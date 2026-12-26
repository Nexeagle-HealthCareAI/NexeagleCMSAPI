using System.Text.Json;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// The rules for the change log (script 66): the daily limit on automatic changes, when a change's effect is measured
/// and how it is judged, and what changed in words.
/// </summary>
public static class ChangeRules
{
    /// <summary>Automatic (Claude) changes allowed per site per India day, so one bad idea cannot rewrite a site at once.</summary>
    public const int DailyLimit = 10;
    /// <summary>Search Console figures arrive about three days late, so the weeks compared stay clear of the change day.</summary>
    public const int Lag = 3;
    /// <summary>Below this many showings in the two weeks together, there is too little to judge.</summary>
    public const int MinImpressions = 40;

    public static DateTime IndiaMidnightUtc(DateTime utcNow) => utcNow.AddHours(5.5).Date.AddHours(-5.5);
    public static DateOnly IndiaDay(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(5.5));

    /// <summary>The week before and the week after a change, and the day the second week's figures are in.</summary>
    public static (DateOnly BeforeFrom, DateOnly BeforeTo, DateOnly AfterFrom, DateOnly AfterTo, DateOnly MeasureOn) Windows(DateTime changedAtUtc)
    {
        var d = IndiaDay(changedAtUtc);
        return (d.AddDays(-7 - Lag), d.AddDays(-1 - Lag), d.AddDays(1 + Lag), d.AddDays(7 + Lag), d.AddDays(7 + Lag + Lag));
    }

    /// <summary>better | worse | same | too-little. Position first (a lower number is better), then clicks.</summary>
    public static string Verdict(PageStat before, PageStat after)
    {
        if (before.Impressions + after.Impressions < MinImpressions) return "too-little";
        if (before.Position is { } b && after.Position is { } a)
        {
            if (b - a >= 1.0m) return "better";
            if (a - b >= 1.0m) return "worse";
        }
        var gained = after.Clicks - before.Clicks;
        if (gained >= 3 && after.Clicks >= before.Clicks * 1.25m) return "better";
        if (-gained >= 3 && after.Clicks <= before.Clicks * 0.75m) return "worse";
        return "same";
    }

    public static string VerdictWords(string? verdict) => verdict switch
    {
        "better" => "Better",
        "worse" => "Worse",
        "same" => "About the same",
        "too-little" => "Too few searches to tell",
        _ => "Not measured yet",
    };

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public static string? Write(PageSnapshot? s) => s == null ? null : JsonSerializer.Serialize(s, Web);

    public static PageSnapshot? Read(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<PageSnapshot>(json, Web); } catch (JsonException) { return null; }
    }

    private static string Short(string? s) => string.IsNullOrWhiteSpace(s) ? "(none)" : s.Length > 90 ? s[..90] + "…" : s;

    /// <summary>What changed between two snapshots, field by field, in words.</summary>
    public static List<string> Describe(PageSnapshot? before, PageSnapshot? after)
    {
        before ??= new PageSnapshot();
        after ??= new PageSnapshot();
        var list = new List<string>();
        void Text(string name, string? a, string? b) { if ((a ?? "") != (b ?? "")) list.Add($"{name}: {Short(a)} → {Short(b)}"); }
        void Count<T>(string name, List<T> a, List<T> b, Func<T, string> key)
        {
            var ka = a.Select(key).ToList(); var kb = b.Select(key).ToList();
            if (ka.SequenceEqual(kb)) return;
            var added = kb.Except(ka).ToList(); var gone = ka.Except(kb).ToList();
            var parts = new List<string>();
            if (added.Count > 0) parts.Add("added " + string.Join("; ", added.Select(Short)));
            if (gone.Count > 0) parts.Add("removed " + string.Join("; ", gone.Select(Short)));
            if (parts.Count == 0) parts.Add("reworded");
            list.Add($"{name}: {string.Join(", ", parts)}");
        }
        Text("Title", before.Title, after.Title);
        Text("Description", before.Description, after.Description);
        Text("Intro", before.Intro, after.Intro);
        Count("Questions", WebsiteRules.ReadFaq(before.FaqJson), WebsiteRules.ReadFaq(after.FaqJson), f => f.Q + "\u0001" + f.A);
        Count("Sections", WebsiteRules.ReadSections(before.SectionsJson), WebsiteRules.ReadSections(after.SectionsJson), x => x.Heading + "\u0001" + x.Body);
        Count("Links", WebsiteRules.ReadLinks(before.LinksJson), WebsiteRules.ReadLinks(after.LinksJson), l => l.Text + " " + l.Path);
        Text("Hindi intro", before.IntroHi, after.IntroHi);
        var ab = WebsiteRules.ReadAbout(before.AboutJson); var aa = WebsiteRules.ReadAbout(after.AboutJson);
        if (!ab.About.SequenceEqual(aa.About) || !ab.AlternateNames.SequenceEqual(aa.AlternateNames))
            list.Add($"Topics: {string.Join(", ", ab.About.Concat(ab.AlternateNames).DefaultIfEmpty("(none)"))} → {string.Join(", ", aa.About.Concat(aa.AlternateNames).DefaultIfEmpty("(none)"))}");
        // Readable names: the \u0001 joins only kept question and answer apart for the comparison.
        return list.Select(l => l.Replace("\u0001", " — ")).ToList();
    }
}
