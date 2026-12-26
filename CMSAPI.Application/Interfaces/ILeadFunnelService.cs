using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// The lead funnel for hospitals and doctors (script 68): stage moves with their history, the next step and demo time,
/// the hospital or doctor a lead became, "who is this" on chats, a lead's timeline, and the background run that reads
/// every channel into touches and moves leads on by themselves where the CMS can see it.
/// </summary>
public interface ILeadFunnelService
{
    Task<WorkResult<LeadDetailDto>> GetAsync(Guid leadId, CancellationToken ct = default);
    Task<WorkResult<LeadDetailDto>> MoveAsync(LeadActor actor, Guid leadId, LeadMoveRequest request, CancellationToken ct = default);
    Task<WorkResult<LeadDetailDto>> SetNextAsync(LeadActor actor, Guid leadId, LeadNextRequest request, CancellationToken ct = default);
    Task<WorkResult<LeadDetailDto>> LinkAsync(LeadActor actor, Guid leadId, LeadLinkRequest request, CancellationToken ct = default);
    Task<WorkResult<LeadWhoResult>> WhoAsync(LeadActor actor, LeadWhoRequest request, CancellationToken ct = default);
    /// <summary>A call, visit or note logged from the lead's page (a call or visit moves Enquiry to Talking).</summary>
    Task<WorkResult<LeadDetailDto>> LogAsync(LeadActor actor, Guid leadId, LeadLogRequest request, CancellationToken ct = default);
    /// <summary>A demo whose time passed: done (Demo done), moved (a new time) or no-show.</summary>
    Task<WorkResult<LeadDetailDto>> DemoOutcomeAsync(LeadActor actor, Guid leadId, LeadDemoOutcomeRequest request, CancellationToken ct = default);

    /// <summary>Keeps the history when a stage is changed elsewhere (the Sales leads form, a webhook).</summary>
    Task RecordAsync(Guid leadId, string? from, string to, string byName, string? rule, string? reason, CancellationToken ct = default);

    /// <summary>Touches from every channel, "who is this" suggestions, first and last touch, automatic moves, Gone quiet.</summary>
    Task<LeadWorkResult> WorkAsync(CancellationToken ct = default);
}

/// <summary>Marketing → Leads (phase 2): the funnel, what each channel brings and costs, the board and Today.</summary>
public interface ILeadReports
{
    /// <summary>What hospitals and doctors asked and objected to in a period, by topic, against the period before.</summary>
    Task<LeadAskedDto> AskedAsync(LeadAskedQuery q, CancellationToken ct = default);
    Task<LeadFunnelDto> FunnelAsync(LeadQuery query, Guid? me, CancellationToken ct = default);
    Task<LeadChannelsDto> ChannelsAsync(LeadQuery query, Guid? me, CancellationToken ct = default);
    Task<LeadBoardDto> BoardAsync(LeadBoardQuery query, Guid? me, CancellationToken ct = default);
    Task<LeadTodayDto> TodayAsync(Guid? me, CancellationToken ct = default);
}
