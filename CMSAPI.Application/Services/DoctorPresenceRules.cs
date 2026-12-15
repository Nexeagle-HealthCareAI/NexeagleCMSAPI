using System.Text.Json;
using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// Doctor Dekho doctors' pages and the links to them, with no database: reading the site's /api/seo/doctors feed,
/// naming what a page lacks, which doctors to ask first, the message to send them, and the pages a badge was seen on.
/// </summary>
public static class DoctorPresenceRules
{
    public static readonly string[] ListingStatuses = { "Unknown", "Asked", "Linked", "NoListing", "Declined" };

    public sealed record FeedDoctor(string Slug, string Name, string Kind, string? Specialty, string? City, List<string> Gaps,
        string? Clinic = null, string? Address = null, string? Pincode = null, string? Phone = null, string DoctorKey = "", string? Qualifications = null);

    /// <summary>The site's feed; anything malformed is skipped.</summary>
    public static List<FeedDoctor> ReadFeed(string json)
    {
        var list = new List<FeedDoctor>();
        try
        {
            var doc = JsonDocument.Parse(json).RootElement;
            if (!doc.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
            foreach (var d in data.EnumerateArray())
            {
                string? S(string n) => d.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                var slug = S("slug");
                var name = S("name");
                // Doctor Dekho now serves partner doctors at a clean address with no id in it, so the feed names the id;
                // an older feed without it still works for addresses that end in "--id".
                var id = S("id");
                var key = id != null && id.Length <= 80 && Regex.IsMatch(id, "^[A-Za-z0-9-]+$") ? id.ToLowerInvariant() : slug == null ? null : Key(slug);
                if (slug == null || name == null || !ValidSlug(slug) || key == null) continue;
                var gaps = d.TryGetProperty("gaps", out var g) && g.ValueKind == JsonValueKind.Array
                    ? g.EnumerateArray().Select(x => x.GetString() ?? string.Empty).Where(x => GapLabels.ContainsKey(x)).ToList() : new List<string>();
                list.Add(new FeedDoctor(slug, Trim(name, 200)!, S("kind") == "unclaimed" ? "unclaimed" : "partner", Trim(S("specialty"), 120), Trim(S("city"), 120), gaps,
                    Trim(S("clinic"), 200), Trim(S("address"), 400), Trim(S("pincode"), 10), Trim(S("phone"), 30), key, Trim(S("qualifications"), 300)));
            }
        }
        catch (JsonException) { }
        return list;
    }

    private static string? Trim(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];

    public static bool ValidSlug(string slug) => slug.Length is >= 3 and <= 220 && Regex.IsMatch(slug, "^[a-z0-9-]+$");

    /// <summary>The doctor's id: the part after "--" in the page address (stays the same when the name changes).</summary>
    public static string? Key(string slug)
    {
        var i = slug.LastIndexOf("--", StringComparison.Ordinal);
        var key = i < 0 ? null : slug[(i + 2)..];
        return string.IsNullOrEmpty(key) || key.Length > 80 ? null : key.ToLowerInvariant();
    }

    /// <summary>The doctor behind a page address: its "--id" if it has one, else the doctor served at that clean address.</summary>
    public static string? KeyOfPage(string pageOrPath, IReadOnlyDictionary<string, string> keyBySlug)
    {
        var last = pageOrPath.Split('?')[0].Split('#')[0].TrimEnd('/').Split('/').Last().ToLowerInvariant();
        return Key(last) ?? keyBySlug.GetValueOrDefault(last);
    }

    public static readonly IReadOnlyDictionary<string, string> GapLabels = new Dictionary<string, string>
    {
        ["photo"] = "Photo", ["about"] = "About", ["timings"] = "OPD timings", ["fee"] = "Fee", ["qualifications"] = "Qualifications",
        ["experience"] = "Experience", ["languages"] = "Languages", ["address"] = "Clinic address", ["map"] = "Map pin",
        ["registration"] = "Registration check", ["conditions"] = "Conditions treated",
    };

    /// <summary>Ask first: doctors Search shows most, then those with the most gaps.</summary>
    public static int Priority(int impressions, int gaps, string listingStatus, bool hasBadge) =>
        impressions * 3 + gaps * 20 + (listingStatus is "Unknown" ? 50 : 0) + (hasBadge ? 0 : 10);

    /// <summary>The message the team sends a doctor (by WhatsApp or SMS), with the share page and what is missing.</summary>
    public static string Message(string doctorName, string shareUrl, IReadOnlyList<string> gaps, bool hindi)
    {
        var missing = gaps.Select(g => GapLabels.TryGetValue(g, out var l) ? l : g).ToList();
        return hindi
            ? $"नमस्ते {doctorName}, डॉक्टर देखो पर आपका पेज है। ज़्यादा मरीज़ आप तक पहुंचें, इसके लिए यह लिंक अपनी Google लिस्टिंग और क्लिनिक की वेबसाइट पर लगाएं: {shareUrl}" +
              (missing.Count > 0 ? $"\nआपके पेज पर ये जानकारी अभी नहीं है: {string.Join(", ", missing)}। भेज दें तो हम जोड़ देंगे।" : string.Empty)
            : $"Hello {doctorName}, you have a page on Doctor Dekho. To bring more patients to it, please add this link to your Google listing and clinic website: {shareUrl}" +
              (missing.Count > 0 ? $"\nYour page does not yet show: {string.Join(", ", missing)}. Send them and we will add them." : string.Empty);
    }

    /// <summary>Adds a page that shows the badge; keeps at most 10, one per line, newest first.</summary>
    public static (string Pages, bool Added) AddBadgePage(string? pages, string page)
    {
        var list = (pages ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (list.Contains(page, StringComparer.OrdinalIgnoreCase)) return (string.Join('\n', list), false);
        list.Insert(0, page);
        return (string.Join('\n', list.Take(10)), true);
    }

    /// <summary>A badge page as reported: a web address, not on Doctor Dekho or NexEagle, without a query.</summary>
    public static string? CleanBadgePage(string? page)
    {
        if (string.IsNullOrWhiteSpace(page) || page.Length > 400) return null;
        if (!Uri.TryCreate(page.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return null;
        if (u.Host.EndsWith("nexeagle.com", StringComparison.OrdinalIgnoreCase) || u.Host is "localhost") return null;
        return $"{u.Scheme}://{u.Host}{u.AbsolutePath}".TrimEnd('/');
    }
}
