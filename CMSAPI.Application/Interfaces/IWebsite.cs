using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

// Marketing → Manage Website. Plan: claude/cms-marketing-tab-plan.md.
public interface IWebsiteService
{
    Task<List<SitePlaceDto>> PlacesAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<SitePlaceDto>> CreatePlaceAsync(WebsiteActor actor, SitePlaceSave save, CancellationToken ct = default);
    Task<WorkResult<SitePlaceDto>> UpdatePlaceAsync(WebsiteActor actor, Guid placeId, SitePlaceSave save, CancellationToken ct = default);

    Task<List<PageTextDto>> PageTextsAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<PageTextDto>> PageTextAsync(string? site, string? path, CancellationToken ct = default);
    /// <summary>Saves a draft beside the live text; nothing changes on the site.</summary>
    Task<WorkResult<PageTextDto>> SaveDraftAsync(WebsiteActor actor, PageTextSave save, CancellationToken ct = default);
    /// <summary>Puts the draft live. Needs website.publish.</summary>
    Task<WorkResult<PageTextDto>> ApplyDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default);
    Task<WorkResult<PageTextDto>> DiscardDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default);

    Task<List<PublicPlaceDto>> PublicPlacesAsync(string site, CancellationToken ct = default);
    Task<List<PublicPageTextDto>> PublicPageTextsAsync(string site, CancellationToken ct = default);
    /// <summary>The brand's Google "write a review" link from Business profile, or null (public; cached).</summary>
    Task<string?> PublicReviewLinkAsync(string site, CancellationToken ct = default);

    Task<CoverageDto> CoverageAsync(string? site, CancellationToken ct = default);
    Task<List<FixItemDto>> FixListAsync(string? site, CancellationToken ct = default);
    Task<WebsiteTodayDto> TodayAsync(string? site, CancellationToken ct = default);
    Task<WorkResult<PageCheckDto>> CheckPageAsync(PageCheckRequest request, CancellationToken ct = default);

    /// <summary>Pages worth work, busiest first, named as people would name them.</summary>
    Task<List<WorkPageDto>> WorkPagesAsync(string? site, CancellationToken ct = default);
    /// <summary>Page text the CMS suggests for a page (not saved): from its searches and the town's name.</summary>
    Task<WorkResult<PageTextSave>> SuggestAsync(string? site, string? path, CancellationToken ct = default);
    /// <summary>Saves suggestions as drafts for the busiest page-two pages that have no text or draft yet. Returns how many.</summary>
    Task<int> AutoSuggestAsync(string site, int max, CancellationToken ct = default);
    /// <summary>Works out coverage and the fix list ahead of time so the screens open at once.</summary>
    Task WarmAsync(string site, CancellationToken ct = default);
}

/// <summary>Reads the live sites. Kept apart so the rules can be tested without a network.</summary>
public interface IWebsiteFetcher
{
    /// <summary>Every page address in the site's sitemap (paths), or an error.</summary>
    Task<(List<string> Paths, string? Error)> SitemapAsync(string site, CancellationToken ct = default);
    Task<(int Status, string Html, long Milliseconds, string? Error)> PageAsync(string url, CancellationToken ct = default);
    /// <summary>Google PageSpeed Insights for a page on phones (performance only), as Google's JSON, or null when it could not be reached.</summary>
    Task<string?> PageSpeedAsync(string url, CancellationToken ct = default);
    /// <summary>POSTs JSON and returns the answer code and body (0 and the error when it could not be sent).</summary>
    Task<(int Status, string Body)> PostJsonAsync(string url, string json, CancellationToken ct = default);
    /// <summary>Google Places Text Search (New), place IDs only; (0, error) when Google:PlacesApiKey is missing or Google cannot be reached.</summary>
    Task<(int Status, string Body)> PlacesSearchAsync(string json, CancellationToken ct = default);
    /// <summary>Google Places details (New) for one place, the fields in PlaceLeadRules.DetailsFields.</summary>
    Task<(int Status, string Body)> PlaceDetailsAsync(string placeId, CancellationToken ct = default);
    bool PlacesConfigured { get; }
}

/// <summary>Doctors found on Google Maps as a call list for adding them to Doctor Dekho (script 53).</summary>
public interface IGoogleDoctorLeadService
{
    Task<GoogleDoctorLeadsDto> ListAsync(string? town, string? status, int page, CancellationToken ct = default);
    Task<WorkResult<GoogleDoctorSearchDto>> SearchAsync(WebsiteActor actor, string town, CancellationToken ct = default);
    Task<WorkResult<GoogleDoctorLeadDto>> SaveAsync(WebsiteActor actor, string placeId, GoogleDoctorLeadSave save, bool viaClaude, CancellationToken ct = default);
    /// <summary>For Today: towns with places still to call, most first.</summary>
    Task<List<GoogleDoctorTownDto>> TownsAsync(CancellationToken ct = default);
    /// <summary>What Google shows for one place now (kept in memory 10 minutes, never saved); null when Google cannot be read.</summary>
    Task<GooglePlaceNowDto?> PlaceAsync(string placeId, CancellationToken ct = default);
}

/// <summary>Doctor Dekho → Doctor records (script 55): every doctor and hospital the team knows, in one sheet.</summary>
/// <summary>Doctor records → Quality and call lists (MARKETING-11, script 72).</summary>
public interface IDoctorRecordsQuality
{
    /// <summary>What needs a call, for one area or all.</summary>
    Task<RecordQualityDto> QualityAsync(string? area, CancellationToken ct = default);
    Task<WorkResult<RecordCallListDto>> CallListAsync(string area, CancellationToken ct = default);
    Task<WorkResult<RecordQualityRowDto>> LogCallAsync(WebsiteActor actor, string rowKey, RecordCallRequest req, CancellationToken ct = default);
    Task<WorkResult<bool>> PairAsync(WebsiteActor actor, RecordPairRequest req, CancellationToken ct = default);
    Task<WorkResult<int>> FixSpellingAsync(WebsiteActor actor, RecordSpellingRequest req, CancellationToken ct = default);
    Task<WorkResult<RecordAreaDto>> SaveAreaAsync(WebsiteActor actor, Guid areaId, RecordAreaSave save, CancellationToken ct = default);
    /// <summary>One page per area with people to call, in Docs → Doctor records, saved under the person's name.</summary>
    Task<WorkResult<List<string>>> SaveCallListsAsync(DocsActor actor, CancellationToken ct = default);
}

public interface IDoctorRecordsService
{
    Task<DoctorRecordsDto> ListAsync(CancellationToken ct = default);
    /// <summary>Adds a row (id null) or changes one the team typed in.</summary>
    Task<WorkResult<DoctorRecordRowDto>> SaveAsync(WebsiteActor actor, Guid? id, DoctorRecordSave save, bool viaClaude, CancellationToken ct = default);
    /// <summary>Adds rows from a spreadsheet, skipping any already in the sheet.</summary>
    Task<WorkResult<DoctorRecordImportDto>> ImportAsync(WebsiteActor actor, List<DoctorRecordSave> rows, bool viaClaude, CancellationToken ct = default);
}

/// <summary>
/// Doctor Dekho doctors' pages and the links that lead to them (script 48): read daily from the site's
/// /api/seo/doctors, with Search Console showings, the Google listing link (status, and visits tagged doctor-listing
/// in Analytics) and the pages that show the badge.
/// </summary>
public interface IDoctorPresenceService
{
    Task<DoctorPresenceListDto> ListAsync(string? view, string? search, CancellationToken ct = default);
    Task<WorkResult<DoctorPresenceDto>> SetListingAsync(WebsiteActor actor, string key, DoctorListingRequest request);
    Task<WorkResult<DoctorPresenceDto>> AskedAsync(WebsiteActor actor, string key);
    /// <summary>Records what a doctor's listing on another site shows (or that there is none), and what disagrees with Doctor Dekho.</summary>
    Task<WorkResult<DoctorPresenceDto>> SaveListingAsync(WebsiteActor actor, string key, string directory, DoctorListingSave save, bool viaClaude);
    /// <summary>The badge was shown on another site (from the badge itself, no sign-in). True when recorded.</summary>
    Task<bool> BadgeSeenAsync(string slug, string page);
    Task<int> RefreshAsync(CancellationToken ct = default);
}
