namespace CMSAPI.Domain.Entities;

// Marketing → Content Planner (script 58). A piece is a KeywordContent row; these tables hold where and when it goes
// out, the weekly rhythm of empty slots, the series it belongs to and each week's theme.

/// <summary>One platform a piece goes out on, at a time (UTC), with its own status and, once posted, its link.</summary>
public class ContentChannel
{
    public Guid ChannelId { get; set; }
    public Guid ContentId { get; set; }
    public string Platform { get; set; } = string.Empty;
    public DateTime? ScheduledAt { get; set; }
    /// <summary>direct (the CMS posts it) or hand (a person posts it and pastes the link back).</summary>
    public string Mode { get; set; } = "hand";
    public string Status { get; set; } = "draft";
    public string? PostUrl { get; set; }
    public DateTime? PostedAt { get; set; }
    public Guid? PostedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>One slot of the weekly rhythm: a platform, a day of the week (1 = Monday) and an India time.</summary>
public class ContentSlot
{
    public Guid SlotId { get; set; }
    public int DayOfWeek { get; set; }
    public TimeOnly Time { get; set; }
    public string Platform { get; set; } = string.Empty;
    public string Format { get; set; } = string.Empty;
    public string? Voice { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A run of pieces with one idea (A day with Vita, The 1,000 counter…).</summary>
public class ContentSeries
{
    public Guid SeriesId { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Pillar { get; set; }
    public string? Platforms { get; set; }
    public string? Rhythm { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A week's theme and recording session, keyed by its Monday.</summary>
public class ContentWeek
{
    public DateOnly WeekStart { get; set; }
    public string? Theme { get; set; }
    public DateTime? RecordingAt { get; set; }
    public string? RecordingNote { get; set; }
    public Guid? UpdatedByUserId { get; set; }
    public DateTime UpdatedAt { get; set; }
}
