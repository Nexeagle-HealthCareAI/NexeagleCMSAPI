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

    /// <summary>The CMS areas a person's role lets Claude work in, as the Connect page and whoami name them.</summary>
    public static List<string> Areas(ICollection<string> permissions)
    {
        var areas = new List<string>();
        if (permissions.Contains("work.view")) areas.Add("Daily Work Board");
        if (permissions.Contains("health-wiki.manage")) areas.Add("Health Wiki (drafts, SEO check, sending for review)");
        if (permissions.Contains("keywords.view")) areas.Add(permissions.Contains("keywords.edit") ? "Keywords and SEO (with the content plan, the Content Planner and the 1,000-doctor drive)" : "Keywords and SEO (read only)");
        if (permissions.Contains("google.view")) areas.Add(permissions.Contains("google.reviews") ? "Google Search, Analytics, leads, indexing and reviews (reply drafts)" : "Google Search, Analytics, leads, indexing and reviews (read only)");
        if (permissions.Contains("marketing.view")) areas.Add("Sales leads (read only)");
        if (permissions.Contains("whatsapp.view"))
            areas.Add(permissions.Contains("whatsapp.reply") ? "WhatsApp enquiries (stages, set answers) and broadcasts" : "WhatsApp enquiries and broadcasts (read only)");
        if (permissions.Contains("social.view"))
            areas.Add(permissions.Contains("social.reply") ? "Facebook & Instagram enquiries (stages, set answers)" : "Facebook & Instagram enquiries (read only)");
        if (permissions.Contains("website.view")) areas.Add(permissions.Contains("website.edit") ? "Manage Website (coverage, fix list, page text drafts, ranks per town, site health, AI search checks, Hindi condition names)" : "Manage Website (read only: coverage, ranks per town, site health, AI search)");
        if (permissions.Contains("brand.view")) areas.Add(permissions.Contains("brand.write") ? "Brand Studio (question bank and ideas, answer and post drafts)" : "Brand Studio (read only)");
        if (permissions.Contains("live-support.view")) areas.Add("Website live chat (read chats, reply as Vita, an AI assistant)");
        if (permissions.Contains("docs.view")) areas.Add(permissions.Contains("docs.edit") ? "Docs (folders, reading and writing pages)" : "Docs (read only)");
        return areas;
    }

    /// <summary>Whether the person may connect Claude at all: the Claude permission and at least one area.</summary>
    public static bool MayConnect(ICollection<string> permissions) =>
        permissions.Contains(ClaudePermission) && Areas(permissions).Count > 0;

    /// <summary>
    /// What the Connect page says Claude can and can never do, from the person's own permissions, so the
    /// promise on the page is the one the connector keeps (each area's tools enforce the same).
    /// </summary>
    public static (List<string> CanDo, List<string> NeverDo) Describe(ICollection<string> permissions, IEnumerable<string> boards)
    {
        var can = new List<string>();
        var never = new List<string>();
        var boardList = boards.ToList();
        if (permissions.Contains("work.view"))
        {
            can.Add(boardList.Count == 0 ? "See the items on the boards you can open" : "See the items on the boards you can open: " + string.Join(", ", boardList));
            if (permissions.Contains("work.edit")) can.Add("Change an item's status, assignee, priority and due date, add items and comments, and @mention people");
            else never.Add("Change anything on the board: your role can only look at it");
            can.Add("Read your notifications and mentions");
            if (!permissions.Contains("work.export"))
                never.Add("Copy out whole boards (your role does not allow exporting, so it sees your own items in a board list)");
            never.Add("Open boards you are not a member of, or change who can see a board");
        }
        if (permissions.Contains("health-wiki.manage"))
        {
            can.Add("Write and edit Health Wiki drafts, check them for SEO and send them for review");
            never.Add("Approve, publish or take down a Health Wiki article: a verified doctor or an editor does that");
        }
        if (permissions.Contains("keywords.view"))
            can.Add(permissions.Contains("keywords.edit")
                ? "See keywords, search demand and topics for Doctor Dekho and the NexEagle website, add to the content plan, plan pieces in the Content Planner by week, platform and pillar (never posting them), and read the 1,000-doctor drive's counter and make its links, see what is due, the checks, results and consent register, and record results and consent entries the person gives"
                : "See keywords, search demand, topics and the content plan for Doctor Dekho and the NexEagle website");
        if (permissions.Contains("google.view"))
        {
            can.Add("See Google Search and Analytics figures, Google leads, which pages Google has not indexed and why, and Business Profile reviews");
            if (permissions.Contains("google.reviews")) can.Add("Draft replies to Google reviews for a person to check and post");
            if (permissions.Contains("google.ads")) can.Add("Suggest Google Ads changes: search terms to block, searches no ad covers, budget and cost hints");
            never.Add("Post a reply to a Google review: a person posts it (only the team's praise replies go out on their own, when that switch is on)");
        }
        if (permissions.Contains("marketing.view")) can.Add("See sales leads and their follow-ups");
        if (permissions.Contains("whatsapp.view"))
        {
            can.Add("See WhatsApp enquiries, which chats wait for a person, what the auto-replies did, and broadcasts");
            if (permissions.Contains("whatsapp.reply"))
                can.Add("Move an enquiry to its stage, mark a chat handled, and send one of the team's set texts (welcome, timings, address, booking, follow-up) inside WhatsApp's 24-hour window");
        }
        if (permissions.Contains("social.view"))
        {
            can.Add("See Facebook & Instagram enquiries: messages, comments and form leads waiting for a person, and what the auto-replies did");
            if (permissions.Contains("social.reply"))
                can.Add("Move a message thread to its stage, mark a thread or comment handled, and send one of the team's set texts in a Messenger or Instagram thread inside Meta's 24-hour window");
            never.Add("Post or reply publicly on Facebook or Instagram");
        }
        if (permissions.Contains("website.view"))
        {
            can.Add(permissions.Contains("website.edit")
                ? "See how Doctor Dekho and the NexEagle website cover each town, check pages, and draft page text"
                : "See how Doctor Dekho and the NexEagle website cover each town, and check pages");
            never.Add("Put page text live or change the places a site serves: a person applies it in Manage Website");
        }
        if (permissions.Contains("brand.view"))
        {
            can.Add(permissions.Contains("brand.write")
                ? "See the Brand Studio question bank and briefs, add questions and ideas with their pillar, series, voice and week, write answers and channel posts (X, WhatsApp Channel, YouTube and Reel scripts too) as drafts or send an answer for review, and send an idea to the Content Planner"
                : "See the Brand Studio question bank, briefs, answers and what was posted");
            never.Add("Approve a Brand Studio answer or post anything: a doctor, an editor or a manager approves, and a person posts");
        }

        if (permissions.Contains("live-support.view"))
        {
            can.Add("Read the nexeagle.com live chats waiting for an answer and reply as Vita, marked to the visitor as an AI assistant, after showing you the reply (or straight away if you tell it to)");
            never.Add("Reply in a live chat that a person on the team has taken over, end a chat, or reply to a visitor as if it were a person");
        }

        if (permissions.Contains("docs.view"))
        {
            can.Add(permissions.Contains("docs.edit")
                ? "See the Docs folders and documents you can open, read pages, make folders, and write or update pages (each save keeps the text before it)"
                : "See the Docs folders and documents you can open, and read pages");
            never.Add("Delete or bin a document or folder, lock a folder or change who may open it, or change an uploaded file");
        }

        never.Add(permissions.Contains("whatsapp.reply")
            ? "Send WhatsApp messages of its own writing, broadcasts or emails, or answer medical, price or complaint questions: only the team's set texts"
            : "Send WhatsApp messages, broadcasts or emails, or reply to anyone");
        never.Add("Spend money or change ads");
        never.Add("Delete anything, or change users, roles or settings");
        return (can, never);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
