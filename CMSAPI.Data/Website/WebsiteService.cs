using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace CMSAPI.Data.Website;

// Marketing → Manage Website. Places and page text live in the CMS (42_CMSDatabase_Manage_Website.sql); coverage and
// the fix list are worked out from the site's sitemap and the Search Console figures Keywords already collects.
public class WebsiteService : IWebsiteService
{
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly IKeywordsService _keywords;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _config;
    private readonly Func<DateTime> _now;
    private readonly ISeoMonitorService? _seo;

    public WebsiteService(CmsDbContext db, IWebsiteFetcher fetch, IKeywordsService keywords, IMemoryCache cache, IConfiguration config, ISeoMonitorService? seo = null, IDeployService? deploys = null, IPullService? pulls = null, IChangeLog? changes = null, IFactsService? facts = null)
        : this(db, fetch, keywords, cache, config, () => DateTime.UtcNow) { _seo = seo; _deploys = deploys; _pulls = pulls; _changes = changes; _facts = facts; }

    /// <summary>Manage Website → Deploys (script 63): a Prod deploy that failed or was rolled back goes on Today.</summary>
    private readonly IDeployService? _deploys;
    private readonly IPullService? _pulls;
    private readonly IChangeLog? _changes;
    private readonly IFactsService? _facts;

    internal WebsiteService(CmsDbContext db, IWebsiteFetcher fetch, IKeywordsService keywords, IMemoryCache cache, IConfiguration config, Func<DateTime> now)
    {
        _db = db;
        _fetch = fetch;
        _keywords = keywords;
        _cache = cache;
        _config = config;
        _now = now;
    }

    private string Base(string site) =>
        (_config[site == "nexeagle" ? "Website:NexEagleUrl" : "Website:DoctorDekhoUrl"] ?? WebsiteRules.DefaultBase(site)).TrimEnd('/');

    private static string PublicKey(string site) => $"website:public:{site}";

    private void ForgetPublic(string site)
    {
        _cache.Remove(PublicKey(site) + ":places");
        _cache.Remove(PublicKey(site) + ":texts");
        ForgetWork(site);
    }

    /// <summary>Coverage and the fix list are kept for ten minutes, and forgotten as soon as text or places change.</summary>
    private void ForgetWork(string site)
    {
        _cache.Remove($"website:coverage:{site}");
        _cache.Remove($"website:fixes:{site}");
    }

    private async Task<List<WebsiteRules.Place>> RulePlacesAsync(string site, CancellationToken ct) =>
        (await _db.SitePlaces.AsNoTracking().Where(p => p.Site == site).ToListAsync(ct))
            .OrderBy(p => p.SortOrder).ThenBy(p => p.City).ThenBy(p => p.Area ?? string.Empty)
            .Select(p => new WebsiteRules.Place { City = p.City, State = p.State, Area = p.Area, Active = p.IsActive, AlsoKnownAs = p.AlsoKnownAs })
            .ToList();

    // ── Places ──────────────────────────────────────────────────────────────

    private static SitePlaceDto ToDto(SitePlace p) => new()
    {
        PlaceId = p.PlaceId, Site = p.Site, City = p.City, State = p.State, Area = p.Area, AlsoKnownAs = p.AlsoKnownAs,
        IsActive = p.IsActive, SortOrder = p.SortOrder, CityId = WebsiteRules.CityId(p.City, p.State),
        AreaSlug = string.IsNullOrWhiteSpace(p.Area) ? null : WebsiteRules.Slug(p.Area), UpdatedByName = p.UpdatedByName, UpdatedAt = p.UpdatedAt,
    };

    public async Task<List<SitePlaceDto>> PlacesAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var rows = await _db.SitePlaces.AsNoTracking().Where(p => p.Site == s).ToListAsync(ct);
        return rows.OrderBy(p => p.SortOrder).ThenBy(p => p.City).ThenBy(p => p.Area ?? string.Empty).Select(ToDto).ToList();
    }

    private static string? Clean(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length > max ? v.Trim()[..max] : v.Trim();

    public async Task<WorkResult<SitePlaceDto>> CreatePlaceAsync(WebsiteActor actor, SitePlaceSave save, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<SitePlaceDto>.Fail(403, "Changing the places served needs the website.publish permission.");
        var site = WebsiteRules.SiteOrDefault(save.Site);
        var city = Clean(save.City, 100);
        var state = Clean(save.State, 100);
        var area = Clean(save.Area, 100);
        if (city == null || state == null) return WorkResult<SitePlaceDto>.Fail(400, "Give the town and its state.");
        if (WebsiteRules.Slug(city).Length == 0 || (area != null && WebsiteRules.Slug(area).Length == 0))
            return WorkResult<SitePlaceDto>.Fail(400, "Write the name in English letters, as it appears in doctors' addresses.");
        var exists = await _db.SitePlaces.AnyAsync(p => p.Site == site && p.City == city && p.State == state && p.Area == area, ct);
        if (exists) return WorkResult<SitePlaceDto>.Fail(409, "That place is already on the list.");
        if (area != null && !await _db.SitePlaces.AnyAsync(p => p.Site == site && p.City == city && p.State == state && p.Area == null, ct))
            return WorkResult<SitePlaceDto>.Fail(400, $"Add the town {city} first, then its areas.");
        var now = _now();
        var row = new SitePlace
        {
            PlaceId = Guid.NewGuid(), Site = site, City = city, State = state, Area = area, AlsoKnownAs = Clean(save.AlsoKnownAs, 200),
            IsActive = save.IsActive ?? true, SortOrder = save.SortOrder ?? 100, UpdatedByUserId = actor.UserId, UpdatedByName = actor.Name,
            CreatedAt = now, UpdatedAt = now,
        };
        _db.SitePlaces.Add(row);
        await _db.SaveChangesAsync(ct);
        ForgetPublic(site);
        return WorkResult<SitePlaceDto>.Success(ToDto(row), $"{(area == null ? city : $"{area}, {city}")} added.");
    }

    public async Task<WorkResult<SitePlaceDto>> UpdatePlaceAsync(WebsiteActor actor, Guid placeId, SitePlaceSave save, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<SitePlaceDto>.Fail(403, "Changing the places served needs the website.publish permission.");
        var row = await _db.SitePlaces.FirstOrDefaultAsync(p => p.PlaceId == placeId, ct);
        if (row == null) return WorkResult<SitePlaceDto>.Fail(404, "Place not found.");
        // The name is fixed once added (it is in the pages' addresses); only how it is searched, the order and on/off change.
        if (save.AlsoKnownAs != null) row.AlsoKnownAs = Clean(save.AlsoKnownAs, 200);
        if (save.SortOrder != null) row.SortOrder = save.SortOrder.Value;
        if (save.IsActive != null) row.IsActive = save.IsActive.Value;
        row.UpdatedAt = _now();
        row.UpdatedByUserId = actor.UserId;
        row.UpdatedByName = actor.Name;
        await _db.SaveChangesAsync(ct);
        ForgetPublic(row.Site);
        return WorkResult<SitePlaceDto>.Success(ToDto(row), "Saved.");
    }

    public async Task<List<PublicPlaceDto>> PublicPlacesAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync(PublicKey(s) + ":places", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            var rows = await _db.SitePlaces.AsNoTracking().Where(p => p.Site == s && p.IsActive).ToListAsync(ct);
            return rows.GroupBy(p => (p.City, p.State))
                .Where(g => g.Any(p => p.Area == null))
                .OrderBy(g => g.Min(p => p.SortOrder))
                .Select(g => new PublicPlaceDto
                {
                    City = g.Key.City, State = g.Key.State, CityId = WebsiteRules.CityId(g.Key.City, g.Key.State),
                    Areas = g.Where(p => p.Area != null).OrderBy(p => p.SortOrder).Select(p => p.Area!).ToList(),
                    AlsoKnownAs = (g.First(p => p.Area == null).AlsoKnownAs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                }).ToList();
        }))!;
    }

    // ── Page text ───────────────────────────────────────────────────────────

    private PageTextDto ToDto(SitePageText t) => new()
    {
        Site = t.Site, Path = t.Path, Url = Base(t.Site) + t.Path, MainKeyword = t.MainKeyword,
        Title = t.Title, Description = t.Description, Intro = t.Intro, Faq = WebsiteRules.ReadFaq(t.FaqJson),
        Sections = WebsiteRules.ReadSections(t.SectionsJson), Links = WebsiteRules.ReadLinks(t.LinksJson), IntroHi = t.IntroHi, About = WebsiteRules.ReadAbout(t.AboutJson),
        LiveAt = t.LiveAt, LiveByName = t.LiveByName,
        Draft = t.HasDraft ? new PageTextDraftDto
        {
            Title = t.DraftTitle, Description = t.DraftDescription, Intro = t.DraftIntro, Faq = WebsiteRules.ReadFaq(t.DraftFaqJson),
            Sections = WebsiteRules.ReadSections(t.DraftSectionsJson), Links = WebsiteRules.ReadLinks(t.DraftLinksJson), IntroHi = t.DraftIntroHi,
            About = WebsiteRules.ReadAbout(t.DraftAboutJson),
            Note = t.DraftNote, ByName = t.DraftByName, At = t.DraftAt,
        } : null,
    };

    public async Task<List<PageTextDto>> PageTextsAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var rows = await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s).OrderByDescending(t => t.UpdatedAt).ToListAsync(ct);
        return rows.Select(ToDto).ToList();
    }

    public async Task<WorkResult<PageTextDto>> PageTextAsync(string? site, string? path, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var p = WebsiteRules.NormalizePath(path);
        var row = await _db.SitePageTexts.AsNoTracking().FirstOrDefaultAsync(t => t.Site == s && t.Path == p, ct);
        return WorkResult<PageTextDto>.Success(row != null ? ToDto(row) : new PageTextDto { Site = s, Path = p, Url = Base(s) + p });
    }

    public async Task<WorkResult<PageTextDto>> SaveDraftAsync(WebsiteActor actor, PageTextSave save, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<PageTextDto>.Fail(403, "Drafting page text needs the website.edit permission.");
        var problem = WebsiteRules.DraftProblem(save);
        if (problem != null) return WorkResult<PageTextDto>.Fail(400, problem);
        var site = WebsiteRules.SiteOrDefault(save.Site);
        var path = WebsiteRules.NormalizePath(save.Path);
        var now = _now();
        var row = await _db.SitePageTexts.FirstOrDefaultAsync(t => t.Site == site && t.Path == path, ct);
        if (row == null)
        {
            row = new SitePageText { PageTextId = Guid.NewGuid(), Site = site, Path = path, CreatedAt = now };
            _db.SitePageTexts.Add(row);
        }
        if (save.MainKeyword != null) row.MainKeyword = Clean(save.MainKeyword, 200);
        row.DraftTitle = Clean(save.Title, 200);
        row.DraftDescription = Clean(save.Description, 400);
        row.DraftIntro = Clean(save.Intro, 4000);
        row.DraftFaqJson = WebsiteRules.WriteFaq(save.Faq);
        // The script 65 slots: left out of a save, they stay as the draft (or, with no draft, the live page) has them, so an
        // older screen or a tool that does not know them never clears them.
        var had = row.HasDraft;
        row.DraftSectionsJson = save.Sections == null ? (had ? row.DraftSectionsJson : row.SectionsJson) : WebsiteRules.WriteSections(save.Sections);
        row.DraftLinksJson = save.Links == null ? (had ? row.DraftLinksJson : row.LinksJson) : WebsiteRules.WriteLinks(save.Links);
        row.DraftIntroHi = save.IntroHi == null ? (had ? row.DraftIntroHi : row.IntroHi) : Clean(save.IntroHi, 1500);
        row.DraftAboutJson = save.About == null ? (had ? row.DraftAboutJson : row.AboutJson) : WebsiteRules.WriteAbout(save.About);
        row.DraftNote = Clean(save.Note, 1000);
        row.DraftByName = actor.Name;
        row.DraftAt = now;
        row.HasDraft = true;
        row.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        ForgetWork(site);
        return WorkResult<PageTextDto>.Success(ToDto(row), "Draft saved. Nothing changes on the site until it is applied.");
    }

    public async Task<WorkResult<PageTextDto>> ApplyDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default)
    {
        if (!actor.CanPublish) return WorkResult<PageTextDto>.Fail(403, "Putting page text live needs the website.publish permission.");
        var site = WebsiteRules.SiteOrDefault(page.Site);
        var path = WebsiteRules.NormalizePath(page.Path);
        var row = await _db.SitePageTexts.FirstOrDefaultAsync(t => t.Site == site && t.Path == path, ct);
        if (row == null || !row.HasDraft) return WorkResult<PageTextDto>.Fail(404, "There is no draft for that page.");
        if (actor.Automatic && await ChangeLog.AutomaticTodayAsync(_db, site, _now(), ct) is var done && done >= ChangeRules.DailyLimit)
            return WorkResult<PageTextDto>.Fail(429, $"{done} automatic changes have gone live on this site today, the most in a day. The draft stays; it can go live tomorrow, or a person can apply it now.");
        var before = ChangeLog.Snapshot(row);
        // The content check (NMC words, prices, partner consent) on what the draft adds to the live text.
        var live = WebsiteRules.AllText(row.Title, row.Description, row.Intro, WebsiteRules.ReadFaq(row.FaqJson), WebsiteRules.ReadSections(row.SectionsJson),
            WebsiteRules.ReadLinks(row.LinksJson), row.IntroHi, WebsiteRules.ReadAbout(row.AboutJson));
        var draft = WebsiteRules.AllText(row.DraftTitle, row.DraftDescription, row.DraftIntro, WebsiteRules.ReadFaq(row.DraftFaqJson), WebsiteRules.ReadSections(row.DraftSectionsJson),
            WebsiteRules.ReadLinks(row.DraftLinksJson), row.DraftIntroHi, WebsiteRules.ReadAbout(row.DraftAboutJson));
        var problems = WebContentGuard.Problems(path, WebContentGuard.AddedLines(live, draft),
            await CMSAPI.Data.Marketing.ContentOpsService.ConsentListAsync(_db, ct), DateOnly.FromDateTime(_now().AddHours(5.5)));
        if (problems.Count > 0) return WorkResult<PageTextDto>.Fail(422, "Not live: the content check found " + string.Join(" ", problems) + " Change the draft and apply again.");
        row.Title = row.DraftTitle;
        row.Description = row.DraftDescription;
        row.Intro = row.DraftIntro;
        row.FaqJson = row.DraftFaqJson;
        row.SectionsJson = row.DraftSectionsJson;
        row.LinksJson = row.DraftLinksJson;
        row.IntroHi = row.DraftIntroHi;
        row.AboutJson = row.DraftAboutJson;
        row.LiveAt = _now();
        row.LiveByName = actor.Name;
        var why = row.DraftNote;
        ClearDraft(row);
        ChangeLog.Add(_db, site, "page-text", path, $"Page text: {path}", why, actor.Name, actor.Automatic, before, ChangeLog.Snapshot(row), null, row.LiveAt.Value);
        row.UpdatedAt = row.LiveAt.Value;
        await _db.SaveChangesAsync(ct);
        ForgetPublic(site);
        return WorkResult<PageTextDto>.Success(ToDto(row), "Live. Doctor Dekho shows it within a few minutes.");
    }

    private static void ClearDraft(SitePageText row)
    {
        row.DraftTitle = row.DraftDescription = row.DraftIntro = row.DraftFaqJson = row.DraftNote = row.DraftByName = null;
        row.DraftSectionsJson = row.DraftLinksJson = row.DraftIntroHi = row.DraftAboutJson = null;
        row.DraftAt = null;
        row.HasDraft = false;
    }

    public async Task<WorkResult<PageTextDto>> DiscardDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return WorkResult<PageTextDto>.Fail(403, "Needs the website.edit permission.");
        var site = WebsiteRules.SiteOrDefault(page.Site);
        var path = WebsiteRules.NormalizePath(page.Path);
        var row = await _db.SitePageTexts.FirstOrDefaultAsync(t => t.Site == site && t.Path == path, ct);
        if (row == null || !row.HasDraft) return WorkResult<PageTextDto>.Fail(404, "There is no draft for that page.");
        ClearDraft(row);
        row.UpdatedAt = _now();
        if (row.LiveAt == null) _db.SitePageTexts.Remove(row);
        await _db.SaveChangesAsync(ct);
        ForgetWork(site);
        return WorkResult<PageTextDto>.Success(ToDto(row), "Draft discarded.");
    }

    public async Task<string?> PublicReviewLinkAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return await _cache.GetOrCreateAsync(PublicKey(s) + ":review", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var url = await _db.BrandProfiles.AsNoTracking().Where(p => p.Brand == s).Select(p => p.ReviewUrl).FirstOrDefaultAsync(ct);
            return BrandRules.CleanReviewUrl(url);
        });
    }

    public async Task<List<PublicPageTextDto>> PublicPageTextsAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync(PublicKey(s) + ":texts", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5);
            var rows = await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s && t.LiveAt != null).ToListAsync(ct);
            return rows.Select(t => new PublicPageTextDto
            {
                Path = t.Path, Title = t.Title, Description = t.Description, Intro = t.Intro, Faq = WebsiteRules.ReadFaq(t.FaqJson),
                Sections = WebsiteRules.ReadSections(t.SectionsJson), Links = WebsiteRules.ReadLinks(t.LinksJson), IntroHi = t.IntroHi,
                About = WebsiteRules.ReadAbout(t.AboutJson),
            }).Where(t => t.Title != null || t.Description != null || t.Intro != null || t.Faq.Count > 0 || t.Sections.Count > 0 || t.Links.Count > 0
                          || t.IntroHi != null || t.About.About.Count + t.About.AlternateNames.Count > 0).ToList();
        }))!;
    }

    // ── Coverage, fix list, today ───────────────────────────────────────────

    private (DateOnly From, DateOnly To) Window()
    {
        var to = DateOnly.FromDateTime(_now()).AddDays(-1);
        return (to.AddDays(-27), to);
    }

    /// <summary>Search Console figures per page for the last 28 days, from what Keywords collects.</summary>
    private Task<Dictionary<string, PageStat>> PageStatsAsync(string site, DateOnly fromDay, DateOnly toDay, CancellationToken ct) =>
        PageStatsFor(_db, site, fromDay, toDay, ct);

    /// <summary>Search Console figures per page between two days, from what Keywords collects (also read by the change log).</summary>
    internal static async Task<Dictionary<string, PageStat>> PageStatsFor(CmsDbContext db, string site, DateOnly fromDay, DateOnly toDay, CancellationToken ct)
    {
        var rows = await (from o in db.KeywordObservations.AsNoTracking()
                          join k in db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                          where k.Site == site && o.Source == "gsc" && o.Day >= fromDay && o.Day <= toDay && o.Page != null
                          group o by o.Page into g
                          select new
                          {
                              Page = g.Key!,
                              Imp = g.Sum(x => x.Impressions),
                              Clicks = g.Sum(x => x.Clicks),
                              PosW = g.Sum(x => x.Position != null ? x.Position.Value * x.Impressions : 0m),
                              PosImp = g.Sum(x => x.Position != null ? x.Impressions : 0),
                          }).ToListAsync(ct);
        return rows.GroupBy(r => WebsiteRules.NormalizePath(r.Page)).ToDictionary(g => g.Key, g =>
        {
            var posImp = g.Sum(r => r.PosImp);
            return new PageStat
            {
                Impressions = g.Sum(r => r.Imp), Clicks = g.Sum(r => r.Clicks),
                Position = posImp == 0 ? null : Math.Round(g.Sum(r => r.PosW) / posImp, 1),
            };
        });
    }

    private async Task<(List<string> Paths, string? Error)> SitemapAsync(string site, CancellationToken ct) =>
        (await _cache.GetOrCreateAsync($"website:sitemap:{site}", async e =>
        {
            var r = await _fetch.SitemapAsync(site, ct);
            e.AbsoluteExpirationRelativeToNow = r.Error == null ? TimeSpan.FromMinutes(30) : TimeSpan.FromMinutes(1);
            return r;
        }));

    public async Task<CoverageDto> CoverageAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync($"website:coverage:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var (from, to) = Window();
            var sitemap = await SitemapAsync(s, ct);
            var stats = await PageStatsAsync(s, from, to, ct);
            var withText = await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s && t.LiveAt != null).Select(t => t.Path).ToListAsync(ct);
            var dto = WebsiteRules.Coverage(s, await RulePlacesAsync(s, ct), sitemap.Paths, stats, withText.ToHashSet());
            dto.SitemapRead = sitemap.Error == null;
            dto.SitemapError = sitemap.Error;
            dto.From = from;
            dto.To = to;
            return dto;
        }))!;
    }

    public async Task<List<FixItemDto>> FixListAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        return (await _cache.GetOrCreateAsync($"website:fixes:{s}", async e =>
        {
            e.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(10);
            var (from, to) = Window();
            var sitemap = await SitemapAsync(s, ct);
            var stats = await PageStatsAsync(s, from, to, ct);
            var topics = await _db.KeywordTopics.AsNoTracking().Where(t => t.Site == s).Select(t => new { t.TopicId, t.Name }).ToListAsync(ct);
            var drafts = await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s && t.HasDraft).ToListAsync(ct);
            var coverage = s == "doctordekho" ? await CoverageAsync(s, ct) : null;
            var places = await RulePlacesAsync(s, ct);
            var list = WebsiteRules.Fixes(sitemap.Paths, stats, topics.Select(t => (t.TopicId, t.Name)), drafts.Select(d => (d.Path, d.DraftByName)), coverage);
            foreach (var f in list)
            {
                if (f.Path != null && f.Path.StartsWith('/')) f.Label = WebsiteRules.Label(f.Path, places);
                if (f.Kind == "draft-waiting" && drafts.FirstOrDefault(d => d.Path == f.Path) is { } d)
                {
                    f.Draft = ToDto(d).Draft;
                    f.Title = $"Page text ready: {f.Label}";
                }
                else if (f.Kind == "page-two" && f.Label != null) f.Title = $"On page two: {f.Label}";
                else if (f.Kind == "low-clicks" && f.Label != null) f.Title = $"Shown but not clicked: {f.Label}";
            }
            return list;
        }))!;
    }

    // ── Pages worth work and suggestions ────────────────────────────────────

    private static string KindOf(string path)
    {
        var seg = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return seg.Length == 0 ? "home" : seg[0] switch
        {
            "specialties" => "specialty", "conditions" => "condition", "doctors" => "doctor", "hospitals" => "hospital", "health" => "article", _ => "other",
        };
    }

    public async Task<List<WorkPageDto>> WorkPagesAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var (from, to) = Window();
        var stats = await PageStatsAsync(s, from, to, ct);
        var texts = await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s).Select(t => new { t.Path, t.LiveAt, t.HasDraft }).ToListAsync(ct);
        var places = await RulePlacesAsync(s, ct);
        var paths = stats.Keys.Concat(texts.Select(t => t.Path)).Distinct();
        return paths.Select(p =>
        {
            stats.TryGetValue(p, out var st);
            var t = texts.FirstOrDefault(x => x.Path == p);
            var kind = KindOf(p);
            return new WorkPageDto
            {
                Path = p, Label = WebsiteRules.Label(p, places), Kind = kind, Impressions = st?.Impressions ?? 0, Clicks = st?.Clicks ?? 0,
                Position = st?.Position, HasText = t?.LiveAt != null, HasDraft = t?.HasDraft ?? false,
                CanSuggest = s == "doctordekho" && kind is "specialty" or "condition" or "doctor",
            };
        }).OrderByDescending(w => w.HasDraft).ThenByDescending(w => w.Impressions).Take(300).ToList();
    }

    private async Task<List<(string Text, long Impressions)>> SearchesForAsync(string site, string path, CancellationToken ct)
    {
        var (fromDay, toDay) = Window();
        var rows = await (from o in _db.KeywordObservations.AsNoTracking()
                          join k in _db.Keywords.AsNoTracking() on o.KeywordId equals k.KeywordId
                          where k.Site == site && o.Source == "gsc" && o.Day >= fromDay && o.Day <= toDay && o.Page != null
                          group o by new { o.Page, k.Text } into g
                          select new { g.Key.Page, g.Key.Text, Imp = g.Sum(x => (long)x.Impressions) }).ToListAsync(ct);
        return rows.Where(r => WebsiteRules.NormalizePath(r.Page) == path).Select(r => (r.Text, r.Imp)).ToList();
    }

    public async Task<WorkResult<PageTextSave>> SuggestAsync(string? site, string? path, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var p = WebsiteRules.NormalizePath(path);
        var (from, to) = Window();
        var stats = await PageStatsAsync(s, from, to, ct);
        stats.TryGetValue(p, out var st);
        var suggestion = s == "doctordekho" ? WebsiteRules.Suggest(s, p, await RulePlacesAsync(s, ct), await SearchesForAsync(s, p, ct), st) : null;
        return suggestion == null
            ? WorkResult<PageTextSave>.Fail(404, "The CMS can suggest text for Doctor Dekho speciality, condition and doctor pages. Write this one by hand, or ask Claude.")
            : WorkResult<PageTextSave>.Success(suggestion);
    }

    public async Task<int> AutoSuggestAsync(string site, int max, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        if (s != "doctordekho" || max <= 0) return 0;
        var (from, to) = Window();
        var stats = await PageStatsAsync(s, from, to, ct);
        var taken = (await _db.SitePageTexts.AsNoTracking().Where(t => t.Site == s && (t.HasDraft || t.LiveAt != null)).Select(t => t.Path).ToListAsync(ct)).ToHashSet();
        var places = await RulePlacesAsync(s, ct);
        var made = 0;
        foreach (var (path, st) in stats.Where(kv => kv.Value.Position > 10 && kv.Value.Impressions >= 30 && !taken.Contains(kv.Key))
                     .OrderByDescending(kv => kv.Value.Impressions))
        {
            if (made >= max) break;
            var suggestion = WebsiteRules.Suggest(s, path, places, await SearchesForAsync(s, path, ct), st);
            if (suggestion == null) continue;
            var r = await SaveDraftAsync(new WebsiteActor { Name = "CMS suggestion", CanEdit = true }, suggestion, ct);
            if (r.Ok) made++;
        }
        return made;
    }

    public async Task WarmAsync(string site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        _cache.Remove($"website:sitemap:{s}");
        ForgetWork(s);
        await FixListAsync(s, ct);   // works out coverage and the sitemap on the way
    }

    public async Task<WebsiteTodayDto> TodayAsync(string? site, CancellationToken ct = default)
    {
        var s = WebsiteRules.SiteOrDefault(site);
        var overview = await _keywords.OverviewAsync(s, ct);
        var fixes = await FixListAsync(s, ct);
        var places = await _db.SitePlaces.AsNoTracking().Where(p => p.Site == s && p.IsActive && p.Area == null).CountAsync(ct);
        var coverage = s == "doctordekho" ? await CoverageAsync(s, ct) : null;
        // One ranked to-do list: the fix list, the keyword opportunities and the SEO monitor's items (drops, site health, AI search,
        // reviews, indexing, doctor pages, Hindi names), most urgent first and the busiest first within each level.
        var tasks = fixes.ToList();
        if (_seo != null)
        {
            try { tasks.AddRange(await _seo.TasksAsync(s, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { tasks.Add(new FixItemDto { Kind = "monitor", Priority = 3, Title = "The SEO monitor could not be read", Detail = ex.Message, Action = "Try again later." }); }
        }
        if (_deploys != null)
        {
            try { tasks.AddRange(await _deploys.TasksAsync(s, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }   // deploys are optional on Today
        }
        if (_pulls != null)
        {
            try { tasks.AddRange(await _pulls.TasksAsync(s, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }   // so are pull requests
        }
        if (_changes != null)
        {
            try { tasks.AddRange(await _changes.TasksAsync(s, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }   // and changes that did worse
        }
        if (_facts != null)
        {
            try { tasks.AddRange(await _facts.TasksAsync(s, ct)); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _ = ex; }   // and pages or listings that contradict a fact
        }
        // Keyword opportunities, with the searches they cover.
        foreach (var o in overview.Opportunities.Take(5))
            tasks.Add(new FixItemDto
            {
                Kind = "opportunity", Priority = 2, Title = WebsiteRules.CleanName(o.Title),
                Detail = o.Keywords.Count == 0 ? o.Why : $"{o.Why} Searches: {string.Join(", ", o.Keywords.Take(3))}.",
                Action = "Write page text or an article for it.",
            });
        return new WebsiteTodayDto
        {
            Site = s, Impressions = overview.Impressions, PreviousImpressions = overview.PreviousImpressions, Clicks = overview.Clicks,
            Position = overview.Position, DraftsWaiting = fixes.Count(f => f.Kind == "draft-waiting"), PlacesServed = places,
            PlacesWithoutPages = coverage?.Rows.Count(r => r.Area == null && r.Served && r.Pages == 0 && r.ConditionPages == 0) ?? 0,
            Tasks = SeoRules.Rank(tasks, 25),
        };
    }

    // ── Page check ──────────────────────────────────────────────────────────

    public async Task<WorkResult<PageCheckDto>> CheckPageAsync(PageCheckRequest request, CancellationToken ct = default)
    {
        var raw = (request.Url ?? string.Empty).Trim();
        if (raw.StartsWith('/')) raw = Base("doctordekho") + raw;
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var u) || u.Scheme != "https")
            return WorkResult<PageCheckDto>.Fail(400, "Give a page address on Doctor Dekho or nexeagle.com, e.g. /specialties/urology/purnea-bihar.");
        // Only our own sites: the CMS must not be used to fetch other addresses.
        var allowed = WebsiteRules.Sites.Select(s => new Uri(Base(s)).Host).Append("www.nexeagle.com").ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!allowed.Contains(u.Host)) return WorkResult<PageCheckDto>.Fail(400, "Only Doctor Dekho and nexeagle.com pages can be checked.");
        var page = await _fetch.PageAsync(u.ToString(), ct);
        if (page.Error != null && page.Status == 0) return WorkResult<PageCheckDto>.Fail(502, $"The page could not be read: {page.Error}");
        return WorkResult<PageCheckDto>.Success(WebsiteRules.CheckHtml(u.ToString(), page.Status, page.Html, page.Milliseconds, request.Keyword));
    }
}
