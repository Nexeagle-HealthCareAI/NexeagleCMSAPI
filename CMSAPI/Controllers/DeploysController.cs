using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CMSAPI.Controllers;

// Manage Website → Deploys (script 63): what is live on Dev and Prod for nexeagle.com and Doctor Dekho, and Redeploy,
// Promote and Rollback through the NexEagle CMS GitHub App. website.view to see, website.deploy to act.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/deploys")]
[HasPermission("website.view")]
public class DeploysController : ControllerBase
{
    private readonly IDeployService _deploys;

    public DeploysController(IDeployService deploys) => _deploys = deploys;

    private DeployActor Actor => new()
    {
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanDeploy = User.HasClaim(PermissionConstants.ClaimType, "website.deploy"),
    };

    private IActionResult Reply<T>(WorkResult<T> r) => r.Ok
        ? Ok(new { success = true, data = r.Data, message = r.Message })
        : StatusCode(r.Status, new { success = false, message = r.Message });

    private static string Site(string? s) => s == "nexeagle" ? "nexeagle" : "doctordekho";

    [HttpGet]
    public async Task<IActionResult> Overview([FromQuery] string? site, CancellationToken ct)
    {
        var r = await _deploys.OverviewAsync(Site(site), ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, canDeploy = Actor.CanDeploy }) : Reply(r);
    }

    public class EnvBody { public string Site { get; set; } = "doctordekho"; public string Env { get; set; } = "dev"; public string? ImageTag { get; set; } }

    [HttpPost("redeploy")]
    public async Task<IActionResult> Redeploy([FromBody] EnvBody b, CancellationToken ct) => Reply(await _deploys.RedeployAsync(Actor, Site(b.Site), b.Env, ct));

    [HttpPost("promote")]
    public async Task<IActionResult> Promote([FromBody] EnvBody b, CancellationToken ct) => Reply(await _deploys.PromoteAsync(Actor, Site(b.Site), ct));

    [HttpPost("rollback")]
    public async Task<IActionResult> Rollback([FromBody] EnvBody b, CancellationToken ct) => Reply(await _deploys.RollbackAsync(Actor, Site(b.Site), b.Env, b.ImageTag, ct));

    /// <summary>Reads GitHub now instead of waiting for the next 2-minute round.</summary>
    [HttpPost("refresh")]
    public async Task<IActionResult> Refresh([FromQuery] string? site, CancellationToken ct)
    {
        await _deploys.SyncAsync(ct);
        var r = await _deploys.OverviewAsync(Site(site), ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, canDeploy = Actor.CanDeploy }) : Reply(r);
    }
}
