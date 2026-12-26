namespace CMSAPI.Application.Models;

// Manage Website → Facts (script 67): the same facts on every page, listing and AI answer.

public class SiteFactDto
{
    public Guid FactId { get; set; }
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = "text";
    public string Value { get; set; } = string.Empty;
    public string? Product { get; set; }
    public List<string> AlsoAccept { get; set; } = new();
    public bool IsActive { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>What one source showed for one fact. State: found | missing | clash.</summary>
public class FactFindingDto
{
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string State { get; set; } = "missing";
    public string? Seen { get; set; }
}

public class FactSourceDto
{
    public Guid SourceId { get; set; }
    public string Kind { get; set; } = "page";
    public string Name { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string Status { get; set; } = "live";
    public string? Note { get; set; }
    public DateTime? CheckedAt { get; set; }
    public int? CheckHttp { get; set; }
    /// <summary>Could not be read (blocked, down) at the last check.</summary>
    public string? ReadProblem { get; set; }
    public int Clashes { get; set; }
    public List<FactFindingDto> Findings { get; set; } = new();
    public string? UpdatedBy { get; set; }
}

public class SiteFactsDto
{
    public string Site { get; set; } = string.Empty;
    public List<SiteFactDto> Facts { get; set; } = new();
    public List<FactSourceDto> Pages { get; set; } = new();
    public List<FactSourceDto> Directories { get; set; } = new();
    public int Clashes { get; set; }
    public int ListedLive { get; set; }
    public int NotListed { get; set; }
    public DateTime? LastCheckedAt { get; set; }
}

public class SiteFactSave
{
    public string? Site { get; set; }
    public string Key { get; set; } = string.Empty;
    public string? Label { get; set; }
    public string? Kind { get; set; }
    public string Value { get; set; } = string.Empty;
    public string? Product { get; set; }
    public List<string>? AlsoAccept { get; set; }
    public bool? IsActive { get; set; }
}

public class FactSourceSave
{
    public string? Site { get; set; }
    public string Name { get; set; } = string.Empty;
    /// <summary>page or directory; new sources only.</summary>
    public string? Kind { get; set; }
    /// <summary>The listing's or page's address; empty to clear.</summary>
    public string? Url { get; set; }
    public string? Status { get; set; }
    public string? Note { get; set; }
}
