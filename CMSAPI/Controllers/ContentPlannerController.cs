using System.Globalization;
using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// Marketing → Content Planner (script 58): the Content Playbook's pieces by week and platform, the weekly rhythm,
// series and the pillar mix. keywords.view to read, keywords.edit to change (the same as Keywords → Content plan,
// which shows the same pieces). Nothing is posted from here.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/marketing/content")]
[HasPermission("keywords.view")]
public class ContentPlannerController : ControllerBase
{
    private readonly IContentPlannerService _planner;

    public ContentPlannerController(IContentPlannerService planner) => _planner = planner;

    private ContentActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null,
        CanEdit = User.HasClaim(PermissionConstants.ClaimType, "keywords.edit"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    private static DateOnly Day(string? date) =>
        DateOnly.TryParseExact(date ?? string.Empty, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));

    [HttpGet("week")]
    public async Task<IActionResult> Week([FromQuery] string? date, [FromQuery] string? voice, [FromQuery] string? pillar, CancellationToken ct) =>
        Ok(new { success = true, data = await _planner.WeekAsync(Day(date), string.IsNullOrWhiteSpace(voice) ? null : voice, string.IsNullOrWhiteSpace(pillar) ? null : pillar, ct), canEdit = Actor.CanEdit });

    [HttpPut("weeks/{date}")]
    public async Task<IActionResult> SaveWeek(string date, [FromBody] PlannerWeekSave save, CancellationToken ct) => Reply(await _planner.SaveWeekAsync(Actor, Day(date), save, ct));

    [HttpGet("pieces/{id:guid}")]
    public async Task<IActionResult> Piece(Guid id, CancellationToken ct) => Reply(await _planner.PieceAsync(id, ct));

    [HttpPost("pieces")]
    public async Task<IActionResult> Create([FromBody] PlannerPieceSave save, CancellationToken ct) => Reply(await _planner.SavePieceAsync(Actor, null, save, ct));

    [HttpPut("pieces/{id:guid}")]
    public async Task<IActionResult> Update(Guid id, [FromBody] PlannerPieceSave save, CancellationToken ct) => Reply(await _planner.SavePieceAsync(Actor, id, save, ct));

    // A person posted it by hand and pastes the post's link.
    [HttpPost("channels/{id:guid}/posted")]
    public async Task<IActionResult> Posted(Guid id, [FromBody] PlannerPostedSave save, CancellationToken ct) => Reply(await _planner.MarkPostedAsync(Actor, id, save.Url, ct));

    [HttpGet("mix")]
    public async Task<IActionResult> Mix([FromQuery] string? month, CancellationToken ct)
    {
        var m = DateOnly.TryParseExact((month ?? string.Empty) + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
            ? d : DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
        return Ok(new { success = true, data = await _planner.MixAsync(m.Year, m.Month, ct) });
    }

    [HttpGet("series")]
    public async Task<IActionResult> Series(CancellationToken ct) => Ok(new { success = true, data = await _planner.SeriesAsync(ct) });

    [HttpPost("series")]
    public async Task<IActionResult> CreateSeries([FromBody] PlannerSeriesSave save, CancellationToken ct) => Reply(await _planner.SaveSeriesAsync(Actor, null, save, ct));

    [HttpPut("series/{id:guid}")]
    public async Task<IActionResult> UpdateSeries(Guid id, [FromBody] PlannerSeriesSave save, CancellationToken ct) => Reply(await _planner.SaveSeriesAsync(Actor, id, save, ct));

    [HttpGet("slots")]
    public async Task<IActionResult> Slots(CancellationToken ct) => Ok(new { success = true, data = await _planner.SlotsAsync(ct) });

    [HttpPost("slots")]
    public async Task<IActionResult> CreateSlot([FromBody] PlannerSlotSave save, CancellationToken ct) => Reply(await _planner.SaveSlotAsync(Actor, null, save, ct));

    [HttpPut("slots/{id:guid}")]
    public async Task<IActionResult> UpdateSlot(Guid id, [FromBody] PlannerSlotSave save, CancellationToken ct) => Reply(await _planner.SaveSlotAsync(Actor, id, save, ct));
}
