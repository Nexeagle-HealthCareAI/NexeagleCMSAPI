using System.Globalization;
using System.Net;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// The SEO monitor's rules, kept apart from the database so they can be tested: rank moves per town from Search Console,
/// what a page read tells us (structured data problems, links, a text fingerprint), orphans, broken links and near-copies,
/// uptime, Core Web Vitals, which AI crawlers robots.txt lets in, AI referral sources, the weekly report and the ranked
/// to-do list. Nothing here is a blended "SEO score": each item says what it is and why it matters.
/// </summary>
public static class SeoRules
{
    // ── Rank tracking ───────────────────────────────────────────────────────

    /// <summary>The town a search belongs to: the town named in it, else the town in the page address it showed.</summary>
    public static string? TownOf(string? city, string? page, IReadOnlyDictionary<string, string> cityIds)
    {
        if (!string.IsNullOrWhiteSpace(city)) return city;
        var path = WebsiteRules.NormalizePath(page);
        foreach (var seg in path.Split('/', StringSplitOptions.RemoveEmptyEntries))
            if (cityIds.TryGetValue(seg, out var town)) return town;
        return null;
    }

    private sealed class Week
    {
        public long Imp, Clicks;
        public decimal PosW;
        public long PosImp;
        public string? Page;
        public long PageImp;
        public decimal? Pos => PosImp == 0 ? null : Math.Round(PosW / PosImp, 1);
    }

    /// <summary>
    /// The last 7 days of Search Console figures against the 7 before, per search and per town. A drop needs at least 10
    /// showings the week before; "fell off page one" is from 1–10 to past 10, "dropped" is 3 or more places worse from the
    /// first two pages, "vanished" is showings down by 70% or more from 30 or more.
    /// </summary>
    public static RanksDto Ranks(string site, IReadOnlyList<RankRow> rows, IReadOnlyDictionary<string, string> cityIds)
    {
        var dto = new RanksDto { Site = site };
        if (rows.Count == 0) { dto.Problem = "No Search Console figures yet. Keywords reads them every day once Google → Setup has a Search Console site."; return dto; }
        var last = rows.Max(r => r.Day);
        dto.To = last; dto.From = last.AddDays(-6); dto.PreviousTo = last.AddDays(-7); dto.PreviousFrom = last.AddDays(-13);

        var now = new Dictionary<string, Week>();
        var before = new Dictionary<string, Week>();
        var town = new Dictionary<string, string?>();
        foreach (var r in rows.Where(r => r.Day >= dto.PreviousFrom))
        {
            var w = r.Day >= dto.From ? now : before;
            if (!w.TryGetValue(r.Query, out var x)) w[r.Query] = x = new Week();
            x.Imp += r.Impressions; x.Clicks += r.Clicks;
            if (r.Position != null) { x.PosW += r.Position.Value * r.Impressions; x.PosImp += r.Impressions; }
            if (r.Page != null && r.Impressions >= x.PageImp) { x.Page = r.Page; x.PageImp = r.Impressions; }
            if (!town.ContainsKey(r.Query) || town[r.Query] == null) town[r.Query] = TownOf(r.City, r.Page, cityIds);
        }

        foreach (var q in now.Keys.Union(before.Keys))
        {
            now.TryGetValue(q, out var n);
            before.TryGetValue(q, out var b);
            var move = new RankMoveDto
            {
                Query = q, Town = town.GetValueOrDefault(q), Page = n?.Page ?? b?.Page, Position = n?.Pos, PreviousPosition = b?.Pos,
                Impressions = n?.Imp ?? 0, PreviousImpressions = b?.Imp ?? 0,
            };
            move.Page = move.Page == null ? null : WebsiteRules.NormalizePath(move.Page);
            if (b != null && b.Imp >= 10 && b.Pos != null)
            {
                if (b.Imp >= 30 && move.Impressions <= b.Imp * 0.3m)
                { move.Kind = "vanished"; move.Priority = b.Pos <= 10 ? 1 : 2; move.Plain = $"Shown {move.Impressions} times this week against {b.Imp} the week before."; }
                else if (b.Pos <= 10 && n?.Pos > 10)
                { move.Kind = "fell-off-page-one"; move.Priority = 1; move.Plain = $"Fell off Google's first page: from {Fmt(b.Pos)} to {Fmt(n.Pos)}."; }
                else if (b.Pos <= 20 && n?.Pos != null && n.Pos - b.Pos >= 3)
                { move.Kind = "dropped"; move.Priority = 2; move.Plain = $"Dropped from {Fmt(b.Pos)} to {Fmt(n.Pos)}."; }
                if (move.Kind.Length > 0) { dto.Drops.Add(move); continue; }
            }
            if (n != null && n.Imp >= 5 && n.Pos != null)
            {
                if (n.Pos <= 10 && (b?.Pos == null || b.Pos > 10) && b != null)
                { move.Kind = "page-one"; move.Plain = $"Reached Google's first page: from {Fmt(b.Pos)} to {Fmt(n.Pos)}."; dto.Gains.Add(move); }
                else if (b?.Pos != null && n.Imp >= 10 && b.Pos - n.Pos >= 3)
                { move.Kind = "climbed"; move.Plain = $"Climbed from {Fmt(b.Pos)} to {Fmt(n.Pos)}."; dto.Gains.Add(move); }
            }
        }
        dto.Drops = dto.Drops.OrderBy(d => d.Priority).ThenByDescending(d => d.PreviousImpressions).ToList();
        dto.Gains = dto.Gains.OrderByDescending(g => g.Impressions).ToList();

        var towns = town.Where(t => t.Value != null).GroupBy(t => t.Value!);
        foreach (var g in towns)
        {
            var qs = g.Select(t => t.Key).ToList();
            var ns = qs.Select(q => now.GetValueOrDefault(q)).Where(x => x != null).Select(x => x!).ToList();
            var bs = qs.Select(q => before.GetValueOrDefault(q)).Where(x => x != null).Select(x => x!).ToList();
            static decimal? Avg(List<Week> ws) { var imp = ws.Sum(w => w.PosImp); return imp == 0 ? null : Math.Round(ws.Sum(w => w.PosW) / imp, 1); }
            dto.Towns.Add(new TownRankDto
            {
                Town = g.Key, Searches = qs.Count, Impressions = ns.Sum(w => w.Imp), PreviousImpressions = bs.Sum(w => w.Imp), Clicks = ns.Sum(w => w.Clicks),
                Position = Avg(ns), PreviousPosition = Avg(bs),
                Top3 = ns.Count(w => w.Pos <= 3), Top10 = ns.Count(w => w.Pos <= 10), PageTwo = ns.Count(w => w.Pos > 10 && w.Pos <= 20),
                Drops = dto.Drops.Count(d => d.Town == g.Key), Gains = dto.Gains.Count(d => d.Town == g.Key),
            });
        }
        dto.Towns = dto.Towns.OrderByDescending(t => t.Impressions).ToList();
        return dto;
    }

    public static string Fmt(decimal? p) => p == null ? "not shown" : p.Value.ToString("0.#", CultureInfo.InvariantCulture);

    // ── Reading a page ──────────────────────────────────────────────────────

    private static readonly Regex Anchor = new(@"<a\b[^>]*\bhref\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex LdJson = new(@"<script[^>]*application/ld\+json[^>]*>(.*?)</script>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Hidden = new(@"<(script|style|noscript|svg|template|nav|header|footer)\b.*?</\1>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Main = new(@"<main\b[^>]*>(.*)</main>", RegexOptions.Singleline | RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Tag = new(@"<[^>]+>", RegexOptions.Compiled);
    private static readonly Regex Space = new(@"\s+", RegexOptions.Compiled);
    private static readonly Regex Word = new(@"[\p{L}\p{M}\p{N}]+", RegexOptions.Compiled);

    /// <summary>Reads a fetched page: what WebsiteRules.CheckHtml finds, the structured data problems, the site's own pages
    /// it links to, and a fingerprint of its main text.</summary>
    public static SeoPageRead ReadPage(string url, int status, string? html, long ms)
    {
        html ??= string.Empty;
        var check = WebsiteRules.CheckHtml(url, status, html, ms, null);
        var read = new SeoPageRead
        {
            Status = status, Ms = (int)Math.Min(ms, int.MaxValue), Title = check.Title, Canonical = check.Canonical, NoIndex = check.NoIndex,
            SchemaTypes = check.SchemaTypes, Words = check.Words,
        };
        foreach (Match m in LdJson.Matches(html))
        {
            try { using var doc = JsonDocument.Parse(m.Groups[1].Value); SchemaProblems(doc.RootElement, read.SchemaProblems); }
            catch (JsonException) { read.SchemaProblems.Add("A structured data block is not valid JSON, so Google ignores it."); }
        }
        read.SchemaProblems = read.SchemaProblems.Distinct().Take(10).ToList();
        read.LinksOut = InternalLinks(url, html);
        var main = Main.Match(html);
        read.TextPrint = Fingerprint(Plain(main.Success ? main.Groups[1].Value : html));
        return read;
    }

    public static string Plain(string html) => Space.Replace(WebUtility.HtmlDecode(Tag.Replace(Hidden.Replace(html ?? string.Empty, " "), " ")), " ").Trim();

    /// <summary>The site's own page paths a page links to: same host or relative, without query or anchor, no API or asset paths.</summary>
    public static List<string> InternalLinks(string url, string html)
    {
        var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : string.Empty;
        var list = new HashSet<string>();
        foreach (Match m in Anchor.Matches(html ?? string.Empty))
        {
            var h = WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            if (h.StartsWith("mailto:") || h.StartsWith("tel:") || h.StartsWith('#') || h.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase)) continue;
            string? path = null;
            if (h.StartsWith('/') && !h.StartsWith("//")) path = h;
            else if (Uri.TryCreate(h, UriKind.Absolute, out var hu) && hu.Host.Equals(host, StringComparison.OrdinalIgnoreCase)) path = hu.AbsolutePath;
            if (path == null) continue;
            path = WebsiteRules.NormalizePath(path.Split('?', '#')[0]);
            if (path.StartsWith("/api/") || path.StartsWith("/_next/") || path.Contains('.')) continue;
            list.Add(path);
        }
        return list.OrderBy(x => x, StringComparer.Ordinal).ToList();
    }

    private static string? Str(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length > 0 ? v.GetString() : null;

    private static bool Has(JsonElement o, string name) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(name, out var v) && v.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined
        && !(v.ValueKind == JsonValueKind.String && v.GetString()!.Trim().Length == 0) && !(v.ValueKind == JsonValueKind.Array && v.GetArrayLength() == 0);

    private static IEnumerable<string> Types(JsonElement o)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty("@type", out var t)) yield break;
        if (t.ValueKind == JsonValueKind.String) yield return t.GetString()!;
        else if (t.ValueKind == JsonValueKind.Array)
            foreach (var x in t.EnumerateArray()) if (x.ValueKind == JsonValueKind.String) yield return x.GetString()!;
    }

    private static decimal? Number(JsonElement o, string name)
    {
        if (o.ValueKind != JsonValueKind.Object || !o.TryGetProperty(name, out var v)) return null;
        if (v.ValueKind == JsonValueKind.Number && v.TryGetDecimal(out var d)) return d;
        if (v.ValueKind == JsonValueKind.String && decimal.TryParse(v.GetString(), NumberStyles.Any, CultureInfo.InvariantCulture, out var s)) return s;
        return null;
    }

    /// <summary>
    /// What Google needs from the structured data the site uses: a name for doctors, clinics and hospitals (and an address for
    /// a clinic or hospital); questions with answers in an FAQ; named, numbered breadcrumbs; items in a list; and a rating with a
    /// value and a count above zero.
    /// </summary>
    public static void SchemaProblems(JsonElement e, List<string> into)
    {
        if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) SchemaProblems(x, into); return; }
        if (e.ValueKind != JsonValueKind.Object) return;
        if (e.TryGetProperty("@graph", out var graph)) SchemaProblems(graph, into);
        foreach (var type in Types(e))
        {
            switch (type)
            {
                case "Physician" or "Doctor":
                    if (!Has(e, "name")) into.Add($"{type}: the doctor's name is missing.");
                    break;
                case "MedicalClinic" or "Hospital" or "MedicalBusiness" or "LocalBusiness" or "MedicalOrganization":
                    if (!Has(e, "name")) into.Add($"{type}: the name is missing.");
                    if (type is not "MedicalOrganization" && !Has(e, "address")) into.Add($"{type}: the address is missing, so it cannot show in local results.");
                    break;
                case "FAQPage":
                    if (!e.TryGetProperty("mainEntity", out var qs) || qs.ValueKind != JsonValueKind.Array || qs.GetArrayLength() == 0)
                        into.Add("FAQPage: there are no questions in it.");
                    else
                        foreach (var q in qs.EnumerateArray())
                            if (Str(q, "name") == null || !q.TryGetProperty("acceptedAnswer", out var a) || Str(a, "text") == null)
                            { into.Add("FAQPage: a question has no text or no answer."); break; }
                    break;
                case "BreadcrumbList":
                    if (!e.TryGetProperty("itemListElement", out var crumbs) || crumbs.ValueKind != JsonValueKind.Array || crumbs.GetArrayLength() == 0)
                        into.Add("BreadcrumbList: there are no steps in it.");
                    else
                        foreach (var c in crumbs.EnumerateArray())
                            if (Number(c, "position") == null || (Str(c, "name") == null && !(c.TryGetProperty("item", out var it) && Str(it, "name") != null)))
                            { into.Add("BreadcrumbList: a step has no position or no name."); break; }
                    break;
                case "ItemList":
                    if (!Has(e, "itemListElement")) into.Add("ItemList: the list is empty.");
                    break;
                case "AggregateRating":
                    var value = Number(e, "ratingValue");
                    var count = Number(e, "ratingCount") ?? Number(e, "reviewCount");
                    if (value == null) into.Add("AggregateRating: there is no rating value.");
                    if (count is null or <= 0) into.Add("AggregateRating: the number of ratings must be above zero, or Google shows a warning.");
                    break;
            }
        }
        foreach (var p in e.EnumerateObject())
            if (p.Name != "@graph" && p.Value.ValueKind is JsonValueKind.Object or JsonValueKind.Array) SchemaProblems(p.Value, into);
    }

    // ── Fingerprints and near-copies ────────────────────────────────────────

    /// <summary>A 64-bit SimHash of the text's three-word runs, as 16 hex digits; null under 50 words.</summary>
    public static string? Fingerprint(string text)
    {
        var words = Word.Matches((text ?? string.Empty).ToLowerInvariant()).Select(m => m.Value).ToList();
        if (words.Count < 50) return null;
        var v = new int[64];
        for (var i = 0; i + 2 < words.Count; i++)
        {
            var h = Fnv($"{words[i]} {words[i + 1]} {words[i + 2]}");
            for (var b = 0; b < 64; b++) v[b] += ((h >> b) & 1) == 1 ? 1 : -1;
        }
        ulong print = 0;
        for (var b = 0; b < 64; b++) if (v[b] > 0) print |= 1UL << b;
        return print.ToString("x16");
    }

    private static ulong Fnv(string s)
    {
        var h = 14695981039346656037UL;
        foreach (var b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 1099511628211UL; }
        return h;
    }

    public static int Distance(string a, string b) =>
        BitOperations.PopCount(ulong.Parse(a, NumberStyles.HexNumber) ^ ulong.Parse(b, NumberStyles.HexNumber));

    // ── Site health ─────────────────────────────────────────────────────────

    public record PageFacts(string Path, int Status, bool NoIndex, string? Canonical, IReadOnlyList<string> SchemaProblems, int Words,
        IReadOnlyList<string> LinksOut, string? TextPrint, bool InSitemap, string? Error);

    private static string Kind(string path)
    {
        var seg = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return seg.Length == 0 ? "home" : seg[0] == "hi" && seg.Length > 1 ? "hi-" + seg[1] : seg[0];
    }

    /// <summary>
    /// Problems across the pages read: sitemap pages that do not answer 200, links to pages that are gone, structured data
    /// problems, sitemap pages marked noindex or pointing their canonical elsewhere, pages nothing links to (only once most of
    /// the sitemap has been read), and near-copies (fingerprints 3 bits or fewer apart, both 150 words or more, same kind of page).
    /// Busy pages first within each kind.
    /// </summary>
    public static List<SeoIssueDto> Issues(string baseUrl, IReadOnlyList<PageFacts> pages, ICollection<string> sitemap, IReadOnlyDictionary<string, long> impressions)
    {
        var list = new List<SeoIssueDto>();
        long Imp(string p) => impressions.GetValueOrDefault(p);
        var byPath = pages.ToDictionary(p => p.Path);
        foreach (var p in pages)
        {
            if (p.Status != 200 && p.InSitemap)
                list.Add(new SeoIssueDto
                {
                    Kind = "page-error", Path = p.Path, Impressions = Imp(p.Path), Priority = 1,
                    Plain = p.Status == 0 ? $"The page did not answer ({p.Error ?? "no reply"})." : p.Status is 404 or 410 ? $"The page is gone ({p.Status}) but still in the sitemap." : $"The page answered {p.Status}.",
                    Action = p.Status is 404 or 410 ? "Take it out of the sitemap, or bring the page back, or send it on (301) to the nearest page." : "Check the server and the page; Google drops pages that keep failing.",
                });
            if (p.Status != 200) continue;
            if (p.SchemaProblems.Count > 0)
                list.Add(new SeoIssueDto
                {
                    Kind = "schema", Path = p.Path, Impressions = Imp(p.Path), Priority = Imp(p.Path) >= 50 ? 2 : 3,
                    Plain = string.Join(" ", p.SchemaProblems.Take(3)), Action = "Fix the page's structured data in the site's code; test it in Google's Rich Results Test.",
                });
            if (p.InSitemap && p.NoIndex)
                list.Add(new SeoIssueDto { Kind = "noindex", Path = p.Path, Impressions = Imp(p.Path), Priority = 2, Plain = "In the sitemap but marked noindex, so Google is told two different things.", Action = "Either take it out of the sitemap or let it be indexed." });
            if (p.InSitemap && p.Canonical != null && WebsiteRules.NormalizePath(p.Canonical) != p.Path)
                list.Add(new SeoIssueDto { Kind = "canonical", Path = p.Path, OtherPath = WebsiteRules.NormalizePath(p.Canonical), Impressions = Imp(p.Path), Priority = 2, Plain = $"In the sitemap but its canonical points to {WebsiteRules.NormalizePath(p.Canonical)}.", Action = "List only canonical pages in the sitemap." });
            foreach (var l in p.LinksOut)
                if (byPath.TryGetValue(l, out var target) && target.Status is 404 or 410)
                    list.Add(new SeoIssueDto { Kind = "broken-link", Path = p.Path, OtherPath = l, Impressions = Imp(p.Path), Priority = 2, Plain = $"Links to {l}, which is gone ({target.Status}).", Action = "Change or remove the link." });
        }

        var read = pages.Count(p => p.InSitemap && (p.Status != 0 || p.Error != null));
        if (sitemap.Count > 0 && read >= sitemap.Count * 0.8)
        {
            var inbound = new HashSet<string>(pages.Where(p => p.Status == 200).SelectMany(p => p.LinksOut.Where(l => l != p.Path)));
            foreach (var p in pages.Where(p => p.Status == 200 && p.InSitemap && p.Path != "/" && !inbound.Contains(p.Path)))
                list.Add(new SeoIssueDto
                {
                    Kind = "orphan", Path = p.Path, Impressions = Imp(p.Path), Priority = 3,
                    Plain = "No other page on the site links to it; Google finds it only through the sitemap and treats it as less important.",
                    Action = "Link to it from its town, speciality or condition page.",
                });
        }

        var printed = pages.Where(p => p.Status == 200 && p.TextPrint != null && p.Words >= 150 && !p.NoIndex).ToList();
        var pairs = new List<(PageFacts A, PageFacts B, int D)>();
        foreach (var group in printed.GroupBy(p => Kind(p.Path)))
        {
            var g = group.ToList();
            for (var i = 0; i < g.Count; i++)
                for (var j = i + 1; j < g.Count; j++)
                {
                    var d = Distance(g[i].TextPrint!, g[j].TextPrint!);
                    if (d <= 3) pairs.Add((g[i], g[j], d));
                }
        }
        foreach (var (a, b, d) in pairs.OrderByDescending(x => Imp(x.A.Path) + Imp(x.B.Path)).Take(50))
        {
            var (keep, other) = Imp(a.Path) >= Imp(b.Path) ? (a, b) : (b, a);
            list.Add(new SeoIssueDto
            {
                Kind = "near-copy", Path = other.Path, OtherPath = keep.Path, Impressions = Imp(other.Path), Priority = 3,
                Plain = d == 0 ? $"Reads the same as {keep.Path}." : $"Reads almost the same as {keep.Path}.",
                Action = "Give it something of its own (its own doctors, timings, local questions), or point its canonical to the other page.",
            });
        }
        return list.OrderBy(i => i.Priority).ThenByDescending(i => i.Impressions).ToList();
    }

    // ── Uptime ──────────────────────────────────────────────────────────────

    public record UptimeFact(DateTime At, bool Ok, int Ms);

    /// <summary>An outage is two or more failed checks in a row; "up" is the last check answering.</summary>
    public static UptimeDto Uptime(IReadOnlyList<UptimeFact> checks, DateTime now)
    {
        var dto = new UptimeDto();
        var list = checks.OrderBy(c => c.At).ToList();
        if (list.Count == 0) return dto;
        var lastWeek = list.Where(c => c.At >= now.AddDays(-7)).ToList();
        dto.LastCheck = list[^1].At;
        dto.LastMs = list[^1].Ms;
        dto.Up = list[^1].Ok || (list.Count >= 2 && list[^2].Ok);
        dto.UpPercent = lastWeek.Count == 0 ? null : Math.Round(100m * lastWeek.Count(c => c.Ok) / lastWeek.Count, 2);
        DateTime? start = null; var run = 0;
        void Close(DateTime end)
        {
            if (run >= 2 && start != null) { dto.Outages++; dto.LastOutageAt = start; dto.LastOutageMinutes = (int)Math.Max(10, (end - start.Value).TotalMinutes); }
            start = null; run = 0;
        }
        foreach (var c in lastWeek)
        {
            if (!c.Ok) { start ??= c.At; run++; }
            else Close(c.At);
        }
        if (run >= 2) Close(now);
        return dto;
    }

    // ── Core Web Vitals ─────────────────────────────────────────────────────

    public record Vitals(int? LcpMs, int? InpMs, decimal? Cls, string? Category, string? Source, int? Score, string? Error);

    /// <summary>
    /// Reads a PageSpeed Insights answer: real-user figures for the page, else for the whole site (origin), else only the
    /// lab test. CLS comes from Google as a whole number (times 100).
    /// </summary>
    public static Vitals ReadPageSpeed(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return new Vitals(null, null, null, null, null, null, "PageSpeed Insights gave no answer.");
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.TryGetProperty("error", out var err)) return new Vitals(null, null, null, null, null, null, Str(err, "message") ?? "PageSpeed Insights refused the request.");
            int? score = null;
            if (root.TryGetProperty("lighthouseResult", out var lh) && lh.TryGetProperty("categories", out var cats) && cats.TryGetProperty("performance", out var perf)
                && perf.TryGetProperty("score", out var sc) && sc.ValueKind == JsonValueKind.Number) score = (int)Math.Round(sc.GetDouble() * 100);
            foreach (var (prop, source) in new[] { ("loadingExperience", "page"), ("originLoadingExperience", "origin") })
            {
                if (!root.TryGetProperty(prop, out var le) || !le.TryGetProperty("metrics", out var m) || m.ValueKind != JsonValueKind.Object) continue;
                int? P(string name) => m.TryGetProperty(name, out var x) && x.TryGetProperty("percentile", out var p) && p.ValueKind == JsonValueKind.Number ? p.GetInt32() : null;
                var lcp = P("LARGEST_CONTENTFUL_PAINT_MS");
                var inp = P("INTERACTION_TO_NEXT_PAINT");
                var cls = P("CUMULATIVE_LAYOUT_SHIFT_SCORE");
                if (lcp == null && inp == null && cls == null) continue;
                return new Vitals(lcp, inp, cls == null ? null : cls.Value / 100m, Str(le, "overall_category"), source, score, null);
            }
            int? Lab(string audit)
            {
                if (!root.TryGetProperty("lighthouseResult", out var l) || !l.TryGetProperty("audits", out var a) || !a.TryGetProperty(audit, out var x)) return null;
                return x.TryGetProperty("numericValue", out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : null;
            }
            decimal? LabCls() =>
                root.TryGetProperty("lighthouseResult", out var l) && l.TryGetProperty("audits", out var a) && a.TryGetProperty("cumulative-layout-shift", out var x)
                && x.TryGetProperty("numericValue", out var v) && v.ValueKind == JsonValueKind.Number ? Math.Round((decimal)v.GetDouble(), 3) : null;
            return new Vitals(Lab("largest-contentful-paint"), null, LabCls(), null, "lab", score, null);
        }
        catch (JsonException)
        {
            return new Vitals(null, null, null, null, null, null, "PageSpeed Insights gave an answer the CMS could not read.");
        }
    }

    /// <summary>Google's thresholds: LCP 2.5 s, INP 200 ms, CLS 0.1.</summary>
    public static (bool Good, string Plain) VitalsPlain(int? lcp, int? inp, decimal? cls, string? source)
    {
        var bad = new List<string>();
        if (lcp > 2500) bad.Add($"the main content takes {lcp / 1000m:0.0} s to show (good is under 2.5 s)");
        if (inp > 200) bad.Add($"taps take {inp} ms to respond (good is under 200 ms)");
        if (cls > 0.1m) bad.Add($"the page jumps while loading ({cls:0.00}; good is under 0.1)");
        var who = source switch { "page" => "Real visitors on phones", "origin" => "Real visitors across the site", "lab" => "Google's test (not enough real visitors yet)", _ => "No figures yet" };
        if (lcp == null && inp == null && cls == null) return (true, "No figures yet.");
        return bad.Count == 0 ? (true, $"{who}: fast enough.") : (false, $"{who}: {string.Join("; ", bad)}.");
    }

    // ── AI search ───────────────────────────────────────────────────────────

    public static readonly (string Bot, string Owner, string Use)[] AiBots =
    {
        ("OAI-SearchBot", "OpenAI", "ChatGPT search results"),
        ("ChatGPT-User", "OpenAI", "Pages ChatGPT opens for a user"),
        ("GPTBot", "OpenAI", "Training OpenAI's models"),
        ("ClaudeBot", "Anthropic", "Training Claude"),
        ("Claude-User", "Anthropic", "Pages Claude opens for a user"),
        ("Claude-SearchBot", "Anthropic", "Claude's search results"),
        ("PerplexityBot", "Perplexity", "Perplexity's search results"),
        ("Google-Extended", "Google", "Gemini training and grounding (not Google Search)"),
        ("Googlebot", "Google", "Google Search, including AI Overviews"),
        ("Bingbot", "Microsoft", "Bing and Copilot, and ChatGPT's web search"),
        ("Applebot-Extended", "Apple", "Apple Intelligence"),
    };

    /// <summary>
    /// Whether each AI crawler may read the site's home page under robots.txt: the group naming the bot decides, else the "*"
    /// group; within a group the longest matching Allow or Disallow wins (Allow on a tie), as Google reads it.
    /// </summary>
    public static List<AiCrawlerDto> AiCrawlers(string? robots, string path = "/")
    {
        var groups = new List<(List<string> Agents, List<(bool Allow, string Path)> Rules)>();
        List<string>? agents = null; List<(bool, string)>? rules = null; var lastWasAgent = false;
        foreach (var raw in (robots ?? string.Empty).Split('\n'))
        {
            var line = raw.Split('#')[0].Trim();
            var i = line.IndexOf(':');
            if (i <= 0) continue;
            var key = line[..i].Trim().ToLowerInvariant();
            var value = line[(i + 1)..].Trim();
            if (key == "user-agent")
            {
                if (!lastWasAgent) { agents = new List<string>(); rules = new List<(bool, string)>(); groups.Add((agents, rules)); }
                agents!.Add(value.ToLowerInvariant());
                lastWasAgent = true;
            }
            else if (key is "allow" or "disallow" && rules != null)
            {
                lastWasAgent = false;
                if (value.Length > 0 || key == "allow") rules.Add((key == "allow", value));
            }
            else lastWasAgent = false;
        }
        bool Allowed(List<(bool Allow, string Path)> r)
        {
            var match = r.Where(x => path.StartsWith(x.Path.TrimEnd('*').Split('$')[0], StringComparison.Ordinal))
                .OrderByDescending(x => x.Path.Length).ThenByDescending(x => x.Allow).FirstOrDefault();
            return match == default || match.Allow;
        }
        return AiBots.Select(b =>
        {
            var own = groups.Where(g => g.Agents.Contains(b.Bot.ToLowerInvariant())).ToList();
            var star = groups.Where(g => g.Agents.Contains("*")).ToList();
            var used = own.Count > 0 ? own : star;
            return new AiCrawlerDto
            {
                Bot = b.Bot, Owner = b.Owner, Use = b.Use, Group = own.Count > 0 ? b.Bot : "*",
                Allowed = used.Count == 0 || Allowed(used.SelectMany(g => g.Rules).ToList()),
            };
        }).ToList();
    }

    /// <summary>The AI assistant behind a Google Analytics session source, or null.</summary>
    public static string? AiEngine(string? source)
    {
        var s = (source ?? string.Empty).ToLowerInvariant();
        if (s.Contains("chatgpt") || s.Contains("openai")) return "ChatGPT";
        if (s.Contains("perplexity")) return "Perplexity";
        if (s.Contains("gemini") || s.Contains("bard.google")) return "Gemini";
        if (s.Contains("copilot")) return "Copilot";
        if (s.Contains("claude.ai") || s == "claude" || s.Contains("anthropic")) return "Claude";
        if (s.Contains("deepseek")) return "DeepSeek";
        if (s.Contains("meta.ai")) return "Meta AI";
        return null;
    }

    public static readonly string[] Engines = { "chatgpt", "gemini", "google-ai", "perplexity", "copilot", "claude", "other" };

    public static string EngineName(string engine) => engine switch
    {
        "chatgpt" => "ChatGPT", "gemini" => "Gemini", "google-ai" => "Google AI Overview", "perplexity" => "Perplexity", "copilot" => "Copilot", "claude" => "Claude", _ => "Other",
    };

    // ── Condition names ─────────────────────────────────────────────────────

    /// <summary>Condition address parts Doctor Dekho already has Hindi names for in its own code (src/lib/seo/hindi.ts).</summary>
    public static readonly HashSet<string> BuiltInHindi = new(StringComparer.Ordinal)
    {
        "kidney-stones", "kidney-stone", "renal-stones", "stones", "gallbladder-stones", "gall-stones", "gallstones", "prostate", "prostate-enlargement", "bph",
        "uti", "urinary-tract-infection", "urinary-tract-infections", "diabetes", "hypertension", "high-blood-pressure", "thyroid", "thyroid-disorders", "fever",
        "typhoid", "dengue", "malaria", "jaundice", "asthma", "tuberculosis", "tb", "cough", "arthritis", "joint-pain", "back-pain", "knee-pain", "fractures",
        "fracture", "migraine", "headache", "epilepsy", "stroke", "paralysis", "depression", "anxiety", "pregnancy", "pcos", "pcod", "infertility", "skin-allergy",
        "acne", "hair-fall", "hair-loss", "psoriasis", "eczema", "cataract", "glaucoma", "heart-disease", "chest-pain", "piles", "hemorrhoids", "hernia",
        "gastritis", "acidity", "constipation", "fatty-liver", "kidney-disease", "dialysis", "tooth-pain", "root-canal", "ear-infection", "sinusitis",
        "tonsillitis", "obesity", "anemia", "vaccination", "child-vaccination",
    };

    private static readonly Regex Devanagari = new(@"^[ऀ-ॿ\s()A-Za-z,.\-/]+$", RegexOptions.Compiled);
    private static readonly Regex Roman = new(@"^[A-Za-z0-9\s,'\-]+$", RegexOptions.Compiled);

    /// <summary>A Hindi name must be in Devanagari (an English abbreviation in brackets is fine), at most 60 characters; Hinglish
    /// names are Roman letters, comma separated, at most 8 of 40 characters each.</summary>
    public static string? CheckConditionName(ConditionNameSave s)
    {
        var hi = s.Hindi?.Trim();
        if (!string.IsNullOrEmpty(hi))
        {
            if (hi.Length > 60) return "The Hindi name can be at most 60 characters.";
            if (!Devanagari.IsMatch(hi) || !hi.Any(c => c >= 'ऀ' && c <= 'ॿ')) return "Write the Hindi name in Devanagari (हिंदी), for example किडनी की पथरी.";
        }
        var parts = HinglishParts(s.Hinglish);
        if (parts.Count > 8) return "Give at most 8 Hinglish names.";
        if (parts.Any(p => p.Length > 40 || !Roman.IsMatch(p))) return "Hinglish names are in Roman letters, separated by commas, for example pathri, gurde ki pathri.";
        return null;
    }

    public static List<string> HinglishParts(string? text) =>
        (text ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => Space.Replace(p, " ").ToLowerInvariant()).Where(p => p.Length > 0).Distinct().ToList();

    /// <summary>The condition address parts in a sitemap (/conditions/{slug}/… and /hi/conditions/{slug}/…), with how many pages each has.</summary>
    public static Dictionary<string, int> ConditionSlugs(IEnumerable<string> sitemapPaths)
    {
        var map = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var p in sitemapPaths)
        {
            var seg = p.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var i = seg.Length > 1 && seg[0] == "conditions" ? 1 : seg.Length > 2 && seg[0] == "hi" && seg[1] == "conditions" ? 2 : -1;
            if (i < 0 || seg[0] == "hi") continue;
            map[seg[i]] = map.GetValueOrDefault(seg[i]) + 1;
        }
        return map;
    }

    // ── IndexNow (Bing) ─────────────────────────────────────────────────────

    /// <summary>The live hosts. IndexNow is only told about these, so a test CMS can never send test addresses.</summary>
    public static readonly string[] LiveHosts = { "doctordekho.nexeagle.com", "nexeagle.com" };

    public static bool IsLiveBase(string baseUrl) =>
        Uri.TryCreate(baseUrl, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && LiveHosts.Contains(u.Host.ToLowerInvariant());

    /// <summary>A new key: 32 lower-case hex characters (IndexNow allows 8 to 128 of a-z, A-Z, 0-9 and dashes).</summary>
    public static string NewIndexNowKey() => Guid.NewGuid().ToString("N");

    public static bool ValidIndexNowKey(string? key) => key != null && Regex.IsMatch(key, "^[a-zA-Z0-9-]{8,128}$");

    /// <summary>What a page looks like, for "has it changed since it was sent": its text fingerprint and its title.</summary>
    public static string ContentPrint(string? textPrint, string? title) => $"{textPrint ?? "-"}:{Fnv(title ?? string.Empty):x16}";

    public record IndexNowPage(string Path, int Status, bool InSitemap, bool NoIndex, string? Canonical, string Print, string? SentPrint);

    /// <summary>
    /// The pages to send: in the sitemap, answering 200, indexable, canonical to themselves, and new or changed since they were
    /// last sent. Never-sent pages first. IndexNow takes at most 10,000 addresses a call.
    /// </summary>
    public static List<string> IndexNowDue(IEnumerable<IndexNowPage> pages, int max = 10_000) =>
        pages.Where(p => p.InSitemap && p.Status == 200 && !p.NoIndex
                         && (p.Canonical == null || WebsiteRules.NormalizePath(p.Canonical) == p.Path)
                         && p.SentPrint != p.Print)
            .OrderBy(p => p.SentPrint == null ? 0 : 1).ThenBy(p => p.Path, StringComparer.Ordinal)
            .Select(p => p.Path).Take(max).ToList();

    /// <summary>The IndexNow request body for a site's pages.</summary>
    public static string IndexNowBody(string baseUrl, string key, IEnumerable<string> paths)
    {
        var b = baseUrl.TrimEnd('/');
        var host = new Uri(b).Host;
        return JsonSerializer.Serialize(new { host, key, keyLocation = $"{b}/indexnow-key.txt", urlList = paths.Select(p => b + (p == "/" ? "/" : p)).ToList() });
    }

    /// <summary>IndexNow's answer in plain words (200 and 202 are both accepted).</summary>
    public static (bool Ok, string Plain) IndexNowAnswer(int status, string? body) => status switch
    {
        200 => (true, "Bing has the addresses."),
        202 => (true, "Bing took the addresses and is checking the site's key."),
        400 => (false, "Bing refused the request as badly formed."),
        403 => (false, "Bing could not confirm the key: check that /indexnow-key.txt on the site shows the same key as the CMS."),
        422 => (false, "Bing refused addresses that are not on this site."),
        429 => (false, "Bing says too many requests; the CMS tries again tomorrow."),
        0 => (false, "Bing could not be reached: " + (body ?? "no answer") + "."),
        _ => (false, $"Bing answered {status}."),
    };

    // ── The ranked to-do list ───────────────────────────────────────────────

    /// <summary>
    /// Today's one list: level 1 first (site down, pages lost from Google's first page, sitemap pages that fail, urgent
    /// reviews, drafts ready to go live), then 2, then 3; within a level, what Google shows most first. The same job for the
    /// same page appears once. Levels and showings are kept side by side, never blended into one score.
    /// </summary>
    public static List<FixItemDto> Rank(IEnumerable<FixItemDto> items, int max)
    {
        var seen = new HashSet<string>();
        return items.OrderBy(i => i.Priority).ThenByDescending(i => i.Impressions)
            .Where(i => seen.Add($"{i.Kind}|{i.Path}|{i.OtherPath}|{(i.Path == null ? i.Title : string.Empty)}"))
            .Take(max).ToList();
    }

    // ── Weekly report ───────────────────────────────────────────────────────

    public record WeekFacts(string SiteName, RanksDto Ranks, long Clicks, long PreviousClicks, UptimeDto Uptime, int PageErrors, int SchemaProblems,
        int SlowPages, IReadOnlyList<AiVisitsDto> AiVisits, int AiChecks, int AiMentioned, int ReviewsWaiting, int NewGoogleReviews, int DoctorsLinked);

    /// <summary>The weekly report as plain text the team can read or paste into WhatsApp.</summary>
    public static string WeeklyText(WeekFacts f)
    {
        var r = f.Ranks;
        var sb = new StringBuilder();
        string D(DateOnly? d) => d?.ToString("d MMM", CultureInfo.InvariantCulture) ?? "-";
        sb.AppendLine($"{f.SiteName}: Google search, week to {D(r.To)}");
        if (r.Problem != null) { sb.AppendLine(r.Problem); return sb.ToString().Trim(); }
        var imp = r.Towns.Sum(t => t.Impressions); var prevImp = r.Towns.Sum(t => t.PreviousImpressions);
        sb.AppendLine($"Shown {imp:N0} times in the towns we serve ({Change(imp, prevImp)}), {f.Clicks:N0} clicks ({Change(f.Clicks, f.PreviousClicks)}).");
        if (r.Towns.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Towns:");
            foreach (var t in r.Towns.Take(8))
                sb.AppendLine($"- {t.Town}: shown {t.Impressions:N0} times, average place {Fmt(t.Position)} (was {Fmt(t.PreviousPosition)}), {t.Top10} searches on page one, {t.PageTwo} on page two.");
        }
        if (r.Gains.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Going up:");
            foreach (var g in r.Gains.Take(5)) sb.AppendLine($"- \"{g.Query}\": {g.Plain}");
        }
        if (r.Drops.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Needs a look:");
            foreach (var d in r.Drops.Take(5)) sb.AppendLine($"- \"{d.Query}\": {d.Plain}");
        }
        sb.AppendLine();
        sb.AppendLine("Site health:");
        sb.AppendLine(f.Uptime.UpPercent == null ? "- Uptime: not checked yet." : $"- Up {f.Uptime.UpPercent:0.##}% of the week" + (f.Uptime.Outages > 0 ? $", {f.Uptime.Outages} outage(s)." : "."));
        sb.AppendLine($"- Pages with errors: {f.PageErrors}. Structured data problems: {f.SchemaProblems}. Slow pages on phones: {f.SlowPages}.");
        var ai = f.AiVisits.Sum(v => v.Sessions); var aiPrev = f.AiVisits.Sum(v => v.PreviousSessions);
        if (ai > 0 || aiPrev > 0 || f.AiChecks > 0)
        {
            sb.AppendLine();
            sb.AppendLine("AI search:");
            if (ai > 0 || aiPrev > 0) sb.AppendLine($"- Visits from AI assistants: {ai:N0} ({Change(ai, aiPrev)})" + (ai > 0 ? ": " + string.Join(", ", f.AiVisits.Where(v => v.Sessions > 0).Select(v => $"{v.Engine} {v.Sessions:N0}")) + "." : "."));
            if (f.AiChecks > 0) sb.AppendLine($"- Answers checked: {f.AiChecks}; {f.SiteName} named in {f.AiMentioned}.");
        }
        if (f.NewGoogleReviews > 0 || f.ReviewsWaiting > 0 || f.DoctorsLinked > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Reviews and links:");
            if (f.NewGoogleReviews > 0 || f.ReviewsWaiting > 0) sb.AppendLine($"- New Google reviews: {f.NewGoogleReviews}; waiting for a reply: {f.ReviewsWaiting}.");
            if (f.DoctorsLinked > 0) sb.AppendLine($"- Doctors whose Google listing links to their page: {f.DoctorsLinked}.");
        }
        return sb.ToString().Trim();
    }

    public static string Change(long now, long before)
    {
        if (before == 0) return now == 0 ? "no change" : "new this week";
        var pct = Math.Round((now - before) * 100m / before);
        return pct == 0 ? "no change" : pct > 0 ? $"up {pct}%" : $"down {-pct}%";
    }

    /// <summary>The report covers the 7 days to the last day Search Console has; one report per such week, made on Mondays.</summary>
    public static bool ReportDue(DateTime nowIndia, DateOnly? lastReportWeekEnd, DateOnly? lastDataDay) =>
        nowIndia.DayOfWeek == DayOfWeek.Monday && nowIndia.Hour >= 8 && lastDataDay != null && (lastReportWeekEnd == null || lastDataDay.Value >= lastReportWeekEnd.Value.AddDays(5));

    /// <summary>What is missing in a site's Google set-up, worst first; null when Search Console and Analytics are both read.</summary>
    public static (int Priority, string Title, string Detail)? GoogleGaps(bool hasAccount, bool signedIn, bool hasSearchConsole, bool hasAnalytics)
    {
        if (!hasAccount || !signedIn)
            return (1, "Google is not connected", "Without a Google sign-in the CMS has no Search Console or Analytics figures for this site, so Ranks, Indexing, AI visits and keyword ideas stay empty.");
        if (!hasSearchConsole)
            return (1, "Search Console is not chosen", "Google is signed in but no Search Console site is chosen, so Ranks, Indexing and keyword ideas stay empty.");
        if (!hasAnalytics)
            return (2, "Analytics is not chosen", "Search Console is read but no Analytics property is chosen, so visits and visits from AI assistants are not counted.");
        return null;
    }
}
