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

    private static List<DoctorListingDto> Listings(DoctorPresence p, IEnumerable<DoctorListing> rows) =>
        ListingRules.Directories.Select(d =>
        {
            var r = rows.FirstOrDefault(x => x.DoctorKey == p.DoctorKey && x.Directory == d.Id);
            return new DoctorListingDto
            {
                Directory = d.Id, Name = d.Name, Why = d.Why, SearchUrl = ListingRules.SearchUrl(d.Id, p.Name, p.Clinic, p.City),
                Status = r?.Status ?? "Unchecked", Url = r?.Url, FoundName = r?.FoundName, FoundPhone = r?.FoundPhone, FoundAddress = r?.FoundAddress,
                Problems = (r?.Problems ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList(), Note = r?.Note,
                CheckedBy = r?.CheckedBy, ViaClaude = r?.ViaClaude ?? false, CheckedAt = r?.CheckedAt,
            };
        }).ToList();

    private static DoctorPresenceDto Dto(DoctorPresence p) => Dto(p, Array.Empty<DoctorListing>());

    private static DoctorPresenceDto Dto(DoctorPresence p, IEnumerable<DoctorListing> listingRows)
    {
        var listings = Listings(p, listingRows);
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
            Clinic = p.Clinic, Address = p.Address, Phone = p.Phone, Listings = listings, ListingProblems = listings.Sum(l => l.Problems.Count),
        };
    }

    private async Task<DoctorPresenceDto> FullAsync(DoctorPresence p) =>
        Dto(p, await _db.DoctorListings.AsNoTracking().Where(l => l.DoctorKey == p.DoctorKey).ToListAsync());

    public async Task<DoctorPresenceListDto> ListAsync(string? view, string? search, CancellationToken ct = default)
    {
        var all = await _db.DoctorPresence.AsNoTracking().Where(p => p.Listed).ToListAsync(ct);
        var listed = await _db.DoctorListings.AsNoTracking().ToListAsync(ct);
        IEnumerable<DoctorPresence> rows = all;
        rows = view switch
        {
            "gaps" => rows.Where(p => p.Gaps.Length > 0),
            "nolink" => rows.Where(p => p.ListingStatus is "Unknown" or "Asked"),
            "linked" => rows.Where(p => p.ListingStatus == "Linked" || p.BadgePages != null),
            "listings" => rows.Where(p => listed.Any(l => l.DoctorKey == p.DoctorKey && l.Problems != null)),
            _ => rows,
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            rows = rows.Where(p => p.Name.Contains(s, StringComparison.OrdinalIgnoreCase) || (p.City ?? "").Contains(s, StringComparison.OrdinalIgnoreCase)
                                   || (p.Specialty ?? "").Contains(s, StringComparison.OrdinalIgnoreCase));
        }
        var list = rows.OrderByDescending(p => DoctorPresenceRules.Priority(p.Impressions, Gaps(p).Count, p.ListingStatus, p.BadgePages != null))
            .ThenBy(p => p.Name).Take(300).Select(p => Dto(p, listed)).ToList();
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
        return WorkResult<DoctorPresenceDto>.Success(await FullAsync(p), "Saved.");
    }

    public async Task<WorkResult<DoctorPresenceDto>> SaveListingAsync(WebsiteActor actor, string key, string directory, DoctorListingSave save, bool viaClaude)
    {
        if (!actor.CanEdit) return WorkResult<DoctorPresenceDto>.Fail(403, "This needs \"Edit page text\" in Manage Website.");
        var dir = (directory ?? string.Empty).Trim().ToLowerInvariant();
        if (!ListingRules.Valid(dir)) return WorkResult<DoctorPresenceDto>.Fail(400, "Choose the site: " + string.Join(", ", ListingRules.Directories.Select(d => d.Id)) + ".");
        if (save.Status is not ("Listed" or "NotListed")) return WorkResult<DoctorPresenceDto>.Fail(400, "Say whether the doctor is listed there.");
        static string? C(string? v, int max) => string.IsNullOrWhiteSpace(v) ? null : v.Trim().Length <= max ? v.Trim() : v.Trim()[..max];
        var url = C(save.Url, 500);
        if (url != null && !(Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "https" or "http"))
            return WorkResult<DoctorPresenceDto>.Fail(400, "The listing's address must start with https://.");
        var p = await _db.DoctorPresence.FirstOrDefaultAsync(x => x.DoctorKey == key);
        if (p == null) return WorkResult<DoctorPresenceDto>.Fail(404, "This doctor is not in the list.");
        var row = await _db.DoctorListings.FirstOrDefaultAsync(x => x.DoctorKey == key && x.Directory == dir);
        if (row == null) { row = new DoctorListing { DoctorKey = key, Directory = dir }; _db.DoctorListings.Add(row); }
        row.Status = save.Status;
        row.Url = save.Status == "Listed" ? url : null;
        row.FoundName = save.Status == "Listed" ? C(save.FoundName, 200) : null;
        row.FoundPhone = save.Status == "Listed" ? C(save.FoundPhone, 60) : null;
        row.FoundAddress = save.Status == "Listed" ? C(save.FoundAddress, 400) : null;
        row.Note = C(save.Note, 500);
        var name = ListingRules.Directories.First(d => d.Id == dir).Name;
        var problems = save.Status == "Listed"
            ? ListingRules.Compare(name, p.Name, p.Clinic, p.Address, p.Pincode, p.City, p.Phone, row.FoundName, row.FoundPhone, row.FoundAddress)
            : dir == "google" ? new List<string> { "Not on Google Maps: the clinic can add itself at business.google.com, or the team can suggest it in Google Maps." } : new List<string>();
        row.Problems = problems.Count == 0 ? null : string.Join("\n", problems);
        row.CheckedBy = actor.Name; row.ViaClaude = viaClaude; row.CheckedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<DoctorPresenceDto>.Success(await FullAsync(p), problems.Count == 0 ? "Saved: it matches Doctor Dekho." : "Saved. " + string.Join(" ", problems));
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
        return WorkResult<DoctorPresenceDto>.Success(await FullAsync(p), "Marked as asked.");
    }

    public async Task<bool> BadgeSeenAsync(string slug, string page)
    {
        var clean = DoctorPresenceRules.CleanBadgePage(page);
        if (clean == null || !DoctorPresenceRules.ValidSlug(slug ?? string.Empty)) return false;
        var key = DoctorPresenceRules.Key(slug!);
        // Only doctors already in the list, so the endpoint cannot be used to add rows. A clean address has no id in it.
        var p = key != null ? await _db.DoctorPresence.FirstOrDefaultAsync(x => x.DoctorKey == key)
            : await _db.DoctorPresence.FirstOrDefaultAsync(x => x.Slug == slug);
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
        var keyBySlug = feed.GroupBy(d => d.Slug).ToDictionary(g => g.Key, g => g.First().DoctorKey);

        // Search Console showings of each doctor page, 28 days.
        var since = DateOnly.FromDateTime(now.AddDays(-28));
        var pages = (await _db.KeywordObservations.AsNoTracking()
                .Where(o => o.Source == "gsc" && o.Day >= since && o.Page != null && o.Page.Contains("/doctors/"))
                .Select(o => new { o.Page, o.Impressions, o.Clicks }).ToListAsync(ct))
            .GroupBy(o => DoctorPresenceRules.KeyOfPage(o.Page!, keyBySlug) ?? string.Empty)
            .ToDictionary(g => g.Key, g => (Impressions: g.Sum(x => x.Impressions), Clicks: g.Sum(x => x.Clicks)));

        var visits = await VisitsAsync(now, keyBySlug, ct);

        var rows = await _db.DoctorPresence.ToDictionaryAsync(p => p.DoctorKey, ct);
        var seen = new HashSet<string>();
        foreach (var d in feed)
        {
            var key = d.DoctorKey;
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
            p.Clinic = d.Clinic; p.Address = d.Address; p.Pincode = d.Pincode; p.Phone = d.Phone; p.Qualifications = d.Qualifications;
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
    private async Task<Dictionary<(string, string), int>?> VisitsAsync(DateTime now, IReadOnlyDictionary<string, string> keyBySlug, CancellationToken ct)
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
                var key = DoctorPresenceRules.KeyOfPage(r.Dimensions.ElementAtOrDefault(1) ?? string.Empty, keyBySlug);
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
