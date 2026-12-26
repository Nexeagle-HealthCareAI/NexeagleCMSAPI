using System.Globalization;
using System.Net;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// The rules for Manage Website → Facts (script 67): reading a page's words, and whether it shows each fact, misses it or
/// contradicts it. Text facts are found when their words (or an accepted other way of writing them) appear. A phone fact
/// clashes when the page shows another phone number. A price clashes when a different amount appears beside its product.
/// </summary>
public static class FactRules
{
    public static readonly string[] Kinds = { "text", "phone", "price" };
    public static readonly string[] Statuses = { "live", "not-listed", "submitted", "wrong" };

    private static readonly Regex Hidden = new(@"<(script|style|noscript|svg|template)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Phone = new(@"(?<![\d])(?:\+?91[\s.-]?|0)?([6-9]\d{4})[\s.-]?(\d{5})(?![\d])", RegexOptions.Compiled);
    private static readonly Regex KeyShape = new(@"^[a-z0-9][a-z0-9-]{1,38}$", RegexOptions.Compiled);

    public static bool KeyOk(string? key) => key != null && KeyShape.IsMatch(key);

    /// <summary>The words a reader sees: scripts, styles and tags removed, entities decoded, spaces joined.</summary>
    public static string Words(string htmlOrText)
    {
        var t = Hidden.Replace(htmlOrText ?? "", " ");
        t = Tag.Replace(t, " ");
        t = WebUtility.HtmlDecode(t);
        return Space.Replace(t, " ").Trim();
    }

    private static string Norm(string s) => Space.Replace(s.Replace('\u00a0', ' '), " ").Trim().ToLowerInvariant();

    /// <summary>The ten digits of an Indian phone number, or null.</summary>
    public static string? PhoneDigits(string s)
    {
        var m = Phone.Match(s);
        return m.Success ? m.Groups[1].Value + m.Groups[2].Value : null;
    }

    public static List<string> Accepted(SiteFactDto f) => new[] { f.Value }.Concat(f.AlsoAccept).Where(v => !string.IsNullOrWhiteSpace(v)).ToList();

    private static int? Rupees(string s) => int.TryParse(Regex.Replace(s, @"[^\d]", ""), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : null;

    public static FactFindingDto Check(SiteFactDto f, string words)
    {
        var finding = new FactFindingDto { Key = f.Key, Label = f.Label, State = "missing" };
        var text = Norm(words);
        switch (f.Kind)
        {
            case "phone":
            {
                var known = Accepted(f).Select(PhoneDigits).Where(d => d != null).ToHashSet();
                var seen = Phone.Matches(words).Select(m => m.Groups[1].Value + m.Groups[2].Value).Distinct().ToList();
                var other = seen.Where(d => !known.Contains(d)).ToList();
                if (other.Count > 0) { finding.State = "clash"; finding.Seen = "Shows " + string.Join(", ", other.Take(3).Select(d => $"{d[..5]} {d[5..]}")); }
                else if (seen.Count > 0) finding.State = "found";
                break;
            }
            case "price":
            {
                if (string.IsNullOrWhiteSpace(f.Product)) break;
                var want = Accepted(f).Select(Rupees).Where(n => n != null).ToHashSet();
                var near = new Regex($@"{Regex.Escape(f.Product)}[^₹\n]{{0,120}}?₹\s?([\d,]+)", RegexOptions.IgnoreCase);
                var amounts = near.Matches(words).Select(m => Rupees(m.Groups[1].Value)).Where(n => n != null).Distinct().ToList();
                var wrong = amounts.Where(a => !want.Contains(a)).ToList();
                if (wrong.Count > 0) { finding.State = "clash"; finding.Seen = $"{f.Product} shown at ₹{string.Join(", ₹", wrong.Select(w => w!.Value.ToString("N0", CultureInfo.GetCultureInfo("en-IN"))))}"; }
                else if (amounts.Count > 0) finding.State = "found";
                break;
            }
            default:
                if (Accepted(f).Any(v => text.Contains(Norm(v)))) finding.State = "found";
                break;
        }
        return finding;
    }

    public static List<FactFindingDto> CheckAll(IEnumerable<SiteFactDto> facts, string words) =>
        facts.Where(f => f.IsActive).Select(f => Check(f, words)).ToList();

    /// <summary>Problems that stop a fact being saved, or null.</summary>
    public static string? FactProblem(SiteFactSave s)
    {
        if (!KeyOk(s.Key?.Trim().ToLowerInvariant())) return "Give the fact a short key: lower-case letters, digits and -, e.g. phone or price-1hms.";
        var kind = s.Kind ?? "text";
        if (!Kinds.Contains(kind)) return "The kind is text, phone or price.";
        var v = s.Value?.Trim() ?? "";
        if (v.Length is 0 or > 400) return "Give the fact as it should read (up to 400 characters).";
        if (kind == "phone" && PhoneDigits(v) == null) return $"\"{v}\" is not an Indian phone number.";
        if (kind == "price")
        {
            if (Rupees(v) is not > 0) return "A price is the amount in rupees, e.g. 12000.";
            if (string.IsNullOrWhiteSpace(s.Product)) return "Say which product the price belongs to, e.g. 1HMS.";
        }
        if ((s.AlsoAccept?.Count ?? 0) > 10) return "Up to 10 other ways of writing it.";
        return null;
    }

    public static bool UrlOk(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) && url!.Length <= 500;
}
