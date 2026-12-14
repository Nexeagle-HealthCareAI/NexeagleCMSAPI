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
    public DateTime? LiveAt { get; set; }
    public string? LiveByName { get; set; }
    public string? DraftTitle { get; set; }
    public string? DraftDescription { get; set; }
    public string? DraftIntro { get; set; }
    public string? DraftFaqJson { get; set; }
    public string? DraftNote { get; set; }
    public string? DraftByName { get; set; }
    public DateTime? DraftAt { get; set; }
    public bool HasDraft { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
