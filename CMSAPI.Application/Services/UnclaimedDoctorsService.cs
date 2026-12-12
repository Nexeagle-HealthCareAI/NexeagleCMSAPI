using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Application.Services;

// Calls 1HMSAPI's /internal/unclaimed routes: unclaimed doctors and clinics, appointment requests, help calls and follow-ups. Every rule
// (what can be published, which status moves are allowed, who gets a WhatsApp message) is enforced once, in 1HMSAPI. Same address and
// internal key as the Health Wiki (EasyHmsApi:BaseUrl, ServiceAuth:HealthWikiServiceKey = 1HMSAPI's Internal:HealthArticlesKey).
public class UnclaimedDoctorsService : IUnclaimedDoctorsService
{
    private const string Root = "internal/unclaimed/";
    private readonly HttpClient _httpClient;
    private readonly IConfiguration _configuration;
    private readonly ILogger<UnclaimedDoctorsService> _logger;

    public UnclaimedDoctorsService(HttpClient httpClient, IConfiguration configuration, ILogger<UnclaimedDoctorsService> logger)
    {
        _httpClient = httpClient;
        _configuration = configuration;
        _logger = logger;
    }

    public Task<HealthWikiProxyResponse> GetAsync(string path, string? query, string actor, bool showMobile)
    {
        var url = string.IsNullOrEmpty(query) ? Root + path : $"{Root}{path}?{query}";
        return RelayAsync(() => new HttpRequestMessage(HttpMethod.Get, url), actor, showMobile);
    }

    public Task<HealthWikiProxyResponse> SendAsync(HttpMethod method, string path, JsonElement? body, string actor, bool showMobile) =>
        RelayAsync(() =>
        {
            var request = new HttpRequestMessage(method, Root + path);
            request.Content = new StringContent(body.HasValue && body.Value.ValueKind != JsonValueKind.Undefined ? body.Value.GetRawText() : "{}", Encoding.UTF8, "application/json");
            return request;
        }, actor, showMobile);

    public Task<HealthWikiProxyResponse> UploadAsync(string path, string fileName, string contentType, Stream content, string actor) =>
        RelayAsync(() =>
        {
            var file = new StreamContent(content);
            file.Headers.ContentType = new MediaTypeHeaderValue(string.IsNullOrWhiteSpace(contentType) ? "application/octet-stream" : contentType);
            var form = new MultipartFormDataContent { { file, "file", string.IsNullOrWhiteSpace(fileName) ? "doctors.xlsx" : fileName } };
            return new HttpRequestMessage(HttpMethod.Post, Root + path) { Content = form };
        }, actor, false);

    public async Task<UnclaimedFile?> DownloadAsync(string path, string actor)
    {
        var (baseUrl, key) = Settings();
        if (baseUrl == null || key == null) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{baseUrl}/{Root}{path}");
        request.Headers.Add("X-Internal-Key", key);
        request.Headers.Add("X-Actor", HealthWikiService.SafeActor(actor));
        try
        {
            using var response = await _httpClient.SendAsync(request);
            if (!response.IsSuccessStatusCode) return null;
            return new UnclaimedFile(await response.Content.ReadAsByteArrayAsync(),
                response.Content.Headers.ContentType?.MediaType ?? "application/octet-stream",
                response.Content.Headers.ContentDisposition?.FileNameStar ?? response.Content.Headers.ContentDisposition?.FileName?.Trim('"') ?? "download");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            _logger.LogWarning(ex, "Could not download {Path} from 1HMSAPI.", path);
            return null;
        }
    }

    private (string? BaseUrl, string? Key) Settings() =>
        (Clean(_configuration["EasyHmsApi:BaseUrl"])?.TrimEnd('/'), Clean(_configuration["ServiceAuth:HealthWikiServiceKey"]));

    private async Task<HealthWikiProxyResponse> RelayAsync(Func<HttpRequestMessage> build, string actor, bool showMobile)
    {
        var (baseUrl, key) = Settings();
        if (baseUrl == null || key == null)
        {
            _logger.LogWarning("Unclaimed doctors call skipped: EasyHmsApi:BaseUrl or ServiceAuth:HealthWikiServiceKey isn't configured.");
            return HealthWikiProxyResponse.Fail(503, "Unclaimed doctors are not connected on this environment yet.");
        }

        using var request = build();
        request.RequestUri = new Uri($"{baseUrl}/{request.RequestUri!.OriginalString.TrimStart('/')}");
        request.Headers.Add("X-Internal-Key", key);
        request.Headers.Add("X-Actor", HealthWikiService.SafeActor(actor));
        if (showMobile) request.Headers.Add("X-Show-Mobile", "true");

        try
        {
            using var response = await _httpClient.SendAsync(request);
            var json = TryParse(await response.Content.ReadAsStringAsync());
            if (response.IsSuccessStatusCode) return new HealthWikiProxyResponse { Success = true, StatusCode = (int)response.StatusCode, Data = json };
            return Failure(response.StatusCode, json);
        }
        catch (TaskCanceledException ex)
        {
            _logger.LogWarning(ex, "1HMSAPI unclaimed doctors call timed out.");
            return HealthWikiProxyResponse.Fail(504, "1HMS took too long to answer. Please try again.");
        }
        catch (HttpRequestException ex)
        {
            _logger.LogWarning(ex, "Could not reach 1HMSAPI for unclaimed doctors.");
            return HealthWikiProxyResponse.Fail(502, "1HMS could not be reached. Please try again.");
        }
    }

    // 1HMSAPI refusing the key is a server problem, never answered as 401/403 (the CMS web would sign the person out).
    // A 422 from publish carries the list of problems in data.problems, passed on as the diagnostic text.
    private static HealthWikiProxyResponse Failure(HttpStatusCode status, JsonNode? json)
    {
        var message = json?["message"]?.GetValue<string>();
        var problems = json?["data"]?["problems"] is JsonArray list ? string.Join("\n", list.Select(p => p?.GetValue<string>())) : null;
        return (int)status switch
        {
            400 or 404 or 409 or 410 or 422 or 429 => HealthWikiProxyResponse.Fail((int)status, message ?? "The request could not be completed.", problems),
            401 or 403 => HealthWikiProxyResponse.Fail(502, "1HMS did not accept this server. Please contact the platform team."),
            503 => HealthWikiProxyResponse.Fail(503, message ?? "Unclaimed doctors are not available on this environment yet."),
            _ => HealthWikiProxyResponse.Fail(502, message ?? "1HMS is not available right now. Please try again."),
        };
    }

    private static JsonNode? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try { return JsonNode.Parse(text); }
        catch (JsonException) { return null; }
    }

    private static string? Clean(string? value)
    {
        var v = value?.Trim();
        return string.IsNullOrEmpty(v) || v.StartsWith("<") ? null : v;
    }
}
