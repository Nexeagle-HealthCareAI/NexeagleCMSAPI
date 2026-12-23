namespace CMSAPI.Application.Models;

// Marketing → Brand Studio (46_CMSDatabase_Brand_Studio.sql)

public class StudioActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool CanWrite { get; set; }
    /// <summary>brand.approve: NexEagle and general answers.</summary>
    public bool CanApprove { get; set; }
    /// <summary>brand.health: Doctor Dekho health answers.</summary>
    public bool CanApproveHealth { get; set; }
    /// <summary>Claude through the connector: drafts only, never approves or posts.</summary>
    public bool ViaClaude { get; set; }
    /// <summary>keywords.edit: may make or update the Content Planner piece.</summary>
    public bool CanPlan { get; set; }
}

public class StudioQuestionDto
{
    public Guid QuestionId { get; set; }
    public string Brand { get; set; } = string.Empty;
    public string Question { get; set; } = string.Empty;
    public string Language { get; set; } = "en";
    public bool IsHealth { get; set; }
    public List<string> Sources { get; set; } = new();
    public long? Searches { get; set; }
    public int Asked { get; set; }
    public int Score { get; set; }
    public string Status { get; set; } = "New";
    public string? SkipReason { get; set; }
    /// <summary>question or idea.</summary>
    public string Kind { get; set; } = "question";
    public string? Pillar { get; set; }
    public Guid? SeriesId { get; set; }
    public string? SeriesName { get; set; }
    public string? Voice { get; set; }
    public DateOnly? WeekStart { get; set; }
    /// <summary>The Content Planner piece made from it.</summary>
    public Guid? ContentId { get; set; }
    /// <summary>Channel posts written, and posted.</summary>
    public int Pieces { get; set; }
    public int Posted { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class StudioListDto
{
    public List<StudioQuestionDto> Items { get; set; } = new();
    /// <summary>Questions by status, for the brand.</summary>
    public Dictionary<string, int> Counts { get; set; } = new();
    public DateTime? RefreshedAt { get; set; }
}

public class StudioAnswerDto
{
    public string Body { get; set; } = string.Empty;
    public string? SourcesText { get; set; }
    public string Status { get; set; } = "Draft";
    public string? WrittenBy { get; set; }
    public string? ReviewNote { get; set; }
    public string? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    public List<string> Must { get; set; } = new();
    public List<string> Should { get; set; } = new();
}

public class StudioPieceDto
{
    public Guid? PieceId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    /// <summary>compose / google / copy</summary>
    public string Way { get; set; } = "copy";
    public int Max { get; set; }
    public int TitleMax { get; set; }
    public string Hint { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string Body { get; set; } = string.Empty;
    public List<string> Headlines { get; set; } = new();
    public List<string> Descriptions { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string? Caption { get; set; }
    /// <summary>None (not written) / Draft / InCompose / Posted / Skipped / Failed</summary>
    public string Status { get; set; } = "None";
    public Guid? SocialDraftId { get; set; }
    public string? PostedUrl { get; set; }
    public DateTime? PostedAt { get; set; }
    public string? PostedBy { get; set; }
    public string? Error { get; set; }
    public string? WrittenBy { get; set; }
    public List<string> Must { get; set; } = new();
    public List<string> Should { get; set; } = new();
}

public class StudioKeywordDto
{
    public string Text { get; set; } = string.Empty;
    public long? Searches { get; set; }
}

public class StudioDetailDto
{
    public StudioQuestionDto Question { get; set; } = new();
    /// <summary>The page answers link to, as a full address.</summary>
    public string? Link { get; set; }
    /// <summary>Other searches about the same thing.</summary>
    public List<StudioKeywordDto> Related { get; set; } = new();
    /// <summary>What the writer must keep to.</summary>
    public List<string> Guidance { get; set; } = new();
    public StudioAnswerDto? Answer { get; set; }
    public List<StudioPieceDto> Pieces { get; set; } = new();
    public bool CanApprove { get; set; }
    public bool CanPost { get; set; }
}

public class StudioAnswerSave
{
    public string Body { get; set; } = string.Empty;
    public string? SourcesText { get; set; }
    /// <summary>Send for review after saving.</summary>
    public bool Submit { get; set; }
}

public class StudioPieceSave
{
    public string? Title { get; set; }
    public string Body { get; set; } = string.Empty;
    public List<string> Headlines { get; set; } = new();
    public List<string> Descriptions { get; set; } = new();
    /// <summary>YouTube video.</summary>
    public List<string> Tags { get; set; } = new();
    /// <summary>Instagram Reel script.</summary>
    public string? Caption { get; set; }
}

public class StudioReviewRequest
{
    public bool Approve { get; set; }
    public string? Note { get; set; }
}

public class StudioAddRequest : StudioPlanFields
{
    public string Brand { get; set; } = "doctordekho";
    public string Question { get; set; } = string.Empty;
    /// <summary>question (the default) or idea.</summary>
    public string? Kind { get; set; }
}

/// <summary>Where a question or idea sits in the Content Playbook; the Content Planner's values.</summary>
public class StudioPlanFields
{
    /// <summary>proof, vita, doctors, patients, founder or data.</summary>
    public string? Pillar { get; set; }
    public Guid? SeriesId { get; set; }
    /// <summary>founder, nexeagle or doctordekho.</summary>
    public string? Voice { get; set; }
    /// <summary>Any day of the week; kept as its Monday.</summary>
    public DateOnly? WeekStart { get; set; }
}

public class StudioSkipRequest { public string? Reason { get; set; } }
public class StudioPostedRequest { public string? Url { get; set; } }

public class StudioPostedItem
{
    public Guid QuestionId { get; set; }
    public string Question { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Channel { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? PostedUrl { get; set; }
    public DateTime? PostedAt { get; set; }
    public string? PostedBy { get; set; }
    public string? Error { get; set; }
}
