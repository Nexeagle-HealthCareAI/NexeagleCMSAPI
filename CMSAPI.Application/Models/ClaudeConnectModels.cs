using CMSAPI.Application.Services;
using System.Text.Json.Serialization;

namespace CMSAPI.Application.Models;

// Claude on the Daily Work Board: sign-in (OAuth 2.1 with PKCE) and the person's connections.
// The OAuth shapes use the standard snake_case names.

public class OAuthRegisterRequest
{
    [JsonPropertyName("client_name")] public string? ClientName { get; set; }
    [JsonPropertyName("redirect_uris")] public List<string>? RedirectUris { get; set; }
}

public class OAuthRegisterResponse
{
    [JsonPropertyName("client_id")] public string ClientId { get; set; } = string.Empty;
    [JsonPropertyName("client_name")] public string ClientName { get; set; } = string.Empty;
    [JsonPropertyName("redirect_uris")] public List<string> RedirectUris { get; set; } = new List<string>();
    [JsonPropertyName("grant_types")] public List<string> GrantTypes { get; set; } = new List<string> { "authorization_code", "refresh_token" };
    [JsonPropertyName("response_types")] public List<string> ResponseTypes { get; set; } = new List<string> { "code" };
    [JsonPropertyName("token_endpoint_auth_method")] public string TokenEndpointAuthMethod { get; set; } = "none";
    [JsonPropertyName("client_id_issued_at")] public long ClientIdIssuedAt { get; set; }
}

public class OAuthTokenResponse
{
    [JsonPropertyName("access_token")] public string AccessToken { get; set; } = string.Empty;
    [JsonPropertyName("token_type")] public string TokenType { get; set; } = "Bearer";
    [JsonPropertyName("expires_in")] public int ExpiresIn { get; set; }
    [JsonPropertyName("refresh_token")] public string RefreshToken { get; set; } = string.Empty;
    [JsonPropertyName("scope")] public string Scope { get; set; } = ClaudeConnectRules.Scope;
}

/// <summary>An OAuth answer or an OAuth error (error, error_description), as the standard spells them.</summary>
public class OAuthResult<T>
{
    public T? Data { get; private set; }
    public string? Error { get; private set; }
    public string? Description { get; private set; }
    public bool Ok => Error == null;

    public static OAuthResult<T> Success(T data) => new OAuthResult<T> { Data = data };
    public static OAuthResult<T> Fail(string error, string description) => new OAuthResult<T> { Error = error, Description = description };
}

/// <summary>What the "Connect Claude" page shows before the person presses Allow.</summary>
public class ConnectPreviewDto
{
    public string AppName { get; set; } = string.Empty;
    /// <summary>Where the app will be sent back to, so the person can see it is really Claude (claude.ai).</summary>
    public string RedirectHost { get; set; } = string.Empty;
    public string UserName { get; set; } = string.Empty;
    /// <summary>False when the person's role does not include work.claude; the page then explains and offers no Allow.</summary>
    public bool Allowed { get; set; }
    public List<string> Boards { get; set; } = new List<string>();
    public List<string> CanDo { get; set; } = new List<string>();
    public List<string> NeverDo { get; set; } = new List<string>();
}

public class ConnectAllowRequest
{
    public string ClientId { get; set; } = string.Empty;
    public string RedirectUri { get; set; } = string.Empty;
    public string CodeChallenge { get; set; } = string.Empty;
    public string? CodeChallengeMethod { get; set; }
    public string? State { get; set; }
}

public class ConnectAllowResponse
{
    /// <summary>Where the browser goes next: the app's redirect address with the one-time code and state.</summary>
    public string RedirectTo { get; set; } = string.Empty;
}

/// <summary>A row in My profile → Connected apps (and the admin list).</summary>
public class AppConnectionDto
{
    public Guid ConnectionId { get; set; }
    public Guid UserId { get; set; }
    public string UserName { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    /// <summary>When it ends if it is not used before then.</summary>
    public DateTime EndsAt { get; set; }
}

public class ConnectedAppsDto
{
    public List<AppConnectionDto> Connections { get; set; } = new List<AppConnectionDto>();
    /// <summary>Changes made through Claude in the last 7 days (history rows), and comments written.</summary>
    public int ChangesThisWeek { get; set; }
    public int CommentsThisWeek { get; set; }
}

/// <summary>The person behind a valid Claude token, with their permissions as of now.</summary>
public class ConnectedUser
{
    public Guid ConnectionId { get; set; }
    public Guid UserId { get; set; }
    public string FullName { get; set; } = string.Empty;
    public HashSet<string> Permissions { get; set; } = new HashSet<string>();
}
