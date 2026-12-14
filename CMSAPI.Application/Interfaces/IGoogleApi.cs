using System.Text.Json;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// The Google APIs CMS → Google uses, signed in with the account's own OAuth client and refresh token:
/// Google sign-in, Google Analytics (Admin + Data API), Google Ads (REST, GAQL), Search Console, and the
/// Data Manager API (CRM results sent to Google Ads as offline click conversions).
/// </summary>
public interface IGoogleApi
{
    /// <summary>The address Google sends people to for sign-in.</summary>
    string SignInUrl(string clientId, string redirectUri, string state);
    Task<GoogleTokens> ExchangeCodeAsync(string clientId, string clientSecret, string code, string redirectUri, CancellationToken ct = default);
    Task<string?> EmailAsync(string accessToken, CancellationToken ct = default);

    Task<List<GaProperty>> Ga4PropertiesAsync(GoogleClient c, CancellationToken ct = default);
    Task<GaReport> RunReportAsync(GoogleClient c, string propertyId, GaReportRequest r, CancellationToken ct = default);

    Task<List<AdsCustomer>> AdsCustomersAsync(GoogleClient c, CancellationToken ct = default);
    /// <summary>One GAQL query; every row of every page, as Google's JSON (camelCase).</summary>
    Task<List<JsonElement>> AdsSearchAsync(GoogleClient c, string customerId, string? loginCustomerId, string gaql, CancellationToken ct = default);

    Task<List<string>> SearchConsoleSitesAsync(GoogleClient c, CancellationToken ct = default);
    Task<List<GscRow>> SearchConsoleQueriesAsync(GoogleClient c, string site, DateOnly from, DateOnly to, string? pageUrl, int limit, CancellationToken ct = default);

    /// <summary>Sends click conversions; returns Google's request id.</summary>
    Task<string?> IngestConversionsAsync(GoogleClient c, ConversionBatch batch, CancellationToken ct = default);

    // Keywords section (script 38)
    /// <summary>Search Console rows for one day by search and page, India only, up to <paramref name="max"/> rows (paged by 25,000).</summary>
    Task<List<GscQueryPageRow>> SearchConsoleDayAsync(GoogleClient c, string site, DateOnly day, int max, CancellationToken ct = default);
    /// <summary>Keyword Planner ideas (GenerateKeywordIdeas): from seed words or from a website.</summary>
    Task<List<KeywordIdea>> KeywordIdeasAsync(GoogleClient c, string customerId, string? loginCustomerId, KeywordIdeaRequest request, CancellationToken ct = default);

    // Business profile (script 44)
    /// <summary>Every Business Profile location the signed-in person manages, across their accounts.</summary>
    Task<List<GbpLocation>> BusinessLocationsAsync(GoogleClient c, CancellationToken ct = default);
    Task<GbpLocation> BusinessLocationAsync(GoogleClient c, string locationName, CancellationToken ct = default);
    /// <summary>locations.patch with an updateMask; returns the location as Google has it afterwards.</summary>
    Task<GbpLocation> UpdateBusinessLocationAsync(GoogleClient c, string locationName, System.Text.Json.Nodes.JsonObject patch, string updateMask, CancellationToken ct = default);
    /// <summary>A Business Profile post (v4 localPosts, topic STANDARD) with a button; returns Google's post name and its link.</summary>
    Task<(string Name, string? Url)> CreateLocalPostAsync(GoogleClient c, string accountName, string locationName, string summary, string actionType, string? url, CancellationToken ct = default);

    // Reviews and indexing (script 47)
    /// <summary>A location's reviews, most recently changed first (v4 reviews.list), up to max.</summary>
    Task<List<GbpReview>> ReviewsAsync(GoogleClient c, string accountName, string locationName, int max, CancellationToken ct = default);
    /// <summary>Puts (or replaces) the reply to a review; it shows publicly on Google.</summary>
    Task ReplyToReviewAsync(GoogleClient c, string reviewName, string comment, CancellationToken ct = default);
    /// <summary>Search Console URL Inspection: whether Google has the page in its index, and why not.</summary>
    Task<GscInspection> InspectUrlAsync(GoogleClient c, string site, string url, CancellationToken ct = default);
    Task<List<GscSitemap>> SitemapsAsync(GoogleClient c, string site, CancellationToken ct = default);
    /// <summary>Asks Google to read a sitemap again (needs the webmasters scope).</summary>
    Task SubmitSitemapAsync(GoogleClient c, string site, string sitemapUrl, CancellationToken ct = default);
}

public class GbpReview
{
    /// <summary>accounts/1/locations/2/reviews/3</summary>
    public string Name { get; set; } = string.Empty;
    public string? ReviewerName { get; set; }
    public bool Anonymous { get; set; }
    public int Stars { get; set; }
    public string? Comment { get; set; }
    public DateTime WrittenAt { get; set; }
    public DateTime EditedAt { get; set; }
    public string? Reply { get; set; }
    public DateTime? ReplyAt { get; set; }
}

public class GscInspection
{
    /// <summary>PASS, PARTIAL, FAIL or NEUTRAL</summary>
    public string? Verdict { get; set; }
    public string? CoverageState { get; set; }
    public string? IndexingState { get; set; }
    public string? RobotsState { get; set; }
    public string? FetchState { get; set; }
    public string? GoogleCanonical { get; set; }
    public string? UserCanonical { get; set; }
    public DateTime? LastCrawlAt { get; set; }
}

public class GscSitemap
{
    public string Path { get; set; } = string.Empty;
    public DateTime? LastSubmitted { get; set; }
    public DateTime? LastRead { get; set; }
    public bool IsPending { get; set; }
    public int Errors { get; set; }
    public int Warnings { get; set; }
    public long? Submitted { get; set; }
}

/// <summary>A Business Profile location, as far as the CMS uses it.</summary>
public class GbpLocation
{
    /// <summary>locations/456</summary>
    public string Name { get; set; } = string.Empty;
    /// <summary>accounts/123</summary>
    public string? AccountName { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Phone { get; set; }
    public List<string> OtherPhones { get; set; } = new();
    public string? Website { get; set; }
    public string? Description { get; set; }
    public string? Address { get; set; }
    public string? Category { get; set; }
    public List<CMSAPI.Application.Models.DayHours> Hours { get; set; } = new();
    public string? MapsUri { get; set; }
    /// <summary>metadata.newReviewUri: the link that opens Google's review box for this place.</summary>
    public string? NewReviewUri { get; set; }
}

/// <summary>What signs a call in: the account's OAuth client and the refresh token from its sign-in.</summary>
public record GoogleClient(string ClientId, string ClientSecret, string RefreshToken);

public record GoogleTokens(string AccessToken, string? RefreshToken, int ExpiresIn, string? Scope);

/// <summary>Google's refusal, with its HTTP status and reason ("PERMISSION_DENIED", "invalid_grant", …).</summary>
public class GoogleApiException : Exception
{
    public int HttpStatus { get; }
    public string? Reason { get; }
    public GoogleApiException(string message, int httpStatus = 0, string? reason = null) : base(message)
    {
        HttpStatus = httpStatus;
        Reason = reason;
    }
    /// <summary>The sign-in was withdrawn or expired: someone must sign in again.</summary>
    public bool SignInGone => Reason == "invalid_grant";
}

public class GaProperty
{
    public string PropertyId { get; set; } = string.Empty;   // digits
    public string Name { get; set; } = string.Empty;
    public string? AccountName { get; set; }
}

public class GaReportRequest
{
    public DateOnly From { get; set; }
    public DateOnly To { get; set; }
    public List<string> Dimensions { get; set; } = new();
    public List<string> Metrics { get; set; } = new();
    public int Limit { get; set; } = 1000;
    /// <summary>Sort by this metric, largest first.</summary>
    public string? OrderByMetric { get; set; }
    /// <summary>Keep rows whose dimension is one of these values.</summary>
    public string? InListDimension { get; set; }
    public List<string>? InListValues { get; set; }
    /// <summary>Keep rows whose dimension is exactly this value.</summary>
    public string? ExactDimension { get; set; }
    public string? ExactValue { get; set; }
}

public class GaReport
{
    public List<GaRow> Rows { get; set; } = new();
}

public class GaRow
{
    public List<string> Dimensions { get; set; } = new();
    public List<double> Metrics { get; set; } = new();
}

public class AdsCustomer
{
    public string CustomerId { get; set; } = string.Empty;   // digits
    public string Name { get; set; } = string.Empty;
    public string? Currency { get; set; }
    public string? TimeZone { get; set; }
    public bool IsManager { get; set; }
    /// <summary>The manager account it is reached through (login-customer-id), if any.</summary>
    public string? LoginCustomerId { get; set; }
}

public class GscRow
{
    public string Key { get; set; } = string.Empty;   // the query
    public double Clicks { get; set; }
    public double Impressions { get; set; }
    public double Position { get; set; }
}

public class ConversionBatch
{
    public string CustomerId { get; set; } = string.Empty;
    public string? LoginCustomerId { get; set; }
    public string ConversionActionId { get; set; } = string.Empty;
    public List<ConversionEvent> Events { get; set; } = new();
}

public class ConversionEvent
{
    public string? Gclid { get; set; }
    public string? Gbraid { get; set; }
    public string? Wbraid { get; set; }
    public DateTime EventTimeUtc { get; set; }
    public string TransactionId { get; set; } = string.Empty;
    public decimal? Value { get; set; }
    public string? Currency { get; set; }
}

public class GscQueryPageRow
{
    public string Query { get; set; } = string.Empty;
    public string Page { get; set; } = string.Empty;
    public double Clicks { get; set; }
    public double Impressions { get; set; }
    public double Position { get; set; }
}

public class KeywordIdeaRequest
{
    /// <summary>1 to 20 seed words; or none when <see cref="SiteSeed"/> is set.</summary>
    public List<string> Seeds { get; set; } = new();
    /// <summary>A domain such as example.com: ideas from that site's pages.</summary>
    public string? SiteSeed { get; set; }
    /// <summary>Google Ads language constant: 1000 English, 1023 Hindi, 1056 Bengali.</summary>
    public string LanguageId { get; set; } = "1000";
    /// <summary>Google Ads geo target constant: 2356 India.</summary>
    public string GeoId { get; set; } = "2356";
    public int PageSize { get; set; } = 100;
}

public class KeywordIdea
{
    public string Text { get; set; } = string.Empty;
    public long? AvgMonthlySearches { get; set; }
    public string? Competition { get; set; }
    public int? CompetitionIndex { get; set; }
    public long? LowBidMicros { get; set; }
    public long? HighBidMicros { get; set; }
    public List<KeywordMonth> Months { get; set; } = new();
}

public record KeywordMonth(int Y, int M, long V);
