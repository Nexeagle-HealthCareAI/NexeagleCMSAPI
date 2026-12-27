using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Meta's Conversions API on graph.facebook.com (MARKETING-36). The token goes in the Authorization header, never in
/// the address, so it does not end up in logs.
/// </summary>
public class GraphMetaConversions : IMetaConversions
{
    private readonly HttpClient _http;
    private readonly ILogger<GraphMetaConversions> _logger;

    public GraphMetaConversions(HttpClient http, ILogger<GraphMetaConversions> logger)
    {
        _http = http;
        _logger = logger;
    }

    private static string Base(string version) => $"https://graph.facebook.com/{(string.IsNullOrWhiteSpace(version) ? "v23.0" : version.Trim())}/";

    private async Task<JsonNode> CallAsync(HttpMethod method, string url, string token, JsonNode? body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) request.Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await _http.SendAsync(request, ct); }
        catch (HttpRequestException ex) { throw new MetaConversionsException("Meta cannot be reached right now; the CMS tries again later.", null, ex); }
        catch (TaskCanceledException ex) when (!ct.IsCancellationRequested) { throw new MetaConversionsException("Meta did not answer in time; the CMS tries again later.", null, ex); }

        using (response)
        {
            var text = await response.Content.ReadAsStringAsync(ct);
            JsonNode? json = null;
            try { json = string.IsNullOrWhiteSpace(text) ? null : JsonNode.Parse(text); } catch (JsonException) { }
            if (response.IsSuccessStatusCode) return json ?? new JsonObject();
            var error = json?["error"];
            var code = error?["code"]?.GetValueKind() == JsonValueKind.Number ? error["code"]!.GetValue<int>() : (int?)null;
            var message = error?["error_user_msg"]?.ToString() ?? error?["message"]?.ToString() ?? $"Meta answered {(int)response.StatusCode}.";
            var trace = error?["fbtrace_id"]?.ToString();
            _logger.LogWarning("Meta results: Meta refused {Path}: {Status} code {Code} {Message} (trace {Trace})", new Uri(url).AbsolutePath, (int)response.StatusCode, code, message, trace);
            if (code == 190) message = "The Meta access token is not valid any more. Enter a new one in WhatsApp → Setup or Facebook & Instagram → Setup.";
            if (code is 10 or 200) message = $"The token is missing a permission Meta needs for this ({message}). The app needs whatsapp_business_manage_events for WhatsApp, page_events for Messenger and instagram_manage_events for Instagram.";
            throw new MetaConversionsException(message, trace);
        }
    }

    public async Task<MetaSendResult> SendAsync(string graphVersion, string datasetId, string token, JsonArray events, CancellationToken ct = default)
    {
        var answer = await CallAsync(HttpMethod.Post, $"{Base(graphVersion)}{Uri.EscapeDataString(datasetId)}/events", token, new JsonObject { ["data"] = events.DeepClone() }, ct);
        var received = answer["events_received"]?.GetValueKind() == JsonValueKind.Number ? answer["events_received"]!.GetValue<int>() : events.Count;
        return new MetaSendResult(received, answer["fbtrace_id"]?.ToString());
    }

    public Task<string> WhatsAppDatasetAsync(string graphVersion, string wabaId, string token, CancellationToken ct = default) =>
        DatasetAsync(graphVersion, wabaId, token, ct);

    public async Task<string> DatasetAsync(string graphVersion, string ownerId, string token, CancellationToken ct = default)
    {
        var url = $"{Base(graphVersion)}{Uri.EscapeDataString(ownerId)}/dataset";
        var answer = await CallAsync(HttpMethod.Get, url, token, null, ct);
        var id = answer["id"]?.ToString() ?? answer["data"]?[0]?["id"]?.ToString();
        if (string.IsNullOrWhiteSpace(id))
        {
            answer = await CallAsync(HttpMethod.Post, url, token, new JsonObject(), ct);
            id = answer["id"]?.ToString();
        }
        return string.IsNullOrWhiteSpace(id) ? throw new MetaConversionsException("Meta did not return a dataset.") : id;
    }
}
