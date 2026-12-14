using System.Text.RegularExpressions;

namespace CMSAPI.Application.Services;

/// <summary>
/// A doctor's listings on other sites (Google Maps, JustDial, Practo, Bing, Lybrate) against what Doctor Dekho shows.
/// Search engines trust a clinic more when its name, address and phone read the same everywhere, so differences are
/// listed in plain words. Nothing is fetched from those sites (their terms do not allow it): the CMS gives a search link,
/// and a person or Claude records what the listing shows.
/// </summary>
public static class ListingRules
{
    public sealed record Directory(string Id, string Name, string Why);

    public static readonly Directory[] Directories =
    {
        new("google", "Google Maps", "Shows in Google's map results and on the Business Profile; the one that matters most."),
        new("justdial", "JustDial", "Where many people in Bihar look up a clinic's number."),
        new("practo", "Practo", "A doctor directory Google ranks high for doctor searches."),
        new("bing", "Bing Places", "Feeds Bing, Copilot and ChatGPT's web search."),
        new("lybrate", "Lybrate", "Another doctor directory that ranks for doctor names."),
    };

    public static bool Valid(string? id) => Directories.Any(d => d.Id == id);

    /// <summary>A link that searches for the doctor on that site (Google limited to that site where the site has no public search).</summary>
    public static string SearchUrl(string directory, string name, string? clinic, string? city)
    {
        var who = string.Join(" ", new[] { name, clinic, city }.Where(x => !string.IsNullOrWhiteSpace(x)));
        string Q(string s) => Uri.EscapeDataString(s);
        return directory switch
        {
            "google" => "https://www.google.com/maps/search/?api=1&query=" + Q(who),
            "bing" => "https://www.bing.com/maps?q=" + Q(who),
            "justdial" => "https://www.google.com/search?q=" + Q($"site:justdial.com {name} {city}".Trim()),
            "practo" => "https://www.google.com/search?q=" + Q($"site:practo.com {name} {city}".Trim()),
            "lybrate" => "https://www.google.com/search?q=" + Q($"site:lybrate.com {name} {city}".Trim()),
            _ => "https://www.google.com/search?q=" + Q(who),
        };
    }

    private static readonly Regex NotWord = new(@"[^\p{L}\p{N}]+", RegexOptions.Compiled);
    private static readonly Regex Pin = new(@"\b(\d{6})\b", RegexOptions.Compiled);
    private static readonly HashSet<string> Titles = new() { "dr", "doctor", "prof", "md", "mbbs", "ms", "mr", "mrs", "smt", "shri" };

    public static List<string> NameWords(string? s) =>
        NotWord.Split((s ?? string.Empty).ToLowerInvariant()).Where(w => w.Length > 0 && !Titles.Contains(w)).ToList();

    /// <summary>The same person or clinic: all the words of the shorter name are in the longer, or most words are shared.</summary>
    public static bool SameName(string? a, string? b)
    {
        var x = NameWords(a); var y = NameWords(b);
        if (x.Count == 0 || y.Count == 0) return true;
        var (small, big) = x.Count <= y.Count ? (x, y) : (y, x);
        if (small.All(big.Contains)) return true;
        var shared = x.Intersect(y).Count();
        return shared >= 2 && shared * 1.0 / x.Union(y).Count() >= 0.6;
    }

    public static string? Phone10(string? s)
    {
        var d = new string((s ?? string.Empty).Where(char.IsDigit).ToArray());
        if (d.StartsWith("0") && d.Length == 11) d = d[1..];
        return d.Length >= 10 ? d[^10..] : null;
    }

    /// <summary>Every phone number written in the text (a listing often shows two).</summary>
    public static List<string> Phones(string? s) =>
        Regex.Matches(s ?? string.Empty, @"[+\d][\d\s\-()]{8,}\d").Select(m => Phone10(m.Value)).Where(p => p != null).Select(p => p!).Distinct().ToList();

    /// <summary>Spellings of a town that mean the same place.</summary>
    private static readonly Dictionary<string, string[]> TownNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["purnea"] = new[] { "purnea", "purnia" }, ["purnia"] = new[] { "purnea", "purnia" },
        ["forbesganj"] = new[] { "forbesganj", "farbisganj", "forbisganj" },
    };

    /// <summary>
    /// What disagrees between Doctor Dekho and the listing, in plain words. Ours: the doctor's name, clinic, address, PIN and
    /// clinic phone from the Doctor Dekho page. Found: as the listing shows them.
    /// </summary>
    public static List<string> Compare(string directoryName, string ourName, string? ourClinic, string? ourAddress, string? ourPincode, string? ourCity, string? ourPhone,
        string? foundName, string? foundPhone, string? foundAddress)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(foundName) && !SameName(foundName, ourName) && !SameName(foundName, ourClinic))
            list.Add($"Name differs: {directoryName} shows \"{foundName.Trim()}\", Doctor Dekho \"{ourName}\"{(ourClinic != null ? $" at {ourClinic}" : "")}.");
        var ours = Phone10(ourPhone);
        var theirs = Phones(foundPhone);
        if (theirs.Count > 0 && ours != null && !theirs.Contains(ours))
            list.Add($"Phone differs: {directoryName} shows {string.Join(", ", theirs)}, Doctor Dekho {ours}.");
        else if (theirs.Count > 0 && ours == null)
            list.Add($"Doctor Dekho shows no clinic phone; {directoryName} shows {string.Join(", ", theirs)}. Confirm it with the clinic before adding it.");
        if (!string.IsNullOrWhiteSpace(foundAddress))
        {
            var ourPin = Pin.Match(ourPincode ?? ourAddress ?? string.Empty);
            var theirPin = Pin.Match(foundAddress);
            if (ourPin.Success && theirPin.Success && ourPin.Groups[1].Value != theirPin.Groups[1].Value)
                list.Add($"PIN code differs: {directoryName} shows {theirPin.Groups[1].Value}, Doctor Dekho {ourPin.Groups[1].Value}.");
            else if (!string.IsNullOrWhiteSpace(ourCity))
            {
                var names = TownNames.TryGetValue(ourCity.Trim(), out var n) ? n : new[] { ourCity.Trim() };
                if (!names.Any(t => foundAddress.Contains(t, StringComparison.OrdinalIgnoreCase)))
                    list.Add($"Town differs: {directoryName}'s address does not name {ourCity}.");
            }
        }
        return list;
    }
}
