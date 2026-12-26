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

    public LeadFunnelController(ILeadFunnelService funnel) => _funnel = funnel;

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
