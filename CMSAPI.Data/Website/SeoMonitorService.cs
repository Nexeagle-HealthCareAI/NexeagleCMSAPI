using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Google;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CMSAPI.Data.Website;

/// <summary>
/// The SEO monitor (ISeoMonitorService). Rank moves come from the Search Console figures Keywords already keeps; site health
/// from reading the sitemap pages (SeoPages), the home page every 10 minutes (SeoUptime) and PageSpeed Insights (SeoVitals);
/// AI search from robots.txt, llms.txt, Google Analytics session sources and answers a person or Claude checked (SeoAiChecks).
/// Screens read cached results; SeoWorker does the reading in the background.
/// </summary>
public class SeoMonitorService : ISeoMonitorService
{
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _config;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _keys;
    private readonly Func<DateTime> _now;

    public SeoMonitorService(CmsDbContext db, IWebsiteFetcher fetch, IMemoryCache cache, IConfiguration config, IGoogleApi google, GoogleKeys keys)
        : this(db, fetch, cache, config, google, keys, () => DateTime.UtcNow) { }

    public SeoMonitorService(CmsDbContext db, IWebsiteFetcher fetch, IMemoryCache cache, IConfiguration config, IGoogleApi google, GoogleKeys keys, Func<DateTime> now)
    {
        _db = db; _fetch = fetch; _cache = cache; _config = config; _google = google; _keys = keys; _now = now;
    }

    private string Base(string site) =>
        (_config[site == "nexeagle" ? "Website:NexEagleUrl" : "Website:DoctorDekhoUrl"] ?? WebsiteRules.DefaultBase(site)).TrimEnd('/');

    private static string SiteName(string site) => site == "nexeagle" ? "NexEagle" : "Doctor Dekho";

    private async Task<List<WebsiteRules.Place>> PlacesAsync(string site, CancellationToken ct) =>
        (await _db.SitePlaces.AsNoTracking().Where(p => p.Site == site).ToListAsync(ct))
            .Select(p => new WebsiteRules.Place { City = p.City, State = p.State, Area = p.Area, Active = p.IsActive, AlsoKnownAs = p.AlsoKnownAs }).ToList();

    // ── Ranks ───────────────────────────────────────────────────────────────

    public async Task<RanksDto> RanksAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync($"seo:ranks:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(30);
            var last = await (from o in _db.KeywordObservations.AsNoTracking()
                              join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                              where k.Site == s && o.Source == "gsc"
                              select (DateOnly?)o.Day).MaxAsync(ct);
            var rows = new List<RankRow>();
            if (last != null)
            {
                var fromDay = last.Value.AddDays(-13);
                rows = await (from o in _db.KeywordObservations.AsNoTracking()
                              join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                              where k.Site == s && o.Source == "gsc" && o.Day >= fromDay && k.Status != "ignored"
                              select new RankRow { Query = k.Text, City = k.City, Day = o.Day, Impressions = o.Impressions, Clicks = o.Clicks, Position = o.Position, Page = o.Page })
                    .ToListAsync(ct);
            }
            var places = await PlacesAsync(s, ct);
            var cityIds = places.Where(p => p.Area == null).GroupBy(p => WebsiteRules.CityId(p.City, p.State)).ToDictionary(g => g.Key, g => g.First().City);
            var dto = SeoRules.Ranks(s, rows, cityIds);
            foreach (var m in dto.Drops.Concat(dto.Gains)) if (m.Page != null) m.PageLabel = WebsiteRules.Label(m.Page, places);
            return dto;
        }))!;
    }

    // ── Site health ─────────────────────────────────────────────────────────

    private async Task<Dictionary<string, long>> ImpressionsAsync(string site, CancellationToken ct)
    {
        var toDay = DateOnly.FromDateTime(_now()).AddDays(-1);
        var fromDay = toDay.AddDays(-27);
        var rows = await (from o in _db.KeywordObservations.AsNoTracking()
                          join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                          where k.Site == site && o.Source == "gsc" && o.Day >= fromDay && o.Day <= toDay && o.Page != null
                          group o by o.Page into g
                          select new { Page = g.Key!, Imp = g.Sum(x => (long)x.Impressions) }).ToListAsync(ct);
        return rows.GroupBy(r => WebsiteRules.NormalizePath(r.Page)).ToDictionary(g => g.Key, g => g.Sum(r => r.Imp));
    }

    private static SeoRules.PageFacts Facts(SeoPage p) => new(p.Path, p.Status, p.NoIndex, p.Canonical,
        (p.SchemaProblems ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries), p.Words,
        (p.LinksOut ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries), p.TextPrint, p.InSitemap, p.Error);

    public async Task<SiteHealthDto> HealthAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync($"seo:health:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(15);
            var pages = await _db.SeoPages.AsNoTracking().Where(p => p.Site == s).ToListAsync(ct);
            var sitemap = pages.Where(p => p.InSitemap).Select(p => p.Path).ToList();
            var impressions = await ImpressionsAsync(s, ct);
            var places = await PlacesAsync(s, ct);
            var issues = SeoRules.Issues(Base(s), pages.Select(Facts).ToList(), sitemap, impressions);
            var vitals = await _db.SeoVitals.AsNoTracking().Where(v => v.Site == s).ToListAsync(ct);
            var dto = new SiteHealthDto
            {
                Site = s, SitemapPages = sitemap.Count, PagesRead = pages.Count(p => p.Status != 0 || p.Error != null),
                OldestRead = pages.Count == 0 ? null : pages.Min(p => p.CheckedAt),
                Uptime = SeoRules.Uptime((await _db.SeoUptime.AsNoTracking().Where(u => u.Site == s && u.At >= _now().AddDays(-7)).ToListAsync(ct))
                    .Select(u => new SeoRules.UptimeFact(u.At, u.Ok, u.Ms)).ToList(), _now()),
                Vitals = vitals.Select(v =>
                {
                    var (good, plain) = SeoRules.VitalsPlain(v.LcpMs, v.InpMs, v.Cls, v.Source);
                    return new VitalDto
                    {
                        Path = v.Path, Label = WebsiteRules.Label(v.Path, places), LcpMs = v.LcpMs, InpMs = v.InpMs, Cls = v.Cls, Category = v.Category, Source = v.Source,
                        Score = v.Score, Good = good && v.Error == null, Plain = v.Error ?? plain, CheckedAt = v.CheckedAt, Error = v.Error,
                    };
                }).OrderBy(v => v.Good).ThenByDescending(v => impressions.GetValueOrDefault(v.Path)).ToList(),
            };
            foreach (var v in dto.Vitals.Where(v => !v.Good && v.Error == null))
                issues.Add(new SeoIssueDto { Kind = "slow", Path = v.Path, Impressions = impressions.GetValueOrDefault(v.Path), Priority = 2, Plain = v.Plain, Action = "Make the page lighter on phones: smaller images, less script at the start, fixed sizes for images and boxes." });
            foreach (var i in issues) i.Label = i.Path.StartsWith('/') ? WebsiteRules.Label(i.Path, places) : i.Path;
            dto.Issues = issues.OrderBy(i => i.Priority).ThenByDescending(i => i.Impressions).Take(400).ToList();
            dto.IndexNow = await IndexNowStatusAsync(s, pages, ct);
            dto.Counts = issues.GroupBy(i => i.Kind).ToDictionary(g => g.Key, g => g.Count());
            return dto;
        }))!;
    }

    public async Task<int> ReadPagesAsync(string site, int max, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var (paths, error) = await _fetch.SitemapAsync(s, ct);
        if (error != null || paths.Count == 0) return 0;
        var known = await _db.SeoPages.Where(p => p.Site == s).ToListAsync(ct);
        var inMap = paths.ToHashSet();
        foreach (var k in known) k.InSitemap = inMap.Contains(k.Path);
        // Gone pages that left the sitemap are kept a while so broken links to them still show; then dropped.
        _db.SeoPages.RemoveRange(known.Where(k => !k.InSitemap && k.CheckedAt < _now().AddDays(-30)));
        var byPath = known.ToDictionary(k => k.Path);
        var todo = paths.Where(p => !byPath.ContainsKey(p)).Concat(known.Where(k => k.InSitemap).OrderBy(k => k.CheckedAt).Select(k => k.Path))
            .Distinct().Take(max).ToList();
        var done = 0;
        foreach (var path in todo)
        {
            ct.ThrowIfCancellationRequested();
            var page = await _fetch.PageAsync(Base(s) + path, ct);
            var read = SeoRules.ReadPage(Base(s) + path, page.Status, page.Html, page.Milliseconds);
            if (!byPath.TryGetValue(path, out var row))
            {
                row = new SeoPage { Site = s, Path = path };
                _db.SeoPages.Add(row);
                byPath[path] = row;
            }
            row.Status = read.Status; row.Ms = read.Ms; row.Title = Cut(read.Title, 300); row.Canonical = Cut(read.Canonical, 500); row.NoIndex = read.NoIndex;
            row.SchemaTypes = Cut(string.Join(", ", read.SchemaTypes), 300); row.SchemaProblems = read.SchemaProblems.Count == 0 ? null : Cut(string.Join("\n", read.SchemaProblems), 1000);
            row.Words = read.Words; row.LinksOut = read.LinksOut.Count == 0 ? null : string.Join("\n", read.LinksOut.Take(400)); row.TextPrint = read.TextPrint;
            row.InSitemap = inMap.Contains(path); row.Error = Cut(page.Error, 300); row.CheckedAt = _now();
            done++;
            if (done % 25 == 0) await _db.SaveChangesAsync(ct);
            await Task.Delay(300, ct);   // gentle on the site
        }
        await _db.SaveChangesAsync(ct);
        _cache.Remove($"seo:health:{s}");
        return done;
    }

    private static string? Cut(string? s, int max) => s == null ? null : s.Length <= max ? s : s[..max];

    public async Task CheckUptimeAsync(CancellationToken ct = default)
    {
        foreach (var s in WebsiteRules.Sites)
        {
            var page = await _fetch.PageAsync(Base(s) + "/", ct);
            _db.SeoUptime.Add(new SeoUptimeCheck
            {
                Site = s, At = _now(), Status = page.Status, Ms = (int)Math.Min(page.Milliseconds, int.MaxValue),
                Ok = page.Status is >= 200 and < 400 && page.Milliseconds < 15000, Error = Cut(page.Error, 300),
            });
        }
        var old = _now().AddDays(-30);
        _db.SeoUptime.RemoveRange(await _db.SeoUptime.Where(u => u.At < old).Take(500).ToListAsync(ct));
        await _db.SaveChangesAsync(ct);
        foreach (var s in WebsiteRules.Sites) _cache.Remove($"seo:health:{s}");
    }

    public async Task<int> ReadVitalsAsync(string site, int max, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var impressions = await ImpressionsAsync(s, ct);
        var have = await _db.SeoVitals.Where(v => v.Site == s).ToListAsync(ct);
        var busy = new[] { "/" }.Concat(impressions.OrderByDescending(kv => kv.Value).Select(kv => kv.Key)).Distinct().Take(15).ToList();
        var todo = busy.Where(p => have.All(h => h.Path != p) || have.First(h => h.Path == p).CheckedAt < _now().AddDays(-7)).Take(max).ToList();
        _db.SeoVitals.RemoveRange(have.Where(h => !busy.Contains(h.Path)));
        var done = 0;
        foreach (var path in todo)
        {
            var v = SeoRules.ReadPageSpeed(await _fetch.PageSpeedAsync(Base(s) + path, ct));
            var row = have.FirstOrDefault(h => h.Path == path);
            if (row == null) { row = new SeoVital { Site = s, Path = path }; _db.SeoVitals.Add(row); }
            row.LcpMs = v.LcpMs; row.InpMs = v.InpMs; row.Cls = v.Cls; row.Category = v.Category; row.Source = v.Source; row.Score = v.Score;
            row.Error = Cut(v.Error, 300); row.CheckedAt = _now();
            done++;
        }
        await _db.SaveChangesAsync(ct);
        _cache.Remove($"seo:health:{s}");
        return done;
    }

    // ── AI search ───────────────────────────────────────────────────────────

    public async Task<AiSearchDto> AiAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var dto = (await _cache.GetOrCreateAsync($"seo:ai:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromHours(1);
            var d = new AiSearchDto { Site = s };
            var robots = await _fetch.PageAsync(Base(s) + "/robots.txt", ct);
            if (robots.Status == 200) d.Crawlers = SeoRules.AiCrawlers(robots.Html);
            else { d.RobotsError = robots.Status == 0 ? $"robots.txt could not be read ({robots.Error})." : $"robots.txt answered {robots.Status}."; d.Crawlers = SeoRules.AiCrawlers(null); }
            var llms = await _fetch.PageAsync(Base(s) + "/llms.txt", ct);
            d.LlmsTxtStatus = llms.Status;
            d.LlmsTxt = llms.Status == 200 && llms.Html.TrimStart().StartsWith('#');
            await AiVisitsAsync(s, d, ct);
            return d;
        }))!;
        var since = _now().AddDays(-30);
        var checks = await _db.SeoAiChecks.AsNoTracking().Where(c => c.Site == s).OrderByDescending(c => c.CheckedAt).Take(200).ToListAsync(ct);
        var recent = checks.Where(c => c.CheckedAt >= since).ToList();
        dto.Checks = checks.Take(50).Select(ToDto).ToList();
        dto.Checked = recent.Count; dto.Mentioned = recent.Count(c => c.Mentioned); dto.Cited = recent.Count(c => c.Cited);
        dto.Questions = await AiQuestionsAsync(s, checks, ct);
        return dto;
    }

    private async Task AiVisitsAsync(string site, AiSearchDto d, CancellationToken ct)
    {
        var a = await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.IsActive && x.Site == site && x.Ga4PropertyId != null, ct);
        var c = a == null ? null : _keys.Client(a);
        if (a == null || c == null) { d.VisitsProblem = "Google Analytics is not linked for this site (Google → Setup)."; return; }
        try
        {
            var today = DateOnly.FromDateTime(_now());
            async Task<Dictionary<string, long>> Week(DateOnly to)
            {
                var r = await _google.RunReportAsync(c, a.Ga4PropertyId!, new GaReportRequest { From = to.AddDays(-6), To = to, Dimensions = { "sessionSource" }, Metrics = { "sessions" }, Limit = 500 }, ct);
                return r.Rows.Select(x => (E: SeoRules.AiEngine(x.Dimensions.ElementAtOrDefault(0)), N: (long)Math.Round(x.Metrics.ElementAtOrDefault(0))))
                    .Where(x => x.E != null).GroupBy(x => x.E!).ToDictionary(g => g.Key, g => g.Sum(x => x.N));
            }
            var now = await Week(today.AddDays(-1));
            var before = await Week(today.AddDays(-8));
            d.Visits = now.Keys.Union(before.Keys).Select(k => new AiVisitsDto { Engine = k, Sessions = now.GetValueOrDefault(k), PreviousSessions = before.GetValueOrDefault(k) })
                .OrderByDescending(v => v.Sessions).ToList();
        }
        catch (GoogleApiException ex) { d.VisitsProblem = "Google Analytics could not be read: " + ex.Message; }
    }

    /// <summary>Questions worth asking AI assistants: the local "doctor in town" searches that show the site most, and the
    /// Brand Studio questions people ask most.</summary>
    private async Task<List<AiQuestionDto>> AiQuestionsAsync(string site, List<SeoAiCheck> checks, CancellationToken ct)
    {
        var toDay = DateOnly.FromDateTime(_now()).AddDays(-1);
        var fromDay = toDay.AddDays(-27);
        var local = await (from o in _db.KeywordObservations.AsNoTracking()
                           join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                           where k.Site == site && o.Source == "gsc" && o.Day >= fromDay && k.City != null && k.Intent != "brand" && k.Status != "ignored"
                           group o by k.Text into g
                           orderby g.Sum(x => x.Impressions) descending
                           select new { Text = g.Key, Imp = g.Sum(x => x.Impressions) }).Take(8).ToListAsync(ct);
        var asked = await _db.BrandQuestions.AsNoTracking().Where(q => q.Brand == site && q.Status != "Skipped").OrderByDescending(q => q.Score).Take(8)
            .Select(q => new { q.Question, q.Searches, q.Asked }).ToListAsync(ct);
        var list = local.Select(l => new AiQuestionDto { Question = l.Text, Why = $"Shown {l.Imp:N0} times on Google in 28 days." })
            .Concat(asked.Select(q => new AiQuestionDto { Question = q.Question, Why = q.Asked > 0 ? $"Asked {q.Asked} times on WhatsApp and social in 30 days." : $"{q.Searches ?? 0:N0} searches a month." }))
            .GroupBy(q => q.Question.Trim().ToLowerInvariant()).Select(g => g.First()).ToList();
        foreach (var q in list)
        {
            var last = checks.Where(c => string.Equals(c.Question.Trim(), q.Question.Trim(), StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.CheckedAt).FirstOrDefault();
            q.LastChecked = last?.CheckedAt; q.LastMentioned = last?.Mentioned;
        }
        return list.OrderBy(q => q.LastChecked ?? DateTime.MinValue).ToList();
    }

    private static AiCheckDto ToDto(SeoAiCheck c) => new()
    {
        CheckId = c.CheckId, Question = c.Question, Engine = c.Engine, Mentioned = c.Mentioned, Cited = c.Cited, CitedUrl = c.CitedUrl, Others = c.Others,
        Note = c.Note, CheckedBy = c.CheckedBy, ViaClaude = c.ViaClaude, CheckedAt = c.CheckedAt,
    };

    public async Task<WorkResult<AiCheckDto>> SaveAiCheckAsync(WebsiteActor actor, AiCheckSave save, bool viaClaude, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<AiCheckDto>.Fail(403, "Recording an AI answer needs \"Edit the website\".");
        var s = WebsiteRules.SiteOrDefault(save.Site);
        var q = save.Question?.Trim() ?? string.Empty;
        if (q.Length is < 3 or > 300) return WorkResult<AiCheckDto>.Fail(400, "Write the question that was asked (up to 300 characters).");
        var engine = (save.Engine ?? string.Empty).Trim().ToLowerInvariant();
        if (!SeoRules.Engines.Contains(engine)) return WorkResult<AiCheckDto>.Fail(400, "Choose the assistant: " + string.Join(", ", SeoRules.Engines) + ".");
        if (save.Cited && !save.Mentioned) save.Mentioned = true;
        var row = new SeoAiCheck
        {
            CheckId = Guid.NewGuid(), Site = s, Question = q, Engine = engine, Mentioned = save.Mentioned, Cited = save.Cited,
            CitedUrl = Cut(save.CitedUrl?.Trim(), 500), Others = Cut(save.Others?.Trim(), 500), Note = Cut(save.Note?.Trim(), 1000),
            CheckedBy = actor.Name, ViaClaude = viaClaude, CheckedAt = _now(),
        };
        _db.SeoAiChecks.Add(row);
        await _db.SaveChangesAsync(ct);
        return WorkResult<AiCheckDto>.Success(ToDto(row));
    }

    // ── Weekly report ───────────────────────────────────────────────────────

    public async Task<List<SeoReportDto>> ReportsAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return await _db.SeoReports.AsNoTracking().Where(r => r.Site == s).OrderByDescending(r => r.WeekEnd).Take(12)
            .Select(r => new SeoReportDto { ReportId = r.ReportId, Site = r.Site, WeekEnd = r.WeekEnd, Text = r.Text, CreatedAt = r.CreatedAt }).ToListAsync(ct);
    }

    private async Task<SeoReport?> BuildAsync(string s, CancellationToken ct)
    {
        _cache.Remove($"seo:ranks:{s}");
        _cache.Remove($"seo:ai:{s}");
        var ranks = await RanksAsync(s, ct);
        if (ranks.To == null) return null;
        var health = await HealthAsync(s, ct);
        var ai = await AiAsync(s, ct);
        var clicks = await ClicksAsync(s, ranks.From!.Value, ranks.To.Value, ct);
        var before = await ClicksAsync(s, ranks.PreviousFrom!.Value, ranks.PreviousTo!.Value, ct);
        var weekAgo = _now().AddDays(-7);
        var facts = new SeoRules.WeekFacts(SiteName(s), ranks, clicks, before, health.Uptime, health.Counts.GetValueOrDefault("page-error"),
            health.Counts.GetValueOrDefault("schema"), health.Counts.GetValueOrDefault("slow"), ai.Visits, ai.Checks.Count(c => c.CheckedAt >= weekAgo),
            ai.Checks.Count(c => c.CheckedAt >= weekAgo && c.Mentioned),
            await _db.GoogleReviews.CountAsync(r => r.Brand == s && (r.Status == "Draft" || r.Status == "NeedsPerson"), ct),
            await _db.GoogleReviews.CountAsync(r => r.Brand == s && r.FirstSeenAt >= weekAgo, ct),
            s == "doctordekho" ? await _db.DoctorPresence.CountAsync(p => p.ListingStatus == "Linked", ct) : 0);
        var data = new
        {
            ranks.Towns, Drops = ranks.Drops.Take(20), Gains = ranks.Gains.Take(20), Clicks = clicks, PreviousClicks = before, health.Uptime, health.Counts, ai.Visits,
        };
        return new SeoReport
        {
            ReportId = Guid.NewGuid(), Site = s, WeekEnd = ranks.To.Value, Text = SeoRules.WeeklyText(facts),
            DataJson = JsonSerializer.Serialize(data), CreatedAt = _now(),
        };
    }

    private async Task<long> ClicksAsync(string site, DateOnly fromDay, DateOnly toDay, CancellationToken ct) =>
        await (from o in _db.KeywordObservations.AsNoTracking()
               join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
               where k.Site == site && o.Source == "gsc" && o.Day >= fromDay && o.Day <= toDay
               select (long)o.Clicks).SumAsync(ct);

    public async Task<WorkResult<SeoReportDto>> MakeReportAsync(WebsiteActor actor, string? site, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<SeoReportDto>.Fail(403, "Making a report needs \"Edit the website\".");
        var s = WebsiteRules.SiteOrDefault(site);
        var r = await BuildAsync(s, ct);
        if (r == null) return WorkResult<SeoReportDto>.Fail(409, "There are no Search Console figures yet to report on.");
        var old = await _db.SeoReports.FirstOrDefaultAsync(x => x.Site == s && x.WeekEnd == r.WeekEnd, ct);
        if (old != null) { old.Text = r.Text; old.DataJson = r.DataJson; old.CreatedAt = r.CreatedAt; r = old; }
        else _db.SeoReports.Add(r);
        await _db.SaveChangesAsync(ct);
        return WorkResult<SeoReportDto>.Success(new SeoReportDto { ReportId = r.ReportId, Site = r.Site, WeekEnd = r.WeekEnd, Text = r.Text, CreatedAt = r.CreatedAt });
    }

    public async Task<int> WeeklyReportsAsync(CancellationToken ct = default)
    {
        var india = _now().AddHours(5.5);
        var made = 0;
        foreach (var s in WebsiteRules.Sites)
        {
            var lastReport = await _db.SeoReports.AsNoTracking().Where(r => r.Site == s).OrderByDescending(r => r.WeekEnd).Select(r => (DateOnly?)r.WeekEnd).FirstOrDefaultAsync(ct);
            var lastData = await (from o in _db.KeywordObservations.AsNoTracking()
                                  join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                                  where k.Site == s && o.Source == "gsc"
                                  select (DateOnly?)o.Day).MaxAsync(ct);
            if (!SeoRules.ReportDue(india, lastReport, lastData)) continue;
            var r = await BuildAsync(s, ct);
            if (r == null || await _db.SeoReports.AnyAsync(x => x.Site == s && x.WeekEnd == r.WeekEnd, ct)) continue;
            _db.SeoReports.Add(r);
            await _db.SaveChangesAsync(ct);
            made++;
        }
        return made;
    }

    // ── Condition names ─────────────────────────────────────────────────────

    public async Task<List<ConditionNameDto>> ConditionNamesAsync(CancellationToken ct = default)
    {
        const string s = "doctordekho";
        var sitemap = await _db.SeoPages.AsNoTracking().Where(p => p.Site == s && p.InSitemap).Select(p => p.Path).ToListAsync(ct);
        if (sitemap.Count == 0) sitemap = (await _fetch.SitemapAsync(s, ct)).Paths;
        var slugs = SeoRules.ConditionSlugs(sitemap);
        var names = await _db.SiteConditionNames.AsNoTracking().Where(n => n.Site == s).ToListAsync(ct);
        var impressions = await ImpressionsAsync(s, ct);
        var all = slugs.Keys.Union(names.Select(n => n.Slug));
        return all.Select(slug =>
        {
            var n = names.FirstOrDefault(x => x.Slug == slug);
            return new ConditionNameDto
            {
                Slug = slug, Name = WebsiteRules.Cap(WebsiteRules.Pretty(slug)), Hindi = n?.Hindi, Hinglish = n?.Hinglish, BuiltIn = SeoRules.BuiltInHindi.Contains(slug),
                Pages = slugs.GetValueOrDefault(slug),
                Impressions = impressions.Where(kv => kv.Key.StartsWith($"/conditions/{slug}/", StringComparison.Ordinal) || kv.Key == $"/conditions/{slug}").Sum(kv => kv.Value),
                UpdatedBy = n?.UpdatedBy, UpdatedAt = n?.UpdatedAt,
            };
        }).OrderBy(c => c.BuiltIn || c.Hindi != null).ThenByDescending(c => c.Impressions).ThenBy(c => c.Slug).ToList();
    }

    public async Task<WorkResult<ConditionNameDto>> SaveConditionNameAsync(WebsiteActor actor, string slug, ConditionNameSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<ConditionNameDto>.Fail(403, "Changing condition names needs \"Edit the website\".");
        var sl = WebsiteRules.Slug(slug);
        if (sl.Length is 0 or > 120) return WorkResult<ConditionNameDto>.Fail(400, "Give the condition's address part, e.g. kidney-stones.");
        var problem = SeoRules.CheckConditionName(save);
        if (problem != null) return WorkResult<ConditionNameDto>.Fail(400, problem);
        var row = await _db.SiteConditionNames.FirstOrDefaultAsync(n => n.Site == "doctordekho" && n.Slug == sl, ct);
        if (row == null) { row = new SiteConditionName { Site = "doctordekho", Slug = sl }; _db.SiteConditionNames.Add(row); }
        row.Hindi = string.IsNullOrWhiteSpace(save.Hindi) ? null : save.Hindi.Trim();
        var parts = SeoRules.HinglishParts(save.Hinglish);
        row.Hinglish = parts.Count == 0 ? null : string.Join(", ", parts);
        row.UpdatedBy = actor.Name; row.UpdatedAt = _now();
        await _db.SaveChangesAsync(ct);
        _cache.Remove("seo:conditions:public");
        return WorkResult<ConditionNameDto>.Success(new ConditionNameDto
        {
            Slug = sl, Name = WebsiteRules.Cap(WebsiteRules.Pretty(sl)), Hindi = row.Hindi, Hinglish = row.Hinglish, BuiltIn = SeoRules.BuiltInHindi.Contains(sl),
            UpdatedBy = row.UpdatedBy, UpdatedAt = row.UpdatedAt,
        });
    }

    public async Task<List<PublicConditionNameDto>> PublicConditionNamesAsync(CancellationToken ct = default) =>
        (await _cache.GetOrCreateAsync("seo:conditions:public", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return (await _db.SiteConditionNames.AsNoTracking().Where(n => n.Site == "doctordekho").ToListAsync(ct))
                .Select(n => new PublicConditionNameDto { Slug = n.Slug, Hindi = n.Hindi, Hinglish = SeoRules.HinglishParts(n.Hinglish) }).ToList();
        }))!;

    // ── IndexNow (Bing) ─────────────────────────────────────────────────────

    private static SeoRules.IndexNowPage Facts2(SeoPage p) =>
        new(p.Path, p.Status, p.InSitemap, p.NoIndex, p.Canonical, SeoRules.ContentPrint(p.TextPrint, p.Title), p.SentPrint);

    private bool IndexNowOn(string site) =>
        !string.Equals(_config["Seo:IndexNow"], "false", StringComparison.OrdinalIgnoreCase) && SeoRules.IsLiveBase(Base(site));

    private async Task<SeoSite> SiteRowAsync(string site, CancellationToken ct)
    {
        var row = await _db.SeoSites.FirstOrDefaultAsync(x => x.Site == site, ct);
        if (row != null && SeoRules.ValidIndexNowKey(row.IndexNowKey)) return row;
        if (row == null) { row = new SeoSite { Site = site }; _db.SeoSites.Add(row); }
        row.IndexNowKey = SeoRules.NewIndexNowKey();
        await _db.SaveChangesAsync(ct);
        return row;
    }

    public async Task<string?> IndexNowKeyAsync(string site, CancellationToken ct = default)
    {
        var s = (site ?? string.Empty).Trim().ToLowerInvariant();
        if (!WebsiteRules.Sites.Contains(s)) return null;
        return (await _cache.GetOrCreateAsync($"seo:indexnow-key:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            return (await SiteRowAsync(s, ct)).IndexNowKey;
        }));
    }

    private async Task<IndexNowDto> IndexNowStatusAsync(string site, List<SeoPage> pages, CancellationToken ct)
    {
        var row = await _db.SeoSites.AsNoTracking().FirstOrDefaultAsync(x => x.Site == site, ct);
        var on = IndexNowOn(site);
        var dto = new IndexNowDto
        {
            Enabled = on, KeyUrl = Base(site) + "/indexnow-key.txt", LastSentAt = row?.IndexNowSentAt, LastStatus = row?.IndexNowLastStatus,
            LastCount = row?.IndexNowLastCount, LastError = row?.IndexNowError, Total = row?.IndexNowTotal ?? 0,
            Waiting = SeoRules.IndexNowDue(pages.Select(Facts2)).Count,
        };
        dto.Plain = !on ? "Only the live sites are sent to Bing; this CMS points at a test site."
            : row?.IndexNowSentAt == null ? "Not sent yet: the CMS sends new and changed pages after it reads the site each night."
            : row.IndexNowError ?? SeoRules.IndexNowAnswer(row.IndexNowLastStatus ?? 0, null).Plain;
        return dto;
    }

    public async Task<WorkResult<IndexNowDto>> SendIndexNowAsync(WebsiteActor? actor, string site, CancellationToken ct = default)
    {
        if (actor != null && !actor.CanEdit) return WorkResult<IndexNowDto>.Fail(403, "Sending pages to Bing needs \"Edit the website\".");
        var s = WebsiteRules.SiteOrDefault(site);
        var pages = await _db.SeoPages.Where(p => p.Site == s).ToListAsync(ct);
        if (!IndexNowOn(s)) return WorkResult<IndexNowDto>.Success(await IndexNowStatusAsync(s, pages, ct));
        var row = await SiteRowAsync(s, ct);
        var due = SeoRules.IndexNowDue(pages.Select(Facts2));
        if (due.Count > 0)
        {
            var (status, body) = await _fetch.PostJsonAsync("https://api.indexnow.org/indexnow", SeoRules.IndexNowBody(Base(s), row.IndexNowKey, due), ct);
            var (ok, plain) = SeoRules.IndexNowAnswer(status, body.Length > 200 ? body[..200] : body);
            row.IndexNowSentAt = _now(); row.IndexNowLastStatus = status; row.IndexNowLastCount = due.Count; row.IndexNowError = ok ? null : Cut(plain, 300);
            if (ok)
            {
                row.IndexNowTotal += due.Count;
                var set = due.ToHashSet();
                foreach (var p in pages.Where(p => set.Contains(p.Path))) { p.SentPrint = SeoRules.ContentPrint(p.TextPrint, p.Title); p.SentAt = _now(); }
            }
            await _db.SaveChangesAsync(ct);
            _cache.Remove($"seo:health:{s}");
            if (!ok && actor != null) return WorkResult<IndexNowDto>.Fail(502, plain);
        }
        return WorkResult<IndexNowDto>.Success(await IndexNowStatusAsync(s, pages, ct));
    }

    public async Task<(bool Ok, string Note)> PingIndexNowAsync(string site, IReadOnlyList<string> paths, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        if (!IndexNowOn(s)) return (true, "IndexNow is off for this address (not the live site).");
        var list = paths.Select(WebsiteRules.NormalizePath).Distinct().Take(100).ToList();
        if (list.Count == 0) return (true, "No pages to send.");
        var row = await SiteRowAsync(s, ct);
        var (status, body) = await _fetch.PostJsonAsync("https://api.indexnow.org/indexnow", SeoRules.IndexNowBody(Base(s), row.IndexNowKey, list), ct);
        var (ok, plain) = SeoRules.IndexNowAnswer(status, body.Length > 200 ? body[..200] : body);
        return (ok, ok ? $"Sent {list.Count} page(s) to IndexNow." : plain);
    }

    // ── Tasks for Today ─────────────────────────────────────────────────────

    public async Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var list = new List<FixItemDto>();
        var health = await HealthAsync(s, ct);
        if (!health.Uptime.Up)
            list.Add(new FixItemDto { Kind = "site-down", Priority = 1, Title = $"{SiteName(s)} is not answering", Detail = $"The home page has failed its last checks (since {health.Uptime.LastOutageAt:HH:mm} UTC).", Action = "Check the server and the last deploy now.", Impressions = long.MaxValue / 4 });
        var google = await _db.GoogleAccounts.AsNoTracking().Where(a => a.Site == s)
            .Select(a => new { a.RefreshTokenEnc, a.SearchConsoleSite, a.Ga4PropertyId }).ToListAsync(ct);
        var missing = SeoRules.GoogleGaps(google.Count > 0, google.Any(a => a.RefreshTokenEnc != null),
            google.Any(a => a.RefreshTokenEnc != null && a.SearchConsoleSite != null), google.Any(a => a.RefreshTokenEnc != null && a.Ga4PropertyId != null));
        if (missing != null)
            list.Add(new FixItemDto { Kind = "google-setup", Priority = missing.Value.Priority, Title = $"{SiteName(s)}: {missing.Value.Title}", Detail = missing.Value.Detail, Action = "Open Google → Setup, sign in with the Google account that owns the site, then choose its Search Console site and Analytics property.", Impressions = long.MaxValue / 8 });
        foreach (var d in (await RanksAsync(s, ct)).Drops.Take(6))
            list.Add(new FixItemDto
            {
                Kind = "rank-drop", Priority = d.Priority, Path = d.Page, Label = d.PageLabel, Impressions = d.PreviousImpressions, Position = d.Position,
                Title = $"\"{d.Query}\"{(d.Town != null ? $" ({d.Town})" : string.Empty)}", Detail = d.Plain,
                Action = "Open the page: check it still answers and reads well, and look at who took its place on Google.",
            });
        foreach (var i in health.Issues.Where(i => i.Kind is "page-error" or "broken-link" or "schema" or "noindex" or "canonical" or "slow").Take(8))
            list.Add(new FixItemDto { Kind = i.Kind, Priority = i.Priority, Path = i.Path, OtherPath = i.OtherPath, Label = i.Label, Impressions = i.Impressions, Title = $"{Title(i.Kind)}: {i.Label}", Detail = i.Plain, Action = i.Action });
        if (health.IndexNow.Enabled && health.IndexNow.LastError != null)
            list.Add(new FixItemDto { Kind = "indexnow", Priority = 2, Title = "Bing is not taking the site's new pages", Detail = health.IndexNow.LastError, Action = "Open Health: check the key at /indexnow-key.txt, then Send now." });
        var orphans = health.Issues.Where(i => i.Kind == "orphan").ToList();
        if (orphans.Count > 0)
            list.Add(new FixItemDto { Kind = "orphan", Priority = 3, Path = orphans[0].Path, Label = orphans[0].Label, Impressions = orphans.Sum(o => o.Impressions), Title = $"{orphans.Count} page(s) nothing links to", Detail = $"For example {orphans[0].Label}.", Action = orphans[0].Action });
        var copies = health.Issues.Where(i => i.Kind == "near-copy").ToList();
        if (copies.Count > 0)
            list.Add(new FixItemDto { Kind = "near-copy", Priority = 3, Path = copies[0].Path, OtherPath = copies[0].OtherPath, Label = copies[0].Label, Impressions = copies.Sum(o => o.Impressions), Title = $"{copies.Count} page(s) read almost the same as another", Detail = $"For example {copies[0].Label}: {copies[0].Plain}", Action = copies[0].Action });

        var ai = await AiAsync(s, ct);
        var blocked = ai.Crawlers.Where(c => !c.Allowed && c.Bot is "OAI-SearchBot" or "ChatGPT-User" or "PerplexityBot" or "Claude-SearchBot" or "Claude-User" or "Bingbot" or "Googlebot").ToList();
        if (blocked.Count > 0)
            list.Add(new FixItemDto { Kind = "ai-blocked", Priority = 2, Title = $"AI search can't read the site: {string.Join(", ", blocked.Select(b => b.Bot))}", Detail = "robots.txt keeps these out, so their answers cannot use or link the site.", Action = "Allow them in robots.txt." });
        if (!ai.LlmsTxt)
            list.Add(new FixItemDto { Kind = "ai-llms", Priority = 3, Title = "No llms.txt", Detail = $"{Base(s)}/llms.txt answered {ai.LlmsTxtStatus}.", Action = s == "doctordekho" ? "Deploy the Doctor Dekho build that serves /llms.txt." : "Deploy the nexeagle.com build; its llms.txt is in public/llms.txt." });
        var due = ai.Questions.Where(q => q.LastChecked == null || q.LastChecked < _now().AddDays(-14)).ToList();
        if (due.Count > 0)
            list.Add(new FixItemDto { Kind = "ai-check", Priority = 3, Title = $"Ask AI assistants {Math.Min(due.Count, 5)} question(s) people ask", Detail = $"For example \"{due[0].Question}\". Note whether {SiteName(s)} is named or linked.", Action = "Ask Claude to check them, or record what you see in Manage Website → AI search." });

        var waiting = await _db.GoogleReviews.AsNoTracking().Where(r => r.Brand == s && (r.Status == "Draft" || r.Status == "NeedsPerson")).Select(r => r.Urgent).ToListAsync(ct);
        if (waiting.Count > 0)
            list.Add(new FixItemDto { Kind = "review-waiting", Priority = waiting.Any(u => u) ? 1 : 2, Title = $"{waiting.Count} Google review(s) waiting for a reply", Detail = waiting.Any(u => u) ? "One or more is urgent." : "The reply is drafted; check it and post it.", Action = "Open Google → Reviews." });

        var notIndexed = await _db.GoogleIndexChecks.AsNoTracking().Where(c => c.Site == s && c.Verdict != null && c.Verdict != "PASS")
            .OrderByDescending(c => c.Impressions).Take(50).ToListAsync(ct);
        if (notIndexed.Count > 0)
            list.Add(new FixItemDto { Kind = "not-indexed", Priority = notIndexed[0].Impressions >= 50 ? 2 : 3, Path = WebsiteRules.NormalizePath(notIndexed[0].Url), Impressions = notIndexed.Sum(c => (long)c.Impressions), Title = $"{notIndexed.Count} page(s) Google has not indexed", Detail = SeoRulesExplain(notIndexed[0]), Action = "Open Google → Indexing to see why for each." });

        if (s == "doctordekho")
        {
            var toCall = (await _db.GooglePlaceLeads.AsNoTracking().Where(l => l.Status == "ToCall" || l.Status == "NoAnswer" || l.Status == "CallBack")
                .Select(l => new { l.Town, l.Status }).ToListAsync(ct)).GroupBy(l => l.Town).OrderByDescending(g => g.Count()).ToList();
            if (toCall.Count > 0)
                list.Add(new FixItemDto { Kind = "google-doctors", Priority = toCall.Any(g => g.Any(l => l.Status == "CallBack")) ? 2 : 3,
                    Title = $"Call {toCall.Sum(g => g.Count())} place(s) found on Google, starting with {toCall[0].Key}",
                    Detail = string.Join(", ", toCall.Select(g => $"{g.Key} {g.Count()}")) + ". Hospitals first: each can name all its doctors.",
                    Action = "Doctor Dekho → Found on Google: call, then add each doctor with what the clinic confirms." });
            var gaps = await _db.DoctorPresence.AsNoTracking().Where(p => p.Gaps != "").OrderByDescending(p => p.Impressions).Take(3).ToListAsync(ct);
            if (gaps.Count > 0)
                list.Add(new FixItemDto { Kind = "doctor-gaps", Priority = 3, Impressions = gaps.Sum(g => (long)g.Impressions), Title = $"Doctor pages missing details, starting with {gaps[0].Name}", Detail = $"{gaps[0].Name}: no {string.Join(", ", gaps[0].Gaps.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(g => DoctorPresenceRules.GapLabels.TryGetValue(g, out var l) ? l.ToLowerInvariant() : g))}.", Action = "Send the doctor the message from Manage Website → Doctors." });
            var listings = await _db.DoctorListings.AsNoTracking().ToListAsync(ct);
            var doctors = await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).OrderByDescending(p => p.Impressions).Take(200).ToListAsync(ct);
            var wrong = doctors.Where(d => listings.Any(l => l.DoctorKey == d.DoctorKey && l.Problems != null)).ToList();
            if (wrong.Count > 0)
                list.Add(new FixItemDto { Kind = "listing-wrong", Priority = 2, Impressions = wrong.Sum(d => (long)d.Impressions), Title = $"{wrong.Count} doctor(s) listed differently on other sites, starting with {wrong[0].Name}",
                    Detail = listings.First(l => l.DoctorKey == wrong[0].DoctorKey && l.Problems != null).Problems!.Split('\n')[0],
                    Action = "Ask the clinic which is right; fix Doctor Dekho in 1HMS, or the other listing through its owner." });
            var notChecked = doctors.Where(d => d.Impressions > 0 && !listings.Any(l => l.DoctorKey == d.DoctorKey && l.Directory == "google")).Take(5).ToList();
            if (notChecked.Count > 0)
                list.Add(new FixItemDto { Kind = "listing-check", Priority = 3, Impressions = notChecked.Sum(d => (long)d.Impressions), Title = $"Check {notChecked.Count} busy doctor(s) on Google Maps and JustDial, starting with {notChecked[0].Name}",
                    Detail = "Name, address and phone should read the same everywhere; search engines trust a clinic more when they do.", Action = "Manage Website → Doctors → Listings, or ask Claude to check them." });
            var unnamed = (await ConditionNamesAsync(ct)).Where(c => !c.BuiltIn && c.Hindi == null && c.Impressions > 0).ToList();
            if (unnamed.Count > 0)
                list.Add(new FixItemDto { Kind = "condition-names", Priority = 3, Impressions = unnamed.Sum(c => c.Impressions), Title = $"{unnamed.Count} condition(s) have no Hindi pages yet", Detail = $"Starting with {unnamed[0].Name}: add its Hindi and Hinglish names and the Hindi pages follow.", Action = "Manage Website → Hindi names (or ask Claude to suggest them)." });
        }
        return list;
    }

    private static string SeoRulesExplain(GoogleIndexCheck c) => GoogleAdviceRules.Explain(c.Verdict, c.CoverageState, c.GoogleCanonical, c.UserCanonical).Plain;

    private static string Title(string kind) => kind switch
    {
        "page-error" => "Page not answering", "broken-link" => "Broken link", "schema" => "Structured data problem", "noindex" => "Sitemap page marked noindex",
        "canonical" => "Sitemap page points elsewhere", "slow" => "Slow on phones", _ => "Page problem",
    };
}
