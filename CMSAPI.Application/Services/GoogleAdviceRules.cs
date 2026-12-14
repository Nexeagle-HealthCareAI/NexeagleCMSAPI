using System.Text.RegularExpressions;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Plain-words rules for Google, with no database: what Search Console's index states mean and what to do, which
/// pages to check today, and the Google Ads suggestions (wasted search terms, searches no ad covers, budget and cost
/// hints). Suggestions only: nothing here changes an ad or spends money.
/// </summary>
public static class GoogleAdviceRules
{
    // ── Indexing ────────────────────────────────────────────────────────────

    /// <summary>indexed / not-indexed / problem, and what it means for the team.</summary>
    public static (string State, string Plain) Explain(string? verdict, string? coverage, string? googleCanonical, string? userCanonical)
    {
        var c = (coverage ?? string.Empty).ToLowerInvariant();
        if (verdict == "PASS" || c.Contains("submitted and indexed") || c == "indexed, not submitted in sitemap")
            return c.Contains("not submitted in sitemap")
                ? ("indexed", "In Google, but not in the sitemap: add it to the sitemap so changes are picked up sooner.")
                : ("indexed", "In Google.");
        if (c.Contains("crawled - currently not indexed") || c.Contains("crawled – currently not indexed"))
            return ("not-indexed", "Google read it but chose not to show it yet. Give it more useful text of its own, link to it from busy pages, then ask Google to index it.");
        if (c.Contains("discovered - currently not indexed") || c.Contains("discovered – currently not indexed"))
            return ("not-indexed", "Google knows about it but has not read it yet. Link to it from busy pages and ask Google to index it.");
        if (c.Contains("unknown to google"))
            return ("not-indexed", "Google has not found this page. Check it is in the sitemap and linked from another page, then ask Google to index it.");
        if (c.Contains("duplicate") || c.Contains("canonical"))
            return ("problem", googleCanonical != null && googleCanonical != userCanonical
                ? $"Google treats it as a copy of {googleCanonical}. Make the two pages clearly different, or point this one to that one."
                : "Google treats it as a copy of another page. Make it clearly different, or point it to the main page.");
        if (c.Contains("noindex")) return ("problem", "The page tells Google not to index it (noindex). Remove that if the page should be found.");
        if (c.Contains("robots")) return ("problem", "robots.txt blocks Google from this page. Allow it if the page should be found.");
        if (c.Contains("404") || c.Contains("not found")) return ("problem", "The page does not exist (404). Fix the link or take it out of the sitemap.");
        if (c.Contains("soft 404")) return ("problem", "Google thinks the page is empty (soft 404). Add real content or remove it.");
        if (c.Contains("redirect")) return ("problem", "The address redirects. List the final address in the sitemap instead.");
        if (c.Contains("server error") || c.Contains("5xx")) return ("problem", "The server failed when Google came. Check the site was up; Google will try again.");
        if (verdict == "FAIL") return ("problem", coverage ?? "Google could not index this page.");
        return ("not-indexed", coverage == null ? "Not in Google yet." : coverage + ".");
    }

    public static string InspectLink(string site, string url) =>
        $"https://search.google.com/search-console/inspect?resource_id={Uri.EscapeDataString(site)}&id={Uri.EscapeDataString(url)}";

    public sealed record Candidate(string Url, string Why, int Impressions, DateTime? CheckedAt, string? State);

    /// <summary>Today's pages: never checked first (busiest first), then not indexed after 3 days, then indexed after 14.</summary>
    public static List<Candidate> Pick(IEnumerable<Candidate> all, int budget, DateTime now) =>
        all.Select(c => (c, rank: c.CheckedAt == null ? 0
                : c.State is "not-indexed" or "problem" && c.CheckedAt < now.AddDays(-3) ? 1
                : c.CheckedAt < now.AddDays(-14) ? 2 : 9))
            .Where(x => x.rank < 9)
            .OrderBy(x => x.rank).ThenByDescending(x => x.c.Why == "new").ThenByDescending(x => x.c.Impressions)
            .Take(budget).Select(x => x.c).ToList();

    // ── Ads: wasted search terms ────────────────────────────────────────────

    public sealed record TermRow(string Term, string? Campaign, string? AdGroup, decimal Cost, long Clicks, double Conversions, string? Status);

    private static readonly Regex OffTopic = new(
        @"\b(job|jobs|vacancy|vacancies|naukri|salary|recruitment|bharti|course|courses|admission|syllabus|exam|free|pdf|download|meaning|definition|wikipedia|wiki|images?|photos?|video|song|movie|login|apk)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static List<AdsWastedTerm> Wasted(IEnumerable<TermRow> rows, decimal minCost)
    {
        var list = new List<AdsWastedTerm>();
        foreach (var r in rows)
        {
            if (r.Conversions > 0 || r.Status is "ADDED" or "EXCLUDED" or "ADDED_EXCLUDED") continue;
            var off = OffTopic.Match(r.Term);
            if (!off.Success && r.Cost < minCost) continue;
            list.Add(new AdsWastedTerm
            {
                Term = off.Success ? off.Value.ToLowerInvariant() : r.Term, Campaign = r.Campaign, AdGroup = r.AdGroup,
                Cost = Math.Round(r.Cost, 0), Clicks = r.Clicks, Match = off.Success ? "phrase" : "exact",
                Why = off.Success ? $"\"{r.Term}\" looks like a search for {off.Value.ToLowerInvariant()}, not a patient or a customer."
                    : $"{r.Clicks} clicks and no leads in 30 days.",
            });
        }
        // One line per word to block; the most expensive first.
        return list.GroupBy(w => (w.Term, w.Match))
            .Select(g => { var x = g.OrderByDescending(w => w.Cost).First(); x.Cost = g.Sum(w => w.Cost); x.Clicks = g.Sum(w => w.Clicks); return x; })
            .OrderByDescending(w => w.Match == "phrase").ThenByDescending(w => w.Cost).Take(40).ToList();
    }

    // ── Ads: searches no ad covers ──────────────────────────────────────────

    public sealed record KeywordRow(string Text, long? Searches, string? City, string Intent, decimal? HighBid);

    private static string[] Words(string s) => Regex.Split(s.ToLowerInvariant(), @"[^\p{L}\p{N}]+").Where(w => w.Length > 0).ToArray();

    public static List<AdsNewKeyword> NewKeywords(IEnumerable<KeywordRow> keywords, IEnumerable<string> adKeywords, int minSearches = 30)
    {
        var covered = adKeywords.Select(k => Words(k.Trim('"', '[', ']', '+'))).Where(w => w.Length > 0).ToList();
        return keywords
            .Where(k => (k.Searches ?? 0) >= minSearches
                        && (k.Intent == "software" || (k.Intent is "doctor" or "nearme" or "hospital" or "lab" or "cost" && (k.City != null || k.Intent == "nearme"))))
            .Where(k => { var w = Words(k.Text); return !covered.Any(c => c.All(w.Contains)); })
            .OrderByDescending(k => k.Searches).Take(25)
            .Select(k => new AdsNewKeyword { Text = k.Text, Searches = k.Searches, City = k.City, HighBid = k.HighBid }).ToList();
    }

    // ── Ads: budget, rank and cost hints ────────────────────────────────────

    public sealed record CampaignRow(string Name, decimal? DailyBudget, decimal Cost7, double Leads7, decimal CostPrev7, double LeadsPrev7,
        double? LostToBudget, double? LostToRank, decimal Cost14, double Leads14);

    private static string Rs(decimal v) => "₹" + Math.Round(v, 0).ToString("N0", System.Globalization.CultureInfo.GetCultureInfo("en-IN"));

    public static List<AdsHint> Hints(IEnumerable<CampaignRow> rows)
    {
        var hints = new List<AdsHint>();
        foreach (var c in rows)
        {
            if (c.Leads14 == 0 && c.Cost14 >= 1000)
                hints.Add(new() { Campaign = c.Name, Kind = "noleads", Text = $"{Rs(c.Cost14)} spent in 14 days with no leads. Check the search terms and the page the ad opens, or pause it." });
            if (c.LostToBudget is >= 0.2 && c.Leads7 > 0)
                hints.Add(new() { Campaign = c.Name, Kind = "budget", Text = $"Missing {c.LostToBudget:P0} of searches because the daily budget{(c.DailyBudget is { } b ? $" of {Rs(b)}" : "")} runs out. It brings leads, so a higher budget is worth weighing." });
            if (c.LostToRank is >= 0.4)
                hints.Add(new() { Campaign = c.Name, Kind = "rank", Text = $"Missing {c.LostToRank:P0} of searches because the ad ranks low. Better ad text and a closer landing page usually help more than a higher bid." });
            if (c.Leads7 >= 3 && c.LeadsPrev7 >= 3)
            {
                var now = c.Cost7 / (decimal)c.Leads7;
                var before = c.CostPrev7 / (decimal)c.LeadsPrev7;
                if (before > 0 && now >= before * 1.3m)
                    hints.Add(new() { Campaign = c.Name, Kind = "cost", Text = $"Cost per lead rose from {Rs(before)} to {Rs(now)} this week. Look at new search terms and any change made to the campaign." });
            }
        }
        return hints;
    }

    /// <summary>The campaign whose name shares the most words with the question, if any.</summary>
    public static string? Fits(string question, IEnumerable<string> campaigns)
    {
        var q = Words(question).Where(w => w.Length >= 4).ToHashSet();
        return campaigns.Select(c => (c, n: Words(c).Count(q.Contains))).Where(x => x.n > 0).OrderByDescending(x => x.n).Select(x => x.c).FirstOrDefault();
    }
}
