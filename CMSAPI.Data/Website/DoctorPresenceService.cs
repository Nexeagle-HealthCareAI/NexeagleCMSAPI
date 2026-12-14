using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Google;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Website;

/// <summary>
/// Doctor Dekho doctors' pages and the links to them. The rules are DoctorPresenceRules. Once a day (WebsiteWorker):
/// reads the site's doctor list with each page's gaps, adds Search Console showings for each page, and counts visits
/// tagged doctor-listing and doctor-badge in Google Analytics, which also marks a Google listing as linked.
/// </summary>
public class DoctorPresenceService : IDoctorPresenceService
{
    private readonly CmsDbContext _db;
    private readonly IWebsiteFetcher _fetch;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _keys;
    private readonly Func<DateTime> _now;

    public DoctorPresenceService(CmsDbContext db, IWebsiteFetcher fetch, IGoogleApi google, GoogleKeys keys)
        : this(db, fetch, google, keys, () => DateTime.UtcNow) { }

    internal DoctorPresenceService(CmsDbContext db, IWebsiteFetcher fetch, IGoogleApi google, GoogleKeys keys, Func<DateTime> now)
    {
        _db = db;
        _fetch = fetch;
        _google = google;
        _keys = keys;
        _now = now;
    }

    private static string Base => WebsiteRules.DefaultBase("doctordekho");

    private static List<string> Gaps(DoctorPresence p) => p.Gaps.Split(',', StringSplitOptions.RemoveEmptyEntries).ToList();

    private static DoctorPresenceDto Dto(DoctorPresence p)
    {
        var gaps = Gaps(p);
        var share = $"{Base}/doctors/{p.Slug}/share";
        return new DoctorPresenceDto
        {
            Key = p.DoctorKey, Name = p.Name, Kind = p.Kind, Specialty = p.Specialty, City = p.City, PageUrl = $"{Base}/doctors/{p.Slug}", ShareUrl = share,
            Gaps = gaps.Select(g => DoctorPresenceRules.GapLabels.TryGetValue(g, out var l) ? l : g).ToList(),
            Impressions = p.Impressions, Clicks = p.Clicks, ListingStatus = p.ListingStatus, ListingVisits = p.ListingVisits, BadgeVisits = p.BadgeVisits,
            BadgePages = (p.BadgePages ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(),
            AskedAt = p.AskedAt, AskedBy = p.AskedByName, Note = p.Note,
            MessageEn = DoctorPresenceRules.Message(p.Name, share, gaps, false),
            MessageHi = DoctorPresenceRules.Message(p.Name, share, gaps, true),
        };
    }

    public async Task<DoctorPresenceListDto> ListAsync(string? view, string? search, CancellationToken ct = default)
    {
        var all = await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).ToListAsync(ct);
        IEnumerable<DoctorPresence> rows = all;
        rows = view switch
        {
            "gaps" => rows.Where(p => p.Gaps.Length > 0),
            "nolink" => rows.Where(p => p.ListingStatus is "Unknown" or "Asked"),
            "linked" => rows.Where(p => p.ListingStatus == "Linked" || p.BadgePages != null),
            _ => rows,
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            rows = rows.Where(p => p.Name.Contains(s, StringComparison.OrdinalIgnoreCase) || (p.City ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                                   || (p.Specialty ?? "").Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        var list = rows.OrderByDescending(p => DoctorPresenceRules.Priority(p.Impressions, Gaps(p).Count, p.ListingStatus, p.BadgePages != null))
            .ThenBy(p => p.Name).Take(300).Select(Dto).ToList();
        return new DoctorPresenceListDto
        {
            Items = list,
            Counts = new DoctorPresenceCounts
            {
                Doctors = all.Count, WithGaps = all.Count(p => p.Gaps.Length > 0), ListingLinked = all.Count(p => p.ListingStatus == "Linked"),
                ListingAsked = all.Count(p => p.ListingStatus == "Asked"), WithBadge = all.Count(p => p.BadgePages != null),
            },
            RefreshedAt = all.Count == 0 ? null : all.Max(p => p.SeenAt),
            Problem = all.Count == 0 ? "No doctors read yet. The list fills from Doctor Dekho once a day, or tap Read now." : null,
        };
    }

    public async Task<WorkResult<DoctorPresenceDto>> SetListingAsync(WebsiteActor actor, string key, DoctorListingRequest request)
    {
        if (!actor.CanEdit) return WorkResult<DoctorPresenceDto>.Fail(403, "This needs \"Edit page text\" in Manage Website.");
        if (!DoctorPresenceRules.ListingStatuses.Contains(request.Status)) return WorkResult<DoctorPresenceDto>.Fail(400, "Choose a status.");
        var p = await _db.DoctorPresence.FirstOrDefaultAsync(x => x.DoctorKey == key);
        if (p == null) return WorkResult<DoctorPresenceDto>.Fail(404, "This doctor is not in the list.");
        p.ListingStatus = request.Status;
        if (request.Note != null) p.Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim()[..Math.Min(500, request.Note.Trim().Length)];
        if (request.Status == "Asked" && p.AskedAt == null) { p.AskedAt = _now(); p.AskedByName = actor.Name; }
        p.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<DoctorPresenceDto>.Success(Dto(p), "Saved.");
    }

    public async Task<WorkResult<DoctorPresenceDto>> AskedAsync(WebsiteActor actor, string key)
    {
        if (!actor.CanEdit) return WorkResult<DoctorPresenceDto>.Fail(403, "This needs \"Edit page text\" in Manage Website.");
        var p = await _db.DoctorPresence.FirstOrDefaultAsync(x => x.DoctorKey == key);
        if (p == null) return WorkResult<DoctorPresenceDto>.Fail(404, "This doctor is not in the list.");
        p.AskedAt = _now();
        p.AskedByName = actor.Name;
        if (p.ListingStatus == "Unknown") p.ListingStatus = "Asked";
        p.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<DoctorPresenceDto>.Success(Dto(p), "Marked as asked.");
    }

    public async Task<bool> BadgeSeenAsync(string slug, string page)
    {
        var clean = DoctorPresenceRules.CleanBadgePage(page);
        var key = DoctorPresenceRules.ValidSlug(slug ?? string.Empty) ? DoctorPresenceRules.Key(slug!) : null;
        if (clean == null || key == null) return false;
        // Only doctors already in the list, so the endpoint cannot be used to add rows.
        var p = await _db.DoctorPresence.FirstOrDefaultAsync(x => x.DoctorKey == key);
        if (p == null) return false;
        var (pages, added) = DoctorPresenceRules.AddBadgePage(p.BadgePages, clean);
        if (!added && p.BadgeSeenAt > _now().AddHours(-12)) return true;
        p.BadgePages = pages;
        p.BadgeSeenAt = _now();
        await _db.SaveChangesAsync();
        return true;
    }

    public async Task<int> RefreshAsync(CancellationToken ct = default)
    {
        var (status, body, _, error) = await _fetch.PageAsync($"{Base}/api/seo/doctors", ct);
        if (error != null || status != 200) return 0;
        var feed = DoctorPresenceRules.ReadFeed(body);
        if (feed.Count == 0) return 0;
        var now = _now();

        // Search Console showings of each doctor page, 28 days.
        var since = DateOnly.FromDateTime(now.AddDays(-28));
        var pages = (await _db.KeywordObservations.AsNoTracking()
                .Where(o => o.Source == "gsc" && o.Day >= since && o.Page != null && o.Page.Contains("/doctors/"))
                .Select(o => new { o.Page, o.Impressions, o.Clicks }).ToListAsync(ct))
            .GroupBy(o => DoctorPresenceRules.Key(o.Page!.Split('?')[0].TrimEnd('/').Split('/').Last()) ?? string.Empty)
            .ToDictionary(g => g.Key, g => (Impressions: g.Sum(x => x.Impressions), Clicks: g.Sum(x => x.Clicks)));

        var visits = await VisitsAsync(now, ct);

        var rows = await _db.DoctorPresence.ToDictionaryAsync(p => p.DoctorKey, ct);
        var seen = new HashSet<string>();
        foreach (var d in feed)
        {
            var key = DoctorPresenceRules.Key(d.Slug)!;
            if (!seen.Add(key)) continue;
            if (!rows.TryGetValue(key, out var p))
            {
                p = new DoctorPresence { DoctorKey = key, ListingStatus = "Unknown" };
                _db.DoctorPresence.Add(p);
                rows[key] = p;
            }
            p.Slug = d.Slug;
            p.Name = d.Name;
            p.Kind = d.Kind;
            p.Specialty = d.Specialty;
            p.City = d.City;
            p.Gaps = string.Join(",", d.Gaps);
            pages.TryGetValue(key, out var st);
            p.Impressions = st.Impressions;
            p.Clicks = st.Clicks;
            if (visits != null)
            {
                visits.TryGetValue((key, "doctor-listing"), out var lv);
                visits.TryGetValue((key, "doctor-badge"), out var bv);
                p.ListingVisits = lv;
                p.BadgeVisits = bv;
                if (lv > 0 && p.ListingStatus is "Unknown" or "Asked" or "NoListing") p.ListingStatus = "Linked";
            }
            p.Listed = true;
            p.SeenAt = now;
            p.UpdatedAt = now;
        }
        foreach (var gone in rows.Values.Where(p => !seen.Contains(p.DoctorKey) && p.Listed)) { gone.Listed = false; gone.UpdatedAt = now; }
        await _db.SaveChangesAsync(ct);
        return seen.Count;
    }

    /// <summary>Visits tagged doctor-listing or doctor-badge per doctor in 90 days, or null when Analytics cannot be read.</summary>
    private async Task<Dictionary<(string, string), int>?> VisitsAsync(DateTime now, CancellationToken ct)
    {
        var a = await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.IsActive && x.Site == "doctordekho" && x.Ga4PropertyId != null, ct);
        var c = a == null ? null : _keys.Client(a);
        if (a == null || c == null) return null;
        try
        {
            var today = DateOnly.FromDateTime(now);
            var report = await _google.RunReportAsync(c, a.Ga4PropertyId!, new GaReportRequest
            {
                From = today.AddDays(-90), To = today, Dimensions = { "sessionCampaignName", "landingPage" }, Metrics = { "sessions" },
                InListDimension = "sessionCampaignName", InListValues = new List<string> { "doctor-listing", "doctor-badge" }, Limit = 5000,
            }, ct);
            var map = new Dictionary<(string, string), int>();
            foreach (var r in report.Rows)
            {
                var key = DoctorPresenceRules.Key(r.Dimensions.ElementAtOrDefault(1)?.Split('?')[0].TrimEnd('/').Split('/').Last() ?? string.Empty);
                if (key == null) continue;
                var k = (key, r.Dimensions[0]);
                map[k] = map.GetValueOrDefault(k) + (int)Math.Round(r.Metrics.ElementAtOrDefault(0));
            }
            return map;
        }
        catch (GoogleApiException)
        {
            return null;
        }
    }
}
