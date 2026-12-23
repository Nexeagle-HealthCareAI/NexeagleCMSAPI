namespace CMSAPI.Application.Models;

// Careers on nexeagle.com (script 56): what the CMS screens and the website read and send.

/// <summary>What applicants send for a job: each of these is "Required", "Optional" or "Off".</summary>
public class CareerAsks
{
    public string Resume { get; set; } = "Required";
    public string Letter { get; set; } = "Required";
    public string Links { get; set; } = "Optional";
    public string Education { get; set; } = "Off";
    public string Notice { get; set; } = "Off";
}

/// <summary>An extra question for one job. Id is stable so answers stay matched when the wording changes.</summary>
public class CareerQuestion
{
    public string Id { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public bool Required { get; set; }
}

public class CareerJobSave
{
    public string? Title { get; set; }
    public string? Slug { get; set; }
    public string? Team { get; set; }
    public string? JobType { get; set; }
    public string? Location { get; set; }
    public string? WorkMode { get; set; }
    public string? Experience { get; set; }
    public string? Pay { get; set; }
    public string? StartsText { get; set; }
    public string? Summary { get; set; }
    public string? Duties { get; set; }
    public string? Requirements { get; set; }
    public string? NiceToHave { get; set; }
    public string? Skills { get; set; }
    public DateOnly? ClosesOn { get; set; }
    public CareerAsks? Asks { get; set; }
    public List<CareerQuestion>? Questions { get; set; }
    public string? NotifyEmails { get; set; }
    public int? SortOrder { get; set; }
}

public class CareerJobStatusSave
{
    /// <summary>Open, Closed or Draft.</summary>
    public string? Status { get; set; }
}

public class CareerJobDto
{
    public Guid JobId { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Team { get; set; }
    public string JobType { get; set; } = "FullTime";
    public string JobTypeLabel { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string WorkMode { get; set; } = "OnSite";
    public string WorkModeLabel { get; set; } = string.Empty;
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
    public CareerAsks Asks { get; set; } = new();
    public List<CareerQuestion> Questions { get; set; } = new();
    public string? NotifyEmails { get; set; }
    public int SortOrder { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime? ClosedAt { get; set; }
    public string UpdatedByName { get; set; } = string.Empty;
    public DateTime UpdatedAt { get; set; }
    public int Applications { get; set; }
    public int NewApplications { get; set; }
    /// <summary>True when the closing date has passed: the site no longer shows the job, though Status is still Open.</summary>
    public bool PastClosingDate { get; set; }
    public string PageUrl { get; set; } = string.Empty;
}

public class CareerJobsDto
{
    public List<CareerJobDto> Jobs { get; set; } = new();
    public int OpenOnSite { get; set; }
    public int Drafts { get; set; }
    public int ApplicationsThisMonth { get; set; }
    public int WaitingForFirstLook { get; set; }
    /// <summary>Applications without a job (the general form), shown as their own row.</summary>
    public int GeneralApplications { get; set; }
    public bool FilesConfigured { get; set; }
}

// ── Applications ───────────────────────────────────────────────────────────

public class CareerFileDto
{
    public string Name { get; set; } = string.Empty;
    public string Type { get; set; } = string.Empty;
    public int Size { get; set; }
}

public class CareerApplicationRowDto
{
    public Guid ApplicationId { get; set; }
    public Guid? JobId { get; set; }
    public string JobTitle { get; set; } = string.Empty;
    public string FullName { get; set; } = string.Empty;
    public string? City { get; set; }
    public string Stage { get; set; } = "New";
    public string StageLabel { get; set; } = string.Empty;
    public DateTime ReceivedAt { get; set; }
    public bool Seen { get; set; }
}

public class CareerAnswerDto
{
    public string Label { get; set; } = string.Empty;
    public string Value { get; set; } = string.Empty;
}

public class CareerNoteDto
{
    public Guid NoteId { get; set; }
    public string Body { get; set; } = string.Empty;
    public string ByName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
}

public class CareerApplicationDto : CareerApplicationRowDto
{
    public string Email { get; set; } = string.Empty;
    public string Phone { get; set; } = string.Empty;
    public string? College { get; set; }
    public int? GraduationYear { get; set; }
    public List<string> Links { get; set; } = new();
    public string? NoticePeriod { get; set; }
    public string? Letter { get; set; }
    public CareerFileDto? LetterFile { get; set; }
    public CareerFileDto? Resume { get; set; }
    public List<CareerAnswerDto> Answers { get; set; } = new();
    public List<CareerNoteDto> Notes { get; set; } = new();
    public string? SourcePage { get; set; }
    public string? UpdatedByName { get; set; }
    public DateTime? UpdatedAt { get; set; }
    /// <summary>When it will be removed under the privacy policy (12 months after its job closed), if the job is closed.</summary>
    public DateOnly? RemoveAfter { get; set; }
}

public class CareerApplicationsDto
{
    public List<CareerApplicationRowDto> Rows { get; set; } = new();
    public Dictionary<string, int> Stages { get; set; } = new();
    public Dictionary<string, string> StageLabels { get; set; } = new();
}

public class CareerStageSave
{
    public string? Stage { get; set; }
}

public class CareerNoteSave
{
    public string? Body { get; set; }
}

/// <summary>A file the website's form sent, already read into memory (at most 5 MB).</summary>
public class CareerUpload
{
    public string FileName { get; set; } = string.Empty;
    public byte[] Bytes { get; set; } = Array.Empty<byte>();
}

/// <summary>The website's application form, as the website's server forwards it.</summary>
public class CareerApplicationForm
{
    public string? FullName { get; set; }
    public string? Email { get; set; }
    public string? Phone { get; set; }
    public string? City { get; set; }
    public string? College { get; set; }
    public string? GraduationYear { get; set; }
    public string? Links { get; set; }
    public string? NoticePeriod { get; set; }
    public string? Letter { get; set; }
    public Dictionary<string, string>? Answers { get; set; }
    public bool Consent { get; set; }
    public string? SourcePage { get; set; }
    /// <summary>A field people never see; a filled one is a bot (quietly dropped).</summary>
    public string? Website { get; set; }
    public CareerUpload? Resume { get; set; }
    public CareerUpload? LetterFile { get; set; }
}

/// <summary>A job as the public site shows it: no notify list, no counts.</summary>
public class PublicCareerJobDto
{
    public string Slug { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string? Team { get; set; }
    public string JobType { get; set; } = "FullTime";
    public string JobTypeLabel { get; set; } = string.Empty;
    public string? Location { get; set; }
    public string WorkMode { get; set; } = "OnSite";
    public string WorkModeLabel { get; set; } = string.Empty;
    public string? Experience { get; set; }
    public string? Pay { get; set; }
    public string? StartsText { get; set; }
    public string Summary { get; set; } = string.Empty;
    public List<string> Duties { get; set; } = new();
    public List<string> Requirements { get; set; } = new();
    public List<string> NiceToHave { get; set; } = new();
    public List<string> Skills { get; set; } = new();
    public DateOnly? ClosesOn { get; set; }
    public DateTime? PublishedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public CareerAsks Asks { get; set; } = new();
    public List<CareerQuestion> Questions { get; set; } = new();
}

public class CareersActor
{
    public Guid UserId { get; set; }
    public string Name { get; set; } = "Someone";
    public bool CanEdit { get; set; }
    public bool CanPublish { get; set; }
    public bool CanSeeApplications { get; set; }
}
