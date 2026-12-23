using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// The 1,000-doctor drive (script 60): link codes per platform and post, the WhatsApp and page links they make, the
/// JOIN message a doctor sends, and how a sales lead's stage counts as demo booked or live. No database here.
/// </summary>
public static class DriveRules
{
    public const string Campaign = "1000-doctors";

    /// <summary>Platforms a link can be for, with the two letters its code starts with.</summary>
    public static readonly (string Key, string Label, string Prefix)[] Platforms =
    {
        ("linkedin", "LinkedIn", "LI"), ("wachannel", "WhatsApp Channel", "WA"), ("instagram", "Instagram", "IG"),
        ("facebook", "Facebook", "FB"), ("youtube", "YouTube", "YT"), ("x", "X", "XX"), ("reddit", "Reddit", "RD"),
        ("quora", "Quora", "QU"), ("substack", "Substack", "SS"), ("gbp", "Google Business", "GB"), ("other", "Other", "OT"),
    };

    public static readonly string[] Opens = { "whatsapp", "page" };

    public static bool IsPlatform(string? p) => p != null && Platforms.Any(x => x.Key == p);
    public static string Label(string? p) => p == null ? "Not known" : Platforms.FirstOrDefault(x => x.Key == p).Label ?? p;
    public static string Prefix(string p) => Platforms.FirstOrDefault(x => x.Key == p).Prefix ?? "OT";

    private static readonly Regex CodeShape = new(@"^[A-Z]{2}-[A-Z0-9]{2,8}$", RegexOptions.Compiled);
    public static bool IsCode(string? c) => c != null && CodeShape.IsMatch(c);

    /// <summary>LI-0111 for a post on 11 Jan; LI-0111B when that is taken; LI-BIO style codes come from the label.</summary>
    public static string MakeCode(string platform, DateOnly? day, string? label, IReadOnlyCollection<string> taken)
    {
        var stem = Prefix(platform) + "-" + (day is { } d ? d.ToString("MMdd") : Tag(label));
        if (!taken.Contains(stem)) return stem;
        for (var c = 'B'; c <= 'Z'; c++) if (!taken.Contains(stem + c)) return stem + c;
        for (var i = 2; ; i++) if (!taken.Contains(stem + i)) return stem + i;
    }

    private static string Tag(string? label)
    {
        var letters = Regex.Replace((label ?? string.Empty).ToUpperInvariant(), "[^A-Z0-9]", string.Empty);
        return letters.Length >= 2 ? letters[..Math.Min(4, letters.Length)] : "LINK";
    }

    /// <summary>wa.me takes digits with the country code; a 10-digit Indian number gets 91.</summary>
    public static string? Number(string? raw)
    {
        var d = Regex.Replace(raw ?? string.Empty, @"\D", string.Empty);
        if (d.Length == 10) d = "91" + d;
        return d.Length is >= 11 and <= 15 ? d : null;
    }

    public static string JoinText(string code) => "JOIN " + code;

    public static string? WhatsAppLink(string? number, string code) =>
        Number(number) is { } n ? $"https://wa.me/{n}?text={Uri.EscapeDataString(JoinText(code))}" : null;

    public static string? PageLink(string? pageUrl, string platform, string code)
    {
        if (string.IsNullOrWhiteSpace(pageUrl) || !Uri.TryCreate(pageUrl.Trim(), UriKind.Absolute, out var u) || u.Scheme != "https") return null;
        var q = $"utm_source={Uri.EscapeDataString(platform)}&utm_medium=social&utm_campaign={Campaign}&utm_content={Uri.EscapeDataString(code)}";
        var b = u.GetLeftPart(UriPartial.Path);
        var existing = u.Query.TrimStart('?');
        return b + "?" + (existing.Length > 0 ? existing + "&" : string.Empty) + q + u.Fragment;
    }

    private static readonly Regex Join = new(@"^\s*\*?join\*?\b[\s:.\-]*(?<code>[a-z]{2}-[a-z0-9]{2,8})?", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>A WhatsApp message that starts with JOIN, and the link code after it if any (in capitals).</summary>
    public static (bool IsJoin, string? Code) ReadJoin(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return (false, null);
        var m = Join.Match(text);
        if (!m.Success) return (false, null);
        var code = m.Groups["code"].Success ? m.Groups["code"].Value.ToUpperInvariant() : null;
        return (true, code);
    }

    /// <summary>Demo booked counts the leads at or past the demo; live is Closed Won.</summary>
    public static bool IsDemo(string? stage) => stage is "Demo Scheduled" or "Demo Done" or "Negotiation" or "Closed Won";
    public static bool IsLive(string? stage) => stage == "Closed Won";

    /// <summary>Which platform a code belongs to when no link has it (from its two letters).</summary>
    public static string? PlatformOfCode(string? code)
    {
        if (!IsCode(code)) return null;
        var p = code![..2];
        return Platforms.FirstOrDefault(x => x.Prefix == p).Key;
    }

    public const int MaxText = 1000;
}
