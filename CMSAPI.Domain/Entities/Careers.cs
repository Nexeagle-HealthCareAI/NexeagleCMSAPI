namespace CMSAPI.Domain.Entities;

/// <summary>A job or internship on nexeagle.com/careers (script 56). Status Draft, Open or Closed.</summary>
public class CareerJob
{
    public Guid JobId { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Team { get; set; }
    public string JobType { get; set; } = "FullTime";
    public string? Location { get; set; }
    public string WorkMode { get; set; } = "OnSite";
    public string? Experience { get; set; }
    public string? Pay { get; set; }
    public string? StartsText { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? Duties { get; set; }
    public string? Requirements { get; set; }
    public string? NiceToHave { get; set; }
    public string? Skills { get; set; }
    public DateOnly? ClosesOn { get; set; }
    public string Status { get; set; } = "Draft";
    public string? AsksJson { get; set; }
    public string? QuestionsJson { get; set; }
    public string? NotifyEmails { get; set; }
    public int SortOrder { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string CreatedByName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public string UpdatedByName { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
}

/// <summary>One application sent from the site's form (script 56). Files are in the CMS file store; only keys are here.</summary>
public class CareerApplication
{
    public Guid ApplicationId { get; set; }
    public Guid? JobId { get; set; }
    public string JobTitle { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? City { get; set; }
    public string? College { get; set; }
    public short? GraduationYear { get; set; }
    public string? Links { get; set; }
    public string? NoticePeriod { get; set; }
    public string? Letter { get; set; }
    public string? LetterFileKey { get; set; }
    public string? LetterFileName { get; set; }
    public string? LetterFileType { get; set; }
    public int? LetterFileSize { get; set; }
    public string? ResumeKey { get; set; }
    public string? ResumeName { get; set; }
    public string? ResumeType { get; set; }
    public int? ResumeSize { get; set; }
    public string? AnswersJson { get; set; }
    public string Stage { get; set; } = "New";
    public bool Consent { get; set; }
    public string? SourcePage { get; set; }
    public DateTime ReceivedAt { get; set; }
    public DateTime? SeenAt { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
}

/// <summary>A note on an application that only the team sees (script 56).</summary>
public class CareerApplicationNote
{
    public Guid NoteId { get; set; }
    public Guid ApplicationId { get; set; }
    public string Body { get; set; } = string.Empty;
    public string ByName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

/// <summary>One section of a site's content, written in the CMS (script 57). Draft is the team's work; Published is what the site shows.</summary>
public class SiteContentSection
{
    public string Site { get; set; } = string.Empty;
    public string SectionKey { get; set; } = string.Empty;
    public string? DraftJson { get; set; }
    public string? DraftByName { get; set; }
    public DateTime? DraftAt { get; set; }
    public string? PublishedJson { get; set; }
    public string? PublishedByName { get; set; }
    public DateTime? PublishedAt { get; set; }
}
