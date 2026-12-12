using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace CMSAPI.Controllers;

// Sign-in for Claude (OAuth 2.1, authorization code with PKCE, as the MCP spec asks):
//   GET  /.well-known/oauth-protected-resource[/mcp]   where Claude learns who signs it in
//   GET  /.well-known/oauth-authorization-server       the endpoints below
//   POST /oauth/register                               Claude registers itself (no secret; PKCE instead)
//   GET  /oauth/authorize                              checks the request, then sends the browser to the CMS
//                                                      "Connect Claude" page (Claude:CmsWebUrl + /connect/claude)
//   POST /oauth/token                                  code → tokens; refresh → new tokens
// The person signs in to the CMS as usual and presses Allow there (ClaudeConnectController.Allow).
// Addresses are built from Claude:PublicApiUrl, or from the request when it is not set.
[AllowAnonymous]
[ApiController]
[ApiExplorerSettings(IgnoreApi = true)]
public class OAuthController : ControllerBase
{
    private readonly IClaudeConnectService _connect;
    private readonly IConfiguration _config;

    public OAuthController(IClaudeConnectService connect, IConfiguration config)
    {
        _connect = connect;
        _config = config;
    }

    /// <summary>The API's public address, without a trailing slash, e.g. https://cms-api.nexeagle.com.</summary>
    public static string PublicBase(HttpRequest request, IConfiguration config)
    {
        var configured = config["Claude:PublicApiUrl"];
        if (!string.IsNullOrWhiteSpace(configured)) return configured.TrimEnd('/');
        return $"{request.Scheme}://{request.Host}{request.PathBase}".TrimEnd('/');
    }

    private string Base => PublicBase(Request, _config);

    [HttpGet("/.well-known/oauth-protected-resource")]
    [HttpGet("/.well-known/oauth-protected-resource/mcp")]
    public IActionResult ProtectedResource() => Ok(new Dictionary<string, object>
    {
        ["resource"] = Base + "/mcp",
        ["authorization_servers"] = new[] { Base },
        ["scopes_supported"] = new[] { ClaudeConnectRules.Scope },
        ["bearer_methods_supported"] = new[] { "header" },
        ["resource_name"] = "NexEagle CMS — Daily Work Board",
    });

    [HttpGet("/.well-known/oauth-authorization-server")]
    public IActionResult AuthorizationServer() => Ok(new Dictionary<string, object>
    {
        ["issuer"] = Base,
        ["authorization_endpoint"] = Base + "/oauth/authorize",
        ["token_endpoint"] = Base + "/oauth/token",
        ["registration_endpoint"] = Base + "/oauth/register",
        ["response_types_supported"] = new[] { "code" },
        ["grant_types_supported"] = new[] { "authorization_code", "refresh_token" },
        ["code_challenge_methods_supported"] = new[] { "S256" },
        ["token_endpoint_auth_methods_supported"] = new[] { "none" },
        ["scopes_supported"] = new[] { ClaudeConnectRules.Scope },
    });

    [HttpPost("/oauth/register")]
    [EnableRateLimiting("ClaudeOAuth")]
    public async Task<IActionResult> Register([FromBody] OAuthRegisterRequest request)
    {
        var result = await _connect.RegisterClientAsync(request);
        return result.Ok ? StatusCode(201, result.Data) : OAuthError(result.Error!, result.Description!);
    }

    [HttpGet("/oauth/authorize")]
    public async Task<IActionResult> Authorize(
        [FromQuery(Name = "client_id")] string? clientId,
        [FromQuery(Name = "redirect_uri")] string? redirectUri,
        [FromQuery(Name = "response_type")] string? responseType,
        [FromQuery(Name = "code_challenge")] string? codeChallenge,
        [FromQuery(Name = "code_challenge_method")] string? codeChallengeMethod,
        [FromQuery(Name = "state")] string? state)
    {
        var check = await _connect.CheckAuthorizeAsync(clientId, redirectUri, responseType, codeChallenge, codeChallengeMethod);
        // Without a registered client and address there is nowhere safe to send an error, so it is shown here.
        if (!check.Ok) return BadRequest(new { error = check.Error, error_description = check.Description });

        var web = (_config["Claude:CmsWebUrl"] ?? "").TrimEnd('/');
        if (web.Length == 0) return StatusCode(500, new { error = "server_error", error_description = "Claude:CmsWebUrl is not set." });
        var q = new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["redirect_uri"] = redirectUri,
            ["code_challenge"] = codeChallenge,
            ["code_challenge_method"] = codeChallengeMethod ?? "S256",
            ["state"] = state,
        };
        var query = string.Join("&", q.Where(kv => !string.IsNullOrEmpty(kv.Value)).Select(kv => kv.Key + "=" + Uri.EscapeDataString(kv.Value!)));
        return Redirect(web + "/connect/claude?" + query);
    }

    [HttpPost("/oauth/token")]
    [Consumes("application/x-www-form-urlencoded")]
    [EnableRateLimiting("ClaudeOAuth")]
    public async Task<IActionResult> Token(
        [FromForm(Name = "grant_type")] string? grantType,
        [FromForm(Name = "code")] string? code,
        [FromForm(Name = "redirect_uri")] string? redirectUri,
        [FromForm(Name = "client_id")] string? clientId,
        [FromForm(Name = "code_verifier")] string? codeVerifier,
        [FromForm(Name = "refresh_token")] string? refreshToken)
    {
        Response.Headers["Cache-Control"] = "no-store";
        OAuthResult<OAuthTokenResponse> result = grantType switch
        {
            "authorization_code" => await _connect.ExchangeCodeAsync(clientId, code, redirectUri, codeVerifier),
            "refresh_token" => await _connect.RefreshAsync(clientId, refreshToken),
            _ => OAuthResult<OAuthTokenResponse>.Fail("unsupported_grant_type", "Use authorization_code or refresh_token."),
        };
        return result.Ok ? Ok(result.Data) : OAuthError(result.Error!, result.Description!);
    }

    private IActionResult OAuthError(string error, string description) =>
        BadRequest(new Dictionary<string, string> { ["error"] = error, ["error_description"] = description });
}
