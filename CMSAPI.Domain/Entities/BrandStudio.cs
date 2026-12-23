namespace CMSAPI.Domain.Entities;

// Marketing → Brand Studio (46_CMSDatabase_Brand_Studio.sql)

public class BrandQuestion
{
    public Guid QuestionId { get; set; }
    public string Brand { get; set; } = "doctordekho";
    public string Question { get; set; } = string.Empty;
    public string Normalized { get; set; } = string.Empty;
    public string Language { get; set; } = "en";
    public bool IsHealth { get; set; }
    public Guid? TopicId { get; set; }
    public Guid? KeywordId { get; set; }
    public string Sources { get; set; } = string.Empty;
    public long? Searches { get; set; }
    public int Asked { get; set; }
    public int Score { get; set; }
    public string? LinkPath { get; set; }
    public string Status { get; set; } = "New";
    public string? SkipReason { get; set; }
    public string? AddedByName { get; set; }
    /// <summary>question (found in searches and enquiries) or idea (a planned post); script 59.</summary>
    public string Kind { get; set; } = "question";
    public string? Pillar { get; set; }
    public Guid? SeriesId { get; set; }
    public string? Voice { get; set; }
    public DateOnly? WeekStart { get; set; }
    /// <summary>The Content Planner piece made from it.</summary>
    public Guid? ContentId { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class BrandAnswer
{
    public Guid AnswerId { get; set; }
    public Guid QuestionId { get; set; }
    public string Body { get; set; } = string.Empty;
    public string? SourcesText { get; set; }
    public string Status { get; set; } = "Draft";
    public Guid? WrittenByUserId { get; set; }
    public string? WrittenByName { get; set; }
    public string? ReviewNote { get; set; }
    public Guid? ApprovedByUserId { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class BrandPiece
{
    public Guid PieceId { get; set; }
    public Guid QuestionId { get; set; }
    public string Channel { get; set; } = string.Empty;
    public string? Title { get; set; }
    public string Body { get; set; } = string.Empty;
    public string? ExtraJson { get; set; }
    public string Status { get; set; } = "Draft";
    public Guid? SocialDraftId { get; set; }
    public string? ExternalId { get; set; }
    public string? PostedUrl { get; set; }
    public DateTime? PostedAt { get; set; }
    public string? PostedByName { get; set; }
    public string? Error { get; set; }
    public string? WrittenByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
