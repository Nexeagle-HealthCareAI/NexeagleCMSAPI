namespace CMSAPI.Domain.Entities;

// Marketing → Manage Website. Tables: 42_CMSDatabase_Manage_Website.sql. Plan: claude/cms-marketing-tab-plan.md.

/// <summary>A town (Area null) or a neighbourhood or market in it that a site serves.</summary>
public class SitePlace
{
    public Guid PlaceId { get; set; }
    public string Site { get; set; } = "doctordekho";
    public string City { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? Area { get; set; }
    public string? AlsoKnownAs { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>The text of one page: what the site shows (null keeps its template) and a change waiting to be applied.</summary>
public class SitePageText
{
    public Guid PageTextId { get; set; }
    public string Site { get; set; } = "doctordekho";
    public string Path { get; set; } = "/";
    public string? MainKeyword { get; set; }
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public string? FaqJson { get; set; }
    // Script 65: more slots the sites show in a fixed place (sections, internal links, a Hindi intro, structured-data extras).
    public string? SectionsJson { get; set; }
    public string? LinksJson { get; set; }
    public string? IntroHi { get; set; }
    public string? AboutJson { get; set; }
    public DateTime? LiveAt { get; set; }
    public string? LiveByName { get; set; }
    public string? DraftTitle { get; set; }
    public string? DraftDescription { get; set; }
    public string? DraftIntro { get; set; }
    public string? DraftFaqJson { get; set; }
    public string? DraftSectionsJson { get; set; }
    public string? DraftLinksJson { get; set; }
    public string? DraftIntroHi { get; set; }
    public string? DraftAboutJson { get; set; }
    public string? DraftNote { get; set; }
    public string? DraftByName { get; set; }
    public DateTime? DraftAt { get; set; }
    public bool HasDraft { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A Doctor Dekho doctor's page and the links that lead to it (48_CMSDatabase_Doctor_Presence.sql).</summary>
public class DoctorPresence
{
    public string DoctorKey { get; set; } = string.Empty;
    public string Slug { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string Kind { get; set; } = "partner";
    public string? Specialty { get; set; }
    public string? City { get; set; }
    public string Gaps { get; set; } = string.Empty;
    public int Impressions { get; set; }
    public int Clicks { get; set; }
    public string ListingStatus { get; set; } = "Unknown";
    public int ListingVisits { get; set; }
    public int BadgeVisits { get; set; }
    public string? BadgePages { get; set; }
    public DateTime? BadgeSeenAt { get; set; }
    public DateTime? AskedAt { get; set; }
    public string? AskedByName { get; set; }
    public string? Note { get; set; }
    public bool Listed { get; set; } = true;
    public DateTime SeenAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>The clinic name, address, PIN and clinic phone the Doctor Dekho page shows (script 52).</summary>
    public string? Clinic { get; set; }
    public string? Address { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    /// <summary>The degree the page shows (script 55).</summary>
    public string? Qualifications { get; set; }
}

/// <summary>A doctor or hospital the team typed into Doctor records: confirmed on a call, imported or added by hand (script 55).</summary>
public class DoctorRecord
{
    public Guid RecordId { get; set; }
    public string Kind { get; set; } = "Doctor";
    public string Name { get; set; } = string.Empty;
    public string? Qualifications { get; set; }
    public string? Speciality { get; set; }
    public string? Clinic { get; set; }
    public string? Address { get; set; }
    public string? Town { get; set; }
    public string? Pincode { get; set; }
    public string? Phone { get; set; }
    public string? PlaceId { get; set; }
    public string Source { get; set; } = "Manual";
    public string Status { get; set; } = "Confirmed";
    public string? DoctorKey { get; set; }
    public string? Note { get; set; }
    public bool ViaClaude { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string UpdatedByName { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A doctor's listing on another site, as a person or Claude saw it (script 52).</summary>
public class DoctorListing
{
    public string DoctorKey { get; set; } = string.Empty;
    public string Directory { get; set; } = string.Empty;
    public string Status { get; set; } = "Listed";
    public string? Url { get; set; }
    public string? FoundName { get; set; }
    public string? FoundPhone { get; set; }
    public string? FoundAddress { get; set; }
    public string? Problems { get; set; }
    public string? Note { get; set; }
    public string CheckedBy { get; set; } = string.Empty;
    public bool ViaClaude { get; set; }
    public DateTime CheckedAt { get; set; }
}

/// <summary>A Google Maps place found by searching a speciality in a town (script 53). Only Google's place ID is kept.</summary>
public class GooglePlaceLead
{
    public string PlaceId { get; set; } = string.Empty;
    public string Town { get; set; } = string.Empty;
    public string Speciality { get; set; } = string.Empty;
    public string Status { get; set; } = "ToCall";
    public string? Note { get; set; }
    public int DoctorsAdded { get; set; }
    public string? UpdatedByName { get; set; }
    public bool ViaClaude { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public DateTime FoundAt { get; set; }
}

/// <summary>A place the team calls, for Doctor records → Quality (72_CMSDatabase_Doctor_Records_Quality.sql).</summary>
public class DoctorRecordArea
{
    public Guid AreaId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    /// <summary>Other ways the name is written, comma separated.</summary>
    public string? Spellings { get; set; }
    /// <summary>Towns inside the area, comma separated.</summary>
    public string? Places { get; set; }
    /// <summary>Starts of the area's PIN codes, comma separated.</summary>
    public string PinPrefixes { get; set; } = string.Empty;
    /// <summary>Every other town of the state (by PIN code).</summary>
    public bool IsRestOfState { get; set; }
    public Guid? CallerUserId { get; set; }
    public int SortOrder { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A call made from a Doctor records call list.</summary>
public class DoctorRecordCall
{
    public Guid CallId { get; set; }
    /// <summary>The sheet's row id: rec:{guid} or dd:{doctorKey}.</summary>
    public string RowKey { get; set; } = string.Empty;
    /// <summary>confirmed, not-reached, wrong-number or not-interested.</summary>
    public string Outcome { get; set; } = string.Empty;
    public string? Note { get; set; }
    public Guid? ByUserId { get; set; }
    public string ByName { get; set; } = string.Empty;
    public DateTime At { get; set; }
}

/// <summary>Two rows a person said are different people.</summary>
public class DoctorRecordPair
{
    public string KeyA { get; set; } = string.Empty;
    public string KeyB { get; set; } = string.Empty;
    public string ByName { get; set; } = string.Empty;
    public DateTime At { get; set; }
}
