using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website → Progress (script 54): whether the SEO work is paying off, week by week. Search figures per town come
/// from the Search Console rows Keywords keeps (KeywordObservations); health comes from the nightly snapshot. Each area
/// is judged on its own: no blended score.
/// </summary>
public static class ProgressRules
{
    /// <summary>When the SEO work began; the line on the chart. Config Seo:ProgressSince overrides it.</summary>
    public static readonly DateOnly DefaultSince = new(2026, 12, 14);

    public const int WeeksShown = 12;

    private sealed class Agg
    {
        public long Imp, Clicks;
        public decimal PosW;
        public long PosImp;
        public decimal? Pos => PosImp == 0 ? null : Math.Round(PosW / PosImp, 1);
    }

    /// <summary>
    /// The last <paramref name="count"/> weeks ending on <paramref name="last"/> (the newest Search Console day), oldest
    /// first; each town's showings, clicks, searches on page one and average place. Only <paramref name="town"/> when given.
    /// </summary>
    public static List<ProgressWeekDto> Weeks(IReadOnlyList<RankRow> rows, IReadOnlyDictionary<string, string> cityIds, DateOnly last, int count, string? town = null)
    {
        var townOf = new Dictionary<string, string?>();
        foreach (var r in rows)
            if (!townOf.TryGetValue(r.Query, out var t) || t == null) townOf[r.Query] = SeoRules.TownOf(r.City, r.Page, cityIds);
        var weeks = new List<ProgressWeekDto>();
        for (var i = count - 1; i >= 0; i--)
        {
            var to = last.AddDays(-7 * i);
            var from = to.AddDays(-6);
            var byQuery = new Dictionary<string, Agg>();
            foreach (var r in rows.Where(r => r.Day >= from && r.Day <= to))
            {
                if (!byQuery.TryGetValue(r.Query, out var a)) byQuery[r.Query] = a = new Agg();
                a.Imp += r.Impressions; a.Clicks += r.Clicks;
                if (r.Position != null) { a.PosW += r.Position.Value * r.Impressions; a.PosImp += r.Impressions; }
            }
            var w = new ProgressWeekDto { From = from, To = to };
            foreach (var g in byQuery.GroupBy(q => townOf.GetValueOrDefault(q.Key)).Where(g => g.Key != null))
            {
                if (town != null && !string.Equals(g.Key, town, StringComparison.OrdinalIgnoreCase)) continue;
                var aggs = g.Select(x => x.Value).ToList();
                var posImp = aggs.Sum(a => a.PosImp);
                w.Towns.Add(new ProgressTownWeekDto
                {
                    Town = g.Key!, Impressions = aggs.Sum(a => a.Imp), Clicks = aggs.Sum(a => a.Clicks),
                    PageOne = aggs.Count(a => a.Imp > 0 && a.Pos <= 10),
                    Position = posImp == 0 ? null : Math.Round(aggs.Sum(a => a.PosW) / posImp, 1),
                });
            }
            w.Towns = w.Towns.OrderByDescending(t => t.Impressions).ToList();
            weeks.Add(w);
        }
        return weeks;
    }

    /// <summary>The headline numbers: the newest week against the one before.</summary>
    public static ProgressHeadlineDto Headline(IReadOnlyList<ProgressWeekDto> weeks, IEnumerable<TownRankDto> towns)
    {
        var h = new ProgressHeadlineDto
        {
            AppointmentsNote = "Doctor Dekho bookings do not record yet whether the patient came from a Google search.",
        };
        if (weeks.Count == 0) return h;
        var now = weeks[^1];
        var before = weeks.Count > 1 ? weeks[^2] : null;
        h.Clicks = now.Towns.Sum(t => t.Clicks);
        h.Impressions = now.Towns.Sum(t => t.Impressions);
        h.PageOne = now.Towns.Sum(t => t.PageOne);
        h.PreviousClicks = before?.Towns.Sum(t => t.Clicks) ?? 0;
        h.PreviousImpressions = before?.Towns.Sum(t => t.Impressions) ?? 0;
        h.PreviousPageOne = before?.Towns.Sum(t => t.PageOne) ?? 0;
        h.Top3 = towns.Sum(t => t.Top3);
        return h;
    }

    /// <summary>A plain note when the week's drops share one page, which usually means one cause.</summary>
    public static string? DropNote(IReadOnlyList<RankMoveDto> drops)
    {
        if (drops.Count < 3) return null;
        var top = drops.Where(d => d.Page != null).GroupBy(d => d.Page).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (top == null || top.Count() < drops.Count * 0.6) return null;
        var label = top.First().PageLabel ?? top.Key;
        return top.Count() == drops.Count
            ? $"All {drops.Count} drops are searches that lead to one page: {label}. Look at what changed on that page this week (its address, text or doctor details)."
            : $"{top.Count()} of the {drops.Count} drops lead to one page: {label}. Look at what changed on that page this week.";
    }

    /// <summary>Why pages are not in Google, most first, by the first sentence of the CMS's explanation.</summary>
    public static List<ProgressCountDto> NotInGoogleWhy(IEnumerable<(string State, string Plain)> items) =>
        items.Where(i => i.State is "not-indexed" or "problem")
            .GroupBy(i => FirstSentence(i.Plain))
            .Select(g => new ProgressCountDto { Label = g.Key, Count = g.Count() })
            .OrderByDescending(c => c.Count).ThenBy(c => c.Label).ToList();

    private static string FirstSentence(string s)
    {
        var t = (s ?? string.Empty).Trim();
        var i = t.IndexOf(". ", StringComparison.Ordinal);
        return i < 0 ? t.TrimEnd('.') : t[..i];
    }

    /// <summary>The problems the nightly read counts against the site (page errors, links, structured data, copies...).</summary>
    public static int HealthProblems(IReadOnlyDictionary<string, int> counts) =>
        counts.Where(c => c.Key != "slow").Sum(c => c.Value);

    /// <summary>Site health in six areas, each judged on its own.</summary>
    public static List<HealthAreaDto> Areas(SiteHealthDto h, (int Indexed, int NotIndexed, int Problems, bool Connected) index,
        IReadOnlyList<(string Path, int Errors)> sitemapErrors, AiSearchDto ai)
    {
        int C(string k) => h.Counts.GetValueOrDefault(k);
        var list = new List<HealthAreaDto>();

        var up = h.Uptime;
        list.Add(new HealthAreaDto
        {
            Key = "uptime", Title = "Site up", Link = "/website/health", LinkLabel = "Open Health",
            State = up.UpPercent == null ? "none" : up.Up && up.Outages == 0 ? "good" : "work",
            Big = up.UpPercent == null ? "—" : $"{up.UpPercent:0.#}%",
            Lines = up.UpPercent == null ? new() { "No checks yet" } : new()
            {
                up.Outages == 0 ? "No outages this week" : $"{up.Outages} outage(s) this week",
                up.Up ? $"Home page answers in {up.LastMs / 1000m:0.0} s" : "Not answering now",
            },
        });

        var readProblems = C("page-error") + C("broken-link") + C("schema") + C("noindex") + C("canonical");
        list.Add(new HealthAreaDto
        {
            Key = "read", Title = "Google can read every page", Link = "/website/health", LinkLabel = "Open Health",
            State = h.PagesRead == 0 ? "none" : readProblems == 0 ? "good" : "work",
            Big = h.SitemapPages == 0 ? "—" : $"{h.PagesRead} of {h.SitemapPages}",
            Lines = new()
            {
                $"{C("page-error")} page error(s)", $"{C("broken-link")} broken link(s)", $"{C("schema")} structured data problem(s)",
                $"{C("noindex") + C("canonical")} noindex or canonical clash(es)",
            },
        });

        var idx = new HealthAreaDto { Key = "index", Title = "In Google's index", Link = "/google/indexing", LinkLabel = "Open Indexing" };
        if (!index.Connected) { idx.State = "none"; idx.Big = "—"; idx.Lines = new() { "Search Console is not connected for this site" }; idx.Link = "/google/setup"; idx.LinkLabel = "Open Google setup"; }
        else
        {
            idx.State = index.NotIndexed + index.Problems == 0 && sitemapErrors.Count == 0 ? "good" : "work";
            idx.Big = $"{index.Indexed} pages";
            idx.Lines.Add($"{index.NotIndexed + index.Problems} not indexed (reasons below)");
            foreach (var (path, errors) in sitemapErrors.Take(2)) idx.Lines.Add($"Sitemap {path} shows {errors} error(s) in Search Console");
        }
        list.Add(idx);

        list.Add(new HealthAreaDto
        {
            Key = "links", Title = "Links between pages", Link = "/website/health", LinkLabel = "Open Health",
            State = h.PagesRead == 0 ? "none" : C("orphan") + C("near-copy") == 0 ? "good" : "work",
            Big = $"{C("orphan") + C("near-copy")} to fix",
            Lines = new() { $"{C("orphan")} page(s) no other page links to", $"{C("near-copy")} page(s) that read almost the same as another" },
        });

        var measured = h.Vitals.Where(v => v.Error == null).ToList();
        var speed = new HealthAreaDto { Key = "speed", Title = "Page speed on phones", Link = "/website/health", LinkLabel = "Open Health" };
        if (measured.Count == 0)
        {
            speed.State = "none"; speed.Big = "—";
            speed.Lines = h.Vitals.Any(v => (v.Error ?? string.Empty).Contains("Quota", StringComparison.OrdinalIgnoreCase))
                ? new() { "Google's free daily checks ran out", "Add Google:PageSpeedApiKey to measure it" }
                : new() { "Not measured yet" };
        }
        else
        {
            var slow = measured.Count(v => !v.Good);
            speed.State = slow == 0 ? "good" : "work";
            speed.Big = $"{measured.Count - slow} of {measured.Count} fast";
            speed.Lines = new() { slow == 0 ? "The busiest pages load well on phones" : $"{slow} busy page(s) slow on phones" };
        }
        list.Add(speed);

        var blocked = ai.Crawlers.Count(c => !c.Allowed);
        list.Add(new HealthAreaDto
        {
            Key = "bing-ai", Title = "Bing and AI search", Link = "/website/ai", LinkLabel = "Open AI search",
            State = blocked == 0 && ai.LlmsTxt && h.IndexNow.Waiting == 0 ? "good" : "work",
            Big = h.IndexNow.Enabled ? $"{h.IndexNow.Total} sent" : "—",
            Lines = new()
            {
                !h.IndexNow.Enabled ? "Bing is told about pages on the live site only" : h.IndexNow.Waiting == 0 ? "Every page told to Bing (IndexNow)" : $"{h.IndexNow.Waiting} new or changed page(s) waiting for Bing",
                blocked == 0 ? (ai.LlmsTxt ? "Every AI crawler allowed, llms.txt served" : "Every AI crawler allowed; no llms.txt") : $"{blocked} AI crawler(s) kept out by robots.txt",
            },
        });
        return list;
    }
}
