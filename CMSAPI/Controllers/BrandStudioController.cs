using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// CMS → Marketing → Brand Studio: the questions people search for and ask, one approved answer each, and that answer
// written for every channel. brand.view reads; brand.write writes; brand.approve approves and posts NexEagle and general
// answers; brand.health approves and posts Doctor Dekho health answers (checked in the service).
// Tables: 46_CMSDatabase_Brand_Studio.sql.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/brand-studio")]
[HasPermission("brand.view")]
public class BrandStudioController : ControllerBase
{
    private readonly IBrandStudioService _studio;
    private readonly IContentPlannerService _planner;

    public BrandStudioController(IBrandStudioService studio, IContentPlannerService planner)
    {
        _studio = studio;
        _planner = planner;
    }

    private bool Has(string permission) => User.HasClaim(PermissionConstants.ClaimType, permission);

    private StudioActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanWrite = Has("brand.write"),
        CanApprove = Has("brand.approve"),
        CanApproveHealth = Has("brand.health"),
        CanPlan = Has("keywords.edit"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet("questions")]
    public async Task<IActionResult> Questions([FromQuery] string brand = "doctordekho", [FromQuery] string? status = null, [FromQuery] string? search = null) =>
        Reply(await _studio.QuestionsAsync(Actor, brand, status, search));

    [HttpPost("questions")]
    public async Task<IActionResult> Add([FromBody] StudioAddRequest request) => Reply(await _studio.AddAsync(Actor, request));

    [HttpGet("questions/{id:guid}")]
    public async Task<IActionResult> Question(Guid id) => Reply(await _studio.QuestionAsync(Actor, id));

    [HttpPut("questions/{id:guid}/plan")]
    public async Task<IActionResult> SavePlan(Guid id, [FromBody] StudioPlanFields request) => Reply(await _studio.SavePlanAsync(Actor, id, request));

    [HttpPost("questions/{id:guid}/planner")]
    public async Task<IActionResult> ToPlanner(Guid id) => Reply(await _studio.ToPlannerAsync(Actor, id, _planner));

    [HttpPost("questions/{id:guid}/skip")]
    public async Task<IActionResult> Skip(Guid id, [FromBody] StudioSkipRequest request) => Reply(await _studio.SkipAsync(Actor, id, request.Reason, true));

    [HttpPost("questions/{id:guid}/restore")]
    public async Task<IActionResult> Restore(Guid id) => Reply(await _studio.SkipAsync(Actor, id, null, false));

    [HttpPut("questions/{id:guid}/answer")]
    public async Task<IActionResult> SaveAnswer(Guid id, [FromBody] StudioAnswerSave request) => Reply(await _studio.SaveAnswerAsync(Actor, id, request));

    [HttpPost("questions/{id:guid}/review")]
    public async Task<IActionResult> Review(Guid id, [FromBody] StudioReviewRequest request) => Reply(await _studio.ReviewAsync(Actor, id, request));

    [HttpPut("questions/{id:guid}/pieces/{channel}")]
    public async Task<IActionResult> SavePiece(Guid id, string channel, [FromBody] StudioPieceSave request) =>
        Reply(await _studio.SavePieceAsync(Actor, id, channel, request));

    [HttpPost("questions/{id:guid}/pieces/{channel}/send")]
    public async Task<IActionResult> Send(Guid id, string channel) => Reply(await _studio.SendAsync(Actor, id, channel));

    [HttpPost("questions/{id:guid}/pieces/{channel}/posted")]
    public async Task<IActionResult> Posted(Guid id, string channel, [FromBody] StudioPostedRequest request) =>
        Reply(await _studio.MarkAsync(Actor, id, channel, request.Url, false));

    [HttpPost("questions/{id:guid}/pieces/{channel}/skip")]
    public async Task<IActionResult> SkipPiece(Guid id, string channel) => Reply(await _studio.MarkAsync(Actor, id, channel, null, true));

    [HttpGet("posted")]
    public async Task<IActionResult> PostedList([FromQuery] string? brand = null, [FromQuery] int take = 50) => Reply(await _studio.PostedAsync(brand, take));

    [HttpPost("refresh")]
    [HasPermission("brand.write")]
    public async Task<IActionResult> Refresh(CancellationToken ct)
    {
        var changed = await _studio.RefreshAsync(ct);
        return Ok(new { success = true, data = changed, message = changed == 0 ? "Up to date." : $"{changed} questions added or updated." });
    }
}
