namespace CMSAPI.Application.Models;

// Manage Website → Deploys (script 63).

public sealed record GitCommit(string Sha, string Title, string? Author, DateTime? At);

public sealed record GitRun(long Id, string HeadSha, string HeadBranch, string Event, string Status, string? Conclusion,
    DateTime CreatedAt, DateTime UpdatedAt, string HtmlUrl, string? Title);

/// <summary>What the CMS needs from GitHub. GitHubAppClient talks to the API as the "NexEagle CMS" GitHub App.</summary>
public interface IGitHubApp
{
    bool IsConfigured { get; }
    Task<GitCommit?> BranchHeadAsync(string owner, string repo, string branch, CancellationToken ct = default);
    /// <summary>Commits on head that base does not have yet (newest first), up to 50.</summary>
    Task<List<GitCommit>> AheadAsync(string owner, string repo, string @base, string head, CancellationToken ct = default);
    Task<List<GitRun>> RunsAsync(string owner, string repo, string workflow, string branch, int count, CancellationToken ct = default);
    /// <summary>True when the run waits for someone to approve its environment in GitHub.</summary>
    Task<bool> WaitingApprovalAsync(string owner, string repo, long runId, CancellationToken ct = default);
    Task DispatchAsync(string owner, string repo, string workflow, string branch, IDictionary<string, string> inputs, CancellationToken ct = default);
    /// <summary>Merges head into base. Returns the merge commit, or null when there was nothing to merge.</summary>
    Task<GitCommit?> MergeAsync(string owner, string repo, string @base, string head, string message, CancellationToken ct = default);
}

/// <summary>A failed call to GitHub, with a message for people.</summary>
public class GitHubException : Exception
{
    public int Status { get; }
    public GitHubException(int status, string message) : base(message) => Status = status;
}

/// <summary>The CMS's own look at a site after a deploy.</summary>
public interface ISiteChecker
{
    /// <summary>Ok, or what was wrong, for the home page, sitemap.xml, robots.txt and the site's extra pages.</summary>
    Task<(bool Ok, string Note)> CheckAsync(string baseUrl, IEnumerable<string> paths, CancellationToken ct = default);
}

public record DeployActor
{
    public string Name { get; set; } = string.Empty;
    public bool CanDeploy { get; set; }
    public bool ViaClaude { get; set; }
}

public class DeployRowDto
{
    public Guid DeployId { get; set; }
    public string Env { get; set; } = "dev";
    public string Kind { get; set; } = "push";
    public string Status { get; set; } = string.Empty;
    public string? Sha { get; set; }
    public string? ImageTag { get; set; }
    public string? CommitTitle { get; set; }
    public string? RunUrl { get; set; }
    public string? CheckStatus { get; set; }
    public string? CheckNote { get; set; }
    public string? Note { get; set; }
    public string? ByName { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public class DeployEnvDto
{
    public string Env { get; set; } = "dev";
    public string Branch { get; set; } = string.Empty;
    public string Url { get; set; } = string.Empty;
    /// <summary>The newest deploy that finished, and the one going now, if any.</summary>
    public DeployRowDto? Live { get; set; }
    public DeployRowDto? Running { get; set; }
    /// <summary>The earlier image Rollback would go back to.</summary>
    public DeployRowDto? RollbackTo { get; set; }
    public GitCommit? Head { get; set; }
}

public class DeployOverviewDto
{
    public string Site { get; set; } = string.Empty;
    public string Repo { get; set; } = string.Empty;
    public string RepoUrl { get; set; } = string.Empty;
    public bool GitHubReady { get; set; }
    public string? Problem { get; set; }
    public bool AutoRollback { get; set; }
    public DeployEnvDto Dev { get; set; } = new();
    public DeployEnvDto Prod { get; set; } = new();
    /// <summary>Commits on dev not yet on main: what Promote would take to Prod.</summary>
    public List<GitCommit> ToPromote { get; set; } = new();
    public List<DeployRowDto> Recent { get; set; } = new();
}
