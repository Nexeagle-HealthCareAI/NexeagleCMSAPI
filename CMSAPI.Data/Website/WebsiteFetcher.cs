using System.Diagnostics;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Services;
using Microsoft.Extensions.Configuration;

namespace CMSAPI.Data.Website;

/// <summary>Reads Doctor Dekho's and nexeagle.com's sitemap and pages for Manage Website.</summary>
public class WebsiteFetcher : IWebsiteFetcher
{
    private readonly HttpClient _http;
    private readonly IConfiguration _config;

    public WebsiteFetcher(HttpClient http, IConfiguration config)
    {
        _http = http;
        _config = config;
        if (_http.DefaultRequestHeaders.UserAgent.Count == 0)
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("NexEagleCMS-WebsiteCheck/1.0 (+https://cms.nexeagle.com)");
    }

    private string Base(string site) =>
        (_config[site == "nexeagle" ? "Website:NexEagleUrl" : "Website:DoctorDekhoUrl"] ?? WebsiteRules.DefaultBase(site)).TrimEnd('/');

    public async Task<(List<string> Paths, string? Error)> SitemapAsync(string site, CancellationToken ct = default)
    {
        try
        {
            var root = await _http.GetStringAsync($"{Base(site)}/sitemap.xml", ct);
            var locs = WebsiteRules.SitemapLocs(root);
            if (WebsiteRules.IsSitemapIndex(root))
            {
                var all = new List<string>();
                foreach (var child in locs.Take(20))
                    all.AddRange(WebsiteRules.SitemapLocs(await _http.GetStringAsync(child, ct)));
                locs = all;
            }
            return (locs.Select(WebsiteRules.NormalizePath).Distinct().ToList(), null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (new List<string>(), $"The sitemap could not be read ({ex.Message}).");
        }
    }

    public async Task<(int Status, string Html, long Milliseconds, string? Error)> PageAsync(string url, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var res = await _http.GetAsync(url, ct);
            var html = await res.Content.ReadAsStringAsync(ct);
            return ((int)res.StatusCode, html.Length > 3_000_000 ? html[..3_000_000] : html, sw.ElapsedMilliseconds, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, string.Empty, sw.ElapsedMilliseconds, ex.Message);
        }
    }

    public async Task<string?> PageSpeedAsync(string url, CancellationToken ct = default)
    {
        var key = _config["Google:PageSpeedApiKey"];
        var api = "https://www.googleapis.com/pagespeedonline/v5/runPagespeed?strategy=mobile&category=performance&url=" + Uri.EscapeDataString(url)
                  + (string.IsNullOrWhiteSpace(key) ? string.Empty : "&key=" + Uri.EscapeDataString(key));
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(90));
            using var req = new HttpRequestMessage(HttpMethod.Get, api);
            using var res = await _http.SendAsync(req, cts.Token);
            return await res.Content.ReadAsStringAsync(cts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return null;
        }
    }

    public async Task<(int Status, string Body)> PostJsonAsync(string url, string json, CancellationToken ct = default)
    {
        try
        {
            using var content = new StringContent(json, System.Text.Encoding.UTF8, "application/json");
            using var res = await _http.PostAsync(url, content, ct);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, ex.Message);
        }
    }

    public bool PlacesConfigured => !string.IsNullOrWhiteSpace(_config["Google:PlacesApiKey"]);

    public async Task<(int Status, string Body)> PlacesSearchAsync(string json, CancellationToken ct = default)
    {
        var key = _config["Google:PlacesApiKey"];
        if (string.IsNullOrWhiteSpace(key)) return (0, "Google:PlacesApiKey is not set.");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://places.googleapis.com/v1/places:searchText")
            {
                Content = new StringContent(json, System.Text.Encoding.UTF8, "application/json"),
            };
            req.Headers.Add("X-Goog-Api-Key", key);
            req.Headers.Add("X-Goog-FieldMask", "places.id,nextPageToken");   // IDs only: the cheapest search, and all the CMS keeps
            using var res = await _http.SendAsync(req, ct);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, ex.Message);
        }
    }

    public async Task<(int Status, string Body)> PlaceDetailsAsync(string placeId, CancellationToken ct = default)
    {
        var key = _config["Google:PlacesApiKey"];
        if (string.IsNullOrWhiteSpace(key)) return (0, "Google:PlacesApiKey is not set.");
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, "https://places.googleapis.com/v1/places/" + Uri.EscapeDataString(placeId) + "?languageCode=en&regionCode=IN");
            req.Headers.Add("X-Goog-Api-Key", key);
            req.Headers.Add("X-Goog-FieldMask", PlaceLeadRules.DetailsFields);
            using var res = await _http.SendAsync(req, ct);
            return ((int)res.StatusCode, await res.Content.ReadAsStringAsync(ct));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            return (0, ex.Message);
        }
    }
}
