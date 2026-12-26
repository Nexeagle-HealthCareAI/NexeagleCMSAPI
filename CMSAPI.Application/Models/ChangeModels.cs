namespace CMSAPI.Application.Models;

// Manage Website → Log (script 66): every change that went live from the CMS, and what it did.

/// <summary>A page's live text at one moment, kept with a change so it can be undone.</summary>
public class PageSnapshot
{
    public string? Title { get; set; }
    public string? Description { get; set; }
    public string? Intro { get; set; }
    public string? FaqJson { get; set; }
    public string? SectionsJson { get; set; }
    public string? LinksJson { get; set; }
    public string? IntroHi { get; set; }
    public string? AboutJson { get; set; }
    /// <summary>The page had no live text from the CMS (it showed the site's own).</summary>
    public bool Empty => new[] { Title, Description, Intro, FaqJson, SectionsJson, LinksJson, IntroHi, AboutJson }.All(string.IsNullOrWhiteSpace);
}

public class SiteChangeDto
{
    public Guid ChangeId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Path { get; set; }
    public string? Url { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Why { get; set; }
    public string ByName { get; set; } = string.Empty;
    public bool Automatic { get; set; }
    /// <summary>What changed, field by field, in words ("Title: A → B").</summary>
    public List<string> Changed { get; set; } = new();
    public int? PullNumber { get; set; }
    public DateTime? UndoneAt { get; set; }
    public string? UndoneBy { get; set; }
    public bool CanUndo { get; set; }
    public string? UndoNote { get; set; }
    public DateTime? IndexNowAt { get; set; }
    public string? IndexNowNote { get; set; }
    public PageStat? Before { get; set; }
    public PageStat? After { get; set; }
    public string? Verdict { get; set; }
    /// <summary>When the figures will be read, if not yet.</summary>
    public DateOnly? MeasureOn { get; set; }
    public DateTime CreatedAt { get; set; }
}

public class SiteChangesDto
{
    public string Site { get; set; } = string.Empty;
    public int AutomaticToday { get; set; }
    public int DailyLimit { get; set; }
    public int Better { get; set; }
    public int Worse { get; set; }
    public int Same { get; set; }
    public int Waiting { get; set; }
    public List<SiteChangeDto> Items { get; set; } = new();
}
