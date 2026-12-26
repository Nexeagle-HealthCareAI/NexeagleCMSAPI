using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Marketing → Leads (MARKETING-34): the funnel for everyone who first came in during a period (how many reached each
/// stage, where they stopped and why, days between stages), what each channel brings and what the paid ones cost, the
/// board of open leads and the Today items (waiting for a reply, demos coming up or to confirm, gone quiet, payments
/// to approve). Reads only; moves are made by <see cref="LeadFunnelService"/>.
/// </summary>
public class LeadReportsService : ILeadReports
{
    private readonly CmsDbContext _db;
    private readonly AppDbContext? _product;
    private readonly IGoogleReportsService? _google;
    private readonly IRadSubscriptionsService? _radPay;
    private readonly ILogger<LeadReportsService>? _logger;
    private readonly Func<DateTime> _now;

    /// <summary>A message waiting this long for the team is shown on Today.</summary>
    public static readonly TimeSpan ReplyWait = TimeSpan.FromMinutes(15);

    public LeadReportsService(CmsDbContext db, AppDbContext? product = null, IGoogleReportsService? google = null, IRadSubscriptionsService? radPay = null,
        ILogger<LeadReportsService>? logger = null, Func<DateTime>? now = null)
    {
        _db = db;
        _product = product;
        _google = google;
        _radPay = radPay;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
    }

    private static DateTime Utc(DateOnly indiaDay) => indiaDay.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc).AddHours(-5.5);
    private DateOnly TodayIndia() => DateOnly.FromDateTime(_now().AddHours(5.5));

    private (DateOnly From, DateOnly To) Range(LeadQuery q)
    {
        var to = q.To ?? TodayIndia();
        var from = q.From ?? to.AddDays(-89);
        if (from > to) (from, to) = (to, from);
        if (to.DayNumber - from.DayNumber > 730) from = to.AddDays(-730);
        return (from, to);
    }

    private sealed class Row
    {
        public CmsSalesLead Lead = null!;
        public DateTime Start;
        public string Channel = "other";
        public string? Detail;
        public int MaxIndex;
        public Dictionary<string, DateTime> ReachedAt = new();
        public string? LostFrom;
    }

    /// <summary>The leads that first came in during the period, with the filters, and how far each got.</summary>
    private async Task<List<Row>> CohortAsync(LeadQuery q, DateOnly from, DateOnly to, Guid? me, CancellationToken ct)
    {
        var a = Utc(from);
        var b = Utc(to.AddDays(1));
        var leads = _db.CmsSalesLeads.AsNoTracking().Where(l => !l.IsDeleted && (l.FirstTouchAt ?? l.CreatedAt) >= a && (l.FirstTouchAt ?? l.CreatedAt) < b);
        if (!string.IsNullOrWhiteSpace(q.Kind)) leads = leads.Where(l => l.Kind == q.Kind);
        if (!string.IsNullOrWhiteSpace(q.Product)) leads = leads.Where(l => l.Products != null && l.Products.Contains(q.Product));
        if (!string.IsNullOrWhiteSpace(q.Town)) leads = leads.Where(l => l.City != null && l.City.Contains(q.Town));
        if (q.Owner == "none") leads = leads.Where(l => l.AssignedToUserId == null);
        else if (q.Owner == "me" && me != null) leads = leads.Where(l => l.AssignedToUserId == me);
        else if (Guid.TryParse(q.Owner, out var o)) leads = leads.Where(l => l.AssignedToUserId == o);
        var list = await leads.ToListAsync(ct);

        var last = q.Credit == "last";
        var rows = list.Select(l => new Row
        {
            Lead = l, Start = l.FirstTouchAt ?? l.CreatedAt,
            Channel = (last ? l.LastTouchChannel : l.FirstTouchChannel) ?? l.FirstTouchChannel ?? LeadRules.ChannelFromLead(l.Source, l.UtmSource, l.UtmMedium, l.UtmCampaign),
            Detail = last ? l.LastTouchDetail ?? l.FirstTouchDetail : l.FirstTouchDetail,
        }).ToList();
        if (!string.IsNullOrWhiteSpace(q.Channel))
            rows = rows.Where(r => r.Channel == q.Channel || r.Channel.StartsWith(q.Channel + ".", StringComparison.Ordinal)).ToList();
        if (rows.Count == 0) return rows;

        var ids = rows.Select(r => r.Lead.LeadId).ToList();
        var events = new List<LeadStageEvent>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var c = chunk.ToList();
            events.AddRange(await _db.LeadStageEvents.AsNoTracking().Where(e => c.Contains(e.LeadId)).ToListAsync(ct));
        }
        var byLead = events.GroupBy(e => e.LeadId).ToDictionary(g => g.Key, g => g.OrderBy(e => e.At).ToList());
        foreach (var r in rows)
        {
            var current = LeadStages.Normalize(r.Lead.Stage);
            r.MaxIndex = LeadStages.Index(current);
            if (r.MaxIndex >= 0) r.ReachedAt.TryAdd(current!, r.Lead.StageAt ?? r.Start);
            foreach (var e in byLead.GetValueOrDefault(r.Lead.LeadId) ?? new List<LeadStageEvent>())
            {
                var toStage = LeadStages.Normalize(e.ToStage);
                var i = LeadStages.Index(toStage);
                if (i >= 0)
                {
                    r.MaxIndex = Math.Max(r.MaxIndex, i);
                    if (!r.ReachedAt.TryGetValue(toStage!, out var at) || e.At < at) r.ReachedAt[toStage!] = e.At;
                }
                if (toStage == LeadStages.Lost) r.LostFrom = LeadStages.Normalize(e.FromStage) ?? e.FromStage;
            }
            r.MaxIndex = Math.Max(r.MaxIndex, 0);           // every lead in the cohort was at least an enquiry
            r.ReachedAt.TryAdd(LeadStages.Enquiry, r.Start);
            if (r.ReachedAt[LeadStages.Enquiry] > r.Start) r.ReachedAt[LeadStages.Enquiry] = r.Start;
            if (current == LeadStages.Lost && r.LostFrom == null) r.LostFrom = LeadStages.Funnel[r.MaxIndex];
        }
        return rows;
    }

    private static double? Median(List<double> xs)
    {
        if (xs.Count == 0) return null;
        xs.Sort();
        var m = xs.Count / 2;
        return Math.Round(xs.Count % 2 == 1 ? xs[m] : (xs[m - 1] + xs[m]) / 2, 1);
    }

    private static double? Days(Row r, string a, string b) =>
        r.ReachedAt.TryGetValue(a, out var x) && r.ReachedAt.TryGetValue(b, out var y) && y >= x ? (y - x).TotalDays : null;

    // ───────────────────────────── Funnel ─────────────────────────────

    public async Task<LeadFunnelDto> FunnelAsync(LeadQuery q, Guid? me, CancellationToken ct = default)
    {
        var (from, to) = Range(q);
        var rows = await CohortAsync(q, from, to, me, ct);
        var d = new LeadFunnelDto { From = from, To = to, Credit = q.Credit == "last" ? "last" : "first" };
        int? prev = null;
        var worst = int.MaxValue;
        foreach (var (stage, i) in LeadStages.Funnel.Select((s, i) => (s, i)))
        {
            var n = rows.Count(r => r.MaxIndex >= i);
            int? pct = prev is null ? null : prev == 0 ? 0 : (int)Math.Round(100.0 * n / prev.Value);
            d.Stages.Add(new LeadStageCount { Stage = stage, Reached = n, MovedOnPct = pct });
            if (pct is { } p && prev > 0 && p < worst) { worst = p; d.BiggestDrop = stage; }
            prev = n;
        }
        d.Enquiries = d.Stages[0].Reached;
        d.Demos = d.Stages[2].Reached;
        d.Live = d.Stages[5].Reached;
        d.Paying = d.Stages[6].Reached;
        d.PayingValue = rows.Where(r => r.MaxIndex >= 6).Sum(r => r.Lead.DealValue);
        d.MedianEnquiryToDemoDays = Median(rows.Select(r => Days(r, LeadStages.Enquiry, LeadStages.DemoBooked)).OfType<double>().ToList());

        // The period before, as long, with the same filters.
        var len = to.DayNumber - from.DayNumber + 1;
        d.PreviousEnquiries = (await CohortAsync(q, from.AddDays(-len), from.AddDays(-1), me, ct)).Count;

        d.Lost = rows.Where(r => LeadStages.IsLost(r.Lead.Stage)).GroupBy(r => r.LostFrom ?? LeadStages.Enquiry)
            .Select(g => new LeadLostRow
            {
                StageLeft = g.Key, Lost = g.Count(),
                TopReason = g.Select(r => (r.Lead.LostReason ?? "Not said").Split(':')[0].Trim()).GroupBy(x => x).OrderByDescending(x => x.Count()).First().Key,
            })
            .OrderBy(x => Math.Max(0, LeadStages.Index(x.StageLeft))).ToList();

        // Days between stages; the first reply is the team's first message after the lead came in.
        var ids = rows.Select(r => r.Lead.LeadId).ToList();
        var firstOut = new Dictionary<Guid, DateTime>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var c = chunk.ToList();
            foreach (var t in await _db.LeadTouches.AsNoTracking().Where(t => c.Contains(t.LeadId) && (t.Kind == "out" || t.Kind == "call" || t.Kind == "visit"))
                         .GroupBy(t => t.LeadId).Select(g => new { g.Key, At = g.Min(x => x.At) }).ToListAsync(ct))
                firstOut[t.Key] = t.At;
        }
        var reply = rows.Where(r => firstOut.TryGetValue(r.Lead.LeadId, out var o) && o >= r.Start).Select(r => (firstOut[r.Lead.LeadId] - r.Start).TotalDays).ToList();
        d.Durations.Add(new LeadDurationRow { From = LeadStages.Enquiry, To = "First reply from the team", MedianDays = Median(reply), Leads = reply.Count });
        foreach (var (a, b) in new[] { (LeadStages.Talking, LeadStages.DemoBooked), (LeadStages.DemoDone, LeadStages.Onboarding), (LeadStages.Onboarding, LeadStages.Live), (LeadStages.Live, LeadStages.Paying) })
        {
            var xs = rows.Select(r => Days(r, a, b)).OfType<double>().ToList();
            d.Durations.Add(new LeadDurationRow { From = a, To = b, MedianDays = Median(xs), Leads = xs.Count });
        }
        d.GoneQuiet = await _db.CmsSalesLeads.CountAsync(l => !l.IsDeleted && l.GoneQuietAt != null, ct);
        return d;
    }

    // ───────────────────────────── Channels ─────────────────────────────

    private static LeadChannelRow Tally(string key, string channel, string? detail, IReadOnlyCollection<Row> rs)
    {
        var e = rs.Count;
        var demos = rs.Count(r => r.MaxIndex >= 2);
        var paying = rs.Count(r => r.MaxIndex >= 6);
        return new LeadChannelRow
        {
            Key = key, Channel = channel, Label = LeadRules.Label(channel), Detail = detail, Enquiries = e, Talking = rs.Count(r => r.MaxIndex >= 1), Demos = demos,
            Live = rs.Count(r => r.MaxIndex >= 5), Paying = paying,
            ToDemoPct = e == 0 ? 0 : (int)Math.Round(100.0 * demos / e), ToPayingPct = e == 0 ? 0 : Math.Round(100.0 * paying / e, 1),
        };
    }

    public async Task<LeadChannelsDto> ChannelsAsync(LeadQuery q, Guid? me, CancellationToken ct = default)
    {
        var (from, to) = Range(q);
        var rows = await CohortAsync(q, from, to, me, ct);
        var byCampaign = q.GroupBy == "campaign";
        var d = new LeadChannelsDto { From = from, To = to, Credit = q.Credit == "last" ? "last" : "first", GroupBy = byCampaign ? "campaign" : "channel" };
        d.Rows = rows.GroupBy(r => byCampaign ? $"{r.Channel}|{r.Detail}" : r.Channel)
            .Select(g => Tally(g.Key, g.First().Channel, byCampaign ? g.First().Detail : null, g.ToList()))
            .OrderByDescending(r => r.Enquiries).ThenBy(r => r.Label).ToList();
        d.Total = Tally("all", "all", null, rows);
        d.Total.Label = "All channels";

        var a = Utc(from);
        var b = Utc(to.AddDays(1));
        var (ctwa, forms, metaNote) = await MetaSpendAsync(from, to, ct);
        var (google, googleNote) = await GoogleSpendAsync(from, to, ct);
        var broadcast = await _db.WaMessages.AsNoTracking()
            .Where(m => m.BroadcastId != null && m.CreatedAt >= a && m.CreatedAt < b
                        && _db.WaContacts.Any(c => c.ContactId == m.ContactId && (c.WhoIs == "hospital" || c.LeadId != null)))
            .SumAsync(m => (decimal?)m.Cost, ct) ?? 0m;
        d.Paid.Add(Paid("meta-ctwa", "Meta · click-to-WhatsApp ads", new[] { "whatsapp.ad" }, ctwa, metaNote, rows));
        d.Paid.Add(Paid("meta-forms", "Meta · lead forms", new[] { "facebook.form", "instagram.form" }, forms, metaNote, rows));
        d.Paid.Add(Paid("google-ads", "Google Ads", new[] { "website.ads", "google.form" }, google, googleNote, rows));
        d.Paid.Add(Paid("wa-broadcast", "WhatsApp broadcasts to hospitals and doctors", new[] { "whatsapp.broadcast" }, Math.Round(broadcast, 2), null, rows));
        return d;
    }

    private static LeadPaidRow Paid(string key, string label, string[] channels, decimal? spend, string? note, List<Row> rows)
    {
        var mine = rows.Where(r => channels.Contains(r.Channel)).ToList();
        var demos = mine.Count(r => r.MaxIndex >= 2);
        var paying = mine.Count(r => r.MaxIndex >= 6);
        return new LeadPaidRow
        {
            Key = key, Label = label, Channels = channels.ToList(), Spend = spend, Note = note, Enquiries = mine.Count, Demos = demos, Paying = paying,
            PerDemo = spend is { } s1 && demos > 0 ? Math.Round(s1 / demos, 0) : null,
            PerPaying = spend is { } s2 && paying > 0 ? Math.Round(s2 / paying, 0) : null,
        };
    }

    /// <summary>
    /// Meta spend in the period from NexEagle's ad accounts (not Doctor Dekho's), split by campaign: a campaign's spend goes
    /// to click-to-WhatsApp ads and lead forms in proportion to the conversations and leads Meta counted for it.
    /// </summary>
    private async Task<(decimal? Ctwa, decimal? Forms, string? Note)> MetaSpendAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        var accounts = await _db.SocialAccounts.AsNoTracking().Where(x => x.AdAccountId != null).Select(x => new { x.AccountId, x.Name, x.AdAccountName }).ToListAsync(ct);
        var mine = accounts.Where(x => !$"{x.Name} {x.AdAccountName}".Replace(" ", "").Contains("doctordekho", StringComparison.OrdinalIgnoreCase)).Select(x => x.AccountId).ToList();
        if (mine.Count == 0) return (null, null, "No NexEagle Meta ad account is connected in Facebook & Instagram → Setup.");
        var a = from.ToDateTime(TimeOnly.MinValue);
        var b = to.ToDateTime(TimeOnly.MinValue);
        var stats = await _db.SocialAdStats.AsNoTracking().Where(s => mine.Contains(s.AccountId) && s.Level == "campaign" && s.Day >= a && s.Day <= b).ToListAsync(ct);
        decimal ctwa = 0, forms = 0, other = 0;
        foreach (var g in stats.GroupBy(s => s.ObjectId))
        {
            var spend = g.Sum(s => s.Spend);
            var conv = g.Sum(s => s.Conversations);
            var leads = g.Sum(s => s.Leads);
            if (conv + leads == 0) { other += spend; continue; }
            ctwa += spend * conv / (conv + leads);
            forms += spend * leads / (conv + leads);
        }
        var note = other > 0 ? $"₹{other:N0} more went on campaigns with no WhatsApp chats or form leads." : null;
        return (Math.Round(ctwa, 0), Math.Round(forms, 0), note);
    }

    /// <summary>Google Ads spend in the period on nexeagle.com's Google account.</summary>
    private async Task<(decimal? Spend, string? Note)> GoogleSpendAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        if (_google == null) return (null, "Google Ads is not set up.");
        var accounts = await _db.GoogleAccounts.AsNoTracking().Where(x => x.Site == "nexeagle" && x.AdsCustomerId != null).Select(x => x.AccountId).ToListAsync(ct);
        if (accounts.Count == 0) return (null, "nexeagle.com's Google Ads account is not connected in Google → Setup.");
        decimal total = 0;
        foreach (var id in accounts)
        {
            try
            {
                var r = await _google.AdsAsync(new GoogleAdsQuery { AccountId = id, From = from, To = to, Level = "campaign" }, ct);
                if (!r.Ok) return (null, r.Message);
                total += r.Data!.Spend;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger?.LogWarning(ex, "Leads: Google Ads spend could not be read.");
                return (null, "Google Ads could not be read just now.");
            }
        }
        return (Math.Round(total, 0), null);
    }

    // ───────────────────────────── Asked ─────────────────────────────

    public async Task<LeadAskedDto> AskedAsync(LeadAskedQuery q, CancellationToken ct = default)
    {
        var to = q.To ?? TodayIndia();
        var from = q.From ?? to.AddDays(-6);
        if (from > to) (from, to) = (to, from);
        if (to.DayNumber - from.DayNumber > 366) from = to.AddDays(-366);
        var len = to.DayNumber - from.DayNumber + 1;
        var a = Utc(from.AddDays(-len));
        var mid = Utc(from);
        var b = Utc(to.AddDays(1));

        var rows = _db.LeadAsked.AsNoTracking().Where(x => x.At >= a && x.At < b);
        if (!string.IsNullOrWhiteSpace(q.Channel)) rows = rows.Where(x => x.Channel == q.Channel || x.Channel.StartsWith(q.Channel + "."));
        if (!string.IsNullOrWhiteSpace(q.Topic)) rows = rows.Where(x => x.Topic == q.Topic);
        if (!string.IsNullOrWhiteSpace(q.Kind)) rows = rows.Where(x => _db.CmsSalesLeads.Any(l => l.LeadId == x.LeadId && l.Kind == q.Kind));
        if (!string.IsNullOrWhiteSpace(q.Product)) rows = rows.Where(x => _db.CmsSalesLeads.Any(l => l.LeadId == x.LeadId && l.Products != null && l.Products.Contains(q.Product)));
        var all = await rows.ToListAsync(ct);
        var now = all.Where(x => x.At >= mid).ToList();
        var before = all.Where(x => x.At < mid).ToList();

        var ids = now.Select(x => x.LeadId).Distinct().ToList();
        var stages = new Dictionary<Guid, string>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var c = chunk.ToList();
            foreach (var l in await _db.CmsSalesLeads.AsNoTracking().Where(l => c.Contains(l.LeadId)).Select(l => new { l.LeadId, l.Stage }).ToListAsync(ct))
                stages[l.LeadId] = LeadStages.Normalize(l.Stage) ?? l.Stage;
        }
        var perTopic = string.IsNullOrWhiteSpace(q.Topic) ? 3 : 30;
        var d = new LeadAskedDto { From = from, To = to, Messages = now.Select(x => x.RefId).Distinct().Count(), Leads = ids.Count };
        foreach (var t in LeadAskedRules.Topics)
        {
            var mine = now.Where(x => x.Topic == t.Key).ToList();
            var prev = before.Count(x => x.Topic == t.Key);
            if (mine.Count == 0 && prev == 0) continue;
            var leads = mine.Select(x => x.LeadId).Distinct().ToList();
            d.Topics.Add(new LeadAskedTopic
            {
                Topic = t.Key, Label = t.Label, Count = mine.Count, Leads = leads.Count, Previous = prev,
                LostAfter = leads.Count(l => stages.GetValueOrDefault(l) == LeadStages.Lost),
                ByArea = mine.GroupBy(x => x.Channel.Split('.')[0]).ToDictionary(g => g.Key, g => g.Count()),
                Examples = mine.OrderByDescending(x => x.At).GroupBy(x => x.Question.ToLowerInvariant()).Select(g => g.First()).Take(perTopic)
                    .Select(x => new LeadAskedExample { Question = x.Question, Channel = x.Channel, ChannelLabel = LeadRules.Label(x.Channel), At = x.At, LeadId = x.LeadId, Stage = stages.GetValueOrDefault(x.LeadId) ?? "" }).ToList(),
            });
        }
        d.Topics = d.Topics.OrderByDescending(t => t.Count).ThenByDescending(t => t.Previous).ThenBy(t => t.Topic == "other" ? 1 : 0).ToList();
        return d;
    }

    // ───────────────────────────── Board and Today ─────────────────────────────

    /// <summary>When each lead's last message started waiting for the team (its last non-automatic message was theirs).</summary>
    private async Task<Dictionary<Guid, DateTime>> WaitingAsync(List<Guid> ids, CancellationToken ct)
    {
        var since = _now().AddDays(-30);
        var result = new Dictionary<Guid, DateTime>();
        foreach (var chunk in ids.Chunk(1000))
        {
            var c = chunk.ToList();
            var touches = await _db.LeadTouches.AsNoTracking().Where(t => c.Contains(t.LeadId) && t.At >= since && (t.Kind == "in" || t.Kind == "out" || t.Kind == "call" || t.Kind == "visit"))
                .Select(t => new { t.LeadId, t.Kind, t.At }).ToListAsync(ct);
            foreach (var g in touches.GroupBy(t => t.LeadId))
            {
                var ordered = g.OrderBy(t => t.At).ToList();
                if (ordered[^1].Kind != "in") continue;
                var lastTeam = ordered.LastOrDefault(t => t.Kind != "in");
                result[g.Key] = ordered.First(t => t.Kind == "in" && (lastTeam == null || t.At > lastTeam.At)).At;
            }
        }
        return result;
    }

    private LeadCardDto Card(CmsSalesLead l, IReadOnlyDictionary<Guid, DateTime> waiting)
    {
        var now = _now();
        var channel = l.FirstTouchChannel ?? LeadRules.ChannelFromLead(l.Source, l.UtmSource, l.UtmMedium, l.UtmCampaign);
        return new LeadCardDto
        {
            LeadId = l.LeadId, Name = l.HospitalName, Kind = l.Kind, Beds = l.BedCount > 0 ? l.BedCount : null, Town = l.City,
            Channel = channel, ChannelLabel = LeadRules.Label(channel), Stage = LeadStages.Normalize(l.Stage) ?? l.Stage,
            DaysInStage = l.StageAt == null ? 0 : Math.Max(0, (int)(now - l.StageAt.Value).TotalDays),
            DemoAt = l.DemoAt, NextStep = l.NextStep, NextStepAt = l.NextStepAt, OwnerId = l.AssignedToUserId, Owner = l.AssignedTo?.FullName,
            GoneQuiet = l.GoneQuietAt != null, WaitingSince = waiting.TryGetValue(l.LeadId, out var w) ? w : null,
            LostReason = LeadStages.IsLost(l.Stage) ? l.LostReason : null, LastContactAt = l.LastContactAt,
        };
    }

    public async Task<LeadBoardDto> BoardAsync(LeadBoardQuery q, Guid? me, CancellationToken ct = default)
    {
        var leads = _db.CmsSalesLeads.AsNoTracking().Include(l => l.AssignedTo).Where(l => !l.IsDeleted);
        if (!q.ShowLost) leads = leads.Where(l => l.Stage != LeadStages.Lost);
        if (!string.IsNullOrWhiteSpace(q.Search))
        {
            var s = q.Search.Trim();
            leads = leads.Where(l => l.HospitalName.Contains(s) || (l.ContactName != null && l.ContactName.Contains(s)) || (l.Mobile != null && l.Mobile.Contains(s)) || (l.City != null && l.City.Contains(s)));
        }
        if (q.Owner == "none") leads = leads.Where(l => l.AssignedToUserId == null);
        else if (q.Owner == "me" && me != null) leads = leads.Where(l => l.AssignedToUserId == me);
        else if (Guid.TryParse(q.Owner, out var o)) leads = leads.Where(l => l.AssignedToUserId == o);
        if (!string.IsNullOrWhiteSpace(q.Channel)) leads = leads.Where(l => l.FirstTouchChannel != null && l.FirstTouchChannel.StartsWith(q.Channel));
        if (q.Quiet) leads = leads.Where(l => l.GoneQuietAt != null);
        var list = await leads.ToListAsync(ct);
        var waiting = await WaitingAsync(list.Select(l => l.LeadId).ToList(), ct);
        if (q.NeedsReply) list = list.Where(l => waiting.ContainsKey(l.LeadId)).ToList();

        var per = Math.Clamp(q.PerStage, 5, 200);
        var d = new LeadBoardDto();
        foreach (var stage in q.ShowLost ? LeadStages.All : LeadStages.Funnel)
        {
            var inStage = list.Where(l => (LeadStages.Normalize(l.Stage) ?? l.Stage) == stage).Select(l => Card(l, waiting))
                .OrderByDescending(c => c.WaitingSince != null).ThenBy(c => c.WaitingSince).ThenBy(c => c.DemoAt ?? DateTime.MaxValue)
                .ThenByDescending(c => c.LastContactAt ?? DateTime.MinValue).ToList();
            d.Columns.Add(new LeadColumnDto { Stage = stage, Count = inStage.Count, Cards = inStage.Take(per).ToList() });
        }
        d.Today = await TodayAsync(me, ct);
        return d;
    }

    public async Task<LeadTodayDto> TodayAsync(Guid? me, CancellationToken ct = default)
    {
        var now = _now();
        var open = await _db.CmsSalesLeads.AsNoTracking().Include(l => l.AssignedTo)
            .Where(l => !l.IsDeleted && l.Stage != LeadStages.Lost && l.Stage != LeadStages.Paying).ToListAsync(ct);
        var waiting = await WaitingAsync(open.Select(l => l.LeadId).ToList(), ct);
        var t = new LeadTodayDto();
        t.Waiting = open.Where(l => waiting.TryGetValue(l.LeadId, out var w) && now - w >= ReplyWait).Select(l => Card(l, waiting)).OrderBy(c => c.WaitingSince).ToList();
        var dayStart = Utc(TodayIndia());
        var dayAfter = dayStart.AddDays(2);
        t.DemosSoon = open.Where(l => l.DemoAt >= now && l.DemoAt < dayAfter).Select(l => Card(l, waiting)).OrderBy(c => c.DemoAt).ToList();
        t.DemoCheck = open.Where(l => l.DemoAt != null && l.DemoAt < now.AddHours(-1) && LeadStages.Normalize(l.Stage) == LeadStages.DemoBooked)
            .Select(l => Card(l, waiting)).OrderBy(c => c.DemoAt).ToList();
        t.GoneQuiet = open.Count(l => l.GoneQuietAt != null);

        var hospitals = open.Where(l => l.HospitalId != null).Select(l => l.HospitalId!.Value).ToList();
        if (_product != null && hospitals.Count > 0)
        {
            try { t.PaymentsWaiting += await _product.HospitalSubscriptionPayments.AsNoTracking().CountAsync(p => hospitals.Contains(p.HospitalId) && p.Status == "PendingApproval", ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger?.LogWarning(ex, "Leads: 1HMS payments could not be read."); }
        }
        var centres = open.Where(l => l.RadCentreId != null).Select(l => l.RadCentreId!.Value).ToHashSet();
        if (_radPay != null && centres.Count > 0)
        {
            try
            {
                if (await _radPay.GetPaymentRequestsAsync() is { } pays)
                    t.PaymentsWaiting += pays.Count(p => centres.Contains(p.HospitalId) && string.Equals(p.Status, "Pending", StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger?.LogWarning(ex, "Leads: 1Rad payments could not be read."); }
        }
        return t;
    }
}
