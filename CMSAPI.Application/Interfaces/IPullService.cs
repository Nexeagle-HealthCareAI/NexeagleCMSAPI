using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Manage Website → Changes (script 64): the open pull requests on nexeagle.com and Doctor Dekho with their build and
/// whether they can be merged, and opening (from files and a description), merging and closing them from the CMS
/// through the NexEagle CMS GitHub App. Pull requests always go into dev; Prod gets them only through Promote.
/// website.view to see, website.deploy to open, merge and close.
/// </summary>
public interface IPullService
{
    Task<WorkResult<PullsOverviewDto>> ListAsync(string site, CancellationToken ct = default);
    Task<WorkResult<PullDetailDto>> GetAsync(string site, int number, CancellationToken ct = default);
    Task<WorkResult<GitFile>> FileAsync(string site, string path, string? branch, CancellationToken ct = default);
    Task<WorkResult<PullDetailDto>> CreateAsync(DeployActor actor, string site, PullCreateInput input, CancellationToken ct = default);
    Task<WorkResult<PullDoneDto>> MergeAsync(DeployActor actor, string site, int number, CancellationToken ct = default);
    Task<WorkResult<PullDoneDto>> CloseAsync(DeployActor actor, string site, int number, CancellationToken ct = default);
    /// <summary>Items for Manage Website → Today: a pull request opened from the CMS whose build failed or that conflicts.</summary>
    Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default);
}
