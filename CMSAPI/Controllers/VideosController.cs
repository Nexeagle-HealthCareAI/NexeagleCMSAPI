using System.Security.Claims;
using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CMSAPI.Controllers;

// Marketing → Videos (script 62): upload a recording in parts, its sound written out, Claude's cut plan, rendered
// versions, changes asked for, the texts for each platform and who approved which version. keywords.view to see,
// keywords.edit to change, brand.approve to approve. The writing out and rendering run in the video worker container.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/marketing/videos")]
[HasPermission("keywords.view")]
public class VideosController : ControllerBase
{
    private readonly IVideoService _videos;

    public VideosController(IVideoService videos) => _videos = videos;

    private bool Has(string p) => User.HasClaim(PermissionConstants.ClaimType, p);

    private VideoActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : null,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = Has("keywords.edit"),
        CanApprove = Has("brand.approve"),
    };

    private IActionResult Reply<T>(WorkResult<T> result) => result.Ok
        ? Ok(new { success = true, data = result.Data, message = result.Message })
        : StatusCode(result.Status, new { success = false, message = result.Message });

    [HttpGet]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(new { success = true, data = await _videos.ListAsync(ct), canEdit = Actor.CanEdit, canApprove = Actor.CanApprove });

    [HttpPost]
    public async Task<IActionResult> Create([FromBody] VideoCreate create, CancellationToken ct) => Reply(await _videos.CreateAsync(Actor, create, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var r = await _videos.GetAsync(id, ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, canEdit = Actor.CanEdit, canApprove = Actor.CanApprove }) : Reply(r);
    }

    /// <summary>One 4 MB part of the recording, sent as the raw body, in order from 0.</summary>
    [HttpPut("{id:guid}/parts/{index:int}")]
    [RequestSizeLimit(VideoRules.PartBytes + 64 * 1024)]
    [Consumes("application/octet-stream")]
    public async Task<IActionResult> Part(Guid id, int index, CancellationToken ct)
    {
        var r = await _videos.PartAsync(Actor, id, index, Request.Body, Request.ContentLength ?? -1, ct);
        return r.Ok ? Ok(new { success = true, next = r.Data }) : StatusCode(r.Status, new { success = false, message = r.Message });
    }

    [HttpPost("{id:guid}/uploaded")]
    public async Task<IActionResult> Uploaded(Guid id, CancellationToken ct) => Reply(await _videos.FinishUploadAsync(Actor, id, ct));

    [HttpPut("{id:guid}")]
    public async Task<IActionResult> SaveMeta(Guid id, [FromBody] VideoMetaSave save, CancellationToken ct) => Reply(await _videos.SaveMetaAsync(Actor, id, save, ct));

    [HttpPut("{id:guid}/plan")]
    public async Task<IActionResult> SavePlan(Guid id, [FromBody] VideoPlan plan, CancellationToken ct) => Reply(await _videos.SavePlanAsync(Actor, id, plan, ct));

    [HttpPost("{id:guid}/render")]
    public async Task<IActionResult> Render(Guid id, CancellationToken ct) => Reply(await _videos.RenderAsync(Actor, id, ct));

    public class FeedbackBody { public string Text { get; set; } = string.Empty; public int? Version { get; set; } }

    [HttpPost("{id:guid}/feedback")]
    public async Task<IActionResult> Feedback(Guid id, [FromBody] FeedbackBody body, CancellationToken ct) => Reply(await _videos.FeedbackAsync(Actor, id, body.Text, body.Version, ct));

    [HttpPut("{id:guid}/texts")]
    public async Task<IActionResult> Texts(Guid id, [FromBody] VideoTexts texts, CancellationToken ct) => Reply(await _videos.SaveTextsAsync(Actor, id, texts, ct));

    public class ApproveBody { public int Version { get; set; } }

    [HttpPost("{id:guid}/approve")]
    public async Task<IActionResult> Approve(Guid id, [FromBody] ApproveBody body, CancellationToken ct) => Reply(await _videos.ApproveAsync(Actor, id, body.Version, ct));

    [HttpPost("{id:guid}/retry")]
    public async Task<IActionResult> Retry(Guid id, CancellationToken ct) => Reply(await _videos.RetryAsync(Actor, id, ct));

    /// <summary>A rendered version or its poster. ?download=true to save it with its file name.</summary>
    [HttpGet("{id:guid}/file")]
    public async Task<IActionResult> GetFile(Guid id, [FromQuery] string key, [FromQuery] bool download, CancellationToken ct)
    {
        try
        {
            var f = await _videos.OpenFileAsync(id, key, ct);
            if (f == null) return NotFound(new { success = false, message = "That file is not part of this video." });
            return download ? File(f.Value.Content, f.Value.Mime, f.Value.Name) : File(f.Value.Content, f.Value.Mime);
        }
        catch (DocStorageException ex) { return StatusCode(503, new { success = false, message = ex.Message }); }
    }

    [HttpGet("assets")]
    public async Task<IActionResult> Assets(CancellationToken ct) => Ok(new { success = true, data = await _videos.AssetsAsync(ct), canEdit = Actor.CanEdit });

    [HttpPost("assets")]
    [RequestSizeLimit(41 * 1024 * 1024)]
    public async Task<IActionResult> AddAsset([FromForm] IFormFile file, [FromForm] string kind, [FromForm] string? brand, CancellationToken ct)
    {
        if (file == null || file.Length == 0) return BadRequest(new { success = false, message = "Choose a file." });
        await using var s = file.OpenReadStream();
        return Reply(await _videos.AddAssetAsync(Actor, kind, brand, file.FileName, s, file.ContentType, file.Length, ct));
    }
}
