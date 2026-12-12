namespace CMSAPI.Domain.Entities;

// Claude on the Daily Work Board (40_CMSDatabase_Claude_Connector.sql). Tokens are stored as SHA-256 hashes only.

/// <summary>An app that registered itself to ask CMS users for sign-in (Claude registers once per install).</summary>
public class CmsOAuthClient
{
    public string ClientId { get; set; } = string.Empty;
    public string ClientName { get; set; } = string.Empty;
    /// <summary>JSON array of the exact redirect addresses the app may use.</summary>
    public string RedirectUris { get; set; } = "[]";
    public DateTime CreatedAt { get; set; }
}

/// <summary>A one-time code handed to the app after the person pressed Allow. Lives ten minutes.</summary>
public class CmsOAuthCode
{
    public string CodeHash { get; set; } = string.Empty;
    public string ClientId { get; set; } = string.Empty;
    public Guid UserId { get; set; }
    public string RedirectUri { get; set; } = string.Empty;
    /// <summary>PKCE S256 challenge sent with the request.</summary>
    public string CodeChallenge { get; set; } = string.Empty;
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>One connection of an app to a person's account: shown in My profile → Connected apps.</summary>
public class CmsAppConnection
{
    public Guid ConnectionId { get; set; }
    public Guid UserId { get; set; }
    public string ClientId { get; set; } = string.Empty;
    public string AppName { get; set; } = string.Empty;
    public string AccessTokenHash { get; set; } = string.Empty;
    public DateTime AccessExpiresAt { get; set; }
    public string RefreshTokenHash { get; set; } = string.Empty;
    /// <summary>Moves forward each time the app renews; the connection ends if it is not used before then.</summary>
    public DateTime RefreshExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastUsedAt { get; set; }
    public DateTime? RevokedAt { get; set; }
    public Guid? RevokedByUserId { get; set; }
}
