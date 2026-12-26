namespace CMSAPI.Domain.Entities;

// Manage Website → Deploys (63_CMSDatabase_Site_Deploys.sql).

/// <summary>A website's GitHub repo, workflow, branches and the addresses checked after a deploy.</summary>
public class SiteRepo
{
    public string Site { get; set; } = string.Empty;
    public string Owner { get; set; } = string.Empty;
    public string Repo { get; set; } = string.Empty;
    public string Workflow { get; set; } = "deploy.yml";
    public string DevBranch { get; set; } = "dev";
    public string ProdBranch { get; set; } = "main";
    public string DevUrl { get; set; } = string.Empty;
    public string ProdUrl { get; set; } = string.Empty;
    public string? CheckPaths { get; set; }
    public bool AutoRollback { get; set; } = true;
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// One deploy of a site to Dev or Prod. Kind: push | redeploy | promote | rollback | auto-rollback. Status: starting
/// (asked of GitHub, no run seen yet) | queued | running | waiting (for approval in GitHub) | success | failed |
/// cancelled. CheckStatus: the CMS's own look at the site afterwards, ok | retry | failed.
/// </summary>
public class SiteDeploy
{
    public Guid DeployId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Env { get; set; } = "dev";
    public string Kind { get; set; } = "push";
    public long? RunId { get; set; }
    public string? RunUrl { get; set; }
    public string? Sha { get; set; }
    public string? ImageTag { get; set; }
    public string? CommitTitle { get; set; }
    public string Status { get; set; } = "starting";
    public string? CheckStatus { get; set; }
    public string? CheckNote { get; set; }
    public DateTime? CheckedAt { get; set; }
    public string? Note { get; set; }
    public string? ByName { get; set; }
    public DateTime StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>
/// A pull request the CMS opened, merged or closed on a website repo (64_CMSDatabase_Site_Pulls.sql). State: open |
/// merged | closed. OpenedBy is null for one opened outside the CMS that was merged or closed from it.
/// </summary>
public class SitePull
{
    public Guid PullId { get; set; }
    public string Site { get; set; } = string.Empty;
    public int Number { get; set; }
    public string Branch { get; set; } = string.Empty;
    public string BaseBranch { get; set; } = "dev";
    public string Title { get; set; } = string.Empty;
    public string? Files { get; set; }
    public string? HeadSha { get; set; }
    public string? HtmlUrl { get; set; }
    public string State { get; set; } = "open";
    public string? OpenedBy { get; set; }
    public string? GuardNote { get; set; }
    public string? MergedBy { get; set; }
    public string? MergeSha { get; set; }
    public string? ClosedBy { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? FinishedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}
