namespace CMSAPI.Application.Models;

// Manage Website → Changes (script 64): pull requests on nexeagle.com and Doctor Dekho.

public sealed record GitPull(int Number, string Title, string? Body, string Head, string Base, string HeadSha, string? Author,
    bool Draft, string State, bool Merged, bool? Mergeable, string? MergeableState, string HtmlUrl, DateTime CreatedAt, DateTime UpdatedAt,
    int ChangedFiles, int Additions, int Deletions);

public sealed record GitPullFile(string Path, string Status, int Additions, int Deletions, string? Patch);

/// <summary>A file to write in a new branch: Content null deletes it.</summary>
public sealed record GitFileChange(string Path, string? Content);

/// <summary>A file's text, or a folder's entries ("name/" for a folder), at a branch.</summary>
public sealed record GitFile(string Path, bool IsFolder, string? Text, List<string> Entries, int Size);

/// <summary>Pull requests, files and branches through the NexEagle CMS GitHub App (needs Pull requests: read and write).</summary>
public interface IGitHubPulls
{
    bool IsConfigured { get; }
    Task<List<GitPull>> PullsAsync(string owner, string repo, int count, CancellationToken ct = default);
    Task<GitPull?> PullAsync(string owner, string repo, int number, CancellationToken ct = default);
    Task<List<GitPullFile>> PullFilesAsync(string owner, string repo, int number, CancellationToken ct = default);
    /// <summary>The GitHub Actions runs for one commit (the pull request's build).</summary>
    Task<List<GitRun>> RunsForShaAsync(string owner, string repo, string sha, CancellationToken ct = default);
    /// <summary>A file or folder at a branch, or null when it is not there.</summary>
    Task<GitFile?> FileAsync(string owner, string repo, string path, string branch, CancellationToken ct = default);
    /// <summary>One commit with all the changes, on a new branch made from base. Returns the commit.</summary>
    Task<GitCommit> CommitToNewBranchAsync(string owner, string repo, string @base, string branch, string message, IReadOnlyList<GitFileChange> files, CancellationToken ct = default);
    Task<GitPull> OpenPullAsync(string owner, string repo, string head, string @base, string title, string body, CancellationToken ct = default);
    /// <summary>Squash-merges the pull request if its head is still sha. Returns the merge commit's sha.</summary>
    Task<string> MergePullAsync(string owner, string repo, int number, string sha, string title, CancellationToken ct = default);
    Task ClosePullAsync(string owner, string repo, int number, CancellationToken ct = default);
    Task DeleteBranchAsync(string owner, string repo, string branch, CancellationToken ct = default);
}

public class PullFileDto
{
    public string Path { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Additions { get; set; }
    public int Deletions { get; set; }
    public string? Patch { get; set; }
}

public class PullRowDto
{
    public int Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Branch { get; set; } = string.Empty;
    public string Base { get; set; } = string.Empty;
    public string? Author { get; set; }
    /// <summary>Who opened it from the CMS ("Name" or "Name (via Claude)"), null when opened in GitHub.</summary>
    public string? OpenedBy { get; set; }
    public bool Draft { get; set; }
    /// <summary>passed | failed | running | none: the GitHub Actions build for the newest commit.</summary>
    public string Checks { get; set; } = "none";
    public string? ChecksUrl { get; set; }
    public bool? Mergeable { get; set; }
    public int ChangedFiles { get; set; }
    public int Additions { get; set; }
    public int Deletions { get; set; }
    public string HtmlUrl { get; set; } = string.Empty;
    public string HeadSha { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
    /// <summary>Null when Merge would go ahead now; otherwise why not, for people.</summary>
    public string? Blocker { get; set; }
    public string? GuardNote { get; set; }
}

public class PullDetailDto : PullRowDto
{
    public string? Body { get; set; }
    public List<PullFileDto> Files { get; set; } = new();
}

public class PullDoneDto
{
    public int Number { get; set; }
    public string Title { get; set; } = string.Empty;
    public string State { get; set; } = string.Empty;
    public string? OpenedBy { get; set; }
    public string? FinishedBy { get; set; }
    public string? HtmlUrl { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
}

public class PullsOverviewDto
{
    public string Site { get; set; } = string.Empty;
    public string Repo { get; set; } = string.Empty;
    public string RepoUrl { get; set; } = string.Empty;
    public string DevBranch { get; set; } = "dev";
    public string DevUrl { get; set; } = string.Empty;
    public bool GitHubReady { get; set; }
    public string? Problem { get; set; }
    public int OpenedToday { get; set; }
    public int DailyLimit { get; set; }
    public List<PullRowDto> Open { get; set; } = new();
    public List<PullDoneDto> Recent { get; set; } = new();
}

public class PullCreateInput
{
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>Optional branch name; always starts cms/. Made from the title when empty.</summary>
    public string? Branch { get; set; }
    public List<PullFileInput> Files { get; set; } = new();
}

public class PullFileInput
{
    public string Path { get; set; } = string.Empty;
    /// <summary>The whole new file. Ignored when Delete is set.</summary>
    public string? Content { get; set; }
    public bool Delete { get; set; }
}
