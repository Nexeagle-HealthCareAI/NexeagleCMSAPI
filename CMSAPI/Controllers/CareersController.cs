using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// CMS → Website → Careers and Applications, for nexeagle.com (script 56).
//   Jobs: website.view to read, website.edit to write, website.publish to put on or take off the site.
//   Applications and their files: careers.applications (they hold contact details and résumés).
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/website/careers")]
[HasPermission("website.view")]
public class CareersController : ControllerBase
{
    private readonly ICareersService _careers;

    public CareersController(ICareersService careers) => _careers = careers;

    private bool Has(string permission) => User.HasClaim(PermissionConstants.ClaimType, permission);

    private CareersActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = Has("website.edit"),
        CanPublish = Has("website.publish"),
        CanSeeApplications = Has("careers.applications"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet("jobs")]
    public async Task<IActionResult> Jobs(CancellationToken ct)
    {
        var data = await _careers.JobsAsync(ct);
        return Ok(new { success = true, data, canSeeApplications = Actor.CanSeeApplications });
    }

    [HttpGet("jobs/{id:guid}")]
    public async Task<IActionResult> Job(Guid id, CancellationToken ct) => Reply(await _careers.JobAsync(id, ct));

    [HttpPost("jobs")]
    public async Task<IActionResult> Create([FromBody] CareerJobSave save, CancellationToken ct) => Reply(await _careers.SaveJobAsync(Actor, null, save, ct));

    [HttpPut("jobs/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] CareerJobSave save, CancellationToken ct) => Reply(await _careers.SaveJobAsync(Actor, id, save, ct));

    [HttpPost("jobs/{id:guid}/status")]
    public async Task<IActionResult> Status(Guid id, [FromBody] CareerJobStatusSave save, CancellationToken ct) => Reply(await _careers.SetStatusAsync(Actor, id, save.Status, ct));

    [HttpGet("applications")]
    public async Task<IActionResult> Applications([FromQuery] Guid? jobId, [FromQuery] bool general, [FromQuery] string? stage, [FromQuery] string? search, CancellationToken ct) =>
        Reply(await _careers.ApplicationsAsync(Actor, jobId, general, stage, search, ct));

    [HttpGet("applications/{id:guid}")]
    public async Task<IActionResult> Application(Guid id, CancellationToken ct) => Reply(await _careers.ApplicationAsync(Actor, id, ct));

    [HttpPut("applications/{id:guid}/stage")]
    public async Task<IActionResult> Stage(Guid id, [FromBody] CareerStageSave save, CancellationToken ct) => Reply(await _careers.SetStageAsync(Actor, id, save.Stage, ct));

    [HttpPost("applications/{id:guid}/notes")]
    public async Task<IActionResult> Note(Guid id, [FromBody] CareerNoteSave save, CancellationToken ct) => Reply(await _careers.AddNoteAsync(Actor, id, save.Body, ct));

    /// <summary>The résumé or letter, streamed. The CMS opens it as a blob; nothing is ever served from a public link.</summary>
    [HttpGet("applications/{id:guid}/files/{which}")]
    public async Task<IActionResult> File(Guid id, string which, CancellationToken ct)
    {
        if (which is not ("resume" or "letter")) return NotFound();
        var r = await _careers.FileAsync(Actor, id, which, ct);
        if (!r.Ok) return StatusCode(r.Status, new { success = false, message = r.Message });
        var (content, name, type) = r.Data;
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "private, no-store";
        return File(content, type, name);
    }
}
