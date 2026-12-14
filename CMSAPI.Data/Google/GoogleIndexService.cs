using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Google;

/// <summary>
/// Search Console indexing for each site. Once a day: reads the sitemaps as Google reports them, gathers the pages
/// that matter (busy in Search Console, new page text, the sitemap) and inspects the day's share with URL Inspection
/// (Google allows 2,000 a day per site; this uses at most PerDay). Google does not let apps ask for indexing of
/// ordinary pages, so each page links to Search Console, where a person taps "Request indexing".
/// </summary>
public class GoogleIndexService : IGoogleIndexService
{
    public const int PerDay = 150;

    private readonly CmsDbContext _db;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _keys;
    private readonly IWebsiteFetcher _fetcher;
    private readonly Func<DateTime> _now;

    public GoogleIndexService(CmsDbContext db, IGoogleApi google, GoogleKeys keys, IWebsiteFetcher fetcher)
        : this(db, google, keys, fetcher, () => DateTime.UtcNow) { }

    internal GoogleIndexService(CmsDbContext db, IGoogleApi google, GoogleKeys keys, IWebsiteFetcher fetcher, Func<DateTime> now)
    {
        _db = db;
        _google = google;
        _keys = keys;
        _fetcher = fetcher;
        _now = now;
    }

    /// <summary>The site's own address (https://host), from the Search Console property or the brand.</summary>
    private static string Base(GoogleAccount a)
    {
        var p = a.SearchConsoleSite ?? string.Empty;
        if (p.StartsWith("sc-domain:", StringComparison.OrdinalIgnoreCase)) return "https://" + p["sc-domain:".Length..].Trim('/');
        if (p.StartsWith("http", StringComparison.OrdinalIgnoreCase)) return p.TrimEnd('/');
        return WebsiteRules.DefaultBase(a.Site ?? "doctordekho");
    }

    private static bool OnSite(GoogleAccount a, string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps && u.Scheme != Uri.UriSchemeHttp) return false;
        var host = new Uri(Base(a)).Host;
        return (a.SearchConsoleSite ?? string.Empty).StartsWith("sc-domain:", StringComparison.OrdinalIgnoreCase)
            ? u.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || u.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase)
            : url.StartsWith(Base(a), StringComparison.OrdinalIgnoreCase);
    }

    private static GoogleIndexItem Item(GoogleIndexCheck c)
    {
        var (state, plain) = c.CheckedAt == null || c.Verdict == null && c.CoverageState == null
            ? (c.Error != null ? "problem" : "unchecked", c.Error ?? "Not checked yet.")
            : GoogleAdviceRules.Explain(c.Verdict, c.CoverageState, c.GoogleCanonical, c.UserCanonical);
        return new GoogleIndexItem
        {
            Url = c.Url, Why = c.Why, State = state, Coverage = c.CoverageState, Plain = plain, GoogleCanonical = c.GoogleCanonical,
            LastCrawlAt = c.LastCrawlAt, CheckedAt = c.CheckedAt, Impressions = c.Impressions, Error = c.Error,
            InspectLink = GoogleAdviceRules.InspectLink(c.Site, c.Url),
        };
    }

    private async Task<(GoogleAccount? A, GoogleClient? C, string? Problem)> AccountAsync(Guid id)
    {
        var a = await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == id && x.IsActive);
        if (a == null) return (null, null, "This account does not exist.");
        if (string.IsNullOrEmpty(a.SearchConsoleSite)) return (a, null, "Choose the Search Console property in Setup first.");
        var c = _keys.Client(a);
        return c == null ? (a, null, "Sign in with Google in Setup first.") : (a, c, null);
    }

    public async Task<WorkResult<GoogleIndexDto>> OverviewAsync(Guid accountId, string? view)
    {
        var (a, _, problem) = await AccountAsync(accountId);
        if (a == null) return WorkResult<GoogleIndexDto>.Fail(404, problem!);
        var dto = new GoogleIndexDto { AccountId = accountId, Site = a.SearchConsoleSite, Problem = problem, ExpectedSitemap = Base(a) + "/sitemap.xml" };
        if (a.SearchConsoleSite == null) return WorkResult<GoogleIndexDto>.Success(dto);
        var checks = await _db.GoogleIndexChecks.AsNoTracking().Where(c => c.Site == a.SearchConsoleSite).ToListAsync();
        var items = checks.Select(Item).ToList();
        dto.Indexed = items.Count(i => i.State == "indexed");
        dto.NotIndexed = items.Count(i => i.State == "not-indexed");
        dto.Problems = items.Count(i => i.State == "problem");
        dto.Unchecked = items.Count(i => i.State == "unchecked");
        dto.CheckedAt = checks.Max(c => c.CheckedAt);
        dto.Items = items
            .Where(i => view switch { "indexed" => i.State == "indexed", "all" => true, "unchecked" => i.State == "unchecked", _ => i.State is "not-indexed" or "problem" })
            .OrderBy(i => i.State == "problem" ? 0 : i.State == "not-indexed" ? 1 : 2).ThenByDescending(i => i.Impressions).ThenBy(i => i.Url)
            .Take(300).ToList();
        dto.Sitemaps = (await _db.GoogleSitemaps.AsNoTracking().Where(s => s.Site == a.SearchConsoleSite).ToListAsync())
            .OrderBy(s => s.Path).Select(s => new GoogleSitemapDto
            {
                Path = s.Path, LastSubmitted = s.LastSubmitted, LastRead = s.LastRead, IsPending = s.IsPending, Errors = s.Errors, Warnings = s.Warnings, Submitted = s.Submitted,
            }).ToList();
        return WorkResult<GoogleIndexDto>.Success(dto);
    }

    private async Task<GoogleIndexCheck> InspectRowAsync(GoogleAccount a, GoogleClient c, GoogleIndexCheck row, CancellationToken ct)
    {
        try
        {
            var r = await _google.InspectUrlAsync(c, a.SearchConsoleSite!, row.Url, ct);
            row.Verdict = r.Verdict;
            row.CoverageState = GoogleShared.Trim(r.CoverageState, 200);
            row.IndexingState = r.IndexingState;
            row.RobotsState = r.RobotsState;
            row.FetchState = r.FetchState;
            row.GoogleCanonical = GoogleShared.Trim(r.GoogleCanonical, 800);
            row.UserCanonical = GoogleShared.Trim(r.UserCanonical, 800);
            row.LastCrawlAt = r.LastCrawlAt;
            row.Error = null;
        }
        catch (GoogleApiException ex)
        {
            row.Error = GoogleShared.Trim("Google refused the check: " + ex.Message, 500);
            if (ex.HttpStatus is 429 or 401 || ex.SignInGone) throw;    // stop for today; the rest waits
        }
        row.CheckedAt = _now();
        return row;
    }

    public async Task<WorkResult<GoogleIndexItem>> InspectAsync(GoogleActor actor, Guid accountId, string url)
    {
        var (a, c, problem) = await AccountAsync(accountId);
        if (a == null || c == null) return WorkResult<GoogleIndexItem>.Fail(a == null ? 404 : 409, problem!);
        var u = (url ?? string.Empty).Trim();
        if (!OnSite(a, u)) return WorkResult<GoogleIndexItem>.Fail(400, $"Give a full address on {Base(a)}.");
        var row = await _db.GoogleIndexChecks.FirstOrDefaultAsync(x => x.Site == a.SearchConsoleSite && x.Url == u);
        if (row == null)
        {
            row = new GoogleIndexCheck { CheckId = Guid.NewGuid(), AccountId = a.AccountId, Site = a.SearchConsoleSite!, Url = u, Why = "asked", FirstSeenAt = _now() };
            _db.GoogleIndexChecks.Add(row);
        }
        try { await InspectRowAsync(a, c, row, CancellationToken.None); }
        catch (GoogleApiException ex) { return WorkResult<GoogleIndexItem>.Fail(502, ex.Message); }
        await _db.SaveChangesAsync();
        return WorkResult<GoogleIndexItem>.Success(Item(row));
    }

    public async Task<WorkResult<GoogleIndexDto>> SubmitSitemapAsync(GoogleActor actor, Guid accountId, string? url)
    {
        if (!actor.CanConnect || actor.ViaClaude) return WorkResult<GoogleIndexDto>.Fail(403, "Submitting a sitemap needs \"Connect Google accounts\".");
        var (a, c, problem) = await AccountAsync(accountId);
        if (a == null || c == null) return WorkResult<GoogleIndexDto>.Fail(a == null ? 404 : 409, problem!);
        var path = string.IsNullOrWhiteSpace(url) ? Base(a) + "/sitemap.xml" : url.Trim();
        if (!OnSite(a, path)) return WorkResult<GoogleIndexDto>.Fail(400, $"The sitemap must be on {Base(a)}.");
        try
        {
            await _google.SubmitSitemapAsync(c, a.SearchConsoleSite!, path);
            await SitemapsAsync(a, c, CancellationToken.None);
        }
        catch (GoogleApiException ex)
        {
            return WorkResult<GoogleIndexDto>.Fail(502, ex.HttpStatus == 403
                ? "Google refused: " + ex.Message + " Sign in with Google again in Setup so the CMS may submit sitemaps."
                : "Google refused: " + ex.Message);
        }
        var dto = await OverviewAsync(accountId, null);
        return WorkResult<GoogleIndexDto>.Success(dto.Data!, "Sent. Google reads it again in the coming days.");
    }

    private async Task SitemapsAsync(GoogleAccount a, GoogleClient c, CancellationToken ct)
    {
        var maps = await _google.SitemapsAsync(c, a.SearchConsoleSite!, ct);
        var rows = await _db.GoogleSitemaps.Where(s => s.Site == a.SearchConsoleSite).ToListAsync(ct);
        foreach (var m in maps)
        {
            var row = rows.FirstOrDefault(r => r.Path == m.Path);
            if (row == null)
            {
                row = new GoogleSitemapRow { SitemapId = Guid.NewGuid(), AccountId = a.AccountId, Site = a.SearchConsoleSite!, Path = GoogleShared.Trim(m.Path, 800)! };
                _db.GoogleSitemaps.Add(row);
            }
            row.LastSubmitted = m.LastSubmitted;
            row.LastRead = m.LastRead;
            row.IsPending = m.IsPending;
            row.Errors = m.Errors;
            row.Warnings = m.Warnings;
            row.Submitted = m.Submitted;
            row.CheckedAt = _now();
        }
        foreach (var gone in rows.Where(r => maps.All(m => m.Path != r.Path))) _db.GoogleSitemaps.Remove(gone);
        await _db.SaveChangesAsync(ct);
    }

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var now = _now();
        var checkedCount = 0;
        var accounts = await _db.GoogleAccounts.AsNoTracking().Where(a => a.IsActive && a.SearchConsoleSite != null).ToListAsync(ct);
        foreach (var a in accounts)
        {
            var c = _keys.Client(a);
            if (c == null) continue;
            try { await SitemapsAsync(a, c, ct); } catch (GoogleApiException) { }

            // The pages that matter: busy in Search Console (28 days), page text changed lately, and the sitemap.
            var site = a.Site ?? "doctordekho";
            var basis = Base(a);
            var since = DateOnly.FromDateTime(now.AddDays(-28));
            var busy = (await _db.KeywordObservations.AsNoTracking()
                    .Where(o => o.Source == "gsc" && o.Day >= since && o.Page != null)
                    .Join(_db.Keywords.AsNoTracking().Where(k => k.Site == site), o => o.KeywordId, k => k.KeywordId, (o, k) => new { o.Page, o.Impressions })
                    .ToListAsync(ct))
                .GroupBy(x => x.Page!).ToDictionary(g => g.Key, g => g.Sum(x => x.Impressions));
            var recent = now.AddDays(-30);
            var changed = await _db.SitePageTexts.AsNoTracking().Where(p => p.Site == site && p.LiveAt >= recent).Select(p => p.Path).ToListAsync(ct);
            var (paths, _) = await _fetcher.SitemapAsync(site, ct);

            string Full(string p) => p.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? p : basis + (p.StartsWith('/') ? p : "/" + p);
            var wanted = new Dictionary<string, (string Why, int Impressions)>(StringComparer.Ordinal);
            foreach (var p in paths.Take(5000)) wanted[Full(p)] = ("sitemap", 0);
            foreach (var p in changed) wanted[Full(p)] = ("new", 0);
            foreach (var (p, imp) in busy)
            {
                var u = Full(p);
                wanted[u] = (wanted.TryGetValue(u, out var w) && w.Why == "new" ? "new" : "busy", imp);
            }

            var rows = await _db.GoogleIndexChecks.Where(x => x.Site == a.SearchConsoleSite).ToDictionaryAsync(x => x.Url, ct);
            foreach (var (url, (why, imp)) in wanted.Where(w => OnSite(a, w.Key) && w.Key.Length <= 800))
            {
                if (!rows.TryGetValue(url, out var row))
                {
                    row = new GoogleIndexCheck { CheckId = Guid.NewGuid(), AccountId = a.AccountId, Site = a.SearchConsoleSite!, Url = url, Why = why, FirstSeenAt = now };
                    _db.GoogleIndexChecks.Add(row);
                    rows[url] = row;
                }
                else if (why == "new" && row.Why != "asked") row.Why = "new";
                row.Impressions = imp;
            }
            await _db.SaveChangesAsync(ct);

            var today = GoogleAdviceRules.Pick(rows.Values.Select(r => new GoogleAdviceRules.Candidate(r.Url, r.Why, r.Impressions, r.CheckedAt, Item(r).State)), PerDay, now);
            try
            {
                foreach (var cand in today)
                {
                    ct.ThrowIfCancellationRequested();
                    await InspectRowAsync(a, c, rows[cand.Url], ct);
                    checkedCount++;
                    if (checkedCount % 20 == 0) await _db.SaveChangesAsync(ct);
                }
            }
            catch (GoogleApiException) { /* quota or sign-in: the rest waits for tomorrow */ }
            await _db.SaveChangesAsync(ct);
        }
        return checkedCount;
    }
}
