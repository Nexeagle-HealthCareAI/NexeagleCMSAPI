using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Services;

/// <summary>Settings for connecting Claude ("Claude" in appsettings).</summary>
public class ClaudeConnectSettings
{
    /// <summary>Hosts a sign-in code may be sent back to. Claude:RedirectHosts, comma separated.</summary>
    public string[] RedirectHosts { get; set; } = ClaudeConnectRules.DefaultRedirectHosts;
}

/// <summary>See IClaudeConnectService. Tokens and codes are kept as SHA-256 hashes only.</summary>
public class ClaudeConnectService : IClaudeConnectService
{
    private readonly CmsDbContext _db;
    private readonly ICmsAuthRepository _auth;
    private readonly IWorkService _work;
    private readonly IWorkAccessService _access;
    private readonly ClaudeConnectSettings _settings;

    public ClaudeConnectService(CmsDbContext db, ICmsAuthRepository auth, IWorkService work, IWorkAccessService access, ClaudeConnectSettings settings)
    {
        _db = db;
        _auth = auth;
        _work = work;
        _access = access;
        _settings = settings;
    }

    // ── Registration and sign-in ────────────────────────────────────────────────────────────────

    public async Task<OAuthResult<OAuthRegisterResponse>> RegisterClientAsync(OAuthRegisterRequest request)
    {
        var uris = (request.RedirectUris ?? new List<string>()).Select(u => u.Trim()).Where(u => u.Length > 0).Distinct().ToList();
        if (uris.Count == 0 || uris.Count > 5)
            return OAuthResult<OAuthRegisterResponse>.Fail("invalid_redirect_uri", "Give one to five redirect addresses.");
        var refused = uris.FirstOrDefault(u => !ClaudeConnectRules.RedirectAllowed(u, _settings.RedirectHosts));
        if (refused != null)
            return OAuthResult<OAuthRegisterResponse>.Fail("invalid_redirect_uri", "This CMS only signs in Claude. Not allowed: " + refused);

        var name = (request.ClientName ?? "").Trim();
        if (name.Length == 0) name = "Claude";
        if (name.Length > 200) name = name.Substring(0, 200);
        var now = DateTime.UtcNow;
        var client = new CmsOAuthClient
        {
            ClientId = ClaudeConnectRules.NewClientId(),
            ClientName = name,
            RedirectUris = JsonSerializer.Serialize(uris),
            CreatedAt = now,
        };
        _db.CmsOAuthClients.Add(client);
        await _db.SaveChangesAsync();
        return OAuthResult<OAuthRegisterResponse>.Success(new OAuthRegisterResponse
        {
            ClientId = client.ClientId,
            ClientName = client.ClientName,
            RedirectUris = uris,
            ClientIdIssuedAt = new DateTimeOffset(now).ToUnixTimeSeconds(),
        });
    }

    public async Task<OAuthResult<string>> CheckAuthorizeAsync(string? clientId, string? redirectUri, string? responseType, string? codeChallenge, string? codeChallengeMethod)
    {
        var client = await FindClientAsync(clientId);
        if (client == null) return OAuthResult<string>.Fail("invalid_client", "Unknown app. Remove the connector in Claude and add it again.");
        if (!RedirectRegistered(client, redirectUri)) return OAuthResult<string>.Fail("invalid_request", "The redirect address does not match the app's.");
        if (responseType != "code") return OAuthResult<string>.Fail("unsupported_response_type", "Only response_type=code is supported.");
        if (!ClaudeConnectRules.ChallengeLooksRight(codeChallenge, codeChallengeMethod))
            return OAuthResult<string>.Fail("invalid_request", "A PKCE code_challenge with method S256 is required.");
        return OAuthResult<string>.Success(client.ClientName);
    }

    public async Task<WorkResult<ConnectPreviewDto>> PreviewAsync(Guid userId, string clientId, string redirectUri)
    {
        var client = await FindClientAsync(clientId);
        if (client == null || !RedirectRegistered(client, redirectUri))
            return WorkResult<ConnectPreviewDto>.Fail(400, "This link to connect Claude is not valid. Start again from Claude.");
        var user = await _auth.GetUserByIdAsync(userId);
        if (user == null || !user.IsActive) return WorkResult<ConnectPreviewDto>.Fail(403, "Your account is switched off.");

        var permissions = (await _auth.GetEffectivePermissionsAsync(userId)).ToHashSet();
        var boards = await BoardNamesAsync(userId, permissions);
        var (can, never) = ClaudeConnectRules.Describe(permissions, boards);
        return WorkResult<ConnectPreviewDto>.Success(new ConnectPreviewDto
        {
            AppName = client.ClientName,
            RedirectHost = new Uri(redirectUri).Host,
            UserName = user.FullName,
            Allowed = permissions.Contains(ClaudeConnectRules.ClaudePermission) && permissions.Contains("work.view"),
            Boards = boards,
            CanDo = can,
            NeverDo = never,
        });
    }

    public async Task<WorkResult<ConnectAllowResponse>> AllowAsync(Guid userId, ConnectAllowRequest request)
    {
        var client = await FindClientAsync(request.ClientId);
        if (client == null || !RedirectRegistered(client, request.RedirectUri))
            return WorkResult<ConnectAllowResponse>.Fail(400, "This link to connect Claude is not valid. Start again from Claude.");
        if (!ClaudeConnectRules.ChallengeLooksRight(request.CodeChallenge, request.CodeChallengeMethod))
            return WorkResult<ConnectAllowResponse>.Fail(400, "This link to connect Claude is not valid. Start again from Claude.");
        var user = await _auth.GetUserByIdAsync(userId);
        if (user == null || !user.IsActive) return WorkResult<ConnectAllowResponse>.Fail(403, "Your account is switched off.");
        var permissions = await _auth.GetEffectivePermissionsAsync(userId);
        if (!permissions.Contains(ClaudeConnectRules.ClaudePermission) || !permissions.Contains("work.view"))
            return WorkResult<ConnectAllowResponse>.Fail(403, "Your role does not include using the board from Claude. Ask an admin.");

        var code = ClaudeConnectRules.NewSecret("nxc_");
        var now = DateTime.UtcNow;
        _db.CmsOAuthCodes.Add(new CmsOAuthCode
        {
            CodeHash = ClaudeConnectRules.Hash(code),
            ClientId = client.ClientId,
            UserId = userId,
            RedirectUri = request.RedirectUri,
            CodeChallenge = request.CodeChallenge,
            ExpiresAt = now + ClaudeConnectRules.CodeLife,
            CreatedAt = now,
        });
        await _db.SaveChangesAsync();
        return WorkResult<ConnectAllowResponse>.Success(new ConnectAllowResponse
        {
            RedirectTo = ClaudeConnectRules.WithCode(request.RedirectUri, code, request.State),
        });
    }

    public async Task<OAuthResult<OAuthTokenResponse>> ExchangeCodeAsync(string? clientId, string? code, string? redirectUri, string? codeVerifier)
    {
        if (string.IsNullOrEmpty(code)) return OAuthResult<OAuthTokenResponse>.Fail("invalid_request", "code is missing.");
        var hash = ClaudeConnectRules.Hash(code);
        var row = await _db.CmsOAuthCodes.FirstOrDefaultAsync(c => c.CodeHash == hash);
        var now = DateTime.UtcNow;
        if (row == null || row.UsedAt != null || row.ExpiresAt < now)
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "The sign-in code is not valid any more. Connect again.");
        row.UsedAt = now;   // one use, even when the checks below fail
        await _db.SaveChangesAsync();
        if (row.ClientId != clientId || row.RedirectUri != redirectUri)
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "The code was issued to another app or address.");
        if (!ClaudeConnectRules.PkceMatches(codeVerifier, row.CodeChallenge))
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "The PKCE code_verifier does not match.");

        var client = await FindClientAsync(row.ClientId);
        var access = ClaudeConnectRules.NewSecret("nxa_");
        var refresh = ClaudeConnectRules.NewSecret("nxr_");
        _db.CmsAppConnections.Add(new CmsAppConnection
        {
            ConnectionId = Guid.NewGuid(),
            UserId = row.UserId,
            ClientId = row.ClientId,
            AppName = client?.ClientName ?? "Claude",
            AccessTokenHash = ClaudeConnectRules.Hash(access),
            AccessExpiresAt = now + ClaudeConnectRules.AccessLife,
            RefreshTokenHash = ClaudeConnectRules.Hash(refresh),
            RefreshExpiresAt = now + ClaudeConnectRules.IdleLife,
            CreatedAt = now,
            LastUsedAt = now,
        });
        await _db.SaveChangesAsync();
        return OAuthResult<OAuthTokenResponse>.Success(Tokens(access, refresh));
    }

    public async Task<OAuthResult<OAuthTokenResponse>> RefreshAsync(string? clientId, string? refreshToken)
    {
        if (string.IsNullOrEmpty(refreshToken)) return OAuthResult<OAuthTokenResponse>.Fail("invalid_request", "refresh_token is missing.");
        var hash = ClaudeConnectRules.Hash(refreshToken);
        var connection = await _db.CmsAppConnections.FirstOrDefaultAsync(c => c.RefreshTokenHash == hash);
        var now = DateTime.UtcNow;
        if (connection == null || connection.RevokedAt != null || connection.RefreshExpiresAt < now)
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "This connection has ended. Connect Claude again.");
        if (!string.IsNullOrEmpty(clientId) && clientId != connection.ClientId)
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "The token belongs to another app.");
        var user = await _auth.GetUserByIdAsync(connection.UserId);
        if (user == null || !user.IsActive)
            return OAuthResult<OAuthTokenResponse>.Fail("invalid_grant", "The account is switched off.");

        // Both tokens are replaced; the old refresh token stops working.
        var access = ClaudeConnectRules.NewSecret("nxa_");
        var refresh = ClaudeConnectRules.NewSecret("nxr_");
        connection.AccessTokenHash = ClaudeConnectRules.Hash(access);
        connection.AccessExpiresAt = now + ClaudeConnectRules.AccessLife;
        connection.RefreshTokenHash = ClaudeConnectRules.Hash(refresh);
        connection.RefreshExpiresAt = now + ClaudeConnectRules.IdleLife;
        connection.LastUsedAt = now;
        await _db.SaveChangesAsync();
        return OAuthResult<OAuthTokenResponse>.Success(Tokens(access, refresh));
    }

    public async Task<ConnectedUser?> ValidateAccessTokenAsync(string? accessToken)
    {
        if (string.IsNullOrEmpty(accessToken)) return null;
        var hash = ClaudeConnectRules.Hash(accessToken);
        var connection = await _db.CmsAppConnections.FirstOrDefaultAsync(c => c.AccessTokenHash == hash);
        var now = DateTime.UtcNow;
        if (connection == null || connection.RevokedAt != null || connection.AccessExpiresAt < now) return null;
        var user = await _auth.GetUserByIdAsync(connection.UserId);
        if (user == null || !user.IsActive) return null;
        // Permissions are read now, not when Claude was connected: taking a role away applies at once.
        var permissions = (await _auth.GetEffectivePermissionsAsync(user.UserId)).ToHashSet();
        if (!permissions.Contains(ClaudeConnectRules.ClaudePermission) || !permissions.Contains("work.view")) return null;

        if (connection.LastUsedAt == null || now - connection.LastUsedAt.Value > ClaudeConnectRules.TouchEvery)
        {
            connection.LastUsedAt = now;
            await _db.SaveChangesAsync();
        }
        return new ConnectedUser { ConnectionId = connection.ConnectionId, UserId = user.UserId, FullName = user.FullName, Permissions = permissions };
    }

    // ── Connected apps ──────────────────────────────────────────────────────────────────────────

    public async Task<ConnectedAppsDto> GetMineAsync(Guid userId)
    {
        var now = DateTime.UtcNow;
        var weekAgo = now.AddDays(-7);
        var rows = await LiveConnections(now).Where(c => c.UserId == userId).ToListAsync();
        var changes = await _db.WorkItemHistories.AsNoTracking()
            .CountAsync(h => h.ActorUserId == userId && h.Via == WorkOrigin.Claude && h.CreatedAt >= weekAgo);
        var comments = await _db.WorkItemComments.AsNoTracking()
            .CountAsync(c => c.AuthorUserId == userId && c.Via == WorkOrigin.Claude && c.CreatedAt >= weekAgo && !c.IsDeleted);
        var name = (await _auth.GetUserByIdAsync(userId))?.FullName ?? "";
        return new ConnectedAppsDto
        {
            Connections = rows.OrderByDescending(c => c.LastUsedAt ?? c.CreatedAt).Select(c => Map(c, name)).ToList(),
            ChangesThisWeek = changes,
            CommentsThisWeek = comments,
        };
    }

    public async Task<List<AppConnectionDto>> GetAllAsync()
    {
        var rows = await LiveConnections(DateTime.UtcNow).ToListAsync();
        var ids = rows.Select(r => r.UserId).Distinct().ToList();
        var names = await _db.CmsUsers.AsNoTracking().Where(u => ids.Contains(u.UserId)).ToDictionaryAsync(u => u.UserId, u => u.FullName);
        return rows
            .Select(c => Map(c, names.TryGetValue(c.UserId, out var n) ? n : ""))
            .OrderBy(c => c.UserName).ThenByDescending(c => c.LastUsedAt ?? c.CreatedAt)
            .ToList();
    }

    public async Task<WorkResult<bool>> DisconnectAsync(Guid connectionId, Guid actorUserId, bool isAdmin)
    {
        var connection = await _db.CmsAppConnections.FirstOrDefaultAsync(c => c.ConnectionId == connectionId);
        if (connection == null || (!isAdmin && connection.UserId != actorUserId))
            return WorkResult<bool>.Fail(404, "Connection not found.");
        if (connection.RevokedAt == null)
        {
            connection.RevokedAt = DateTime.UtcNow;
            connection.RevokedByUserId = actorUserId;
            await _db.SaveChangesAsync();
        }
        return WorkResult<bool>.Success(true, "Disconnected. Claude can no longer reach the board with it.");
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    private IQueryable<CmsAppConnection> LiveConnections(DateTime now) =>
        _db.CmsAppConnections.AsNoTracking().Where(c => c.RevokedAt == null && c.RefreshExpiresAt > now);

    private static AppConnectionDto Map(CmsAppConnection c, string userName) => new AppConnectionDto
    {
        ConnectionId = c.ConnectionId,
        UserId = c.UserId,
        UserName = userName,
        AppName = c.AppName,
        CreatedAt = DateTime.SpecifyKind(c.CreatedAt, DateTimeKind.Utc),
        LastUsedAt = c.LastUsedAt.HasValue ? DateTime.SpecifyKind(c.LastUsedAt.Value, DateTimeKind.Utc) : null,
        EndsAt = DateTime.SpecifyKind(c.RefreshExpiresAt, DateTimeKind.Utc),
    };

    private static OAuthTokenResponse Tokens(string access, string refresh) => new OAuthTokenResponse
    {
        AccessToken = access,
        RefreshToken = refresh,
        ExpiresIn = (int)ClaudeConnectRules.AccessLife.TotalSeconds,
    };

    private async Task<CmsOAuthClient?> FindClientAsync(string? clientId) =>
        string.IsNullOrEmpty(clientId) ? null : await _db.CmsOAuthClients.AsNoTracking().FirstOrDefaultAsync(c => c.ClientId == clientId);

    private static bool RedirectRegistered(CmsOAuthClient client, string? redirectUri)
    {
        if (string.IsNullOrEmpty(redirectUri)) return false;
        try { return (JsonSerializer.Deserialize<List<string>>(client.RedirectUris) ?? new List<string>()).Contains(redirectUri); }
        catch (JsonException) { return false; }
    }

    private async Task<List<string>> BoardNamesAsync(Guid userId, ICollection<string> permissions)
    {
        if (!permissions.Contains("work.view")) return new List<string>();
        var actor = new WorkActor { UserId = userId, SeesAllBoards = permissions.Contains("work.members") };
        var closed = await _access.ClosedProjectIdsAsync(actor);
        return (await _work.GetProjectsAsync()).Where(p => !p.IsArchived && !closed.Contains(p.ProjectId)).Select(p => p.Name).ToList();
    }
}
