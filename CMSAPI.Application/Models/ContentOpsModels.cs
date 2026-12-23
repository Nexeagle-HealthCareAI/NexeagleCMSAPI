namespace CMSAPI.Application.Models;

// Content Planner: publishing, results and consent (script 61). Rules in ContentGuardrails and ContentPlannerRules.

public class ContentChecksDto
{
    public List<string> Must { get; set; } = new();
    public List<string> Should { get; set; } = new();
}

public class ContentDueDto
{
    public Guid ChannelId { get; set; }
    public Guid ContentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Platform { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>India time, yyyy-MM-ddTHH:mm.</summary>
    public string When { get; set; } = string.Empty;
    public bool Overdue { get; set; }
    /// <summary>hand: copy, post and paste the link; compose: send it to Social → Compose.</summary>
    public string Action { get; set; } = "hand";
    public string Status { get; set; } = "draft";
    public string? MainText { get; set; }
}

public class ContentResultRow
{
    public Guid ChannelId { get; set; }
    public Guid ContentId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Pillar { get; set; }
    public string? Series { get; set; }
    public string Platform { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public DateTime? PostedAt { get; set; }
    public string? PostUrl { get; set; }
    public int? Views { get; set; }
    public int? Likes { get; set; }
    public int? Comments { get; set; }
    public int? Shares { get; set; }
    public int? Clicks { get; set; }
    public int? DoctorComments { get; set; }
    /// <summary>social (from Facebook and Instagram), typed (a person or Claude), or none yet.</summary>
    public string Source { get; set; } = "none";
}

public class ContentResultTotal
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public int Posts { get; set; }
    public int Views { get; set; }
    public int Engagement { get; set; }
    public int DoctorComments { get; set; }
    public int Clicks { get; set; }
    /// <summary>Doctors who joined the 1,000-doctor drive from this platform in the month.</summary>
    public int Joined { get; set; }
}

public class ContentResultsDto
{
    public string Month { get; set; } = string.Empty;
    public List<ContentResultRow> Posts { get; set; } = new();
    public List<ContentResultTotal> ByPlatform { get; set; } = new();
    public List<ContentResultTotal> ByPillar { get; set; } = new();
    public List<ContentResultTotal> BySeries { get; set; } = new();
    /// <summary>Posts posted by hand with no numbers yet.</summary>
    public int Missing { get; set; }
}

public class ContentResultSave
{
    public int? Views { get; set; }
    public int? Likes { get; set; }
    public int? Comments { get; set; }
    public int? Shares { get; set; }
    public int? Clicks { get; set; }
    public int? DoctorComments { get; set; }
}

public class ContentConsentDto
{
    public Guid ConsentId { get; set; }
    public string Name { get; set; } = string.Empty;
    public List<string> OtherNames { get; set; } = new();
    public string Kind { get; set; } = "hospital";
    public List<string> Covers { get; set; } = new();
    public string Status { get; set; } = "asked";
    public DateOnly? Until { get; set; }
    public Guid? LetterDocId { get; set; }
    public string? Notes { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>Agreed, covers the name and not past its date.</summary>
    public bool MayName { get; set; }
}

public class ContentConsentSave
{
    public string Name { get; set; } = string.Empty;
    public List<string>? OtherNames { get; set; }
    public string Kind { get; set; } = "hospital";
    public List<string>? Covers { get; set; }
    public string Status { get; set; } = "asked";
    public DateOnly? Until { get; set; }
    public Guid? LetterDocId { get; set; }
    public string? Notes { get; set; }
}

public class ContentOpsActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool CanEdit { get; set; }
    public bool ViaClaude { get; set; }
}
