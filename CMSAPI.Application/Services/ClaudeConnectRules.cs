using System.Security.Cryptography;
using System.Text;

namespace CMSAPI.Application.Services;

/// <summary>
/// The fixed rules of connecting Claude to the CMS: how long things last, which apps may be sent a code,
/// PKCE, and how tokens are made and stored. Kept free of the database so they can be tested on their own.
/// </summary>
public static class ClaudeConnectRules
{
    public const string Scope = "work";
    public const string ClaudePermission = "work.claude";

    public static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan AccessLife = TimeSpan.FromHours(1);
    /// <summary>A connection ends after this long without being used.</summary>
    public static readonly TimeSpan IdleLife = TimeSpan.FromDays(30);
    /// <summary>LastUsedAt is written at most this often, not on every call.</summary>
    public static readonly TimeSpan TouchEvery = TimeSpan.FromMinutes(5);

    /// <summary>Hosts a code may be sent back to unless the settings say otherwise: Claude, and a person's own computer (Claude Code).</summary>
    public static readonly string[] DefaultRedirectHosts = { "claude.ai", "claude.com", "localhost", "127.0.0.1" };

    /// <summary>
    /// True when the app may be sent a code at this address: https on an allowed host, or http on the
    /// person's own computer. No fragments, no user names in the address.
    /// </summary>
    public static bool RedirectAllowed(string? uri, IEnumerable<string>? allowedHosts = null)
    {
        if (string.IsNullOrWhiteSpace(uri) || uri.Length > 500) return false;
        if (!Uri.TryCreate(uri, UriKind.Absolute, out var u)) return false;
        if (!string.IsNullOrEmpty(u.Fragment) || !string.IsNullOrEmpty(u.UserInfo)) return false;
        var local = u.Host == "localhost" || u.Host == "127.0.0.1";
        if (u.Scheme != Uri.UriSchemeHttps && !(local && u.Scheme == Uri.UriSchemeHttp)) return false;
        var hosts = (allowedHosts ?? DefaultRedirectHosts).Select(h => h.Trim().ToLowerInvariant()).Where(h => h.Length > 0);
        var host = u.Host.ToLowerInvariant();
        return hosts.Any(h => host == h || host.EndsWith("." + h, StringComparison.Ordinal));
    }

    /// <summary>PKCE: BASE64URL(SHA256(verifier)) must equal the challenge sent with the request. Only S256.</summary>
    public static bool PkceMatches(string? verifier, string? challenge)
    {
        if (string.IsNullOrEmpty(verifier) || string.IsNullOrEmpty(challenge)) return false;
        if (verifier.Length < 43 || verifier.Length > 128) return false;
        var computed = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(computed), Encoding.ASCII.GetBytes(challenge));
    }

    /// <summary>A challenge must look like a BASE64URL SHA-256 (43 characters).</summary>
    public static bool ChallengeLooksRight(string? challenge, string? method) =>
        (method == null || method == "S256") && challenge != null && challenge.Length == 43
        && challenge.All(c => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_');

    /// <summary>A new random token or code, prefixed so a leaked one is easy to recognise.</summary>
    public static string NewSecret(string prefix) => prefix + Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret))).ToLowerInvariant();

    public static string NewClientId() => "cl_" + Base64Url(RandomNumberGenerator.GetBytes(16));

    /// <summary>The bearer token in an Authorization header, or null.</summary>
    public static string? BearerToken(string? header)
    {
        if (string.IsNullOrWhiteSpace(header)) return null;
        const string prefix = "Bearer ";
        if (!header.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        var token = header.Substring(prefix.Length).Trim();
        return token.Length == 0 ? null : token;
    }

    /// <summary>The app's address with code and state added to its query.</summary>
    public static string WithCode(string redirectUri, string code, string? state)
    {
        var sep = redirectUri.Contains('?') ? "&" : "?";
        var url = redirectUri + sep + "code=" + Uri.EscapeDataString(code);
        if (!string.IsNullOrEmpty(state)) url += "&state=" + Uri.EscapeDataString(state);
        return url;
    }

    /// <summary>
    /// What the Connect page says Claude can and can never do, from the person's own permissions, so the
    /// promise on the page is the one the connector keeps (WorkBoardTools enforces the same).
    /// </summary>
    public static (List<string> CanDo, List<string> NeverDo) Describe(ICollection<string> permissions, IEnumerable<string> boards)
    {
        var can = new List<string>();
        var never = new List<string>();
        var boardList = boards.ToList();
        if (permissions.Contains("work.view"))
            can.Add(boardList.Count == 0 ? "See the items on the boards you can open" : "See the items on the boards you can open: " + string.Join(", ", boardList));
        if (permissions.Contains("work.edit"))
        {
            can.Add("Change an item's status, assignee, priority and due date");
            can.Add("Add items and comments, and @mention people");
        }
        else never.Add("Change anything: your role can only look at the board");
        can.Add("Read your notifications and mentions");

        never.Add("Delete items, columns or comments");
        never.Add("Open boards you are not a member of, or change who can see a board");
        if (!permissions.Contains("work.export"))
            never.Add("Copy out whole boards (your role does not allow exporting, so it sees your own items in a board list)");
        never.Add("Reach anything outside the Daily Work Board");
        return (can, never);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
