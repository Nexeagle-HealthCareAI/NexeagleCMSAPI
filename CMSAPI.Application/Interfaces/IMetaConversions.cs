using System.Text.Json.Nodes;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>Meta's Conversions API (graph.facebook.com): events into a dataset, and the WhatsApp Business Account's dataset.</summary>
public interface IMetaConversions
{
    /// <summary>POST /{dataset}/events with these events. Returns how many Meta took and its trace id.</summary>
    Task<MetaSendResult> SendAsync(string graphVersion, string datasetId, string token, JsonArray events, CancellationToken ct = default);
    /// <summary>The dataset of a WhatsApp Business Account: made if there is none (POST /{waba-id}/dataset).</summary>
    Task<string> WhatsAppDatasetAsync(string graphVersion, string wabaId, string token, CancellationToken ct = default);
    /// <summary>The dataset of a Facebook Page or an Instagram account: made if there is none (POST /{id}/dataset).</summary>
    Task<string> DatasetAsync(string graphVersion, string ownerId, string token, CancellationToken ct = default);
}

public sealed record MetaSendResult(int Received, string? TraceId);

/// <summary>Meta refused a call; the message is Meta's own words, or a plain one when Meta can't be reached.</summary>
public class MetaConversionsException : Exception
{
    public string? TraceId { get; }
    public MetaConversionsException(string message, string? traceId = null, Exception? inner = null) : base(message, inner) => TraceId = traceId;
}

/// <summary>Sending lead results back to Meta (MARKETING-36).</summary>
public interface IMetaOutcomes
{
    /// <summary>Sends every result that is due; does nothing while both switches are off.</summary>
    Task<MetaOutcomeRun> SendDueAsync(CancellationToken ct = default);
    Task<MetaResultsDto> StatusAsync(CancellationToken ct = default);
    Task<WorkResult<MetaResultsDto>> SaveAsync(LeadActor actor, MetaResultsSave save, CancellationToken ct = default);
    /// <summary>Finds (or makes) the WhatsApp Business Account's dataset and keeps its id.</summary>
    Task<WorkResult<MetaResultsDto>> WhatsAppDatasetAsync(LeadActor actor, CancellationToken ct = default);
    /// <summary>Finds (or makes) the dataset of each NexEagle Facebook Page and Instagram account.</summary>
    Task<WorkResult<MetaResultsDto>> ChatDatasetsAsync(LeadActor actor, CancellationToken ct = default);
}
