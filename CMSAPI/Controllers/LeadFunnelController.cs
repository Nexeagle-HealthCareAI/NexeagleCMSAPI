using Asp.Versioning;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Authorization;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System.Security.Claims;

namespace CMSAPI.Controllers;

// Marketing → Leads (script 68): the lead funnel for hospitals and doctors. marketing.view to see a lead and its
// timeline; marketing.manage to move stages, set the next step and demo time, link a hospital or doctor, and say who is
// writing on a WhatsApp, Facebook or Instagram chat.
[Authorize]
[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}/leads")]
[HasPermission("marketing.view")]
public class LeadFunnelController : ControllerBase
{
    private readonly ILeadFunnelService _funnel;
    private readonly ILeadReports _reports;
    private readonly IMetaOutcomes _metaResults;

    public LeadFunnelController(ILeadFunnelService funnel, ILeadReports reports, IMetaOutcomes metaResults)
    {
        _funnel = funnel;
        _reports = reports;
        _metaResults = metaResults;
    }

    private Guid? Me => Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null;

    private LeadActor Actor => new()
    {
        UserId = Guid.TryParse(User.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ? id : null,
        Name = User.FindFirst("name")?.Value ?? User.FindFirst(ClaimTypes.Email)?.Value ?? "Someone",
        CanEdit = User.HasClaim(PermissionConstants.ClaimType, "marketing.manage"),
    };

    private IActionResult Reply<T>(WorkResult<T> r) => r.Ok
        ? Ok(new { success = true, data = r.Data, message = r.Message })
        : StatusCode(r.Status, new { success = false, message = r.Message });

    /// <summary>Stages, lost reasons, channels, kinds and products, for the screens.</summary>
    [HttpGet("meta")]
    public IActionResult Meta() => Ok(new
    {
        success = true,
        data = new
        {
            stages = LeadStages.All, funnel = LeadStages.Funnel, lostReasons = LeadStages.LostReasons,
            channels = LeadRules.Channels.Select(c => new { key = c.Key, label = c.Label }),
            kinds = LeadRules.Kinds, products = LeadRules.ProductNames, goneQuietDays = LeadRules.GoneQuietDays,
        },
        canEdit = Actor.CanEdit,
    });

    /// <summary>The funnel for leads that first came in between from and to (India dates), with filters.</summary>
    [HttpGet("funnel")]
    public async Task<IActionResult> Funnel([FromQuery] LeadQuery q, CancellationToken ct) =>
        Ok(new { success = true, data = await _reports.FunnelAsync(q, Me, ct) });

    /// <summary>What each channel brought, and what the paid ones cost.</summary>
    [HttpGet("channels")]
    public async Task<IActionResult> Channels([FromQuery] LeadQuery q, CancellationToken ct) =>
        Ok(new { success = true, data = await _reports.ChannelsAsync(q, Me, ct) });

    /// <summary>Open leads by stage, and the Today items.</summary>
    [HttpGet("board")]
    public async Task<IActionResult> Board([FromQuery] LeadBoardQuery q, CancellationToken ct) =>
        Ok(new { success = true, data = await _reports.BoardAsync(q, Me, ct), canEdit = Actor.CanEdit });

    /// <summary>What hospitals and doctors asked and objected to, by topic (default: the last 7 days).</summary>
    [HttpGet("asked")]
    public async Task<IActionResult> Asked([FromQuery] LeadAskedQuery q, CancellationToken ct) =>
        Ok(new { success = true, data = await _reports.AskedAsync(q, ct), topics = LeadAskedRules.Topics.Select(t => new { key = t.Key, label = t.Label }) });

    /// <summary>Lead results back to Meta: the switches, the datasets, what was sent in the last 30 days, errors.</summary>
    [HttpGet("meta-results")]
    public async Task<IActionResult> MetaResults(CancellationToken ct) =>
        Ok(new { success = true, data = await _metaResults.StatusAsync(ct), canEdit = Actor.CanEdit });

    [HttpPut("meta-results")]
    public async Task<IActionResult> SaveMetaResults([FromBody] MetaResultsSave b, CancellationToken ct) => Reply(await _metaResults.SaveAsync(Actor, b, ct));

    /// <summary>Finds (or makes) the WhatsApp Business Account's dataset on Meta.</summary>
    [HttpPost("meta-results/whatsapp-dataset")]
    public async Task<IActionResult> WhatsAppDataset(CancellationToken ct) => Reply(await _metaResults.WhatsAppDatasetAsync(Actor, ct));

    /// <summary>Finds (or makes) the dataset of each NexEagle Facebook Page and Instagram account on Meta.</summary>
    [HttpPost("meta-results/chat-datasets")]
    public async Task<IActionResult> ChatDatasets(CancellationToken ct) => Reply(await _metaResults.ChatDatasetsAsync(Actor, ct));

    [HttpGet("today")]
    public async Task<IActionResult> Today(CancellationToken ct) => Ok(new { success = true, data = await _reports.TodayAsync(Me, ct) });

    [HttpPost("{id:guid}/log")]
    public async Task<IActionResult> Log(Guid id, [FromBody] LeadLogRequest b, CancellationToken ct) => Reply(await _funnel.LogAsync(Actor, id, b, ct));

    [HttpPost("{id:guid}/demo")]
    public async Task<IActionResult> Demo(Guid id, [FromBody] LeadDemoOutcomeRequest b, CancellationToken ct) => Reply(await _funnel.DemoOutcomeAsync(Actor, id, b, ct));

    [HttpGet("{id:guid}")]
    public async Task<IActionResult> Get(Guid id, CancellationToken ct)
    {
        var r = await _funnel.GetAsync(id, ct);
        return r.Ok ? Ok(new { success = true, data = r.Data, canEdit = Actor.CanEdit }) : StatusCode(r.Status, new { success = false, message = r.Message });
    }

    [HttpPost("{id:guid}/stage")]
    public async Task<IActionResult> Move(Guid id, [FromBody] LeadMoveRequest b, CancellationToken ct) => Reply(await _funnel.MoveAsync(Actor, id, b, ct));

    [HttpPut("{id:guid}/next")]
    public async Task<IActionResult> Next(Guid id, [FromBody] LeadNextRequest b, CancellationToken ct) => Reply(await _funnel.SetNextAsync(Actor, id, b, ct));

    [HttpPost("{id:guid}/link")]
    public async Task<IActionResult> Link(Guid id, [FromBody] LeadLinkRequest b, CancellationToken ct) => Reply(await _funnel.LinkAsync(Actor, id, b, ct));

    [HttpPost("who")]
    public async Task<IActionResult> Who([FromBody] LeadWhoRequest b, CancellationToken ct) => Reply(await _funnel.WhoAsync(Actor, b, ct));
}
