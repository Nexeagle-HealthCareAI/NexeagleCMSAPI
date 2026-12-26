using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CMSAPI.Controllers;

// Manage Website → Changes (script 64): pull requests on nexeagle.com and Doctor Dekho. website.view to see,
// website.deploy to open, merge and close. They always go into dev; Prod gets them only through Promote.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/pulls")]
[HasPermission("website.view")]
public class PullsController : ControllerBase
{
    private readonly IPullService _pulls;

    public PullsController(IPullService pulls) => _pulls = pulls;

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
    public async Task<IActionResult> List([FromQuery] string? site, CancellationToken ct)
    {
        var r = await _pulls.ListAsync(Site(site), ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, canDeploy = Actor.CanDeploy }) : Reply(r);
    }

    [HttpGet("{number:int}")]
    public async Task<IActionResult> Get(int number, [FromQuery] string? site, CancellationToken ct) => Reply(await _pulls.GetAsync(Site(site), number, ct));

    [HttpGet("file")]
    public async Task<IActionResult> File([FromQuery] string? site, [FromQuery] string? path, [FromQuery] string? branch, CancellationToken ct) =>
        Reply(await _pulls.FileAsync(Site(site), path ?? "", branch, ct));

    public class CreateBody : PullCreateInput { public string Site { get; set; } = "doctordekho"; }

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateBody b, CancellationToken ct) => Reply(await _pulls.CreateAsync(Actor, Site(b.Site), b, ct));

    [HttpPost("{number:int}/merge")]
    public async Task<IActionResult> Merge(int number, [FromQuery] string? site, CancellationToken ct) => Reply(await _pulls.MergeAsync(Actor, Site(site), number, ct));

    [HttpPost("{number:int}/close")]
    public async Task<IActionResult> Close(int number, [FromQuery] string? site, CancellationToken ct) => Reply(await _pulls.CloseAsync(Actor, Site(site), number, ct));
}
