using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Social;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Tells Meta which of its ad leads turned into business (MARKETING-36), so its ads learn to find more hospitals and
/// doctors like them. Two paths, each switched on in Leads → Channels:
/// <list type="bullet">
/// <item>Click-to-WhatsApp ads (Conversions API for business messaging): leads whose first WhatsApp message carried
/// Meta's click id (ctwa_clid). Enquiry is sent as LeadSubmitted, Demo booked as QualifiedLead and Paying as Purchase
/// with the deal value, into the WhatsApp Business Account's dataset. Meta's list of events for this path has nothing
/// that fits Live, so Live is not sent.</item>
/// <item>Facebook and Instagram lead forms (Conversion Leads, CRM dataset): every stage a form lead reaches is sent
/// under its own name with Meta's lead id, hashed phone and email, action_source system_generated and
/// event_source crm.</item>
/// <item>Ads that open a Messenger or Instagram chat (Conversions API for business messaging): hospital and doctor leads
/// with a Messenger or Instagram chat send the same three events as WhatsApp, with the Page and the person's
/// page-scoped id (page_id, page_scoped_user_id) or the Instagram account and the person's Instagram-scoped id
/// (ig_account_id, ig_sid), into the dataset of that Page or Instagram account. Meta credits them only when the chat
/// came from an ad.</item>
/// </list>
/// Each lead, path and stage is sent once (Meta does not remove duplicates here). Meta takes events up to 7 days old,
/// so a stage reached earlier is recorded as skipped. Never sent: names, messages, anything about patients or health.
/// Doctor Dekho's own Facebook and Instagram accounts are left out (patients use them).
/// </summary>
public class MetaOutcomesService : IMetaOutcomes
{
    public const int MaxAttempts = 5;
    public const int MaxAgeDays = 7;
    public const string Source = "NexEagle CMS";

    /// <summary>What each stage is sent as on the WhatsApp path (Meta's supported business-messaging events).</summary>
    public static readonly IReadOnlyDictionary<string, string> WhatsAppEvents = new Dictionary<string, string>
    {
        [LeadStages.Enquiry] = "LeadSubmitted", [LeadStages.DemoBooked] = "QualifiedLead", [LeadStages.Paying] = "Purchase",
    };

    private readonly CmsDbContext _db;
    private readonly IMetaConversions _meta;
    private readonly IWaConnectionStore? _wa;
    private readonly SocialKeys? _keys;
    private readonly ILogger<MetaOutcomesService>? _logger;
    private readonly Func<DateTime> _now;

    public MetaOutcomesService(CmsDbContext db, IMetaConversions meta, IWaConnectionStore? wa = null, SocialKeys? keys = null,
        ILogger<MetaOutcomesService>? logger = null, Func<DateTime>? now = null)
    {
        _db = db;
        _meta = meta;
        _wa = wa;
        _keys = keys;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
    }

    private async Task<MetaResultSettings> SettingsAsync(CancellationToken ct)
    {
        var s = _db.MetaResultSettings.Local.FirstOrDefault(x => x.SettingsId == 1)
                ?? await _db.MetaResultSettings.FirstOrDefaultAsync(x => x.SettingsId == 1, ct);
        if (s != null) return s;
        s = new MetaResultSettings { SettingsId = 1, UpdatedAt = _now() };
        _db.MetaResultSettings.Add(s);
        return s;
    }

    private static bool IsDoctorDekho(SocialAccount a) =>
        $"{a.Name} {a.AdAccountName} {a.PageName}".Replace(" ", "").Contains("doctordekho", StringComparison.OrdinalIgnoreCase);

    // ───────────────────────────── Hashing (Meta's normalising rules) ─────────────────────────────

    public static string Hash(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    /// <summary>Digits only with the country code (India's 91 added to a 10-digit number); null when it is not a phone number.</summary>
    public static string? NormalPhone(string? phone)
    {
        if (string.IsNullOrWhiteSpace(phone)) return null;
        var d = new string(phone.Where(char.IsDigit).ToArray()).TrimStart('0');
        if (d.Length == 10) d = "91" + d;
        return d.Length is >= 11 and <= 15 ? d : null;
    }

    public static string? NormalEmail(string? email)
    {
        var e = email?.Trim().ToLowerInvariant();
        return string.IsNullOrEmpty(e) || !e.Contains('@') ? null : e;
    }

    // ───────────────────────────── When each stage was reached ─────────────────────────────

    /// <summary>For each funnel stage the lead got to, the first time it got there or past it.</summary>
    private async Task<Dictionary<Guid, Dictionary<string, DateTime>>> ReachedAsync(List<CmsSalesLead> leads, CancellationToken ct)
    {
        var ids = leads.Select(l => l.LeadId).ToList();
        var events = new List<LeadStageEvent>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var c = chunk.ToList();
            events.AddRange(await _db.LeadStageEvents.AsNoTracking().Where(e => c.Contains(e.LeadId)).ToListAsync(ct));
        }
        var byLead = events.GroupBy(e => e.LeadId).ToDictionary(g => g.Key, g => g.ToList());
        var result = new Dictionary<Guid, Dictionary<string, DateTime>>();
        foreach (var l in leads)
        {
            var at = new SortedDictionary<int, DateTime> { [0] = l.FirstTouchAt ?? l.CreatedAt };
            void Add(string? stage, DateTime when)
            {
                var i = LeadStages.Index(LeadStages.Normalize(stage));
                if (i < 0) return;
                if (!at.TryGetValue(i, out var x) || when < x) at[i] = when;
            }
            foreach (var e in byLead.GetValueOrDefault(l.LeadId) ?? new List<LeadStageEvent>()) Add(e.ToStage, e.At);
            Add(l.Stage, l.StageAt ?? l.UpdatedAt);
            var max = at.Keys.Max();
            var reached = new Dictionary<string, DateTime>();
            for (var i = 0; i <= max; i++)
                reached[LeadStages.Funnel[i]] = at.Where(kv => kv.Key >= i).Min(kv => kv.Value);
            result[l.LeadId] = reached;
        }
        return result;
    }

    private sealed class Due
    {
        public Guid LeadId;
        public string Stage = "";
        public string EventName = "";
        public DateTime At;
        public JsonObject Event = new();
        public MetaConversionUpload? Earlier;
    }

    // ───────────────────────────── Sending ─────────────────────────────

    public async Task<MetaOutcomeRun> SendDueAsync(CancellationToken ct = default)
    {
        var run = new MetaOutcomeRun();
        var s = await _db.MetaResultSettings.FirstOrDefaultAsync(x => x.SettingsId == 1, ct);
        if (s == null || (!s.WhatsAppOn && !s.FormsOn && !s.ChatsOn)) return run;
        var since = _now().AddDays(-60);
        string? error = null;

        if (s.WhatsAppOn)
        {
            var wa = _wa?.Current;
            if (wa?.WabaId == null || wa.AccessToken == null || s.WaDatasetId == null)
                error = "WhatsApp results are on, but WhatsApp → Setup has no account id or token, or the WhatsApp dataset is not set. Press \"Find the WhatsApp dataset\".";
            else error = await WhatsAppAsync(s, wa, since, run, ct) ?? error;
        }
        if (s.FormsOn)
        {
            if (string.IsNullOrWhiteSpace(s.CrmDatasetId)) error ??= "Lead-form results are on, but no CRM dataset id is entered.";
            else error = await FormsAsync(s, since, run, ct) ?? error;
        }

        if (s.ChatsOn) error = await ChatsAsync(s, since, run, ct) ?? error;

        if (run.Sent > 0) s.LastSentAt = _now();
        if (error != null) { s.LastError = LeadRules.Short(error, 1000); s.LastErrorAt = _now(); }
        else if (run.Sent > 0) s.LastError = null;
        await _db.SaveChangesAsync(ct);
        return run;
    }

    /// <summary>The click id from the first message of a click-to-WhatsApp ad.</summary>
    internal static string? ClickId(string? referralJson)
    {
        if (string.IsNullOrWhiteSpace(referralJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(referralJson);
            return doc.RootElement.TryGetProperty("ctwa_clid", out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString()) ? v.GetString() : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task<string?> WhatsAppAsync(MetaResultSettings s, WaConnectionInfo wa, DateTime since, MetaOutcomeRun run, CancellationToken ct)
    {
        var contacts = await _db.WaContacts.AsNoTracking().Where(c => c.LeadId != null && c.WhoIs != "patient").Select(c => new { c.ContactId, c.LeadId }).ToListAsync(ct);
        if (contacts.Count == 0) return null;
        var contactIds = contacts.Select(c => c.ContactId).ToList();
        var clicks = new Dictionary<Guid, string>();
        foreach (var chunk in contactIds.Chunk(1000))
        {
            var c = chunk.ToList();
            foreach (var m in await _db.WaMessages.AsNoTracking().Where(m => c.Contains(m.ContactId) && m.Direction == "In" && m.ReferralJson != null)
                         .OrderBy(m => m.CreatedAt).Select(m => new { m.ContactId, m.ReferralJson }).ToListAsync(ct))
            {
                var lead = contacts.First(x => x.ContactId == m.ContactId).LeadId!.Value;
                if (!clicks.ContainsKey(lead) && ClickId(m.ReferralJson) is { } clid) clicks[lead] = clid;
            }
        }
        if (clicks.Count == 0) return null;
        var leadIds = clicks.Keys.ToList();
        var leads = await _db.CmsSalesLeads.AsNoTracking().Where(l => leadIds.Contains(l.LeadId) && !l.IsDeleted && l.UpdatedAt >= since).ToListAsync(ct);
        var reached = await ReachedAsync(leads, ct);
        var earlier = await EarlierAsync(leads.Select(l => l.LeadId).ToList(), "whatsapp", ct);

        var due = new List<Due>();
        foreach (var l in leads)
            foreach (var (stage, name) in WhatsAppEvents)
            {
                if (!reached[l.LeadId].TryGetValue(stage, out var at)) continue;
                var before = earlier.GetValueOrDefault((l.LeadId, stage));
                if (before != null && (before.Status != "failed" || before.Attempts >= MaxAttempts)) continue;
                var ev = new JsonObject
                {
                    ["event_name"] = name, ["event_time"] = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                    ["event_id"] = $"{l.LeadId:N}-{stage.Replace(' ', '-').ToLowerInvariant()}",
                    ["action_source"] = "business_messaging", ["messaging_channel"] = "whatsapp",
                    ["user_data"] = new JsonObject { ["whatsapp_business_account_id"] = wa.WabaId, ["ctwa_clid"] = clicks[l.LeadId] },
                };
                if (stage == LeadStages.Paying)
                    ev["custom_data"] = new JsonObject { ["currency"] = "INR", ["value"] = l.DealValue > 0 ? l.DealValue : 0m };
                due.Add(new Due { LeadId = l.LeadId, Stage = stage, EventName = name, At = at, Event = ev, Earlier = before });
            }
        return await SendAsync(due, "whatsapp", wa.GraphVersion, s.WaDatasetId!, wa.AccessToken!, run, ct);
    }

    private async Task<string?> FormsAsync(MetaResultSettings s, DateTime since, MetaOutcomeRun run, CancellationToken ct)
    {
        var accounts = (await _db.SocialAccounts.AsNoTracking().Where(a => a.IsActive).ToListAsync(ct)).Where(a => !IsDoctorDekho(a)).ToList();
        if (accounts.Count == 0) return null;
        var accountIds = accounts.Select(a => a.AccountId).ToList();
        var forms = await _db.SocialLeads.AsNoTracking().Where(x => accountIds.Contains(x.AccountId) && x.MetaLeadId != null && x.ReceivedAt >= since.AddDays(-30))
            .Select(x => new { x.LeadId, x.AccountId, x.MetaLeadId, x.ReceivedAt }).ToListAsync(ct);
        if (forms.Count == 0) return null;
        var byLead = forms.GroupBy(f => f.LeadId).ToDictionary(g => g.Key, g => g.OrderBy(f => f.ReceivedAt).First());
        var leadIds = byLead.Keys.ToList();
        var leads = await _db.CmsSalesLeads.AsNoTracking().Where(l => leadIds.Contains(l.LeadId) && !l.IsDeleted && l.UpdatedAt >= since).ToListAsync(ct);
        var reached = await ReachedAsync(leads, ct);
        var earlier = await EarlierAsync(leads.Select(l => l.LeadId).ToList(), "form", ct);
        var version = _wa?.Current.GraphVersion ?? "v23.0";

        string? error = null;
        foreach (var account in leads.GroupBy(l => byLead[l.LeadId].AccountId))
        {
            var a = accounts.First(x => x.AccountId == account.Key);
            var token = _keys?.Creds(a)?.Token;
            if (token == null) { error = $"The token of {a.Name} in Facebook & Instagram → Setup cannot be read; enter it again."; continue; }
            var due = new List<Due>();
            foreach (var l in account)
            {
                var form = byLead[l.LeadId];
                if (!long.TryParse(form.MetaLeadId, NumberStyles.None, CultureInfo.InvariantCulture, out var metaLeadId)) continue;
                foreach (var (stage, at0) in reached[l.LeadId])
                {
                    var before = earlier.GetValueOrDefault((l.LeadId, stage));
                    if (before != null && (before.Status != "failed" || before.Attempts >= MaxAttempts)) continue;
                    var at = at0 <= form.ReceivedAt ? form.ReceivedAt.AddSeconds(1) : at0;   // Meta drops events before the lead itself
                    var user = new JsonObject { ["lead_id"] = metaLeadId };
                    if (NormalPhone(l.Mobile) is { } ph) user["ph"] = new JsonArray(Hash(ph));
                    if (NormalEmail(l.Email) is { } em) user["em"] = new JsonArray(Hash(em));
                    due.Add(new Due
                    {
                        LeadId = l.LeadId, Stage = stage, EventName = stage, At = at, Earlier = before,
                        Event = new JsonObject
                        {
                            ["event_name"] = stage, ["event_time"] = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                            ["event_id"] = $"{l.LeadId:N}-{stage.Replace(' ', '-').ToLowerInvariant()}",
                            ["action_source"] = "system_generated", ["user_data"] = user,
                            ["custom_data"] = new JsonObject { ["lead_event_source"] = Source, ["event_source"] = "crm" },
                        },
                    });
                }
            }
            error = await SendAsync(due, "form", version, s.CrmDatasetId!.Trim(), token, run, ct) ?? error;
        }
        return error;
    }

    internal static Dictionary<string, string> ChatDatasets(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? new(); }
        catch (JsonException) { return new(); }
    }

    private static string? DatasetKey(SocialAccount a, string channel) =>
        channel == "instagram" ? (a.IgUserId is { } ig ? $"ig:{ig}" : null) : (a.PageId is { } page ? $"page:{page}" : null);

    private async Task<string?> ChatsAsync(MetaResultSettings s, DateTime since, MetaOutcomeRun run, CancellationToken ct)
    {
        var datasets = ChatDatasets(s.ChatDatasetsJson);
        if (datasets.Count == 0) return "Chat results are on, but no Page or Instagram dataset is found yet. Press \"Find the Page and Instagram datasets\".";
        var accounts = (await _db.SocialAccounts.AsNoTracking().Where(a => a.IsActive).ToListAsync(ct)).Where(a => !IsDoctorDekho(a)).ToDictionary(a => a.AccountId);
        if (accounts.Count == 0) return null;
        var accountIds = accounts.Keys.ToList();
        var contacts = await _db.SocialContacts.AsNoTracking()
            .Where(c => c.LeadId != null && c.WhoIs != "patient" && accountIds.Contains(c.AccountId) && (c.Channel == "messenger" || c.Channel == "instagram"))
            .OrderBy(c => c.CreatedAt).Select(c => new { c.LeadId, c.AccountId, c.Channel, c.ExternalId }).ToListAsync(ct);
        var firstChat = contacts.Where(c => !string.IsNullOrWhiteSpace(c.ExternalId)).GroupBy(c => c.LeadId!.Value).ToDictionary(g => g.Key, g => g.First());
        if (firstChat.Count == 0) return null;
        var leadIds = firstChat.Keys.ToList();
        var leads = await _db.CmsSalesLeads.AsNoTracking().Where(l => leadIds.Contains(l.LeadId) && !l.IsDeleted && l.UpdatedAt >= since).ToListAsync(ct);
        var reached = await ReachedAsync(leads, ct);
        var version = _wa?.Current.GraphVersion ?? "v23.0";

        string? error = null;
        foreach (var group in leads.GroupBy(l => (firstChat[l.LeadId].AccountId, firstChat[l.LeadId].Channel)))
        {
            var a = accounts[group.Key.AccountId];
            var path = group.Key.Channel;
            var key = DatasetKey(a, path);
            if (key == null || !datasets.TryGetValue(key, out var dataset)) continue;
            var token = _keys?.Creds(a)?.Token;
            if (token == null) { error = $"The token of {a.Name} in Facebook & Instagram → Setup cannot be read; enter it again."; continue; }
            var earlier = await EarlierAsync(group.Select(l => l.LeadId).ToList(), path, ct);
            var due = new List<Due>();
            foreach (var l in group)
                foreach (var (stage, name) in WhatsAppEvents)
                {
                    if (!reached[l.LeadId].TryGetValue(stage, out var at)) continue;
                    var before = earlier.GetValueOrDefault((l.LeadId, stage));
                    if (before != null && (before.Status != "failed" || before.Attempts >= MaxAttempts)) continue;
                    var user = path == "instagram"
                        ? new JsonObject { ["ig_account_id"] = a.IgUserId, ["ig_sid"] = firstChat[l.LeadId].ExternalId }
                        : new JsonObject { ["page_id"] = a.PageId, ["page_scoped_user_id"] = firstChat[l.LeadId].ExternalId };
                    var ev = new JsonObject
                    {
                        ["event_name"] = name, ["event_time"] = new DateTimeOffset(DateTime.SpecifyKind(at, DateTimeKind.Utc)).ToUnixTimeSeconds(),
                        ["event_id"] = $"{l.LeadId:N}-{path}-{stage.Replace(' ', '-').ToLowerInvariant()}",
                        ["action_source"] = "business_messaging", ["messaging_channel"] = path, ["user_data"] = user,
                    };
                    if (stage == LeadStages.Paying) ev["custom_data"] = new JsonObject { ["currency"] = "INR", ["value"] = l.DealValue > 0 ? l.DealValue : 0m };
                    due.Add(new Due { LeadId = l.LeadId, Stage = stage, EventName = name, At = at, Event = ev, Earlier = before });
                }
            error = await SendAsync(due, path, version, dataset, token, run, ct) ?? error;
        }
        return error;
    }

    private async Task<Dictionary<(Guid, string), MetaConversionUpload>> EarlierAsync(List<Guid> leadIds, string path, CancellationToken ct)
    {
        var all = new List<MetaConversionUpload>();
        foreach (var chunk in leadIds.Chunk(1000))
        {
            var c = chunk.ToList();
            all.AddRange(await _db.MetaConversionUploads.Where(u => u.Path == path && c.Contains(u.LeadId)).ToListAsync(ct));
        }
        return all.ToDictionary(u => (u.LeadId, u.Stage));
    }

    private void Record(Due d, string path, string status, string? error, string? trace)
    {
        var now = _now();
        if (d.Earlier != null)
        {
            d.Earlier.Status = status;
            d.Earlier.Attempts++;
            d.Earlier.Error = error;
            d.Earlier.TraceId = trace;
            d.Earlier.SentAt = now;
            d.Earlier.EventTime = d.At;
            return;
        }
        _db.MetaConversionUploads.Add(new MetaConversionUpload
        {
            UploadId = Guid.NewGuid(), LeadId = d.LeadId, Path = path, Stage = d.Stage, EventName = d.EventName, EventTime = d.At,
            Status = status, Error = error, TraceId = trace, SentAt = now,
        });
    }

    /// <summary>Sends in batches of 100; a stage reached more than 7 days ago is recorded as skipped. Returns Meta's error, if any.</summary>
    private async Task<string?> SendAsync(List<Due> due, string path, string version, string dataset, string token, MetaOutcomeRun run, CancellationToken ct)
    {
        var now = _now();
        var oldest = now.AddDays(-MaxAgeDays);
        foreach (var d in due.Where(d => d.At < oldest))
        {
            Record(d, path, "skipped", $"Reached on {d.At.AddHours(5.5):d MMM yyyy}, more than {MaxAgeDays} days before it could be sent; Meta does not take older events.", null);
            run.Skipped++;
        }
        string? error = null;
        foreach (var batch in due.Where(d => d.At >= oldest).OrderBy(d => d.At).Chunk(100))
        {
            var events = new JsonArray(batch.Select(d => d.Event.DeepClone()).ToArray());
            try
            {
                var r = await _meta.SendAsync(version, dataset, token, events, ct);
                foreach (var d in batch) Record(d, path, "sent", null, r.TraceId);
                run.Sent += batch.Length;
            }
            catch (MetaConversionsException ex)
            {
                foreach (var d in batch) Record(d, path, "failed", LeadRules.Short(ex.Message, 1000), ex.TraceId);
                run.Failed += batch.Length;
                error = ex.Message;
                _logger?.LogWarning("Meta results ({Path}): {Count} events failed: {Message}", path, batch.Length, ex.Message);
            }
        }
        await _db.SaveChangesAsync(ct);
        return error;
    }

    // ───────────────────────────── Status and settings ─────────────────────────────

    public async Task<MetaResultsDto> StatusAsync(CancellationToken ct = default)
    {
        var s = await _db.MetaResultSettings.AsNoTracking().FirstOrDefaultAsync(x => x.SettingsId == 1, ct) ?? new MetaResultSettings();
        var wa = _wa?.Current;
        var accounts = (await _db.SocialAccounts.AsNoTracking().Where(a => a.IsActive && a.TokenEnc != null).ToListAsync(ct)).Where(a => !IsDoctorDekho(a)).ToList();
        var since = _now().AddDays(-30);
        var uploads = await _db.MetaConversionUploads.AsNoTracking().Where(u => u.SentAt >= since).ToListAsync(ct);
        var errorRows = uploads.Where(u => u.Status == "failed").OrderByDescending(u => u.SentAt).Take(10).ToList();
        var errIds = errorRows.Select(e => e.LeadId).ToList();
        var names = await _db.CmsSalesLeads.AsNoTracking().Where(l => errIds.Contains(l.LeadId)).ToDictionaryAsync(l => l.LeadId, l => l.HospitalName, ct);
        var accountIds = accounts.Select(a => a.AccountId).ToList();
        var waLeads = await _db.WaContacts.AsNoTracking().Where(c => c.LeadId != null && _db.WaMessages.Any(m => m.ContactId == c.ContactId && m.ReferralJson != null && m.ReferralJson.Contains("ctwa_clid")))
            .Select(c => c.LeadId).Distinct().CountAsync(ct);
        var chatDatasets = ChatDatasets(s.ChatDatasetsJson);
        var chatList = new List<MetaChatDataset>();
        foreach (var a in accounts)
        {
            if (a.PageId != null) chatList.Add(new MetaChatDataset { Account = a.Name, Channel = "messenger", OwnerId = a.PageId, DatasetId = chatDatasets.GetValueOrDefault($"page:{a.PageId}") });
            if (a.IgUserId != null) chatList.Add(new MetaChatDataset { Account = a.Name, Channel = "instagram", OwnerId = a.IgUserId, DatasetId = chatDatasets.GetValueOrDefault($"ig:{a.IgUserId}") });
        }
        var chatLeads = await _db.SocialContacts.AsNoTracking()
            .Where(c => c.LeadId != null && c.WhoIs != "patient" && accountIds.Contains(c.AccountId) && (c.Channel == "messenger" || c.Channel == "instagram"))
            .Select(c => c.LeadId).Distinct().CountAsync(ct);
        return new MetaResultsDto
        {
            WhatsAppOn = s.WhatsAppOn, FormsOn = s.FormsOn, ChatsOn = s.ChatsOn, ChatDatasets = chatList, ChatLeads = chatLeads, WaDatasetId = s.WaDatasetId, CrmDatasetId = s.CrmDatasetId,
            WhatsAppConnected = wa?.WabaId != null && wa.AccessToken != null,
            FormAccounts = accounts.Select(a => a.Name).ToList(),
            LastSentAt = s.LastSentAt, LastError = s.LastError, LastErrorAt = s.LastErrorAt,
            WhatsAppLeads = waLeads,
            FormLeads = await _db.SocialLeads.AsNoTracking().Where(x => accountIds.Contains(x.AccountId) && x.MetaLeadId != null).Select(x => x.LeadId).Distinct().CountAsync(ct),
            Rows = uploads.GroupBy(u => (u.Path, u.Stage, u.EventName)).Select(g => new MetaResultRow
            {
                Path = g.Key.Path, Stage = g.Key.Stage, EventName = g.Key.EventName,
                Sent = g.Count(u => u.Status == "sent"), Failed = g.Count(u => u.Status == "failed"), Skipped = g.Count(u => u.Status == "skipped"),
            }).OrderBy(r => r.Path).ThenBy(r => LeadStages.Index(r.Stage)).ToList(),
            Errors = errorRows.Select(e => new MetaResultError { LeadId = e.LeadId, Lead = names.GetValueOrDefault(e.LeadId) ?? "", Path = e.Path, Stage = e.Stage, Error = e.Error ?? "", At = e.SentAt }).ToList(),
            EventNames = new()
            {
                ["whatsapp"] = WhatsAppEvents.ToDictionary(kv => kv.Key, kv => kv.Value),
                ["messenger"] = WhatsAppEvents.ToDictionary(kv => kv.Key, kv => kv.Value),
                ["instagram"] = WhatsAppEvents.ToDictionary(kv => kv.Key, kv => kv.Value),
                ["form"] = LeadStages.Funnel.ToDictionary(x => x, x => x),
            },
        };
    }

    public async Task<WorkResult<MetaResultsDto>> SaveAsync(LeadActor actor, MetaResultsSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<MetaResultsDto>.Fail(403, "You can't change this (needs marketing.manage).");
        var s = await SettingsAsync(ct);
        if (save.CrmDatasetId != null)
        {
            var id = save.CrmDatasetId.Trim();
            if (id.Length > 0 && !id.All(char.IsDigit)) return WorkResult<MetaResultsDto>.Fail(400, "The CRM dataset id is a number, from Meta Events Manager → the dataset → Settings.");
            s.CrmDatasetId = id.Length == 0 ? null : id;
        }
        if (save.WhatsAppOn == true && s.WaDatasetId == null)
            return WorkResult<MetaResultsDto>.Fail(400, "Find the WhatsApp dataset first, so the CMS knows where to send.");
        if (save.FormsOn == true && s.CrmDatasetId == null)
            return WorkResult<MetaResultsDto>.Fail(400, "Enter the CRM dataset id first.");
        if (save.ChatsOn == true && ChatDatasets(s.ChatDatasetsJson).Count == 0)
            return WorkResult<MetaResultsDto>.Fail(400, "Find the Page and Instagram datasets first, so the CMS knows where to send.");
        if (save.ChatsOn is { } chats) s.ChatsOn = chats;
        if (save.WhatsAppOn is { } w) s.WhatsAppOn = w;
        if (save.FormsOn is { } f) s.FormsOn = f;
        s.UpdatedByUserId = actor.UserId;
        s.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<MetaResultsDto>.Success(await StatusAsync(ct), "Saved.");
    }

    public async Task<WorkResult<MetaResultsDto>> WhatsAppDatasetAsync(LeadActor actor, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<MetaResultsDto>.Fail(403, "You can't change this (needs marketing.manage).");
        var wa = _wa?.Current;
        if (wa?.WabaId == null || wa.AccessToken == null) return WorkResult<MetaResultsDto>.Fail(400, "WhatsApp → Setup has no WhatsApp Business Account id or token yet.");
        try
        {
            var id = await _meta.WhatsAppDatasetAsync(wa.GraphVersion, wa.WabaId, wa.AccessToken, ct);
            var s = await SettingsAsync(ct);
            s.WaDatasetId = id;
            s.UpdatedByUserId = actor.UserId;
            s.UpdatedAt = _now();
            await _db.SaveChangesAsync(ct);
            return WorkResult<MetaResultsDto>.Success(await StatusAsync(ct), $"WhatsApp dataset {id} found.");
        }
        catch (MetaConversionsException ex) { return WorkResult<MetaResultsDto>.Fail(400, ex.Message); }
    }

    public async Task<WorkResult<MetaResultsDto>> ChatDatasetsAsync(LeadActor actor, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<MetaResultsDto>.Fail(403, "You can't change this (needs marketing.manage).");
        var accounts = (await _db.SocialAccounts.AsNoTracking().Where(a => a.IsActive).ToListAsync(ct)).Where(a => !IsDoctorDekho(a)).ToList();
        if (accounts.Count == 0) return WorkResult<MetaResultsDto>.Fail(400, "There is no NexEagle account in Facebook & Instagram → Setup yet.");
        var s = await SettingsAsync(ct);
        var found = ChatDatasets(s.ChatDatasetsJson);
        var problems = new List<string>();
        var version = _wa?.Current.GraphVersion ?? "v23.0";
        foreach (var a in accounts)
        {
            var token = _keys?.Creds(a)?.Token;
            if (token == null) { problems.Add($"{a.Name}: the token cannot be read; enter it again in Facebook & Instagram → Setup."); continue; }
            foreach (var (owner, key, label) in new[] { (a.PageId, a.PageId is { } p ? $"page:{p}" : null, "Facebook Page"), (a.IgUserId, a.IgUserId is { } i ? $"ig:{i}" : null, "Instagram account") })
            {
                if (owner == null || key == null) continue;
                try { found[key] = await _meta.DatasetAsync(version, owner, token, ct); }
                catch (MetaConversionsException ex) { problems.Add($"{a.Name} {label}: {ex.Message}"); }
            }
        }
        if (found.Count == 0) return WorkResult<MetaResultsDto>.Fail(400, problems.Count > 0 ? string.Join(" ", problems) : "No Facebook Page or Instagram account is set in Facebook & Instagram → Setup.");
        s.ChatDatasetsJson = JsonSerializer.Serialize(found);
        s.UpdatedByUserId = actor.UserId;
        s.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        var message = $"{found.Count} dataset{(found.Count == 1 ? "" : "s")} found." + (problems.Count > 0 ? " Not found: " + string.Join(" ", problems) : "");
        return WorkResult<MetaResultsDto>.Success(await StatusAsync(ct), message);
    }
}
