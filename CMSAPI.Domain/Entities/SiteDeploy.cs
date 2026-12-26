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

/// <summary>
/// One change that went live on a website from the CMS (66_CMSDatabase_Site_Changes.sql). Kind: page-text | pull-request
/// | undo. Automatic: made by Claude (counted against the daily limit). The Search Console figures are for the week before
/// and the week after, filled in about two weeks later with a Verdict: better | worse | same | too-little.
/// </summary>
public class SiteChange
{
    public Guid ChangeId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Kind { get; set; } = "page-text";
    public string? Path { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Why { get; set; }
    public string ByName { get; set; } = string.Empty;
    public bool Automatic { get; set; }
    public string? BeforeJson { get; set; }
    public string? AfterJson { get; set; }
    public int? PullNumber { get; set; }
    public Guid? UndoOf { get; set; }
    public DateTime? UndoneAt { get; set; }
    public string? UndoneBy { get; set; }
    public DateTime? IndexNowAt { get; set; }
    public string? IndexNowNote { get; set; }
    public int? BeforeImpressions { get; set; }
    public int? BeforeClicks { get; set; }
    public decimal? BeforePosition { get; set; }
    public int? AfterImpressions { get; set; }
    public int? AfterClicks { get; set; }
    public decimal? AfterPosition { get; set; }
    public string? Verdict { get; set; }
    public DateTime? MeasuredAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>A fact a site wants given the same way everywhere (67_CMSDatabase_Site_Facts.sql). Kind: text | phone | price.</summary>
public class SiteFact
{
    public Guid FactId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string Label { get; set; } = string.Empty;
    public string Kind { get; set; } = "text";
    public string Value { get; set; } = string.Empty;
    public string? Product { get; set; }
    public string? AlsoAccept { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A page or listing the facts are read from. Kind: page | directory. Status: live | not-listed | submitted | wrong.</summary>
public class SiteFactSource
{
    public Guid SourceId { get; set; }
    public string Site { get; set; } = string.Empty;
    public string Kind { get; set; } = "page";
    public string Name { get; set; } = string.Empty;
    public string? Url { get; set; }
    public string Status { get; set; } = "live";
    public string? Note { get; set; }
    public DateTime? CheckedAt { get; set; }
    public int? CheckHttp { get; set; }
    public int? ClashCount { get; set; }
    public string? ResultJson { get; set; }
    public string? UpdatedBy { get; set; }
    public DateTime UpdatedAt { get; set; }
}
