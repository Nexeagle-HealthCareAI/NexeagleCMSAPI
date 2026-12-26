using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Manage Website → Deploys (script 63): what is live on Dev and Prod for nexeagle.com and Doctor Dekho, and Redeploy,
/// Promote (dev into main) and Rollback from the CMS, through the NexEagle CMS GitHub App. website.view to see,
/// website.deploy to act. SyncAsync (every 2 minutes) follows the GitHub Actions runs, checks each site after a deploy
/// and rolls Prod back by itself when the check fails twice.
/// </summary>
public interface IDeployService
{
    Task<WorkResult<DeployOverviewDto>> OverviewAsync(string site, CancellationToken ct = default);
    Task<WorkResult<DeployRowDto>> RedeployAsync(DeployActor actor, string site, string env, CancellationToken ct = default);
    Task<WorkResult<DeployRowDto>> PromoteAsync(DeployActor actor, string site, CancellationToken ct = default);
    /// <summary>Back to imageTag, or to the deploy before the one live now when imageTag is empty.</summary>
    Task<WorkResult<DeployRowDto>> RollbackAsync(DeployActor actor, string site, string env, string? imageTag, CancellationToken ct = default);
    Task<int> SyncAsync(CancellationToken ct = default);
    /// <summary>Items for Manage Website → Today: a Prod deploy that failed, failed its check or was rolled back.</summary>
    Task<List<FixItemDto>> TasksAsync(string site, CancellationToken ct = default);
}
