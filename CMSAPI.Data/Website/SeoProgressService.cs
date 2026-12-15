using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CMSAPI.Data.Website;

/// <summary>
/// Manage Website → Progress (script 54). Rules in ProgressRules. Search figures week by week from KeywordObservations,
/// site health from the monitor and the daily snapshot in SeoProgressDays, team work from the tables the work is done in.
/// </summary>
public class SeoProgressService : ISeoProgressService
{
    private readonly CmsDbContext _db;
    private readonly ISeoMonitorService _seo;
    private readonly IMemoryCache _cache;
    private readonly DateOnly _since;
    private readonly Func<DateTime> _now;

    public SeoProgressService(CmsDbContext db, ISeoMonitorService seo, IMemoryCache cache, IConfiguration config)
        : this(db, seo, cache, DateOnly.TryParse(config["Seo:ProgressSince"], out var d) ? d : ProgressRules.DefaultSince, () => DateTime.UtcNow) { }

    internal SeoProgressService(CmsDbContext db, ISeoMonitorService seo, IMemoryCache cache, DateOnly since, Func<DateTime> now)
    {
        _db = db;
        _seo = seo;
        _cache = cache;
        _since = since;
        _now = now;
    }

    private DateOnly IndiaToday => DateOnly.FromDateTime(_now().AddHours(5.5));

    private async Task<Dictionary<string, string>> CityIdsAsync(string site, CancellationToken ct) =>
        (await _db.SitePlaces.AsNoTracking().Where(p => p.Site == site && p.Area == null).ToListAsync(ct))
            .GroupBy(p => WebsiteRules.CityId(p.City, p.State)).ToDictionary(g => g.Key, g => g.First().City);

    private async Task<(int Indexed, int NotIndexed, int Problems, bool Connected, List<(string State, string Plain)> Items, List<(string, int)> SitemapErrors)> IndexAsync(string site, CancellationToken ct)
    {
        var props = await _db.GoogleAccounts.AsNoTracking().Where(a => a.Site == site && a.IsActive && a.SearchConsoleSite != null && a.RefreshTokenEnc != null)
            .Select(a => new { a.AccountId, a.SearchConsoleSite }).ToListAsync(ct);
        if (props.Count == 0) return (0, 0, 0, false, new(), new());
        var sc = props.Select(p => p.SearchConsoleSite!).ToList();
        var ids = props.Select(p => p.AccountId).ToList();
        var checks = await _db.GoogleIndexChecks.AsNoTracking().Where(c => sc.Contains(c.Site)).ToListAsync(ct);
        var items = checks.Select(c => c.CheckedAt == null || c.Verdict == null && c.CoverageState == null
            ? (c.Error != null ? "problem" : "unchecked", c.Error ?? "Not checked yet.")
            : GoogleAdviceRules.Explain(c.Verdict, c.CoverageState, c.GoogleCanonical, c.UserCanonical)).ToList();
        var maps = await _db.GoogleSitemaps.AsNoTracking().Where(m => ids.Contains(m.AccountId) && m.Errors > 0)
            .Select(m => new { m.Path, m.Errors }).ToListAsync(ct);
        return (items.Count(i => i.Item1 == "indexed"), items.Count(i => i.Item1 == "not-indexed"), items.Count(i => i.Item1 == "problem"), true,
            items.Select(i => (i.Item1, i.Item2)).ToList(), maps.Select(m => (m.Path, m.Errors)).ToList());
    }

    public async Task<SeoProgressDay> SnapshotAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var health = await _seo.HealthAsync(s, ct);
        var idx = await IndexAsync(s, ct);
        var day = IndiaToday;
        var row = await _db.SeoProgressDays.FirstOrDefaultAsync(r => r.Site == s && r.Day == day, ct);
        if (row == null) _db.SeoProgressDays.Add(row = new SeoProgressDay { Site = s, Day = day });
        row.PagesInGoogle = idx.Connected ? idx.Indexed : null;
        row.NotInGoogle = idx.Connected ? idx.NotIndexed + idx.Problems : null;
        row.IndexProblems = idx.Connected ? idx.Problems : null;
        row.HealthProblems = ProgressRules.HealthProblems(health.Counts);
        row.PagesRead = health.PagesRead;
        row.PagesInSitemap = health.SitemapPages;
        row.UpPercent = health.Uptime.UpPercent;
        row.SavedAt = _now();
        await _db.SaveChangesAsync(ct);
        return row;
    }

    public async Task<ProgressDto> ProgressAsync(string? site, string? town, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var t = string.IsNullOrWhiteSpace(town) ? null : town.Trim();
        if (!await _db.SeoProgressDays.AnyAsync(r => r.Site == s && r.Day == IndiaToday, ct)) await SnapshotAsync(s, ct);
        return (await _cache.GetOrCreateAsync($"seo:progress:{s}:{t}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return await BuildAsync(s, t, ct);
        }))!;
    }

    private async Task<ProgressDto> BuildAsync(string s, string? t, CancellationToken ct)
    {
        var dto = new ProgressDto { Site = s, Town = t, Since = _since };
        var ranks = await _seo.RanksAsync(s, ct);
        var towns = t == null ? ranks.Towns : ranks.Towns.Where(x => string.Equals(x.Town, t, StringComparison.OrdinalIgnoreCase)).ToList();
        dto.Towns = towns;
        dto.TownNames = ranks.Towns.OrderByDescending(x => x.Impressions).Select(x => x.Town).ToList();
        dto.From = ranks.From; dto.To = ranks.To; dto.SearchProblem = ranks.Problem;
        dto.Drops = (t == null ? ranks.Drops : ranks.Drops.Where(d => string.Equals(d.Town, t, StringComparison.OrdinalIgnoreCase))).Take(10).ToList();
        dto.DropNote = ProgressRules.DropNote(dto.Drops);

        if (ranks.To != null)
        {
            var last = ranks.To.Value;
            var fromDay = last.AddDays(-7 * ProgressRules.WeeksShown + 1);
            var rows = await (from o in _db.KeywordObservations.AsNoTracking()
                              join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                              where k.Site == s && o.Source == "gsc" && o.Day >= fromDay && o.Day <= last && k.Status != "ignored"
                              select new RankRow { Query = k.Text, City = k.City, Day = o.Day, Impressions = o.Impressions, Clicks = o.Clicks, Position = o.Position, Page = o.Page })
                .ToListAsync(ct);
            // Weeks before the first Search Console day are left out, so the chart starts where the figures do.
            var first = rows.Count == 0 ? last : rows.Min(r => r.Day);
            var count = Math.Clamp((last.DayNumber - first.DayNumber) / 7 + 1, 1, ProgressRules.WeeksShown);
            dto.Weeks = ProgressRules.Weeks(rows, await CityIdsAsync(s, ct), last, count, t);
            var snaps = await _db.SeoProgressDays.AsNoTracking().Where(r => r.Site == s && r.Day >= fromDay).ToListAsync(ct);
            foreach (var w in dto.Weeks)
            {
                // A week's health is its last snapshot up to a few days after it ends (Search Console runs behind).
                var snap = snaps.Where(r => r.Day >= w.From && r.Day <= w.To.AddDays(3)).OrderByDescending(r => r.Day).FirstOrDefault();
                w.PagesInGoogle = snap?.PagesInGoogle;
                w.HealthProblems = snap?.HealthProblems;
                w.HealthDay = snap?.Day;
            }
        }
        dto.Headline = ProgressRules.Headline(dto.Weeks, towns);

        var health = await _seo.HealthAsync(s, ct);
        var ai = await _seo.AiAsync(s, ct);
        var idx = await IndexAsync(s, ct);
        dto.Health = ProgressRules.Areas(health, (idx.Indexed, idx.NotIndexed, idx.Problems, idx.Connected), idx.SitemapErrors, ai);
        if (idx.Connected)
        {
            dto.NotInGoogle = idx.NotIndexed + idx.Problems;
            dto.NotInGoogleWhy = ProgressRules.NotInGoogleWhy(idx.Items);
        }

        dto.Work = await WorkAsync(s, health, ct);
        dto.Gaps = Gaps(s, ranks, idx.Connected);
        return dto;
    }

    private async Task<List<ProgressWorkDto>> WorkAsync(string s, SiteHealthDto health, CancellationToken ct)
    {
        var weekAgo = _now().AddDays(-7);
        var work = new List<ProgressWorkDto>
        {
            new() { Key = "bing", Label = "Pages sent to Bing", Done = await _db.SeoPages.CountAsync(p => p.Site == s && p.SentAt >= weekAgo, ct) },
            new() { Key = "page-text", Label = "Page titles and text put live", Done = await _db.SitePageTexts.CountAsync(p => p.Site == s && p.LiveAt >= weekAgo, ct) },
            new() { Key = "ai", Label = "AI answers checked", Done = await _db.SeoAiChecks.CountAsync(c => c.Site == s && c.CheckedAt >= weekAgo, ct) },
        };
        if (s == "doctordekho")
        {
            var leads = await _db.GooglePlaceLeads.AsNoTracking().Select(l => new { l.Status, l.UpdatedAt, l.DoctorsAdded }).ToListAsync(ct);
            var doctors = await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).Select(p => new { p.Gaps, p.ListingStatus }).ToListAsync(ct);
            work.InsertRange(1, new ProgressWorkDto[]
            {
                new() { Key = "called", Label = "Places on Google called", Done = leads.Count(l => l.Status != "ToCall" && l.UpdatedAt >= weekAgo), Of = leads.Count == 0 ? null : leads.Count },
                new() { Key = "added", Label = "Doctors added from those calls", Done = leads.Where(l => l.UpdatedAt >= weekAgo).Sum(l => l.DoctorsAdded) },
                new() { Key = "complete", Label = "Doctor pages complete", Done = doctors.Count(d => string.IsNullOrEmpty(d.Gaps)), Of = doctors.Count },
                new() { Key = "linked", Label = "Doctors' Google listings linked", Done = doctors.Count(d => d.ListingStatus == "Linked"), Of = doctors.Count },
                new() { Key = "listings", Label = "Listings on other sites checked", Done = await _db.DoctorListings.CountAsync(l => l.CheckedAt >= weekAgo, ct) },
                new() { Key = "hindi", Label = "Hindi and Hinglish names added", Done = await _db.SiteConditionNames.CountAsync(n => n.Site == s && n.UpdatedAt >= weekAgo, ct) },
            });
        }
        work.Add(new ProgressWorkDto { Key = "problems", Label = "Site problems left to fix", Done = ProgressRules.HealthProblems(health.Counts) });
        return work;
    }

    private static List<ProgressGapDto> Gaps(string s, RanksDto ranks, bool searchConsole)
    {
        var gaps = new List<ProgressGapDto>();
        if (s == "doctordekho")
            gaps.Add(new ProgressGapDto { Title = "Appointments from Google", Detail = "Needs Doctor Dekho to record where each booking came from." });
        if (!searchConsole || ranks.To == null)
            gaps.Add(new ProgressGapDto { Title = $"{(s == "nexeagle" ? "nexeagle.com" : "Doctor Dekho")} on Google", Detail = "Search Console is not connected for this site, so search figures and indexing are empty.", Link = "/google/setup", LinkLabel = "Open Google setup" });
        return gaps;
    }
}
