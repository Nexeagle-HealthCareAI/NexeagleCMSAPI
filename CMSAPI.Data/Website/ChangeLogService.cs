using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Website;

/// <summary>Writing to the change log, from wherever a change goes live (page text, pull requests, undo).</summary>
public static class ChangeLog
{
    public static PageSnapshot Snapshot(SitePageText t) => new()
    {
        Title = t.Title, Description = t.Description, Intro = t.Intro, FaqJson = t.FaqJson, SectionsJson = t.SectionsJson,
        LinksJson = t.LinksJson, IntroHi = t.IntroHi, AboutJson = t.AboutJson,
    };

    public static void Restore(SitePageText t, PageSnapshot s)
    {
        t.Title = s.Title; t.Description = s.Description; t.Intro = s.Intro; t.FaqJson = s.FaqJson; t.SectionsJson = s.SectionsJson;
        t.LinksJson = s.LinksJson; t.IntroHi = s.IntroHi; t.AboutJson = s.AboutJson;
    }

    /// <summary>Automatic changes that went live on the site today (India time), undos included.</summary>
    public static Task<int> AutomaticTodayAsync(CmsDbContext db, string site, DateTime utcNow, CancellationToken ct)
    {
        var since = ChangeRules.IndiaMidnightUtc(utcNow);
        return db.SiteChanges.CountAsync(c => c.Site == site && c.Automatic && c.CreatedAt >= since, ct);
    }

    /// <summary>Adds a row; the caller saves.</summary>
    public static SiteChange Add(CmsDbContext db, string site, string kind, string? path, string title, string? why, string byName, bool automatic,
        PageSnapshot? before, PageSnapshot? after, int? pullNumber, DateTime at, Guid? undoOf = null)
    {
        static string? Cut(string? s, int max) => s == null ? null : s.Length > max ? s[..max] : s;
        var row = new SiteChange
        {
            ChangeId = Guid.NewGuid(), Site = site, Kind = kind, Path = path, Title = Cut(title, 300)!, Why = Cut(why, 1000), ByName = Cut(byName, 200)!,
            Automatic = automatic, BeforeJson = ChangeRules.Write(before), AfterJson = ChangeRules.Write(after), PullNumber = pullNumber, UndoOf = undoOf,
            CreatedAt = at,
        };
        db.SiteChanges.Add(row);
        return row;
    }
}

/// <summary>See IChangeLog.</summary>
public class ChangeLogService : IChangeLog
{
    private readonly CmsDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _config;
    private readonly ISeoMonitorService? _seo;
    private readonly ILogger<ChangeLogService>? _logger;
    private readonly Func<DateTime> _now;

    public ChangeLogService(CmsDbContext db, IMemoryCache cache, IConfiguration config, ILogger<ChangeLogService> logger, ISeoMonitorService? seo = null)
        : this(db, cache, config, logger, seo, () => DateTime.UtcNow) { }

    internal ChangeLogService(CmsDbContext db, IMemoryCache cache, IConfiguration config, ILogger<ChangeLogService>? logger, ISeoMonitorService? seo, Func<DateTime> now)
    {
        _db = db; _cache = cache; _config = config; _logger = logger; _seo = seo; _now = now;
    }

    private string Base(string site) =>
        (_config[site == "nexeagle" ? "Website:NexEagleUrl" : "Website:DoctorDekhoUrl"] ?? WebsiteRules.DefaultBase(site)).TrimEnd('/');

    private static PageStat? Stat(int? imp, int? clicks, decimal? pos) => imp == null ? null : new PageStat { Impressions = imp.Value, Clicks = clicks ?? 0, Position = pos };

    /// <summary>Why a change cannot be undone now, or null when it can.</summary>
    internal static string? UndoBlocker(SiteChange c, IReadOnlyCollection<SiteChange> laterOnSamePage)
    {
        if (c.UndoneAt != null) return "It has already been undone.";
        if (c.Kind == "pull-request") return "A code change is undone with Roll back on the Deploys tab (Dev), or by reverting it in GitHub.";
        if (c.Kind == "undo") return "This is an undo; put the text back by editing the page.";
        if (c.Path == null || c.BeforeJson == null) return "There is no earlier text kept for it.";
        if (laterOnSamePage.Any(l => l.UndoneAt == null && l.UndoOf != c.ChangeId))
            return "The page has changed again since; undo the newer change first.";
        return null;
    }

    private SiteChangeDto Dto(SiteChange c, IReadOnlyCollection<SiteChange> laterOnSamePage)
    {
        var blocker = UndoBlocker(c, laterOnSamePage);
        return new SiteChangeDto
        {
            ChangeId = c.ChangeId, Kind = c.Kind, Path = c.Path, Url = c.Path == null ? null : Base(c.Site) + c.Path, Title = c.Title, Why = c.Why,
            ByName = c.ByName, Automatic = c.Automatic, PullNumber = c.PullNumber, UndoneAt = c.UndoneAt, UndoneBy = c.UndoneBy,
            Changed = c.Kind == "pull-request" ? new() : ChangeRules.Describe(ChangeRules.Read(c.BeforeJson), ChangeRules.Read(c.AfterJson)),
            CanUndo = blocker == null, UndoNote = blocker, IndexNowAt = c.IndexNowAt, IndexNowNote = c.IndexNowNote,
            Before = Stat(c.BeforeImpressions, c.BeforeClicks, c.BeforePosition), After = Stat(c.AfterImpressions, c.AfterClicks, c.AfterPosition),
            Verdict = c.Verdict, MeasureOn = c.Path != null && c.MeasuredAt == null ? ChangeRules.Windows(c.CreatedAt).MeasureOn : null, CreatedAt = c.CreatedAt,
        };
    }

    public async Task<WorkResult<SiteChangesDto>> ListAsync(string site, int days, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var since = _now().AddDays(-Math.Clamp(days, 1, 365));
        var rows = await _db.SiteChanges.AsNoTracking().Where(c => c.Site == s && c.CreatedAt >= since).OrderByDescending(c => c.CreatedAt).Take(300).ToListAsync(ct);
        var dto = new SiteChangesDto
        {
            Site = s, DailyLimit = ChangeRules.DailyLimit, AutomaticToday = await ChangeLog.AutomaticTodayAsync(_db, s, _now(), ct),
            Better = rows.Count(r => r.Verdict == "better"), Worse = rows.Count(r => r.Verdict == "worse"), Same = rows.Count(r => r.Verdict == "same"),
            Waiting = rows.Count(r => r.Path != null && r.MeasuredAt == null && r.Kind != "pull-request"),
        };
        foreach (var r in rows)
            dto.Items.Add(Dto(r, rows.Where(o => o.Path == r.Path && o.CreatedAt > r.CreatedAt).ToList()));
        return WorkResult<SiteChangesDto>.Success(dto);
    }

    public async Task<WorkResult<SiteChangeDto>> UndoAsync(WebsiteActor actor, Guid changeId, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<SiteChangeDto>.Fail(403, "Undoing a live change needs the website.publish permission.");
        var c = await _db.SiteChanges.FirstOrDefaultAsync(x => x.ChangeId == changeId, ct);
        if (c == null) return WorkResult<SiteChangeDto>.Fail(404, "There is no such change in the log.");
        var later = await _db.SiteChanges.Where(o => o.Site == c.Site && o.Path == c.Path && o.CreatedAt > c.CreatedAt).ToListAsync(ct);
        if (UndoBlocker(c, later) is { } why) return WorkResult<SiteChangeDto>.Fail(409, "Not undone: " + why);
        var now = _now();
        if (actor.Automatic && await ChangeLog.AutomaticTodayAsync(_db, c.Site, now, ct) >= ChangeRules.DailyLimit)
            return WorkResult<SiteChangeDto>.Fail(429, "Today's automatic changes are used up on this site; a person can undo it now.");
        var page = await _db.SitePageTexts.FirstOrDefaultAsync(t => t.Site == c.Site && t.Path == c.Path, ct);
        var back = ChangeRules.Read(c.BeforeJson) ?? new PageSnapshot();
        if (page == null)
        {
            if (back.Empty) return WorkResult<SiteChangeDto>.Fail(409, "Not undone: the page has no CMS text now, which is how it was before.");
            page = new SitePageText { PageTextId = Guid.NewGuid(), Site = c.Site, Path = c.Path!, CreatedAt = now };
            _db.SitePageTexts.Add(page);
        }
        var current = ChangeLog.Snapshot(page);
        // The text that was live before goes back exactly as it was (it was live once already). A draft waiting stays.
        ChangeLog.Restore(page, back);
        page.LiveAt = back.Empty ? null : now;
        page.LiveByName = back.Empty ? null : actor.Name + " (undo)";
        page.UpdatedAt = now;
        c.UndoneAt = now;
        c.UndoneBy = actor.Name;
        var undo = ChangeLog.Add(_db, c.Site, "undo", c.Path, $"Undo: {c.Title}", $"Undid the change of {ChangeRules.IndiaDay(c.CreatedAt):d MMM}.", actor.Name, actor.Automatic,
            current, back, null, now, c.ChangeId);
        await _db.SaveChangesAsync(ct);
        _cache.Remove($"website:public:{c.Site}:texts");
        return WorkResult<SiteChangeDto>.Success(Dto(undo, Array.Empty<SiteChange>()), $"Undone. {c.Path} shows its earlier text within five minutes.");
    }

    public async Task<int> WorkAsync(CancellationToken ct = default)
    {
        var now = _now();
        var done = 0;

        // IndexNow: tell Bing about pages whose text changed, ten minutes on (the sites refresh CMS text every five).
        if (_seo != null)
        {
            var due = await _db.SiteChanges.Where(c => c.Path != null && c.IndexNowAt == null && c.Kind != "pull-request"
                                                       && c.CreatedAt <= now.AddMinutes(-10) && c.CreatedAt >= now.AddDays(-2)).ToListAsync(ct);
            foreach (var g in due.GroupBy(c => c.Site))
            {
                var paths = g.Select(c => c.Path!).Where(p => p != WebsiteRules.LlmsPath).Distinct().ToList();
                var (ok, note) = paths.Count == 0 ? (true, "Nothing to send for llms.txt.") : await _seo.PingIndexNowAsync(g.Key, paths, ct);
                foreach (var c in g) { c.IndexNowAt = now; c.IndexNowNote = note.Length > 300 ? note[..300] : note; }
                done += g.Count();
                if (!ok) _logger?.LogWarning("IndexNow for {Site}: {Note}", g.Key, note);
            }
            if (due.Count > 0) await _db.SaveChangesAsync(ct);
        }

        // Measure: the week before and the week after, once the second week's figures are in.
        var waiting = await _db.SiteChanges.Where(c => c.Path != null && c.MeasuredAt == null && c.Kind != "pull-request" && c.CreatedAt <= now.AddDays(-12))
            .OrderBy(c => c.CreatedAt).Take(50).ToListAsync(ct);
        foreach (var c in waiting)
        {
            var w = ChangeRules.Windows(c.CreatedAt);
            if (ChangeRules.IndiaDay(now) < w.MeasureOn) continue;
            var path = WebsiteRules.NormalizePath(c.Path);
            var before = (await WebsiteService.PageStatsFor(_db, c.Site, w.BeforeFrom, w.BeforeTo, ct)).GetValueOrDefault(path) ?? new PageStat();
            var after = (await WebsiteService.PageStatsFor(_db, c.Site, w.AfterFrom, w.AfterTo, ct)).GetValueOrDefault(path) ?? new PageStat();
            c.BeforeImpressions = (int)Math.Min(before.Impressions, int.MaxValue); c.BeforeClicks = (int)Math.Min(before.Clicks, int.MaxValue); c.BeforePosition = before.Position;
            c.AfterImpressions = (int)Math.Min(after.Impressions, int.MaxValue); c.AfterClicks = (int)Math.Min(after.Clicks, int.MaxValue); c.AfterPosition = after.Position;
            c.Verdict = c.Path == WebsiteRules.LlmsPath ? "too-little" : ChangeRules.Verdict(before, after);
            c.MeasuredAt = now;
            done++;
        }
        if (waiting.Count > 0) await _db.SaveChangesAsync(ct);
        return done;
    }

    public async Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var since = _now().AddDays(-21);
        var worse = await _db.SiteChanges.AsNoTracking()
            .Where(c => c.Site == s && c.Verdict == "worse" && c.UndoneAt == null && c.MeasuredAt >= since).OrderByDescending(c => c.MeasuredAt).Take(5).ToListAsync(ct);
        return worse.Select(c => new FixItemDto
        {
            Kind = "change-worse", Priority = 2, Path = c.Path, Label = c.Path, Impressions = c.BeforeImpressions ?? 0, Position = c.AfterPosition,
            Title = $"A change made {c.Path} do worse",
            Detail = $"Week before: position {c.BeforePosition?.ToString() ?? "-"}, {c.BeforeClicks} clicks. Week after: position {c.AfterPosition?.ToString() ?? "-"}, {c.AfterClicks} clicks. Changed {ChangeRules.IndiaDay(c.CreatedAt):d MMM} by {c.ByName}.",
            Action = "Open Log and undo it, or improve the page again.",
        }).ToList();
    }
}
