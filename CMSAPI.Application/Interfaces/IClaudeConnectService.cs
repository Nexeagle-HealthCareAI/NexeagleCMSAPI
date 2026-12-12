using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Connecting Claude to a person's CMS account (40_CMSDatabase_Claude_Connector.sql). Claude registers itself,
/// sends the person to the CMS "Connect Claude" page, gets a one-time code when they press Allow, and swaps it
/// for tokens. Every call to the board connector checks the token here, with the person's permissions as of now.
/// </summary>
public interface IClaudeConnectService
{
    Task<OAuthResult<OAuthRegisterResponse>> RegisterClientAsync(OAuthRegisterRequest request);

    /// <summary>Checks an authorize request before the person is sent to the Connect page. Returns the app's name.</summary>
    Task<OAuthResult<string>> CheckAuthorizeAsync(string? clientId, string? redirectUri, string? responseType, string? codeChallenge, string? codeChallengeMethod);

    Task<WorkResult<ConnectPreviewDto>> PreviewAsync(Guid userId, string clientId, string redirectUri);

    /// <summary>The person pressed Allow: a one-time code for the app, and where to send the browser.</summary>
    Task<WorkResult<ConnectAllowResponse>> AllowAsync(Guid userId, ConnectAllowRequest request);

    Task<OAuthResult<OAuthTokenResponse>> ExchangeCodeAsync(string? clientId, string? code, string? redirectUri, string? codeVerifier);
    Task<OAuthResult<OAuthTokenResponse>> RefreshAsync(string? clientId, string? refreshToken);

    /// <summary>The person behind a live access token, or null (unknown, expired, disconnected, account off, or no work.claude).</summary>
    Task<ConnectedUser?> ValidateAccessTokenAsync(string? accessToken);

    Task<ConnectedAppsDto> GetMineAsync(Guid userId);
    /// <summary>Every live connection, for admins.</summary>
    Task<List<AppConnectionDto>> GetAllAsync();

    /// <summary>Ends a connection. Only its owner, or an admin (isAdmin), may.</summary>
    Task<WorkResult<bool>> DisconnectAsync(Guid connectionId, Guid actorUserId, bool isAdmin);
}
