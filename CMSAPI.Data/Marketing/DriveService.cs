using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Marketing;

/// <summary>Marketing → 1,000-doctor drive (script 60). Joins are recorded by DriveShared; this reads and counts them.</summary>
public class DriveService : IDriveService
{
    private readonly CmsDbContext _db;
    private readonly Func<DateTime> _now;

    public DriveService(CmsDbContext db) : this(db, () => DateTime.UtcNow) { }

    internal DriveService(CmsDbContext db, Func<DateTime> now)
    {
        _db = db;
        _now = now;
    }

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);

    private async Task<DriveSettings> RowAsync(CancellationToken ct)
    {
        var row = await _db.DriveSettings.FirstOrDefaultAsync(s => s.SettingsId == 1, ct);
        if (row != null) return row;
        row = new DriveSettings { SettingsId = 1, UpdatedAt = _now() };
        _db.DriveSettings.Add(row);
        await _db.SaveChangesAsync(ct);
        return row;
    }

    private sealed record JoinRow(DriveJoin J, CmsSalesLead? Lead, WaContact? Contact);

    private async Task<List<JoinRow>> JoinsAsync(CancellationToken ct)
    {
        var joins = await _db.DriveJoins.AsNoTracking().ToListAsync(ct);
        var leadIds = joins.Where(j => j.LeadId != null).Select(j => j.LeadId!.Value).Distinct().ToList();
        var contactIds = joins.Where(j => j.ContactId != null).Select(j => j.ContactId!.Value).Distinct().ToList();
        var leads = await _db.CmsSalesLeads.AsNoTracking().Where(l => leadIds.Contains(l.LeadId)).ToDictionaryAsync(l => l.LeadId, ct);
        var contacts = await _db.WaContacts.AsNoTracking().Where(c => contactIds.Contains(c.ContactId)).ToDictionaryAsync(c => c.ContactId, ct);
        return joins.Select(j => new JoinRow(j,
            j.LeadId is { } l && leads.TryGetValue(l, out var lead) && !lead.IsDeleted ? lead : null,
            j.ContactId is { } c && contacts.TryGetValue(c, out var contact) ? contact : null)).ToList();
    }

    private static string StageOf(JoinRow r) =>
        DriveRules.IsLive(r.Lead?.Stage) ? "Live"
        : DriveRules.IsDemo(r.Lead?.Stage) ? "Demo"
        : LeadStages.IsLost(r.Lead?.Stage) ? "Lost"
        : r.Contact is { NeedsPerson: true } || (r.Contact?.Stage == "New" && (r.Lead?.Stage == null || LeadStages.Normalize(r.Lead.Stage) == LeadStages.Enquiry)) ? "Waiting"
        : "Talking";

    public async Task<DriveOverviewDto> OverviewAsync(CancellationToken ct = default)
    {
        var s = await RowAsync(ct);
        var rows = await JoinsAsync(ct);
        var links = await _db.DriveLinks.AsNoTracking().ToListAsync(ct);
        var pieceIds = links.Where(l => l.ContentId != null).Select(l => l.ContentId!.Value).Distinct().ToList();
        var titles = await _db.KeywordContent.AsNoTracking().Where(k => pieceIds.Contains(k.ContentId)).ToDictionaryAsync(k => k.ContentId, k => k.Title, ct);
        string? LinkName(string code)
        {
            var l = links.FirstOrDefault(x => x.Code == code);
            return l == null ? null : l.ContentId is { } c && titles.TryGetValue(c, out var t) ? t : l.Label ?? l.Code;
        }

        DriveCountRow Count(string key, string label, IEnumerable<JoinRow> list)
        {
            var l = list.ToList();
            var best = l.Where(r => r.J.Code != null).GroupBy(r => r.J.Code!).OrderByDescending(g => g.Count()).Select(g => LinkName(g.Key)).FirstOrDefault(n => n != null);
            return new DriveCountRow
            {
                Key = key, Label = label, Joined = l.Count, Demo = l.Count(r => DriveRules.IsDemo(r.Lead?.Stage)), Live = l.Count(r => DriveRules.IsLive(r.Lead?.Stage)), Best = best,
            };
        }

        var platforms = rows.GroupBy(r => r.J.Via == "form" && r.J.Platform == null ? "form" : r.J.Platform ?? "unknown")
            .Select(g => Count(g.Key, g.Key == "form" ? "nexeagle.com form" : g.Key == "unknown" ? "Code not known" : DriveRules.Label(g.Key), g))
            .OrderByDescending(x => x.Joined).ToList();
        var states = rows.Where(r => !string.IsNullOrWhiteSpace(r.Lead?.State)).GroupBy(r => r.Lead!.State!.Trim())
            .Select(g => Count(g.Key, g.Key, g)).OrderByDescending(x => x.Joined).ThenBy(x => x.Label).ToList();

        var products = LeadRules.ProductNames
            .Select(n => Count(n, n, rows.Where(r => LeadProducts(r.Lead?.Products).Contains(n, StringComparer.OrdinalIgnoreCase))))
            .ToList();

        return new DriveOverviewDto
        {
            Products = products,
            Target = s.Target, StartsOn = s.StartsOn, Joined = rows.Count,
            Demo = rows.Count(r => DriveRules.IsDemo(r.Lead?.Stage)), Live = rows.Count(r => DriveRules.IsLive(r.Lead?.Stage)),
            Waiting = rows.Count(r => StageOf(r) == "Waiting"),
            Platforms = platforms, States = states, NoState = rows.Count(r => string.IsNullOrWhiteSpace(r.Lead?.State)),
            Latest = rows.OrderByDescending(r => r.J.JoinedAt).Take(25).Select(r => new DriveJoinDto
            {
                JoinId = r.J.JoinId, Via = r.J.Via, Code = r.J.Code, Platform = r.J.Platform,
                PlatformLabel = r.J.Platform != null ? DriveRules.Label(r.J.Platform) : r.J.Via == "form" ? "nexeagle.com form" : "Code not known",
                Who = r.Lead?.ContactName ?? r.Contact?.Name ?? r.Contact?.ProfileName ?? (r.Contact != null ? "+" + r.Contact.Phone : "A doctor"),
                City = r.Lead?.City, State = r.Lead?.State, Stage = StageOf(r), ContactId = r.J.ContactId, LeadId = r.J.LeadId, JoinedAt = r.J.JoinedAt,
            }).ToList(),
        };
    }

    private static string[] LeadProducts(string? csv) =>
        (csv ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    public async Task<List<DriveLinkDto>> LinksAsync(CancellationToken ct = default)
    {
        var s = await RowAsync(ct);
        var links = await _db.DriveLinks.AsNoTracking().OrderByDescending(l => l.CreatedAt).ToListAsync(ct);
        var rows = await JoinsAsync(ct);
        var pieceIds = links.Where(l => l.ContentId != null).Select(l => l.ContentId!.Value).Distinct().ToList();
        var titles = await _db.KeywordContent.AsNoTracking().Where(k => pieceIds.Contains(k.ContentId)).ToDictionaryAsync(k => k.ContentId, k => k.Title, ct);
        return links.Select(l => Dto(l, s, titles, rows)).ToList();
    }

    private static DriveLinkDto Dto(DriveLink l, DriveSettings s, IReadOnlyDictionary<Guid, string> titles, IReadOnlyCollection<JoinRow> rows)
    {
        var mine = rows.Where(r => r.J.Code == l.Code).ToList();
        return new DriveLinkDto
        {
            LinkId = l.LinkId, Code = l.Code, Platform = l.Platform, PlatformLabel = DriveRules.Label(l.Platform), ContentId = l.ContentId,
            PieceTitle = l.ContentId is { } c && titles.TryGetValue(c, out var t) ? t : null, Label = l.Label, Opens = l.Opens,
            Url = l.Opens == "page" ? DriveRules.PageLink(s.PageUrl, l.Platform, l.Code) : DriveRules.WhatsAppLink(s.WaNumber, l.Code),
            Joined = mine.Count, Live = mine.Count(r => DriveRules.IsLive(r.Lead?.Stage)), CreatedBy = l.CreatedByName, CreatedAt = l.CreatedAt,
        };
    }

    public async Task<WorkResult<DriveLinkDto>> CreateLinkAsync(DriveActor actor, DriveLinkSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<DriveLinkDto>(403, "Making drive links needs \"Sort keywords, make topics and plan content\".");
        var platform = save.Platform?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!DriveRules.IsPlatform(platform)) return Fail<DriveLinkDto>(400, "Platform is one of " + string.Join(", ", DriveRules.Platforms.Select(p => p.Key)) + ".");
        var opens = string.IsNullOrWhiteSpace(save.Opens) ? "whatsapp" : save.Opens.Trim().ToLowerInvariant();
        if (!DriveRules.Opens.Contains(opens)) return Fail<DriveLinkDto>(400, "A link opens whatsapp or page.");
        var label = string.IsNullOrWhiteSpace(save.Label) ? null : save.Label.Trim();
        if (label?.Length > 200) return Fail<DriveLinkDto>(400, "The label can be up to 200 characters.");

        KeywordContent? piece = null;
        DateOnly? day = null;
        if (save.ContentId is { } cid)
        {
            piece = await _db.KeywordContent.AsNoTracking().FirstOrDefaultAsync(k => k.ContentId == cid, ct);
            if (piece == null) return Fail<DriveLinkDto>(404, "That piece is not in the Content Planner.");
            var at = await _db.ContentChannels.AsNoTracking().Where(c => c.ContentId == cid && c.Platform == platform && c.ScheduledAt != null)
                .Select(c => c.ScheduledAt).FirstOrDefaultAsync(ct)
                ?? await _db.ContentChannels.AsNoTracking().Where(c => c.ContentId == cid && c.ScheduledAt != null).OrderBy(c => c.ScheduledAt).Select(c => c.ScheduledAt).FirstOrDefaultAsync(ct);
            day = at is { } a ? ContentPlannerRules.IndiaDay(a) : piece.WeekStart;
        }
        else if (label == null) return Fail<DriveLinkDto>(400, "Choose the post, or say where the link goes (for example \"channel description\").");

        var s = await RowAsync(ct);
        if (opens == "whatsapp" && DriveRules.Number(s.WaNumber) == null) return Fail<DriveLinkDto>(400, "Set the WhatsApp number in the drive settings first.");
        if (opens == "page" && DriveRules.PageLink(s.PageUrl, platform, "XX-0000") == null) return Fail<DriveLinkDto>(400, "Set the drive page (an https address) in the drive settings first.");

        var taken = await _db.DriveLinks.AsNoTracking().Select(l => l.Code).ToListAsync(ct);
        var link = new DriveLink
        {
            LinkId = Guid.NewGuid(), Code = DriveRules.MakeCode(platform, day, label, taken), Platform = platform, ContentId = piece?.ContentId, Label = label,
            Opens = opens, CreatedByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name, CreatedAt = _now(),
        };
        _db.DriveLinks.Add(link);
        await _db.SaveChangesAsync(ct);
        var titles = piece != null ? new Dictionary<Guid, string> { [piece.ContentId] = piece.Title } : new Dictionary<Guid, string>();
        return WorkResult<DriveLinkDto>.Success(Dto(link, s, titles, Array.Empty<JoinRow>()), $"Link {link.Code} made.");
    }

    public async Task<DriveSettingsDto> SettingsAsync(CancellationToken ct = default)
    {
        var s = await RowAsync(ct);
        var rules = await _db.WaAutoRules.AsNoTracking().FirstOrDefaultAsync(r => r.RulesId == 1, ct);
        return new DriveSettingsDto
        {
            WaNumber = s.WaNumber, PageUrl = s.PageUrl, Target = s.Target, StartsOn = s.StartsOn, UpdatedBy = s.UpdatedByName,
            JoinReply = rules?.DriveText, AutoRepliesOn = rules?.IsOn ?? false,
        };
    }

    public async Task<WorkResult<DriveSettingsDto>> SaveSettingsAsync(DriveActor actor, DriveSettingsSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<DriveSettingsDto>(403, "Changing the drive settings needs \"Sort keywords, make topics and plan content\".");
        string? number = null;
        if (!string.IsNullOrWhiteSpace(save.WaNumber))
        {
            number = DriveRules.Number(save.WaNumber);
            if (number == null) return Fail<DriveSettingsDto>(400, "The WhatsApp number needs the country code, for example 91 98765 43210.");
        }
        string? page = null;
        if (!string.IsNullOrWhiteSpace(save.PageUrl))
        {
            page = save.PageUrl.Trim();
            if (page.Length > 400 || DriveRules.PageLink(page, "linkedin", "XX-0000") == null) return Fail<DriveSettingsDto>(400, "The drive page must be an https address, for example https://nexeagle.com/1000-doctors.");
        }
        if (save.Target is { } t && t is < 1 or > 100_000) return Fail<DriveSettingsDto>(400, "The target is between 1 and 100,000 doctors.");
        var s = await RowAsync(ct);
        s.WaNumber = number;
        s.PageUrl = page;
        if (save.Target is { } target) s.Target = target;
        s.StartsOn = save.StartsOn ?? s.StartsOn;
        s.UpdatedByName = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        s.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        return WorkResult<DriveSettingsDto>.Success(await SettingsAsync(ct), "Saved.");
    }
}
