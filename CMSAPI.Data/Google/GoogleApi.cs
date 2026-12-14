using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using Microsoft.Extensions.Configuration;

namespace CMSAPI.Data.Google;

/// <summary>
/// Google's REST APIs over HttpClient, signed in with an account's OAuth client and refresh token.
///   Sign-in      accounts.google.com / oauth2.googleapis.com (offline access, so a refresh token comes back)
///   Analytics    analyticsadmin.googleapis.com v1beta (properties) and analyticsdata.googleapis.com v1beta (reports)
///   Google Ads   googleads.googleapis.com, version Google:AdsApiVersion (default v26). Access comes from the Google
///                Cloud project of the OAuth client (since Sep 2026); a developer token is optional
///                (Google:AdsDeveloperToken) and sent only when set.
///   Search Console  www.googleapis.com/webmasters/v3
///   Data Manager datamanager.googleapis.com v1 events:ingest (offline click conversions)
///   Business Profile  mybusinessaccountmanagement v1 (accounts) and mybusinessbusinessinformation v1 (locations).
///                Needs Google's approval of the Cloud project for the Business Profile APIs (quota 0 until then).
/// </summary>
public class GoogleApi : IGoogleApi
{
    public static readonly string[] Scopes =
    {
        "openid", "email",
        "https://www.googleapis.com/auth/analytics.readonly",
        "https://www.googleapis.com/auth/adwords",
        "https://www.googleapis.com/auth/webmasters",
        "https://www.googleapis.com/auth/datamanager",
        "https://www.googleapis.com/auth/business.manage",
    };

    private static readonly ConcurrentDictionary<string, (string Token, DateTime Until)> Tokens = new();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HttpClient _http;
    private readonly string _adsVersion;
    private readonly string? _developerToken;

    public GoogleApi(HttpClient http, IConfiguration config)
    {
        _http = http;
        _adsVersion = string.IsNullOrWhiteSpace(config["Google:AdsApiVersion"]) ? "v26" : config["Google:AdsApiVersion"]!.Trim();
        _developerToken = string.IsNullOrWhiteSpace(config["Google:AdsDeveloperToken"]) ? null : config["Google:AdsDeveloperToken"]!.Trim();
    }

    // ── sign-in ──────────────────────────────────────────────────────────────

    public string SignInUrl(string clientId, string redirectUri, string state)
    {
        var q = new Dictionary<string, string>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["response_type"] = "code",
            ["scope"] = string.Join(' ', Scopes),
            ["access_type"] = "offline",
            ["prompt"] = "consent",            // always returns a refresh token
            ["include_granted_scopes"] = "true",
            ["state"] = state,
        };
        return "https://accounts.google.com/o/oauth2/v2/auth?" + string.Join('&', q.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}"));
    }

    public async Task<GoogleTokens> ExchangeCodeAsync(string clientId, string clientSecret, string code, string redirectUri, CancellationToken ct = default)
    {
        var doc = await TokenCallAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["client_id"] = clientId, ["client_secret"] = clientSecret, ["redirect_uri"] = redirectUri,
        }, ct);
        return new GoogleTokens(Str(doc, "access_token") ?? string.Empty, Str(doc, "refresh_token"), Int(doc, "expires_in") ?? 3600, Str(doc, "scope"));
    }

    public async Task<string?> EmailAsync(string accessToken, CancellationToken ct = default)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "https://openidconnect.googleapis.com/v1/userinfo");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        var doc = await SendAsync(req, ct);
        return Str(doc, "email");
    }

    private async Task<JsonElement> TokenCallAsync(Dictionary<string, string> form, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "https://oauth2.googleapis.com/token") { Content = new FormUrlEncodedContent(form) };
        return await SendAsync(req, ct);
    }

    private async Task<string> AccessTokenAsync(GoogleClient c, CancellationToken ct)
    {
        var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(c.ClientId + "\n" + c.RefreshToken)));
        if (Tokens.TryGetValue(key, out var t) && t.Until > DateTime.UtcNow.AddMinutes(2)) return t.Token;
        var doc = await TokenCallAsync(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = c.RefreshToken, ["client_id"] = c.ClientId, ["client_secret"] = c.ClientSecret,
        }, ct);
        var token = Str(doc, "access_token") ?? throw new GoogleApiException("Google did not return an access token.");
        Tokens[key] = (token, DateTime.UtcNow.AddSeconds(Int(doc, "expires_in") ?? 3600));
        return token;
    }

    private async Task<JsonElement> CallAsync(GoogleClient c, HttpMethod method, string url, object? body, CancellationToken ct, Action<HttpRequestMessage>? headers = null)
    {
        var token = await AccessTokenAsync(c, ct);
        using var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = new StringContent(JsonSerializer.Serialize(body, Json), Encoding.UTF8, "application/json");
        headers?.Invoke(req);
        return await SendAsync(req, ct);
    }

    private async Task<JsonElement> SendAsync(HttpRequestMessage req, CancellationToken ct)
    {
        HttpResponseMessage res;
        try { res = await _http.SendAsync(req, ct); }
        catch (HttpRequestException ex) { throw new GoogleApiException($"Google could not be reached ({ex.Message}).", 0, "unreachable"); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new GoogleApiException("Google did not answer in time.", 0, "timeout"); }
        using (res)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            JsonElement doc = default;
            if (!string.IsNullOrWhiteSpace(text))
            {
                try { doc = JsonSerializer.Deserialize<JsonElement>(text); }
                catch (JsonException) { if (res.IsSuccessStatusCode) throw new GoogleApiException("Google answered with something that is not JSON.", (int)res.StatusCode); }
            }
            if (res.IsSuccessStatusCode) return doc;
            throw Refusal(doc, (int)res.StatusCode);
        }
    }

    /// <summary>Google's error in its own words: OAuth ({error, error_description}) or API ({error:{message,status,details}}).</summary>
    public static GoogleApiException Refusal(JsonElement doc, int status)
    {
        if (doc.ValueKind == JsonValueKind.Object && doc.TryGetProperty("error", out var e))
        {
            if (e.ValueKind == JsonValueKind.String)
            {
                var reason = e.GetString();
                var desc = Str(doc, "error_description");
                var words = reason == "invalid_grant"
                    ? "The Google sign-in has expired or was withdrawn. Sign in with Google again in Setup."
                    : $"Google refused the sign-in ({reason}{(desc != null ? ": " + desc : "")}).";
                return new GoogleApiException(words, status, reason);
            }
            if (e.ValueKind == JsonValueKind.Object)
            {
                var message = Str(e, "message") ?? "Google refused the request.";
                // Google Ads puts the useful words in details[].errors[].message.
                if (e.TryGetProperty("details", out var details) && details.ValueKind == JsonValueKind.Array)
                    foreach (var d in details.EnumerateArray())
                        if (d.TryGetProperty("errors", out var errs) && errs.ValueKind == JsonValueKind.Array)
                            foreach (var x in errs.EnumerateArray())
                                if (Str(x, "message") is { } m) { message = m; goto done; }
                done:
                return new GoogleApiException(message, status, Str(e, "status"));
            }
        }
        return new GoogleApiException($"Google answered {status}.", status);
    }

    // ── Analytics ────────────────────────────────────────────────────────────

    public async Task<List<GaProperty>> Ga4PropertiesAsync(GoogleClient c, CancellationToken ct = default)
    {
        var list = new List<GaProperty>();
        string? page = null;
        do
        {
            var url = "https://analyticsadmin.googleapis.com/v1beta/accountSummaries?pageSize=200" + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : "");
            var doc = await CallAsync(c, HttpMethod.Get, url, null, ct);
            foreach (var acc in Arr(doc, "accountSummaries"))
                foreach (var p in Arr(acc, "propertySummaries"))
                {
                    var id = (Str(p, "property") ?? string.Empty).Replace("properties/", "");
                    if (id.Length > 0) list.Add(new GaProperty { PropertyId = id, Name = Str(p, "displayName") ?? id, AccountName = Str(acc, "displayName") });
                }
            page = Str(doc, "nextPageToken");
        } while (!string.IsNullOrEmpty(page));
        return list;
    }

    public async Task<GaReport> RunReportAsync(GoogleClient c, string propertyId, GaReportRequest r, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["dateRanges"] = new[] { new { startDate = r.From.ToString("yyyy-MM-dd"), endDate = r.To.ToString("yyyy-MM-dd") } },
            ["dimensions"] = r.Dimensions.Select(d => new { name = d }).ToArray(),
            ["metrics"] = r.Metrics.Select(m => new { name = m }).ToArray(),
            ["limit"] = r.Limit,
            ["keepEmptyRows"] = false,
        };
        if (r.OrderByMetric != null) body["orderBys"] = new[] { new { metric = new { metricName = r.OrderByMetric }, desc = true } };
        if (r.InListDimension != null && r.InListValues is { Count: > 0 })
            body["dimensionFilter"] = new { filter = new { fieldName = r.InListDimension, inListFilter = new { values = r.InListValues } } };
        else if (r.ExactDimension != null && r.ExactValue != null)
            body["dimensionFilter"] = new { filter = new { fieldName = r.ExactDimension, stringFilter = new { matchType = "EXACT", value = r.ExactValue } } };

        var doc = await CallAsync(c, HttpMethod.Post, $"https://analyticsdata.googleapis.com/v1beta/properties/{Uri.EscapeDataString(propertyId)}:runReport", body, ct);
        var report = new GaReport();
        foreach (var row in Arr(doc, "rows"))
            report.Rows.Add(new GaRow
            {
                Dimensions = Arr(row, "dimensionValues").Select(v => Str(v, "value") ?? string.Empty).ToList(),
                Metrics = Arr(row, "metricValues").Select(v => double.TryParse(Str(v, "value"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : 0).ToList(),
            });
        return report;
    }

    // ── Google Ads ───────────────────────────────────────────────────────────

    private string AdsUrl(string path) => $"https://googleads.googleapis.com/{_adsVersion}/{path}";

    private void AdsHeaders(HttpRequestMessage req, string? loginCustomerId)
    {
        if (_developerToken != null) req.Headers.TryAddWithoutValidation("developer-token", _developerToken);
        if (!string.IsNullOrEmpty(loginCustomerId)) req.Headers.TryAddWithoutValidation("login-customer-id", loginCustomerId);
    }

    public async Task<List<AdsCustomer>> AdsCustomersAsync(GoogleClient c, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Get, AdsUrl("customers:listAccessibleCustomers"), null, ct, r => AdsHeaders(r, null));
        var ids = Arr(doc, "resourceNames").Select(x => (x.GetString() ?? string.Empty).Replace("customers/", "")).Where(x => x.Length > 0).ToList();
        var result = new List<AdsCustomer>();
        foreach (var id in ids)
        {
            List<JsonElement> rows;
            try
            {
                rows = await AdsSearchAsync(c, id, null,
                    "SELECT customer.id, customer.descriptive_name, customer.currency_code, customer.time_zone, customer.manager FROM customer", ct);
            }
            catch (GoogleApiException) { continue; }   // e.g. a cancelled account the sign-in can still list
            foreach (var row in rows)
            {
                var cu = Obj(row, "customer");
                var manager = Bool(cu, "manager") ?? false;
                result.Add(new AdsCustomer { CustomerId = id, Name = Str(cu, "descriptiveName") ?? id, Currency = Str(cu, "currencyCode"), TimeZone = Str(cu, "timeZone"), IsManager = manager });
                if (!manager) continue;
                // A manager account: the client accounts under it, reached with login-customer-id = the manager.
                List<JsonElement> clients;
                try
                {
                    clients = await AdsSearchAsync(c, id, id,
                        "SELECT customer_client.id, customer_client.descriptive_name, customer_client.currency_code, customer_client.time_zone, customer_client.manager, customer_client.level FROM customer_client WHERE customer_client.level <= 1", ct);
                }
                catch (GoogleApiException) { continue; }
                foreach (var cr in clients)
                {
                    var cc = Obj(cr, "customerClient");
                    var cid = Str(cc, "id") ?? string.Empty;
                    if (cid.Length == 0 || cid == id || (Bool(cc, "manager") ?? false)) continue;
                    result.Add(new AdsCustomer { CustomerId = cid, Name = Str(cc, "descriptiveName") ?? cid, Currency = Str(cc, "currencyCode"), TimeZone = Str(cc, "timeZone"), LoginCustomerId = id });
                }
            }
        }
        // The same account can be listed directly and under its manager: keep the direct one.
        return result.GroupBy(x => x.CustomerId).Select(g => g.OrderBy(x => x.LoginCustomerId == null ? 0 : 1).First()).ToList();
    }

    public async Task<List<JsonElement>> AdsSearchAsync(GoogleClient c, string customerId, string? loginCustomerId, string gaql, CancellationToken ct = default)
    {
        var rows = new List<JsonElement>();
        string? page = null;
        var guard = 0;
        do
        {
            var body = new Dictionary<string, object> { ["query"] = gaql };
            if (page != null) body["pageToken"] = page;
            var doc = await CallAsync(c, HttpMethod.Post, AdsUrl($"customers/{Uri.EscapeDataString(customerId)}/googleAds:search"), body, ct, r => AdsHeaders(r, loginCustomerId));
            rows.AddRange(Arr(doc, "results").Select(x => x.Clone()));
            page = Str(doc, "nextPageToken");
        } while (!string.IsNullOrEmpty(page) && ++guard < 50);
        return rows;
    }

    // ── Search Console ───────────────────────────────────────────────────────

    public async Task<List<string>> SearchConsoleSitesAsync(GoogleClient c, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Get, "https://www.googleapis.com/webmasters/v3/sites", null, ct);
        return Arr(doc, "siteEntry")
            .Where(s => Str(s, "permissionLevel") != "siteUnverifiedUser")
            .Select(s => Str(s, "siteUrl") ?? string.Empty).Where(s => s.Length > 0).ToList();
    }

    // ── Business Profile ─────────────────────────────────────────────────────

    private const string GbpReadMask = "name,title,phoneNumbers,websiteUri,profile,storefrontAddress,categories,regularHours,metadata";

    public async Task<List<GbpLocation>> BusinessLocationsAsync(GoogleClient c, CancellationToken ct = default)
    {
        var accounts = new List<string>();
        string? token = null;
        do
        {
            var doc = await CallAsync(c, HttpMethod.Get, "https://mybusinessaccountmanagement.googleapis.com/v1/accounts?pageSize=20" +
                (token == null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(token)), null, ct);
            accounts.AddRange(Arr(doc, "accounts").Select(a => Str(a, "name")).OfType<string>());
            token = Str(doc, "nextPageToken");
        } while (token != null && accounts.Count < 100);

        var list = new List<GbpLocation>();
        foreach (var account in accounts)
        {
            token = null;
            do
            {
                var doc = await CallAsync(c, HttpMethod.Get, $"https://mybusinessbusinessinformation.googleapis.com/v1/{account}/locations?pageSize=100&readMask={GbpReadMask}" +
                    (token == null ? string.Empty : "&pageToken=" + Uri.EscapeDataString(token)), null, ct);
                list.AddRange(Arr(doc, "locations").Select(l => Location(l, account)));
                token = Str(doc, "nextPageToken");
            } while (token != null && list.Count < 500);
        }
        return list;
    }

    public async Task<GbpLocation> BusinessLocationAsync(GoogleClient c, string locationName, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Get, $"https://mybusinessbusinessinformation.googleapis.com/v1/{locationName}?readMask={GbpReadMask}", null, ct);
        return Location(doc, null);
    }

    public async Task<GbpLocation> UpdateBusinessLocationAsync(GoogleClient c, string locationName, System.Text.Json.Nodes.JsonObject patch, string updateMask, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Patch,
            $"https://mybusinessbusinessinformation.googleapis.com/v1/{locationName}?updateMask={Uri.EscapeDataString(updateMask)}", patch, ct);
        return doc.ValueKind == JsonValueKind.Object && Str(doc, "name") != null ? Location(doc, null) : await BusinessLocationAsync(c, locationName, ct);
    }

    public async Task<(string Name, string? Url)> CreateLocalPostAsync(GoogleClient c, string accountName, string locationName, string summary, string actionType, string? url, CancellationToken ct = default)
    {
        var parent = $"{accountName}/{locationName}";   // accounts/1/locations/2
        var body = new Dictionary<string, object> { ["languageCode"] = "en", ["summary"] = summary, ["topicType"] = "STANDARD" };
        if (!string.IsNullOrEmpty(url) && actionType != "CALL") body["callToAction"] = new { actionType, url };
        var doc = await CallAsync(c, HttpMethod.Post, $"https://mybusiness.googleapis.com/v4/{parent}/localPosts", body, ct);
        return (Str(doc, "name") ?? string.Empty, Str(doc, "searchUrl"));
    }

    // ── Reviews and indexing ─────────────────────────────────────────────────

    private static readonly string[] StarWords = { "STAR_RATING_UNSPECIFIED", "ONE", "TWO", "THREE", "FOUR", "FIVE" };

    private static DateTime When(JsonElement e, string name) =>
        DateTime.TryParse(Str(e, name), System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : DateTime.MinValue;

    public async Task<List<GbpReview>> ReviewsAsync(GoogleClient c, string accountName, string locationName, int max, CancellationToken ct = default)
    {
        var list = new List<GbpReview>();
        string? page = null;
        do
        {
            var url = $"https://mybusiness.googleapis.com/v4/{accountName}/{locationName}/reviews?pageSize=50&orderBy=updateTime%20desc"
                      + (page != null ? "&pageToken=" + Uri.EscapeDataString(page) : string.Empty);
            var doc = await CallAsync(c, HttpMethod.Get, url, null, ct);
            foreach (var r in Arr(doc, "reviews"))
            {
                var who = Obj(r, "reviewer");
                var reply = Obj(r, "reviewReply");
                list.Add(new GbpReview
                {
                    Name = Str(r, "name") ?? string.Empty,
                    ReviewerName = Str(who, "displayName"),
                    Anonymous = Bool(who, "isAnonymous") == true,
                    Stars = Math.Max(0, Array.IndexOf(StarWords, Str(r, "starRating") ?? string.Empty)),
                    Comment = Str(r, "comment"),
                    WrittenAt = When(r, "createTime"),
                    EditedAt = When(r, "updateTime"),
                    Reply = Str(reply, "comment"),
                    ReplyAt = reply.ValueKind == JsonValueKind.Object ? When(reply, "updateTime") : null,
                });
            }
            page = Str(doc, "nextPageToken");
        } while (page != null && list.Count < max);
        return list.Take(max).ToList();
    }

    public async Task ReplyToReviewAsync(GoogleClient c, string reviewName, string comment, CancellationToken ct = default) =>
        await CallAsync(c, HttpMethod.Put, $"https://mybusiness.googleapis.com/v4/{reviewName}/reply", new { comment }, ct);

    public async Task<GscInspection> InspectUrlAsync(GoogleClient c, string site, string url, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Post, "https://searchconsole.googleapis.com/v1/urlInspection/index:inspect",
            new { inspectionUrl = url, siteUrl = site, languageCode = "en-US" }, ct);
        var x = Obj(Obj(doc, "inspectionResult"), "indexStatusResult");
        var crawl = When(x, "lastCrawlTime");
        return new GscInspection
        {
            Verdict = Str(x, "verdict"), CoverageState = Str(x, "coverageState"), IndexingState = Str(x, "indexingState"),
            RobotsState = Str(x, "robotsTxtState"), FetchState = Str(x, "pageFetchState"),
            GoogleCanonical = Str(x, "googleCanonical"), UserCanonical = Str(x, "userCanonical"),
            LastCrawlAt = crawl == DateTime.MinValue ? null : crawl,
        };
    }

    public async Task<List<GscSitemap>> SitemapsAsync(GoogleClient c, string site, CancellationToken ct = default)
    {
        var doc = await CallAsync(c, HttpMethod.Get, $"https://www.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(site)}/sitemaps", null, ct);
        return Arr(doc, "sitemap").Select(m =>
        {
            DateTime? D(string n) { var d = When(m, n); return d == DateTime.MinValue ? null : d; }
            return new GscSitemap
            {
                Path = Str(m, "path") ?? string.Empty, LastSubmitted = D("lastSubmitted"), LastRead = D("lastDownloaded"),
                IsPending = Bool(m, "isPending") == true, Errors = Int(m, "errors") ?? 0, Warnings = Int(m, "warnings") ?? 0,
                Submitted = Arr(m, "contents").Select(x => (long?)(Num(x, "submitted") ?? 0)).Sum(),
            };
        }).Where(m => m.Path.Length > 0).ToList();
    }

    public async Task SubmitSitemapAsync(GoogleClient c, string site, string sitemapUrl, CancellationToken ct = default) =>
        await CallAsync(c, HttpMethod.Put, $"https://www.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(site)}/sitemaps/{Uri.EscapeDataString(sitemapUrl)}", null, ct);

    private static GbpLocation Location(JsonElement l, string? account)
    {
        string? Inner(string obj, string name) => l.TryGetProperty(obj, out var o) && o.ValueKind == JsonValueKind.Object ? Str(o, name) : null;
        string? address = null;
        if (l.TryGetProperty("storefrontAddress", out var a) && a.ValueKind == JsonValueKind.Object)
        {
            var parts = Arr(a, "addressLines").Select(x => x.GetString()).Concat(new[] { Str(a, "sublocality"), Str(a, "locality"), Str(a, "administrativeArea") })
                .Where(x => !string.IsNullOrWhiteSpace(x)).ToList();
            var pin = Str(a, "postalCode");
            address = string.Join(", ", parts) + (pin == null ? string.Empty : " " + pin);
        }
        string? category = null;
        if (l.TryGetProperty("categories", out var cats) && cats.ValueKind == JsonValueKind.Object && cats.TryGetProperty("primaryCategory", out var pc) && pc.ValueKind == JsonValueKind.Object)
            category = Str(pc, "displayName");
        var other = new List<string>();
        if (l.TryGetProperty("phoneNumbers", out var ph) && ph.ValueKind == JsonValueKind.Object)
            other = Arr(ph, "additionalPhones").Select(x => x.GetString() ?? string.Empty).Where(x => x.Length > 0).ToList();
        return new GbpLocation
        {
            Name = Str(l, "name") ?? string.Empty,
            AccountName = account,
            Title = Str(l, "title") ?? string.Empty,
            Phone = Inner("phoneNumbers", "primaryPhone"),
            OtherPhones = other,
            Website = Str(l, "websiteUri"),
            Description = Inner("profile", "description"),
            Address = string.IsNullOrWhiteSpace(address) ? null : address,
            Category = category,
            Hours = l.TryGetProperty("regularHours", out var rh) ? CMSAPI.Application.Services.BrandRules.FromGoogleHours(rh) : new(),
            MapsUri = Inner("metadata", "mapsUri"),
            NewReviewUri = Inner("metadata", "newReviewUri"),
        };
    }

    public async Task<List<GscRow>> SearchConsoleQueriesAsync(GoogleClient c, string site, DateOnly from, DateOnly to, string? pageUrl, int limit, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["startDate"] = from.ToString("yyyy-MM-dd"), ["endDate"] = to.ToString("yyyy-MM-dd"), ["dimensions"] = new[] { "query" }, ["rowLimit"] = limit,
        };
        if (pageUrl != null)
            body["dimensionFilterGroups"] = new[] { new { filters = new[] { new { dimension = "page", @operator = "equals", expression = pageUrl } } } };
        var doc = await CallAsync(c, HttpMethod.Post, $"https://www.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(site)}/searchAnalytics/query", body, ct);
        return Arr(doc, "rows").Select(r => new GscRow
        {
            Key = Arr(r, "keys").Select(k => k.GetString()).FirstOrDefault() ?? string.Empty,
            Clicks = Num(r, "clicks") ?? 0, Impressions = Num(r, "impressions") ?? 0, Position = Num(r, "position") ?? 0,
        }).ToList();
    }

    public async Task<List<GscQueryPageRow>> SearchConsoleDayAsync(GoogleClient c, string site, DateOnly day, int max, CancellationToken ct = default)
    {
        var rows = new List<GscQueryPageRow>();
        var url = $"https://www.googleapis.com/webmasters/v3/sites/{Uri.EscapeDataString(site)}/searchAnalytics/query";
        // Google returns at most 25,000 rows a call and 50,000 a day per site and search type.
        for (var start = 0; start < max; start += 25_000)
        {
            var body = new Dictionary<string, object>
            {
                ["startDate"] = day.ToString("yyyy-MM-dd"), ["endDate"] = day.ToString("yyyy-MM-dd"), ["dimensions"] = new[] { "query", "page" },
                ["rowLimit"] = Math.Min(25_000, max - start), ["startRow"] = start, ["type"] = "web",
                ["dimensionFilterGroups"] = new[] { new { filters = new[] { new { dimension = "country", @operator = "equals", expression = "ind" } } } },
            };
            var doc = await CallAsync(c, HttpMethod.Post, url, body, ct);
            var page = Arr(doc, "rows").Select(r =>
            {
                var keys = Arr(r, "keys").Select(k => k.GetString() ?? string.Empty).ToList();
                return new GscQueryPageRow
                {
                    Query = keys.ElementAtOrDefault(0) ?? string.Empty, Page = keys.ElementAtOrDefault(1) ?? string.Empty,
                    Clicks = Num(r, "clicks") ?? 0, Impressions = Num(r, "impressions") ?? 0, Position = Num(r, "position") ?? 0,
                };
            }).ToList();
            rows.AddRange(page);
            if (page.Count < 25_000) break;
        }
        return rows;
    }

    public async Task<List<KeywordIdea>> KeywordIdeasAsync(GoogleClient c, string customerId, string? loginCustomerId, KeywordIdeaRequest request, CancellationToken ct = default)
    {
        var body = new Dictionary<string, object>
        {
            ["language"] = $"languageConstants/{request.LanguageId}",
            ["geoTargetConstants"] = new[] { $"geoTargetConstants/{request.GeoId}" },
            ["keywordPlanNetwork"] = "GOOGLE_SEARCH",
            ["includeAdultKeywords"] = false,
            ["pageSize"] = Math.Clamp(request.PageSize, 1, 1000),
        };
        if (!string.IsNullOrWhiteSpace(request.SiteSeed)) body["siteSeed"] = new { site = request.SiteSeed.Trim() };
        else body["keywordSeed"] = new { keywords = request.Seeds.Where(x => !string.IsNullOrWhiteSpace(x)).Take(20).ToArray() };
        var doc = await CallAsync(c, HttpMethod.Post, AdsUrl($"customers/{Uri.EscapeDataString(customerId)}:generateKeywordIdeas"), body, ct, r => AdsHeaders(r, loginCustomerId));
        return Arr(doc, "results").Select(r =>
        {
            var m = Obj(r, "keywordIdeaMetrics");
            long? L(string name) => long.TryParse(Str(m, name), out var n) ? n : null;
            return new KeywordIdea
            {
                Text = Str(r, "text") ?? string.Empty,
                AvgMonthlySearches = L("avgMonthlySearches"),
                Competition = Str(m, "competition"),
                CompetitionIndex = (int?)L("competitionIndex"),
                LowBidMicros = L("lowTopOfPageBidMicros"),
                HighBidMicros = L("highTopOfPageBidMicros"),
                Months = Arr(m, "monthlySearchVolumes")
                    .Select(x => new KeywordMonth(Int(x, "year") ?? 0, MonthNumber(Str(x, "month")), long.TryParse(Str(x, "monthlySearches"), out var v) ? v : 0))
                    .Where(x => x.Y > 0 && x.M > 0).ToList(),
            };
        }).Where(i => i.Text.Length > 0).ToList();
    }

    private static int MonthNumber(string? month) => month == null ? 0
        : Array.IndexOf(new[] { "JANUARY", "FEBRUARY", "MARCH", "APRIL", "MAY", "JUNE", "JULY", "AUGUST", "SEPTEMBER", "OCTOBER", "NOVEMBER", "DECEMBER" }, month.ToUpperInvariant()) + 1;

    // ── Data Manager ─────────────────────────────────────────────────────────

    public async Task<string?> IngestConversionsAsync(GoogleClient c, ConversionBatch batch, CancellationToken ct = default)
    {
        var destination = new Dictionary<string, object>
        {
            ["operatingAccount"] = new { accountType = "GOOGLE_ADS", accountId = batch.CustomerId },
            ["productDestinationId"] = batch.ConversionActionId,
        };
        if (!string.IsNullOrEmpty(batch.LoginCustomerId))
            destination["loginAccount"] = new { accountType = "GOOGLE_ADS", accountId = batch.LoginCustomerId };
        var events = batch.Events.Select(e =>
        {
            var ids = new Dictionary<string, string>();
            if (!string.IsNullOrEmpty(e.Gclid)) ids["gclid"] = e.Gclid;
            else if (!string.IsNullOrEmpty(e.Gbraid)) ids["gbraid"] = e.Gbraid;
            else if (!string.IsNullOrEmpty(e.Wbraid)) ids["wbraid"] = e.Wbraid;
            var ev = new Dictionary<string, object>
            {
                ["adIdentifiers"] = ids,
                ["eventTimestamp"] = DateTime.SpecifyKind(e.EventTimeUtc, DateTimeKind.Utc).ToString("yyyy-MM-ddTHH:mm:ssZ"),
                ["transactionId"] = e.TransactionId,
                ["eventSource"] = "WEB",
            };
            if (e.Value is { } v) { ev["conversionValue"] = v; ev["currency"] = e.Currency ?? "INR"; }
            return ev;
        }).ToList();
        var doc = await CallAsync(c, HttpMethod.Post, "https://datamanager.googleapis.com/v1/events:ingest",
            new Dictionary<string, object> { ["destinations"] = new[] { destination }, ["events"] = events, ["validateOnly"] = false }, ct);
        return Str(doc, "requestId");
    }

    // ── JSON helpers ─────────────────────────────────────────────────────────

    internal static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v.ValueKind switch
        {
            JsonValueKind.String => v.GetString(),
            JsonValueKind.Number => v.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        } : null;

    internal static int? Int(JsonElement e, string name) => int.TryParse(Str(e, name), out var n) ? n : null;
    internal static double? Num(JsonElement e, string name) =>
        double.TryParse(Str(e, name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) ? n : null;
    internal static bool? Bool(JsonElement e, string name) => Str(e, name) switch { "true" => true, "false" => false, _ => null };
    internal static JsonElement Obj(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) ? v : default;
    internal static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Array ? v.EnumerateArray() : Enumerable.Empty<JsonElement>();
}
