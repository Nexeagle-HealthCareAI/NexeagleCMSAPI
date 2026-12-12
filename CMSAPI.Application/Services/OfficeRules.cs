using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CMSAPI.Application.Services;

/// <summary>
/// The fixed rules of the document editor (ONLYOFFICE Docs), kept apart from the database so they can
/// be tested on their own: which files it opens, how its settings are signed, and the signed links it
/// uses to fetch a file and to hand an edited file back.
/// </summary>
public static class OfficeRules
{
    /// <summary>Files the editor shows, by ending, with the kind of editor each opens in.</summary>
    private static readonly Dictionary<string, string> Types = new Dictionary<string, string>
    {
        [".docx"] = "word", [".doc"] = "word",
        [".xlsx"] = "cell", [".xls"] = "cell",
        [".pptx"] = "slide", [".ppt"] = "slide",
    };

    /// <summary>
    /// Files that can be edited and saved back in the same format. The older .doc, .xls and .ppt open
    /// for reading only: the editor would save them as .docx, .xlsx or .pptx, which is a different file.
    /// </summary>
    private static readonly HashSet<string> EditableEndings = new HashSet<string> { ".docx", ".xlsx", ".pptx" };

    public static string Ending(string fileName) =>
        Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();

    /// <summary>"word", "cell" or "slide"; null when the editor does not open this file.</summary>
    public static string? DocumentType(string fileName) =>
        Types.TryGetValue(Ending(fileName), out var type) ? type : null;

    public static bool CanEdit(string fileName) => EditableEndings.Contains(Ending(fileName));

    public static string ContentTypeOf(string fileName) => Ending(fileName) switch
    {
        ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        ".pptx" => "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        _ => "application/octet-stream",
    };

    /// <summary>
    /// The editor's name for one state of a file. Everyone editing the same version shares it, so they
    /// edit together; it changes with every new version, so nobody is shown an old copy.
    /// </summary>
    public static string DocumentKey(Guid documentId, int versionNumber) => $"{documentId:N}-v{versionNumber}";

    /// <summary>The version a key was made for; null when the key is not one of these.</summary>
    public static int? VersionOfKey(string? key, Guid documentId)
    {
        var prefix = $"{documentId:N}-v";
        if (key == null || !key.StartsWith(prefix, StringComparison.Ordinal)) return null;
        return int.TryParse(key.Substring(prefix.Length), out var v) && v > 0 ? v : null;
    }

    // ── Signed settings (JWT, HS256) ────────────────────────────────────────────────────────────
    // The editor and this API share one secret. The API signs the settings it hands the browser, so
    // nobody can change them on the way (turn "view" into "edit", or point at another file), and the
    // editor signs what it sends back, so nobody else can post a "saved" file.

    public static string SignJwt(object payload, string secret)
    {
        var header = Base64Url(Encoding.UTF8.GetBytes("{\"alg\":\"HS256\",\"typ\":\"JWT\"}"));
        var body = Base64Url(JsonSerializer.SerializeToUtf8Bytes(payload));
        var signature = Base64Url(Hmac(Encoding.UTF8.GetBytes(secret), $"{header}.{body}"));
        return $"{header}.{body}.{signature}";
    }

    /// <summary>The token's contents when it was signed with this secret (HS256) and has not run out; else null.</summary>
    public static JsonElement? ReadJwt(string? token, string secret, DateTime nowUtc)
    {
        if (string.IsNullOrWhiteSpace(token) || string.IsNullOrEmpty(secret)) return null;
        var parts = token.Trim().Split('.');
        if (parts.Length != 3) return null;
        try
        {
            using (var head = JsonDocument.Parse(FromBase64Url(parts[0])))
            {
                if (!head.RootElement.TryGetProperty("alg", out var alg) || alg.GetString() != "HS256") return null;
            }
            var expected = Hmac(Encoding.UTF8.GetBytes(secret), $"{parts[0]}.{parts[1]}");
            if (!CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(parts[2]))) return null;

            var payload = JsonDocument.Parse(FromBase64Url(parts[1])).RootElement.Clone();
            if (payload.ValueKind != JsonValueKind.Object) return null;
            if (payload.TryGetProperty("exp", out var exp) && exp.ValueKind == JsonValueKind.Number
                && DateTimeOffset.FromUnixTimeSeconds(exp.GetInt64()).UtcDateTime < nowUtc)
                return null;
            return payload;
        }
        catch (Exception ex) when (ex is FormatException || ex is JsonException || ex is ArgumentException)
        {
            return null;
        }
    }

    // ── Signed links ────────────────────────────────────────────────────────────────────────────
    // The editor fetches the file, and posts the edited file back, without anyone's CMS login, so each
    // address carries its own proof: a signature over the document, the version and an expiry.

    /// <summary>How long the editor may fetch a file with one link. Long enough for a working day.</summary>
    public static readonly TimeSpan FileLinkLife = TimeSpan.FromHours(12);

    public static string FileLinkToken(Guid documentId, int versionNumber, DateTime expiresUtc, string secret)
    {
        var exp = new DateTimeOffset(DateTime.SpecifyKind(expiresUtc, DateTimeKind.Utc)).ToUnixTimeSeconds();
        return $"{exp}.{Base64Url(Hmac(LinkKey(secret), $"file|{documentId:N}|{versionNumber}|{exp}"))}";
    }

    public static bool FileLinkOk(string? token, Guid documentId, int versionNumber, string secret, DateTime nowUtc)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(secret)) return false;
        var dot = token.IndexOf('.');
        if (dot <= 0 || !long.TryParse(token.Substring(0, dot), out var exp)) return false;
        if (DateTimeOffset.FromUnixTimeSeconds(exp).UtcDateTime < nowUtc) return false;
        try
        {
            var expected = Hmac(LinkKey(secret), $"file|{documentId:N}|{versionNumber}|{exp}");
            return CryptographicOperations.FixedTimeEquals(expected, FromBase64Url(token.Substring(dot + 1)));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Proof on the address the editor posts its saves to. The body is signed as well (ReadJwt).</summary>
    public static string CallbackToken(Guid documentId, string secret) =>
        Base64Url(Hmac(LinkKey(secret), $"callback|{documentId:N}"));

    public static bool CallbackOk(string? token, Guid documentId, string secret)
    {
        if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(secret)) return false;
        try
        {
            return CryptographicOperations.FixedTimeEquals(
                Hmac(LinkKey(secret), $"callback|{documentId:N}"), FromBase64Url(token));
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>
    /// The edited file is fetched from the address the editor gives. Only the editor's own server is
    /// trusted, so a forged or mistaken address cannot make this API fetch anything else.
    /// </summary>
    public static bool FromEditorServer(string? url, IEnumerable<string?> editorAddresses)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target)) return false;
        if (target.Scheme != Uri.UriSchemeHttp && target.Scheme != Uri.UriSchemeHttps) return false;
        foreach (var address in editorAddresses)
        {
            if (!Uri.TryCreate(address, UriKind.Absolute, out var allowed)) continue;
            if (string.Equals(allowed.Host, target.Host, StringComparison.OrdinalIgnoreCase) && allowed.Port == target.Port)
                return true;
        }
        return false;
    }

    // ── Helpers ─────────────────────────────────────────────────────────────────────────────────

    /// <summary>Links are signed with a key derived from the shared secret, never the secret itself.</summary>
    private static byte[] LinkKey(string secret)
    {
        using var sha = SHA256.Create();
        return sha.ComputeHash(Encoding.UTF8.GetBytes("nexeagle-cms-office-links:" + secret));
    }

    private static byte[] Hmac(byte[] key, string text)
    {
        using var h = new HMACSHA256(key);
        return h.ComputeHash(Encoding.UTF8.GetBytes(text));
    }

    public static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static byte[] FromBase64Url(string text)
    {
        var s = text.Replace('-', '+').Replace('_', '/');
        switch (s.Length % 4)
        {
            case 2: s += "=="; break;
            case 3: s += "="; break;
            case 1: throw new FormatException("Not base64url.");
        }
        return Convert.FromBase64String(s);
    }
}
