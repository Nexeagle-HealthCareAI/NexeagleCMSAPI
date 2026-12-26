using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Marketing → Manage Website, the parts that need no database or network: Doctor Dekho's addresses, coverage of
/// the places served, the fix list and the page check. Doctor Dekho builds its addresses the same way
/// (src/data/patient.ts: cityId, doctorSlug; app/sitemap.ts), so these must stay in step with it.
/// </summary>
public static class WebsiteRules
{
    public static readonly string[] Sites = { "doctordekho", "nexeagle" };

    public static string SiteOrDefault(string? site) =>
        Sites.Contains((site ?? string.Empty).Trim().ToLowerInvariant()) ? site!.Trim().ToLowerInvariant() : "doctordekho";

    public static string DefaultBase(string site) => site == "nexeagle" ? "https://nexeagle.com" : "https://doctordekho.nexeagle.com";

    private static readonly Regex NotSlug = new(@"[^a-z0-9]+", RegexOptions.Compiled);

    /// <summary>As Doctor Dekho: lower case, anything else becomes a hyphen, no hyphen at either end.</summary>
    public static string Slug(string? text) => NotSlug.Replace((text ?? string.Empty).ToLowerInvariant(), "-").Trim('-');

    public static string CityId(string city, string state) => Slug($"{city}-{state}");

    /// <summary>A full address or a path, as /a/b in lower case with no query, fragment or trailing slash.</summary>
    public static string NormalizePath(string? urlOrPath)
    {
        var s = (urlOrPath ?? string.Empty).Trim();
        if (Uri.TryCreate(s, UriKind.Absolute, out var u) && (u.Scheme == "http" || u.Scheme == "https")) s = u.AbsolutePath;
        var cut = s.IndexOfAny(new[] { '?', '#' });
        if (cut >= 0) s = s[..cut];
        s = s.Trim().ToLowerInvariant();
        if (!s.StartsWith('/')) s = "/" + s;
        while (s.Length > 1 && s.EndsWith('/')) s = s[..^1];
        return s;
    }

    private static readonly Regex Loc = new(@"<loc>\s*([^<\s]+)\s*</loc>", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The addresses in a sitemap (or the child sitemaps in a sitemap index).</summary>
    public static List<string> SitemapLocs(string? xml) =>
        Loc.Matches(xml ?? string.Empty).Select(m => WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();

    public static bool IsSitemapIndex(string? xml) => (xml ?? string.Empty).Contains("<sitemapindex", StringComparison.OrdinalIgnoreCase);

    private static string[] Segments(string path) => path.Split('/', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The doctor part of /doctors/dr-x-urology-purnea--id, without the id.</summary>
    public static string? DoctorBase(string path)
    {
        var seg = Segments(path);
        if (seg.Length != 2 || seg[0] != "doctors") return null;
        var at = seg[1].LastIndexOf("--", StringComparison.Ordinal);
        return at < 0 ? seg[1] : seg[1][..at];
    }

    // ── Coverage ────────────────────────────────────────────────────────────

    public class Place
    {
        public string City { get; set; } = string.Empty;
        public string State { get; set; } = string.Empty;
        public string? Area { get; set; }
        public bool Active { get; set; } = true;
        /// <summary>How people search for it (Purnia for Purnea), comma separated.</summary>
        public string? AlsoKnownAs { get; set; }
    }

    public static CoverageDto Coverage(string site, IEnumerable<Place> places, ICollection<string> sitemapPaths,
        IReadOnlyDictionary<string, PageStat> stats, ICollection<string> pagesWithText)
    {
        var sitemap = new HashSet<string>(sitemapPaths.Select(NormalizePath));
        var allPaths = new HashSet<string>(sitemap.Concat(stats.Keys));
        var specialties = sitemap.Select(Segments)
            .Where(s => s.Length >= 2 && s[0] == "specialties")
            .Select(s => s[1]).Distinct()
            .OrderByDescending(s => stats.Where(kv => kv.Key.StartsWith($"/specialties/{s}", StringComparison.Ordinal)).Sum(kv => kv.Value.Impressions))
            .ThenBy(s => s, StringComparer.Ordinal)
            .ToList();
        var doctorBases = allPaths.Select(DoctorBase).Where(b => b != null).Select(b => b!).Distinct().ToList();

        var rows = new List<CoverageRowDto>();
        foreach (var p in places)
        {
            var cityId = CityId(p.City, p.State);
            var areaSlug = string.IsNullOrWhiteSpace(p.Area) ? null : Slug(p.Area);
            var tail = areaSlug == null ? cityId : $"{cityId}/{areaSlug}";
            var row = new CoverageRowDto { City = p.City, State = p.State, Area = p.Area, Path = tail, Served = p.Active };

            foreach (var s in specialties)
            {
                var path = $"/specialties/{s}/{tail}";
                stats.TryGetValue(path, out var st);
                row.Cells.Add(new CoverageCellDto
                {
                    Specialty = s, Path = path, Exists = sitemap.Contains(path), HasPageText = pagesWithText.Contains(path),
                    Impressions = st?.Impressions ?? 0, Clicks = st?.Clicks ?? 0, Position = st?.Position,
                });
            }
            row.Pages = row.Cells.Count(c => c.Exists);
            row.ConditionPages = sitemap.Count(path =>
            {
                var seg = Segments(path);
                return seg.Length >= 3 && seg[0] == "conditions" && seg[2] == cityId && (areaSlug == null ? seg.Length == 3 : seg.Length == 4 && seg[3] == areaSlug);
            });

            var citySlug = Slug(p.City);
            if (areaSlug == null) row.Doctors = doctorBases.Count(b => b.EndsWith("-" + citySlug, StringComparison.Ordinal));

            // Search figures for every page of this place: its speciality and condition pages, and for a town its doctors too.
            var mine = stats.Where(kv =>
            {
                var seg = Segments(kv.Key);
                if (seg.Length >= 3 && (seg[0] == "specialties" || seg[0] == "conditions") && seg[2] == cityId)
                    return areaSlug == null ? true : seg.Length == 4 && seg[3] == areaSlug;
                if (areaSlug == null && DoctorBase(kv.Key) is { } b) return b.EndsWith("-" + citySlug, StringComparison.Ordinal);
                return false;
            }).Select(kv => kv.Value).ToList();
            row.Impressions = mine.Sum(m => m.Impressions);
            row.Clicks = mine.Sum(m => m.Clicks);
            row.Position = WeightedPosition(mine);

            var name = p.Area == null ? p.City : $"{p.Area}, {p.City}";
            if (row.Pages == 0 && row.ConditionPages == 0)
            {
                if (areaSlug == null && (row.Doctors ?? 0) == 0)
                {
                    row.Status = "no-doctors";
                    row.Advice = $"No doctors are listed in {name} yet. Add the town's doctors in Unclaimed doctors; Doctor Dekho makes the pages once a doctor is there.";
                }
                else if (areaSlug == null)
                {
                    row.Status = "no-pages";
                    row.Advice = $"{row.Doctors} doctor pages name {p.City}, but no town pages exist. Check that their address says {p.City}, {p.State}.";
                }
                else
                {
                    row.Status = "no-pages";
                    row.Advice = $"No doctor's address names {p.Area} yet. Add the area to the addresses of doctors who practise there.";
                }
            }
            else if (row.Impressions == 0)
            {
                row.Status = "not-shown";
                row.Advice = "Pages exist but Google has not shown them in 28 days. Link to them from doctor pages and articles, and check they are indexed.";
            }
            else if (row.Position > 10 && row.Impressions >= 20)
            {
                row.Status = "page-two";
                row.Advice = $"Shown {row.Impressions} times at position {row.Position:0.#}: on page two. Add page text (intro and questions) to the busiest pages.";
            }
            else if (row.Impressions >= 50 && row.Clicks == 0)
            {
                row.Status = "low-clicks";
                row.Advice = "On page one but nobody clicks. Rewrite the titles and descriptions so they answer the search.";
            }
            else
            {
                row.Status = "good";
                row.Advice = "Doing well. Keep adding doctors and reviews.";
            }
            rows.Add(row);
        }

        return new CoverageDto { Site = site, Specialties = specialties, Rows = rows, SitemapPages = sitemap.Count };
    }

    public static decimal? WeightedPosition(IEnumerable<PageStat> stats)
    {
        var withPos = stats.Where(s => s.Position != null && s.Impressions > 0).ToList();
        var imp = withPos.Sum(s => s.Impressions);
        return imp == 0 ? null : Math.Round(withPos.Sum(s => s.Position!.Value * s.Impressions) / imp, 1);
    }

    // ── Fix list ────────────────────────────────────────────────────────────

    private static readonly Regex IdInName = new(@"\b[0-9a-f]{8}\b|\b[0-9a-f]{4} [0-9a-f]{4}\b", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool LooksLikeIdName(string name) => IdInName.IsMatch(name);

    private static readonly Regex IdWords = new(@"\s+(?=[0-9a-f]*\d)[0-9a-f]{4,12}(?=\s|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>A topic name made from a page address, without the ID words ("... Purnea  F7445125 Df8b 45D9" → "... Purnea").</summary>
    public static string CleanName(string name) => Regex.Replace(IdWords.Replace(name ?? string.Empty, string.Empty), @"\s{2,}", " ").Trim();

    public static string Pretty(string slugText)
    {
        var words = slugText.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => w.Length <= 2 && w is "dr" ? "Dr" : char.ToUpperInvariant(w[0]) + w[1..]);
        return string.Join(' ', words);
    }

    public static List<FixItemDto> Fixes(ICollection<string> sitemapPaths, IReadOnlyDictionary<string, PageStat> stats,
        IEnumerable<(Guid Id, string Name)> topics, IEnumerable<(string Path, string? By)> drafts, CoverageDto? coverage)
    {
        var list = new List<FixItemDto>();
        var sitemap = new HashSet<string>(sitemapPaths.Select(NormalizePath));
        var all = new HashSet<string>(sitemap.Concat(stats.Keys));

        foreach (var d in drafts)
            list.Add(new FixItemDto
            {
                Kind = "draft-waiting", Priority = 1, Path = d.Path,
                Title = $"Page text waiting to go live: {d.Path}",
                Detail = d.By == null ? "A draft is saved beside the live text." : $"Drafted by {d.By}.",
                Action = "Read it in Page text, then apply or discard it.",
            });

        foreach (var g in all.Select(p => (Path: p, Base: DoctorBase(p))).Where(x => x.Base != null).GroupBy(x => x.Base!).Where(g => g.Count() > 1))
        {
            var paths = g.Select(x => x.Path).OrderByDescending(p => stats.TryGetValue(p, out var s) ? s.Impressions : 0).ToList();
            // Doctor Dekho moved doctors from "name--id" to clean addresses and sends the old one on for good (308). When the
            // sitemap lists one of them and the others are old "--id" addresses, Google is only carrying the ranking over.
            if (sitemap.Count > 0 && paths.Count(sitemap.Contains) == 1 && paths.Where(p => !sitemap.Contains(p)).All(p => p.Contains("--"))) continue;
            var imp = paths.Sum(p => stats.TryGetValue(p, out var s) ? s.Impressions : 0);
            list.Add(new FixItemDto
            {
                Kind = "duplicate-doctor", Priority = 1, Path = paths[0], OtherPath = paths[1], Impressions = imp,
                Title = $"Two pages for {Pretty(g.Key)}",
                Detail = $"Google sees {paths.Count} addresses for the same doctor and splits the ranking between them: {string.Join(" and ", paths)}.",
                Action = "In Unclaimed doctors, link the listing to the doctor's hospital profile, so the older address sends people and Google to one page.",
            });
        }

        foreach (var (path, s) in stats)
        {
            if (s.Position is null) continue;
            if (s.Position > 10 && s.Position <= 30 && s.Impressions >= 30)
                list.Add(new FixItemDto
                {
                    Kind = "page-two", Priority = 2, Path = path, Impressions = s.Impressions, Position = s.Position,
                    Title = $"On page two: {path}",
                    Detail = $"Shown {s.Impressions} times in 28 days at position {s.Position:0.#}, with {s.Clicks} clicks.",
                    Action = "Write page text for it: a title with the search phrase and the town, an intro and the questions people ask.",
                });
            else if (s.Position <= 10 && s.Impressions >= 30 && s.Clicks == 0)
                list.Add(new FixItemDto
                {
                    Kind = "low-clicks", Priority = 2, Path = path, Impressions = s.Impressions, Position = s.Position,
                    Title = $"Shown but not clicked: {path}",
                    Detail = $"Shown {s.Impressions} times at position {s.Position:0.#} with no clicks.",
                    Action = "Rewrite the title and description so they answer the search and name the town.",
                });
        }

        foreach (var t in topics.Where(t => LooksLikeIdName(t.Name)))
            list.Add(new FixItemDto
            {
                Kind = "topic-name", Priority = 3,
                Title = $"Topic named from its page address: {t.Name}",
                Detail = "The name carries the page's ID, which makes Keywords and the content plan hard to read.",
                Action = "Rename the topic in Keywords → Topics.",
            });

        if (coverage != null)
            foreach (var r in coverage.Rows.Where(r => r.Served && r.Area == null && r.Status == "no-doctors"))
                list.Add(new FixItemDto
                {
                    Kind = "no-doctors", Priority = 3, Path = r.Path,
                    Title = $"No doctors listed in {r.City}", Detail = r.Advice,
                    Action = "Add the town's doctors in Unclaimed doctors.",
                });

        return list.OrderBy(f => f.Priority).ThenBy(f => f.Kind == "draft-waiting" ? 0 : 1).ThenByDescending(f => f.Impressions).Take(100).ToList();
    }


    // ── Names people read, and suggested page text ─────────────────────────

    private static readonly Dictionary<string, (string One, string Many)> SpecialtyNames = new()
    {
        ["urology"] = ("urologist", "urologists"), ["neurology"] = ("neurologist", "neurologists"),
        ["pediatrics"] = ("child specialist", "child specialists"), ["orthopedics"] = ("orthopaedic doctor", "orthopaedic doctors"),
        ["gynecology"] = ("gynaecologist", "gynaecologists"), ["cardiology"] = ("heart specialist", "heart specialists"),
        ["dermatology"] = ("skin specialist", "skin specialists"), ["ent"] = ("ENT doctor", "ENT doctors"),
        ["general"] = ("general physician", "general physicians"), ["dentistry"] = ("dentist", "dentists"),
        ["pulmonology"] = ("chest specialist", "chest specialists"), ["nephrology"] = ("kidney specialist", "kidney specialists"),
        ["endocrinology"] = ("diabetes and thyroid specialist", "diabetes and thyroid specialists"), ["psychiatry"] = ("psychiatrist", "psychiatrists"),
        ["gastroenterology"] = ("gastroenterologist", "gastroenterologists"), ["ophthalmology"] = ("eye specialist", "eye specialists"),
        ["oncology"] = ("cancer specialist", "cancer specialists"), ["anesthesiology"] = ("anaesthetist", "anaesthetists"),
        ["general-surgery"] = ("general surgeon", "general surgeons"), ["physiotherapy"] = ("physiotherapist", "physiotherapists"),
    };

    private static readonly HashSet<string> SpecialtyWords = new(StringComparer.Ordinal)
    {
        "urology", "urologist", "neurology", "neurologist", "orthopedics", "orthopaedics", "orthopedic", "pediatrics", "paediatrician", "pediatrician",
        "child", "gynecology", "gynaecologist", "gynecologist", "obstetrician", "cardiology", "cardiologist", "dermatology", "dermatologist", "ent",
        "general", "dentistry", "dentist", "pulmonology", "nephrology", "endocrinology", "psychiatry", "gastroenterology", "ophthalmology",
        "oncology", "anesthesiology", "anaesthesiology", "critical", "surgery", "surgeon", "physician", "physiotherapy", "radiology", "pathology",
    };

    public static string Cap(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    public static (string One, string Many) Specialty(string slug) =>
        SpecialtyNames.TryGetValue(slug, out var n) ? n : ($"{Pretty(slug).ToLowerInvariant()} doctor", $"{Pretty(slug).ToLowerInvariant()} doctors");

    private static Place? TownFor(string cityId, IEnumerable<Place> places) =>
        places.FirstOrDefault(p => p.Area == null && CityId(p.City, p.State) == cityId);

    /// <summary>The name people search for a town: its first "also known as" (Purnia), else its own name.</summary>
    public static string SearchName(Place p) =>
        (p.AlsoKnownAs ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? p.City;

    /// <summary>"Purnia" for purnea-bihar, and "Line Bazar, Purnia" with an area; an unknown town is spelled from its address.</summary>
    public static string PlaceName(string cityId, string? areaSlug, IEnumerable<Place> places)
    {
        var list = places.ToList();
        var town = TownFor(cityId, list);
        var townName = town != null ? SearchName(town) : Pretty(Regex.Replace(cityId, "-[a-z]+(-[a-z]+)?$", string.Empty));
        if (areaSlug == null) return townName;
        var area = list.FirstOrDefault(p => p.Area != null && town != null && p.City == town.City && Slug(p.Area) == areaSlug);
        return $"{area?.Area ?? Pretty(areaSlug)}, {townName}";
    }

    /// <summary>A page as people would name it: "Urologists in Purnia", "Dr Md Taquedis Noori · Urology · Purnia".</summary>
    public static string Label(string path, IEnumerable<Place> places)
    {
        var list = places.ToList();
        var seg = Segments(NormalizePath(path));
        if (seg.Length == 0) return "Home page";
        // Doctor Dekho's Hindi pages (/hi/...) mirror the English ones; the CMS does not write their text on its own.
        if (seg[0] == "hi") return "Hindi · " + (seg.Length == 1 ? "Home page" : Label("/" + string.Join('/', seg[1..]), list));
        switch (seg[0])
        {
            case "specialties" when seg.Length == 2: return $"{Cap(Specialty(seg[1]).Many)} (every town)";
            case "specialties" when seg.Length >= 3: return $"{Cap(Specialty(seg[1]).Many)} in {PlaceName(seg[2], seg.Length > 3 ? seg[3] : null, list)}";
            case "conditions" when seg.Length >= 3: return $"{Pretty(seg[1])} in {PlaceName(seg[2], seg.Length > 3 ? seg[3] : null, list)}";
            case "hospitals" when seg.Length == 2: return Pretty(seg[1]);
            case "health" when seg.Length >= 3: return $"Article: {Pretty(seg[^1])}";
            case "doctors" when seg.Length == 2: return DoctorLabel(seg[1], list);
            default: return "/" + string.Join('/', seg);
        }
    }

    private static (string Name, string? Specialty, string? Town) DoctorParts(string slugText, IEnumerable<Place> places)
    {
        var baseSlug = DoctorBase("/doctors/" + slugText) ?? slugText;
        var words = baseSlug.Split('-', StringSplitOptions.RemoveEmptyEntries).ToList();
        string? town = null;
        foreach (var p in places.Where(p => p.Area == null))
        {
            var cs = Slug(p.City).Split('-');
            if (words.Count > cs.Length && words.TakeLast(cs.Length).SequenceEqual(cs)) { town = SearchName(p); words.RemoveRange(words.Count - cs.Length, cs.Length); break; }
        }
        var at = words.FindIndex(1, w => SpecialtyWords.Contains(w));
        if (at < 0) return (Pretty(string.Join('-', words)), null, town);
        return (Pretty(string.Join('-', words.Take(at))), Pretty(string.Join('-', words.Skip(at))), town);
    }

    private static string DoctorLabel(string slugText, IEnumerable<Place> places)
    {
        var (name, spec, town) = DoctorParts(slugText, places);
        return string.Join(" · ", new[] { name, spec, town }.Where(x => !string.IsNullOrEmpty(x)));
    }

    private static string Fit(int max, params string[] options) =>
        options.FirstOrDefault(o => o.Length <= max) ?? options[^1][..Math.Min(max, options[^1].Length)].TrimEnd();

    /// <summary>
    /// Page text the CMS suggests for a speciality, condition or doctor page, from the searches that showed it and the name
    /// people use for the town. Plain and careful: no claims about a named doctor, no fees or numbers. Null for other pages.
    /// A person reads it and applies it; it is never put live by itself.
    /// </summary>
    public static PageTextSave? Suggest(string site, string path, IEnumerable<Place> places, IReadOnlyList<(string Text, long Impressions)> searches, PageStat? stat)
    {
        var list = places.ToList();
        var norm = NormalizePath(path);
        var seg = Segments(norm);
        var top = searches.OrderByDescending(x => x.Impressions).Select(x => x.Text).Where(t => !string.IsNullOrWhiteSpace(t)).Distinct().Take(4).ToList();
        var note = top.Count == 0 ? "Suggested by the CMS from the page's town and speciality."
            : $"Suggested by the CMS for the searches that show this page: {string.Join(", ", top)}" +
              (stat?.Position != null ? $" (position {stat.Position:0.#}, {stat.Impressions} showings in 28 days)." : ".");
        var nearMe = top.Any(t => t.Contains("near me", StringComparison.OrdinalIgnoreCase));

        if (seg.Length >= 3 && (seg[0] == "specialties" || seg[0] == "conditions"))
        {
            var place = PlaceName(seg[2], seg.Length > 3 ? seg[3] : null, list);
            var town = PlaceName(seg[2], null, list);
            var markets = seg.Length == 3
                ? list.Where(p => p.Area != null && p.Active && TownFor(seg[2], list) is { } t && p.City == t.City).Select(p => p.Area!).Take(4).ToList()
                : new List<string>();
            var around = markets.Count > 0 ? $", including {string.Join(", ", markets)}" : string.Empty;
            if (seg[0] == "specialties")
            {
                var (one, many) = Specialty(seg[1]);
                var faq = new List<FaqItem>
                {
                    new() { Q = $"How do I book a {one} in {place}?", A = $"Open a doctor from the list, choose a time that suits you and confirm it online. Each profile shows the clinic address in {town}." },
                    new() { Q = $"What are the OPD timings and fees of {many} in {place}?", A = "Each doctor's profile shows their clinic, OPD days and consultation fee. Timings can change, so check the profile before you travel." },
                };
                if (nearMe) faq.Insert(0, new() { Q = $"How do I find a {one} near me in {town}?", A = $"The list shows {many} practising in {place}{around}. Open a profile to see the clinic address and get directions." });
                return new PageTextSave
                {
                    Site = site, Path = norm, MainKeyword = top.FirstOrDefault() ?? $"{one} in {town}".ToLowerInvariant(), Note = note,
                    Title = Fit(60, $"{Cap(many)} in {place}: Timings, Fees and Booking", $"{Cap(many)} in {place}: Book a Visit", $"{Cap(many)} in {place}"),
                    Description = Fit(160,
                        $"Find {many} in {place}{around}. See each doctor's clinic, OPD timings and fee, and book a visit on Doctor Dekho.",
                        $"Find {many} in {place}. See each doctor's clinic, OPD timings and fee, and book a visit on Doctor Dekho.",
                        $"Find {many} in {place} and book a visit on Doctor Dekho."),
                    Intro = $"Looking for a {one} in {place}? Doctor Dekho lists {many} practising in {place}{around}, with their clinic address, OPD days and fee. Compare them and book a visit online; no app or login is needed.",
                    Faq = faq,
                };
            }
            var cond = Pretty(seg[1]);
            return new PageTextSave
            {
                Site = site, Path = norm, MainKeyword = top.FirstOrDefault() ?? $"{cond} treatment in {town}".ToLowerInvariant(), Note = note,
                Title = Fit(60, $"{cond} Treatment in {place}: Doctors and Booking", $"{cond} Doctors in {place}", $"{cond} in {place}"),
                Description = Fit(160,
                    $"Doctors in {place} who treat {cond.ToLowerInvariant()}. See each doctor's clinic, OPD timings and fee, and book a visit on Doctor Dekho.",
                    $"Doctors in {place} for {cond.ToLowerInvariant()}. Book a visit on Doctor Dekho."),
                Intro = $"These doctors in {place}{around} see patients with {cond.ToLowerInvariant()}. Open a profile to see the clinic, OPD days and fee, and book a visit online.",
                Faq = new List<FaqItem>
                {
                    new() { Q = $"Which doctor should I see for {cond.ToLowerInvariant()} in {town}?", A = "Start with a doctor from this list. Each profile shows their speciality, qualifications and clinic, so you can pick the one closest to you." },
                    new() { Q = "How do I book a visit?", A = "Open a doctor, choose a time that suits you and confirm it online." },
                },
            };
        }

        if (seg.Length == 2 && seg[0] == "doctors")
        {
            var (name, spec, town) = DoctorParts(seg[1], list);
            if (string.IsNullOrWhiteSpace(name)) return null;
            var where = town != null ? $" in {town}" : string.Empty;
            var what = spec != null ? $", {spec}" : string.Empty;
            return new PageTextSave
            {
                Site = site, Path = norm, MainKeyword = top.FirstOrDefault() ?? $"{name}{where}".ToLowerInvariant(), Note = note,
                Title = Fit(60, $"{name}{what}{where}: OPD Timings and Booking", $"{name}{what}{where}", $"{name}{where}", name),
                Description = Fit(160,
                    $"{name}{what}{where}. See the clinic address, OPD days and fee, and book a visit on Doctor Dekho.",
                    $"{name}{where}: clinic, OPD days and booking on Doctor Dekho."),
            };
        }
        return null;
    }

    // ── Page check ──────────────────────────────────────────────────────────

    private static readonly Regex TitleTag = new(@"<title[^>]*>(.*?)</title>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MetaTag = new(@"<meta\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LinkTag = new(@"<link\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Attr = new(@"([a-zA-Z:-]+)\s*=\s*(?:""([^""]*)""|'([^']*)')", RegexOptions.Compiled);
    private static readonly Regex Heading = new(@"<h([12])\b[^>]*>(.*?)</h\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LdJson = new(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Anchor = new(@"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Hidden = new(@"<(script|style|noscript|svg|template)\b.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);

    private static Dictionary<string, string> Attrs(string tag) =>
        Attr.Matches(tag).GroupBy(m => m.Groups[1].Value.ToLowerInvariant())
            .ToDictionary(g => g.Key, g => WebUtility.HtmlDecode(g.First().Groups[2].Success && g.First().Groups[2].Length > 0 ? g.First().Groups[2].Value : g.First().Groups[3].Value));

    private static string Text(string html) => Space.Replace(WebUtility.HtmlDecode(Tag.Replace(html, " ")), " ").Trim();

    private static void SchemaTypes(JsonElement e, List<string> into)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var prop in e.EnumerateObject())
                {
                    if (prop.Name == "@type")
                    {
                        if (prop.Value.ValueKind == JsonValueKind.String) into.Add(prop.Value.GetString()!);
                        else if (prop.Value.ValueKind == JsonValueKind.Array) into.AddRange(prop.Value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!));
                    }
                    else SchemaTypes(prop.Value, into);
                }
                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray()) SchemaTypes(item, into);
                break;
        }
    }

    public static PageCheckDto CheckHtml(string url, int status, string html, long ms, string? keyword)
    {
        html ??= string.Empty;
        var r = new PageCheckDto { Url = url, Status = status, Milliseconds = ms, Bytes = System.Text.Encoding.UTF8.GetByteCount(html) };
        var tm = TitleTag.Match(html);
        r.Title = tm.Success ? Text(tm.Groups[1].Value) : null;
        foreach (Match m in MetaTag.Matches(html))
        {
            var a = Attrs(m.Value);
            var name = a.TryGetValue("name", out var n) ? n.ToLowerInvariant() : a.TryGetValue("property", out var pr) ? pr.ToLowerInvariant() : string.Empty;
            if (name == "description" && r.Description == null) r.Description = a.GetValueOrDefault("content");
            if (name == "robots" && (a.GetValueOrDefault("content") ?? string.Empty).Contains("noindex", StringComparison.OrdinalIgnoreCase)) r.NoIndex = true;
        }
        foreach (Match m in LinkTag.Matches(html))
        {
            var a = Attrs(m.Value);
            if ((a.GetValueOrDefault("rel") ?? string.Empty).Equals("canonical", StringComparison.OrdinalIgnoreCase)) { r.Canonical = a.GetValueOrDefault("href"); break; }
        }
        r.Headings = Heading.Matches(html).Select(m => $"H{m.Groups[1].Value}: {Text(m.Groups[2].Value)}").Take(20).ToList();
        foreach (Match m in LdJson.Matches(html))
        {
            try { using var doc = JsonDocument.Parse(m.Groups[1].Value); SchemaTypes(doc.RootElement, r.SchemaTypes); } catch (JsonException) { }
        }
        r.SchemaTypes = r.SchemaTypes.Distinct().ToList();
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : string.Empty;
        r.InternalLinks = Anchor.Matches(html).Select(m => m.Groups[1].Value)
            .Count(h => h.StartsWith('/') && !h.StartsWith("//") || (Uri.TryCreate(h, UriKind.Absolute, out var hu) && hu.Host == host));
        var words = Text(Hidden.Replace(html, " "));
        r.Words = words.Length == 0 ? 0 : words.Split(' ').Length;

        var kw = (keyword ?? string.Empty).Trim().ToLowerInvariant();
        var h1 = r.Headings.Count(h => h.StartsWith("H1:", StringComparison.Ordinal));
        void Add(string name, bool pass, string advice) => r.Checks.Add(new PageCheckItem { Name = name, Pass = pass, Advice = advice });
        var tl = r.Title?.Length ?? 0;
        var dl = r.Description?.Length ?? 0;

        Add("Page answers", status == 200, status == 200 ? "The page answers normally." : $"The page answered {status}. Google drops pages that do not answer 200.");
        Add("Indexable", !r.NoIndex, r.NoIndex ? "The page tells Google not to index it (noindex)." : "Google is allowed to index it.");
        Add("Title length", tl is >= 30 and <= 60, $"The title is {tl} characters. 30 to 60 shows in full on Google.");
        Add("Description length", dl is >= 120 and <= 160, dl == 0 ? "There is no description; Google will pick text from the page." : $"The description is {dl} characters. 120 to 160 is what Google shows.");
        if (kw.Length > 0)
        {
            Add("Keyword in the title", (r.Title ?? string.Empty).ToLowerInvariant().Contains(kw), $"Use \"{keyword}\" in the title.");
            Add("Keyword in the description", (r.Description ?? string.Empty).ToLowerInvariant().Contains(kw), $"Use \"{keyword}\" in the description.");
        }
        Add("One main heading", h1 == 1, h1 == 1 ? "One H1 heading." : $"{h1} H1 headings. A page should have exactly one.");
        var canonicalOk = r.Canonical != null && NormalizePath(r.Canonical) == NormalizePath(url);
        Add("Canonical address", canonicalOk, r.Canonical == null ? "No canonical address; add one so Google knows the main version." : canonicalOk ? "The canonical address is this page." : $"The canonical points elsewhere ({r.Canonical}), so Google will rank that page instead.");
        Add("Structured data", r.SchemaTypes.Count > 0, r.SchemaTypes.Count > 0 ? $"Found: {string.Join(", ", r.SchemaTypes)}." : "No structured data. Doctor, hospital and list pages should describe themselves (Physician, MedicalClinic, ItemList, FAQPage).");
        Add("Enough text", r.Words >= 300, $"About {r.Words} words. Local pages rank better with a short intro and answers to common questions (300 or more words).");
        Add("Links to other pages", r.InternalLinks >= 5, $"{r.InternalLinks} links to other pages on the site.");
        Add("Loads quickly", ms > 0 && ms < 2500, $"The server answered in {ms} ms. Under 2.5 seconds keeps people on a phone.");
        r.Passed = r.Checks.Count(c => c.Pass);
        return r;
    }

    // ── Page text ───────────────────────────────────────────────────────────

    public static List<FaqItem> ReadFaq(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new List<FaqItem>();
        try
        {
            return (JsonSerializer.Deserialize<List<FaqItem>>(json, new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? new List<FaqItem>())
                .Where(f => !string.IsNullOrWhiteSpace(f.Q) && !string.IsNullOrWhiteSpace(f.A)).ToList();
        }
        catch (JsonException) { return new List<FaqItem>(); }
    }

    public static string? WriteFaq(List<FaqItem>? faq)
    {
        var clean = (faq ?? new List<FaqItem>())
            .Select(f => new FaqItem { Q = (f.Q ?? string.Empty).Trim(), A = (f.A ?? string.Empty).Trim() })
            .Where(f => f.Q.Length > 0 && f.A.Length > 0).Take(12).ToList();
        return clean.Count == 0 ? null : JsonSerializer.Serialize(clean, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    }

    // ── Script 65 slots: sections, links, Hindi intro, structured-data extras ─────────────

    /// <summary>The page whose intro holds the team's own lines for the site's llms.txt.</summary>
    public const string LlmsPath = "/llms.txt";
    public const int MaxSections = 4, MaxLinks = 8, MaxAbout = 6;
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private static readonly Regex Devanagari = new(@"[\u0900-\u097F]", RegexOptions.Compiled);

    private static string Tidy(string? s) => Regex.Replace((s ?? string.Empty).Replace("\r", ""), @"[ \t]+", " ").Trim();

    public static List<PageSection> ReadSections(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return (JsonSerializer.Deserialize<List<PageSection>>(json, Web) ?? new()).Where(x => x.Heading.Length > 0 && x.Body.Length > 0).ToList(); }
        catch (JsonException) { return new(); }
    }

    public static string? WriteSections(List<PageSection>? list)
    {
        var clean = (list ?? new()).Select(x => new PageSection { Heading = Tidy(x.Heading), Body = Tidy(x.Body) })
            .Where(x => x.Heading.Length > 0 && x.Body.Length > 0).Take(MaxSections).ToList();
        return clean.Count == 0 ? null : JsonSerializer.Serialize(clean, Web);
    }

    public static List<PageLink> ReadLinks(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return (JsonSerializer.Deserialize<List<PageLink>>(json, Web) ?? new()).Where(x => x.Text.Length > 0 && LinkPathOk(x.Path)).ToList(); }
        catch (JsonException) { return new(); }
    }

    public static string? WriteLinks(List<PageLink>? list)
    {
        // Checked before normalising: NormalizePath would turn https://elsewhere.com into "/".
        var clean = (list ?? new()).Where(x => LinkPathOk(x.Path?.Trim())).Select(x => new PageLink { Text = Tidy(x.Text), Path = NormalizePath(x.Path) })
            .Where(x => x.Text.Length > 0 && LinkPathOk(x.Path)).GroupBy(x => x.Path).Select(g => g.First()).Take(MaxLinks).ToList();
        return clean.Count == 0 ? null : JsonSerializer.Serialize(clean, Web);
    }

    /// <summary>Only a page of the same site: /something, no scheme, no //, no spaces.</summary>
    public static bool LinkPathOk(string? path) =>
        path != null && path.StartsWith('/') && !path.StartsWith("//") && path.Length <= 300 && !path.Contains(' ') && !path.Contains(':') && !path.Contains('\\');

    public static PageAbout ReadAbout(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new();
        try { return JsonSerializer.Deserialize<PageAbout>(json, Web) ?? new(); }
        catch (JsonException) { return new(); }
    }

    public static string? WriteAbout(PageAbout? a)
    {
        static List<string> Clean(List<string>? l) => (l ?? new()).Select(Tidy).Where(x => x.Length > 0 && x.Length <= 80).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaxAbout).ToList();
        var clean = new PageAbout { About = Clean(a?.About), AlternateNames = Clean(a?.AlternateNames) };
        return clean.About.Count == 0 && clean.AlternateNames.Count == 0 ? null : JsonSerializer.Serialize(clean, Web);
    }

    /// <summary>All the words a draft would put on the page, for the content check.</summary>
    public static string AllText(string? title, string? description, string? intro, IEnumerable<FaqItem> faq, IEnumerable<PageSection> sections,
        IEnumerable<PageLink> links, string? introHi, PageAbout about) =>
        string.Join("\n", new[] { title, description, intro, introHi }.Where(t => !string.IsNullOrWhiteSpace(t))
            .Concat(faq.SelectMany(f => new[] { f.Q, f.A })).Concat(sections.SelectMany(x => new[] { x.Heading, x.Body }))
            .Concat(links.Select(l => l.Text)).Concat(about.About).Concat(about.AlternateNames)!);

    /// <summary>Problems that stop a draft being saved, or null.</summary>
    public static string? DraftProblem(PageTextSave s)
    {
        if (string.IsNullOrWhiteSpace(s.Path)) return "Say which page (its address, e.g. /specialties/urology/purnea-bihar).";
        var path = NormalizePath(s.Path);
        if (path == LlmsPath)
        {
            if (!string.IsNullOrWhiteSpace(s.Title) || !string.IsNullOrWhiteSpace(s.Description) || (s.Faq?.Count ?? 0) > 0 || (s.Sections?.Count ?? 0) > 0
                || (s.Links?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(s.IntroHi) || (s.About?.About.Count ?? 0) + (s.About?.AlternateNames.Count ?? 0) > 0)
                return "For /llms.txt, write only the intro: the lines added to the site's llms.txt, one fact per line.";
            var lines = (s.Intro ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Length == 0) return "Give the lines to add to llms.txt.";
            if (lines.Length > 40) return "Up to 40 lines for llms.txt.";
            if (lines.Any(l => l.Length > 400)) return "Each llms.txt line is at most 400 characters.";
            if (lines.Any(l => l.StartsWith('#'))) return "Lines for llms.txt are facts, not headings: leave out #.";
            return null;
        }
        if ((s.Title?.Trim().Length ?? 0) > 200) return "The title is too long (200 characters at most; 60 shows on Google).";
        if ((s.Description?.Trim().Length ?? 0) > 400) return "The description is too long (400 characters at most; 160 shows on Google).";
        if ((s.Intro?.Trim().Length ?? 0) > 4000) return "The intro is too long (4,000 characters at most).";
        if ((s.Faq?.Count ?? 0) > 12) return "Up to 12 questions.";
        if ((s.Sections?.Count ?? 0) > MaxSections) return $"Up to {MaxSections} sections.";
        if (s.Sections?.Any(x => Tidy(x.Heading).Length > 100) == true) return "A section heading is at most 100 characters.";
        if (s.Sections?.Any(x => Tidy(x.Body).Length > 2500) == true) return "A section is at most 2,500 characters.";
        if (s.Sections?.Any(x => (Tidy(x.Heading).Length == 0) != (Tidy(x.Body).Length == 0)) == true) return "Each section needs both a heading and its text.";
        if ((s.Links?.Count ?? 0) > MaxLinks) return $"Up to {MaxLinks} links.";
        if (s.Links?.FirstOrDefault(l => !LinkPathOk(l.Path?.Trim())) is { } bad)
            return $"\"{bad.Path}\" is not a page of this site: links go to an address on the same site, starting with / (e.g. /specialties/urology/purnea-bihar).";
        if (s.Links?.Any(l => Tidy(l.Text).Length is 0 or > 80) == true) return "Each link needs its words, up to 80 characters.";
        if (!string.IsNullOrWhiteSpace(s.IntroHi))
        {
            if (s.IntroHi.Trim().Length > 1500) return "The Hindi intro is at most 1,500 characters.";
            if (!Devanagari.IsMatch(s.IntroHi)) return "The Hindi intro is written in Devanagari (हिंदी).";
        }
        if ((s.About?.About.Count ?? 0) > MaxAbout || (s.About?.AlternateNames.Count ?? 0) > MaxAbout) return $"Up to {MaxAbout} topics and {MaxAbout} other names.";
        var hasNew = (s.Sections?.Count ?? 0) > 0 || (s.Links?.Count ?? 0) > 0 || !string.IsNullOrWhiteSpace(s.IntroHi) || (s.About?.About.Count ?? 0) + (s.About?.AlternateNames.Count ?? 0) > 0;
        if (new[] { s.Title, s.Description, s.Intro }.All(string.IsNullOrWhiteSpace) && (s.Faq == null || s.Faq.Count == 0) && !hasNew)
            return "Nothing to save: give a title, description, intro, questions, sections, links, a Hindi intro or topics.";
        var all = new[] { s.Title, s.Description, s.Intro, s.IntroHi }.Concat((s.Faq ?? new()).SelectMany(f => new[] { f.Q, f.A }))
            .Concat((s.Sections ?? new()).SelectMany(x => new[] { x.Heading, x.Body })).Concat((s.Links ?? new()).Select(l => l.Text));
        if (all.Any(t => t != null && Regex.IsMatch(t, @"<\s*(script|iframe|style)\b", RegexOptions.IgnoreCase)))
            return "Page text is plain text; scripts and frames are not allowed.";
        return null;
    }
}
