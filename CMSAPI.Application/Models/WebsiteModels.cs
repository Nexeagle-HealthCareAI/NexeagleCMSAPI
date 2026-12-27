namespace CMSAPI.Application.Models;

// Marketing → Manage Website. Plan: claude/cms-marketing-tab-plan.md.

public class WebsiteActor
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool CanEdit { get; set; }
    public bool CanPublish { get; set; }
    /// <summary>Claude acting for the person: counted against the daily limit of automatic changes (script 66).</summary>
    public bool Automatic { get; set; }
}

public class SitePlaceDto
{
    public Guid PlaceId { get; set; }
    public string Site { get; set; } = "doctordekho";
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string? AlsoKnownAs { get; set; }
    public bool IsActive { get; set; }
    public int SortOrder { get; set; }
    /// <summary>The address part Doctor Dekho uses: purnea-bihar, and line-bazar for an area.</summary>
    public string CityId { get; set; } = string.Empty;
    public string? AreaSlug { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class SitePlaceSave
{
    public string? Site { get; set; }
    public string? City { get; set; }
    public string? State { get; set; }
    public string? Area { get; set; }
    public string? AlsoKnownAs { get; set; }
    public bool? IsActive { get; set; }
    public int? SortOrder { get; set; }
}

public class FaqItem
{
    public string Q { get; set; } = string.Empty;
    public string A { get; set; } = string.Empty;
}

public class PageTextDto
{
    public string Site { get; set; } = "doctordekho";
    public string Path { get; set; } = "/";
    public string Url { get; set; } = string.Empty;
    public string? MainKeyword { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public List<FaqItem> Faq { get; set; } = new();
    /// <summary>Extra sections the site shows in its CMS slot (script 65).</summary>
    public List<PageSection> Sections { get; set; } = new();
    /// <summary>Links to other pages of the same site, shown as "Related pages".</summary>
    public List<PageLink> Links { get; set; } = new();
    /// <summary>A short intro in Hindi (Devanagari).</summary>
    public string? IntroHi { get; set; }
    /// <summary>Structured-data extras: what the page is about, and other names people use for it.</summary>
    public PageAbout About { get; set; } = new();
    public DateTime? LiveAt { get; set; }
    public string? LiveByName { get; set; }
    public PageTextDraftDto? Draft { get; set; }
}

public class PageTextDraftDto
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public List<FaqItem> Faq { get; set; } = new();
    /// <summary>Extra sections the site shows in its CMS slot (script 65).</summary>
    public List<PageSection> Sections { get; set; } = new();
    /// <summary>Links to other pages of the same site, shown as "Related pages".</summary>
    public List<PageLink> Links { get; set; } = new();
    /// <summary>A short intro in Hindi (Devanagari).</summary>
    public string? IntroHi { get; set; }
    /// <summary>Structured-data extras: what the page is about, and other names people use for it.</summary>
    public PageAbout About { get; set; } = new();
    public string? Note { get; set; }
    public string? ByName { get; set; }
    public DateTime? At { get; set; }
}

/// <summary>What Doctor Dekho reads: only text that has been applied.</summary>
public class PublicPageTextDto
{
    public string Path { get; set; } = "/";
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public List<FaqItem> Faq { get; set; } = new();
    /// <summary>Extra sections the site shows in its CMS slot (script 65).</summary>
    public List<PageSection> Sections { get; set; } = new();
    /// <summary>Links to other pages of the same site, shown as "Related pages".</summary>
    public List<PageLink> Links { get; set; } = new();
    /// <summary>A short intro in Hindi (Devanagari).</summary>
    public string? IntroHi { get; set; }
    /// <summary>Structured-data extras: what the page is about, and other names people use for it.</summary>
    public PageAbout About { get; set; } = new();
}

public class PageSection { public string Heading { get; set; } = string.Empty; public string Body { get; set; } = string.Empty; }
public class PageLink { public string Text { get; set; } = string.Empty; public string Path { get; set; } = "/"; }
public class PageAbout
{
    /// <summary>Topics the page is about (schema.org about), e.g. "Kidney stones".</summary>
    public List<string> About { get; set; } = new();
    /// <summary>Other names people search for it by (schema.org alternateName), e.g. "पथरी का डॉक्टर".</summary>
    public List<string> AlternateNames { get; set; } = new();
}

public class PublicPlaceDto
{
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string CityId { get; set; } = string.Empty;
    public List<string> Areas { get; set; } = new();
    public List<string> AlsoKnownAs { get; set; } = new();
}

public class PageTextSave
{
    public string? Site { get; set; }
    public string? Path { get; set; }
    public string? MainKeyword { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public List<FaqItem>? Faq { get; set; }
    /// <summary>Script 65 slots. Left out (null): the draft keeps what is live; an empty list or text clears it.</summary>
    public List<PageSection>? Sections { get; set; }
    public List<PageLink>? Links { get; set; }
    public string? IntroHi { get; set; }
    public PageAbout? About { get; set; }
    public string? Note { get; set; }
}

public class PageTextRef
{
    public string? Site { get; set; }
    public string? Path { get; set; }
}

// ── Coverage ────────────────────────────────────────────────────────────────

public class PageStat
{
    public long Impressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
}

public class CoverageCellDto
{
    public string Specialty { get; set; } = string.Empty;
    public string Path { get; set; } = string.Empty;
    public bool Exists { get; set; }
    public long Impressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
    public bool HasPageText { get; set; }
}

public class CoverageRowDto
{
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string Path { get; set; } = string.Empty;
    public bool Served { get; set; }
    /// <summary>Doctor pages naming the town; null for a neighbourhood (addresses do not carry it).</summary>
    public int? Doctors { get; set; }
    public int Pages { get; set; }
    public int ConditionPages { get; set; }
    public long Impressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
    /// <summary>no-doctors, no-pages, page-two, low-clicks, good.</summary>
    public string Status { get; set; } = "good";
    public string Advice { get; set; } = string.Empty;
    public List<CoverageCellDto> Cells { get; set; } = new();
}

public class CoverageDto
{
    public string Site { get; set; } = "doctordekho";
    public List<string> Specialties { get; set; } = new();
    public List<CoverageRowDto> Rows { get; set; } = new();
    public int SitemapPages { get; set; }
    public bool SitemapRead { get; set; }
    public string? SitemapError { get; set; }
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
}

// ── Fix list and today ──────────────────────────────────────────────────────

public class FixItemDto
{
    /// <summary>duplicate-doctor, page-two, low-clicks, topic-name, draft-waiting, no-doctors.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public string? Path { get; set; }
    public string? OtherPath { get; set; }
    public long Impressions { get; set; }
    public decimal? Position { get; set; }
    /// <summary>1 most urgent.</summary>
    public int Priority { get; set; } = 3;
    public string Action { get; set; } = string.Empty;
    /// <summary>The page as people would name it ("Urologists in Purnia").</summary>
    public string? Label { get; set; }
    /// <summary>For a draft waiting: what it would put live, so it can be applied from the task.</summary>
    public PageTextDraftDto? Draft { get; set; }
}

/// <summary>A page worth work: what it is, how Google shows it, and whether it has text or a draft.</summary>
public class WorkPageDto
{
    public string Path { get; set; } = "/";
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = "other";
    public long Impressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
    public bool HasText { get; set; }
    public bool HasDraft { get; set; }
    public bool CanSuggest { get; set; }
}

public class WebsiteTodayDto
{
    public string Site { get; set; } = "doctordekho";
    public long Impressions { get; set; }
    public long PreviousImpressions { get; set; }
    public long Clicks { get; set; }
    public decimal? Position { get; set; }
    public int DraftsWaiting { get; set; }
    public int PlacesServed { get; set; }
    public int PlacesWithoutPages { get; set; }
    public List<FixItemDto> Tasks { get; set; } = new();
}

// ── Page check ──────────────────────────────────────────────────────────────

public class PageCheckDto
{
    public string Url { get; set; } = string.Empty;
    public int Status { get; set; }
    public long Milliseconds { get; set; }
    public int Bytes { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Canonical { get; set; }
    public List<string> Headings { get; set; } = new();
    public List<string> SchemaTypes { get; set; } = new();
    public int Words { get; set; }
    public int InternalLinks { get; set; }
    public bool NoIndex { get; set; }
    public int Passed { get; set; }
    public List<PageCheckItem> Checks { get; set; } = new();
}

public class PageCheckItem
{
    public string Name { get; set; } = string.Empty;
    public bool Pass { get; set; }
    public string Advice { get; set; } = string.Empty;
}

public class PageCheckRequest
{
    public string? Url { get; set; }
    public string? Keyword { get; set; }
}

// ── Doctors' pages and links (script 48) ─────────────────────────────────────

public class DoctorPresenceDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "partner";
    public string? Specialty { get; set; }
    public string? City { get; set; }
    public string PageUrl { get; set; } = string.Empty;
    public string ShareUrl { get; set; } = string.Empty;
    /// <summary>What the page lacks, as plain labels ("Photo", "Fee").</summary>
    public List<string> Gaps { get; set; } = new();
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public string ListingStatus { get; set; } = "Unknown";
    public int ListingVisits { get; set; }
    public int BadgeVisits { get; set; }
    public List<string> BadgePages { get; set; } = new();
    public DateTime? AskedAt { get; set; }
    public string? AskedBy { get; set; }
    public string? Note { get; set; }
    public string MessageEn { get; set; } = string.Empty;
    public string MessageHi { get; set; } = string.Empty;
    public string? Clinic { get; set; }
    public string? Address { get; set; }
    public string? Phone { get; set; }
    /// <summary>The doctor's listing on each other site: checked or not, and what disagrees with Doctor Dekho.</summary>
    public List<DoctorListingDto> Listings { get; set; } = new();
    public int ListingProblems { get; set; }
}

public class DoctorListingDto
{
    public string Directory { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Why { get; set; } = string.Empty;
    public string SearchUrl { get; set; } = string.Empty;
    /// <summary>Unchecked, Listed or NotListed.</summary>
    public string Status { get; set; } = "Unchecked";
    public string? Url { get; set; }
    public string? FoundName { get; set; }
    public string? FoundPhone { get; set; }
    public string? FoundAddress { get; set; }
    public List<string> Problems { get; set; } = new();
    public string? Note { get; set; }
    public string? CheckedBy { get; set; }
    public bool ViaClaude { get; set; }
    public DateTime? CheckedAt { get; set; }
}

public class DoctorListingSave
{
    /// <summary>Listed or NotListed.</summary>
    public string Status { get; set; } = "Listed";
    public string? Url { get; set; }
    public string? FoundName { get; set; }
    public string? FoundPhone { get; set; }
    public string? FoundAddress { get; set; }
    public string? Note { get; set; }
}

public class DoctorPresenceCounts
{
    public int Doctors { get; set; }
    public int WithGaps { get; set; }
    public int ListingLinked { get; set; }
    public int ListingAsked { get; set; }
    public int WithBadge { get; set; }
}

public class DoctorPresenceListDto
{
    public List<DoctorPresenceDto> Items { get; set; } = new();
    public DoctorPresenceCounts Counts { get; set; } = new();
    public DateTime? RefreshedAt { get; set; }
    public string? Problem { get; set; }
}

public class DoctorListingRequest
{
    public string Status { get; set; } = "Unknown";
    public string? Note { get; set; }
}

public class BadgeSeenRequest
{
    public string? Slug { get; set; }
    public string? Page { get; set; }
}

/// <summary>A place on Google as Google gives it now: shown to the team while calling, never stored (script 53).</summary>
public class GooglePlaceNowDto
{
    public string Name { get; set; } = string.Empty;
    public string? Address { get; set; }
    public string? Phone { get; set; }
    public string? MapsUrl { get; set; }
    public string? Website { get; set; }
    public List<string> Hours { get; set; } = new();
    public bool ClosedForGood { get; set; }
}

public class GoogleDoctorLeadDto
{
    public string PlaceId { get; set; } = string.Empty;
    public string Town { get; set; } = string.Empty;
    public string Speciality { get; set; } = string.Empty;
    public string Status { get; set; } = "ToCall";
    public string StatusLabel { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int DoctorsAdded { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime FoundAt { get; set; }
    /// <summary>Null when Google could not be read just now.</summary>
    public GooglePlaceNowDto? Google { get; set; }
}

public class GoogleDoctorTownDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int Found { get; set; }
    public int ToCall { get; set; }
    public int Added { get; set; }
    public int DoctorsAdded { get; set; }
}

public class GoogleDoctorLeadsDto
{
    /// <summary>False until Google:PlacesApiKey is set in the API settings.</summary>
    public bool Configured { get; set; }
    public List<GoogleDoctorTownDto> Towns { get; set; } = new();
    public List<GoogleDoctorLeadDto> Items { get; set; } = new();
    public int Total { get; set; }
    public int Page { get; set; }
    public int PageSize { get; set; }
    public Dictionary<string, string> Statuses { get; set; } = new();
}

public class GoogleDoctorLeadSave
{
    public string Status { get; set; } = string.Empty;
    public string? Note { get; set; }
    public int? DoctorsAdded { get; set; }
}

public class GoogleDoctorSearchDto
{
    public string Town { get; set; } = string.Empty;
    public int Searches { get; set; }
    public int Found { get; set; }
    public int New { get; set; }
    public string? Error { get; set; }
}

public class GoogleDoctorSearchRequest
{
    public string Town { get; set; } = string.Empty;
}

/// <summary>One row of Doctor Dekho → Doctor records (script 55).</summary>
public class DoctorRecordRowDto
{
    /// <summary>dd:{doctorKey} for Doctor Dekho and unclaimed doctors, rec:{guid} for rows the team typed, g:{placeId} for Google places.</summary>
    public string Id { get; set; } = string.Empty;
    /// <summary>DoctorDekho, Unclaimed, Call, Import, Manual or Google.</summary>
    public string Source { get; set; } = string.Empty;
    public string SourceLabel { get; set; } = string.Empty;
    public string Kind { get; set; } = "Doctor";
    /// <summary>Null for a Google place: its name is Google's, shown only when asked for.</summary>
    public string? Name { get; set; }
    public string? Qualifications { get; set; }
    public string? Speciality { get; set; }
    public string? Clinic { get; set; }
    public string? Address { get; set; }
    public string? Town { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    public string Status { get; set; } = string.Empty;
    public string StatusLabel { get; set; } = string.Empty;
    /// <summary>What a Doctor Dekho page still lacks.</summary>
    public List<string> Gaps { get; set; } = new();
    public string? Note { get; set; }
    public string? PlaceId { get; set; }
    /// <summary>The doctor's page on Doctor Dekho, when there is one.</summary>
    public string? PageUrl { get; set; }
    /// <summary>True for rows the team typed in; Doctor Dekho doctors are changed in Unclaimed doctors or 1HMS, Google places in Found on Google.</summary>
    public bool Editable { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class DoctorRecordsDto
{
    public List<DoctorRecordRowDto> Rows { get; set; } = new();
    /// <summary>Rows by source, and All.</summary>
    public Dictionary<string, int> Counts { get; set; } = new();
    public Dictionary<string, string> Statuses { get; set; } = new();
    public Dictionary<string, string> Sources { get; set; } = new();
    /// <summary>False until Google:PlacesApiKey is set: Google places then show without their details.</summary>
    public bool PlacesConfigured { get; set; }
}

public class DoctorRecordSave
{
    public string? Kind { get; set; }
    public string? Name { get; set; }
    public string? Qualifications { get; set; }
    public string? Speciality { get; set; }
    public string? Clinic { get; set; }
    public string? Address { get; set; }
    public string? Town { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    /// <summary>The Google place the row was called from, when it was.</summary>
    public string? PlaceId { get; set; }
    public string? Status { get; set; }
    public string? Note { get; set; }
}

public class DoctorRecordImport
{
    public List<DoctorRecordSave> Rows { get; set; } = new();
}

public class DoctorRecordImportDto
{
    public int Added { get; set; }
    public int Same { get; set; }
    public List<string> Problems { get; set; } = new();
}

// ── Doctor records → Quality (MARKETING-11) ─────────────────────────────────

public class RecordAreaDto
{
    public Guid AreaId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public List<string> Spellings { get; set; } = new();
    public List<string> Places { get; set; } = new();
    public List<string> PinPrefixes { get; set; } = new();
    public bool IsRestOfState { get; set; }
    public Guid? CallerUserId { get; set; }
    public string? Caller { get; set; }
    /// <summary>Rows placed in this area, rows with something to check, rows on its call list.</summary>
    public int Rows { get; set; }
    public int WithFindings { get; set; }
    public int ToCall { get; set; }
}

public class RecordAreaSave
{
    public string? Name { get; set; }
    public List<string>? Spellings { get; set; }
    public List<string>? Places { get; set; }
    public List<string>? PinPrefixes { get; set; }
    public Guid? CallerUserId { get; set; }
    public bool ClearCaller { get; set; }
}

public class RecordFindingDto
{
    /// <summary>duplicate, spelling, pin-format, pin-area, no-phone, bad-phone, shared-phone, no-degree, no-speciality, no-address.</summary>
    public string Kind { get; set; } = string.Empty;
    public string Text { get; set; } = string.Empty;
    /// <summary>What to ask on the call.</summary>
    public string Question { get; set; } = string.Empty;
}

public class RecordQualityRowDto
{
    public string Id { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string Kind { get; set; } = "Doctor";
    public string? Clinic { get; set; }
    public string? Town { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    public string SourceLabel { get; set; } = string.Empty;
    public bool Editable { get; set; }
    public string? Area { get; set; }
    public List<RecordFindingDto> Findings { get; set; } = new();
    public string? LastCall { get; set; }
    public DateTime? LastCallAt { get; set; }
    public int NotReached { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

public class RecordPairDto
{
    public RecordQualityRowDto A { get; set; } = new();
    public RecordQualityRowDto B { get; set; } = new();
    /// <summary>Why they look like one: same phone, or nearly the same name in the same area.</summary>
    public string Why { get; set; } = string.Empty;
}

public class RecordSpellingDto
{
    public string Area { get; set; } = string.Empty;
    /// <summary>How the sheet should write it.</summary>
    public string Town { get; set; } = string.Empty;
    public string Written { get; set; } = string.Empty;
    public int Rows { get; set; }
    /// <summary>Rows the team typed in, which one click can fix; Doctor Dekho rows are fixed where they live.</summary>
    public int Fixable { get; set; }
}

public class RecordQualityDto
{
    public List<RecordAreaDto> Areas { get; set; } = new();
    public int Rows { get; set; }
    public int WithFindings { get; set; }
    /// <summary>Findings by kind, all areas.</summary>
    public Dictionary<string, int> ByKind { get; set; } = new();
    public List<RecordPairDto> Duplicates { get; set; } = new();
    public List<RecordSpellingDto> Spellings { get; set; } = new();
    /// <summary>Rows with findings, for the area asked (or all), newest first.</summary>
    public List<RecordQualityRowDto> Findings { get; set; } = new();
    /// <summary>Rows placed in no area: no town or PIN code the CMS knows.</summary>
    public int NoArea { get; set; }
}

public class RecordCallListDto
{
    public string Area { get; set; } = string.Empty;
    public string? Caller { get; set; }
    public List<RecordQualityRowDto> Rows { get; set; } = new();
    /// <summary>Rows with something to check but no phone to call.</summary>
    public int NoPhone { get; set; }
}

public class RecordCallRequest
{
    /// <summary>confirmed, not-reached, wrong-number or not-interested.</summary>
    public string Outcome { get; set; } = string.Empty;
    public string? Note { get; set; }
    /// <summary>What the clinic confirmed, for rows the team typed in.</summary>
    public string? Town { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    public string? Qualifications { get; set; }
    public string? Speciality { get; set; }
    public string? Address { get; set; }
}

public class RecordPairRequest
{
    public string KeyA { get; set; } = string.Empty;
    public string KeyB { get; set; } = string.Empty;
    /// <summary>different, or same (then Keep says which row stays; the other typed row is archived).</summary>
    public string Decision { get; set; } = string.Empty;
    public string? Keep { get; set; }
}

public class RecordSpellingRequest
{
    public string Area { get; set; } = string.Empty;
    public string Written { get; set; } = string.Empty;
}
