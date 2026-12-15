using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The SEO monitor for Claude (website.view): rank moves per town, site health, AI search and the weekly report; Hindi and
/// Hinglish condition names. With website.edit Claude can also record what an AI assistant answered (only what it actually
/// saw) and save condition names. Nothing here changes the live site.
/// </summary>
public class SeoTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "seo_ranks", "seo_progress", "seo_site_health", "seo_ai_search", "seo_ai_record", "seo_weekly_report", "condition_names", "condition_name_save",
    };

    private readonly ISeoMonitorService _seo;
    private readonly ISeoProgressService? _progress;

    public SeoTools(ISeoMonitorService seo, ISeoProgressService? progress = null)
    {
        _seo = seo;
        _progress = progress;
    }

    public bool Handles(string name) => Names.Contains(name);

    private static readonly string SiteHelp = "doctordekho (Doctor Dekho, the default) or nexeagle (the NexEagle website).";

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var site = ("site", E(SiteHelp, WebsiteRules.Sites), false);
        var tools = new List<BoardTool>
        {
            Tool("seo_ranks", "Google ranks per town", "Search Console's last 7 days against the 7 before: each town's showings, average place, searches on page one and two, " +
                 "and the searches that dropped (fell off page one, dropped 3+ places, or vanished) or climbed, with the page Google showed.", true,
                site, ("town", S("Only this town, e.g. Purnea or Kishanganj."), false)),
            Tool("seo_progress", "Is the SEO work paying off", "Progress since the work began, week by week: clicks, showings and searches on page one per town, " +
                 "site health in six areas (each judged on its own, no blended score), why pages are not in Google, what the team did in the last 7 days, " +
                 "and what is not measured yet.", true,
                site, ("town", S("Only this town, e.g. Purnea or Kishanganj."), false)),
            Tool("seo_site_health", "Site health", "Uptime this week, the sitemap pages read (errors, broken links, structured data problems, noindex or canonical clashes, " +
                 "pages nothing links to, near-copies) and Core Web Vitals on phones for the busiest pages. Busy pages first.", true,
                site, ("kind", E("Only one kind of problem.", "page-error", "broken-link", "schema", "noindex", "canonical", "orphan", "near-copy", "slow"), false)),
            Tool("seo_ai_search", "AI search", "Which AI crawlers robots.txt lets in, whether llms.txt is served, visits from AI assistants (Google Analytics, this week " +
                 "against last), the questions worth asking AI assistants (least recently checked first) and the answers checked so far.", true, site),
            Tool("seo_weekly_report", "Weekly SEO report", "The latest weekly reports (plain text, ready to share with the team).", true, site),
            Tool("condition_names", "Hindi condition names", "Doctor Dekho's condition pages and their Hindi and Hinglish names. A condition gets Hindi pages only " +
                 "once it has a Hindi name; those without one, busiest first, are the ones to name.", true,
                ("only_missing", B("Only conditions without a Hindi name."), false)),
        };
        if (Has(u, "website.edit"))
        {
            tools.Add(Tool("seo_ai_record", "Record an AI answer", "Records what an AI assistant answered to a question: whether it named the site, linked it, and " +
                "which other sites it named. Record only what you actually saw in that answer (for example a search you ran or an answer the user pasted); " +
                "never guess or fill in for an assistant you did not check.", false,
                site,
                ("question", S("The question as asked."), true),
                ("engine", E("The assistant.", SeoRules.Engines), true),
                ("mentioned", B("The answer named the site."), true),
                ("cited", B("The answer linked to the site."), false),
                ("cited_url", S("The site's page it linked, if any."), false),
                ("others", S("Other sites or clinics the answer named, comma separated."), false),
                ("note", S("Anything worth knowing, e.g. it named a doctor not listed on the site."), false)));
            tools.Add(Tool("condition_name_save", "Save condition names", "Saves the Hindi name (Devanagari) and the Hinglish names (Roman script, comma separated, " +
                "as people type them, e.g. pathri, gurde ki pathri) for a condition page. Use the everyday names people in Bihar use; keep them accurate; " +
                "the Hindi pages for it follow within the hour.", false,
                ("slug", S("The condition's address part, e.g. kidney-stones."), true),
                ("hindi", S("Hindi name in Devanagari, e.g. किडनी की पथरी."), false),
                ("hinglish", S("Hinglish names, comma separated."), false)));
        }
        return tools;
    }

    private static string? Site(JsonElement args)
    {
        var s = Str(args, "site")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s)) return null;
        return WebsiteRules.Sites.Contains(s) ? s : throw new InputException("site is doctordekho or nexeagle.");
    }

    private static WebsiteActor Actor(ConnectedUser u) => new() { UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanEdit = Has(u, "website.edit") };

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "website.view")) return BoardToolResult.Fail("Your role does not include Manage Website.");
        if (name is "seo_ai_record" or "condition_name_save" && !Has(u, "website.edit")) return BoardToolResult.Fail("Your role can look at the website but not change it.");
        try
        {
            switch (name)
            {
                case "seo_ranks": return Ranks(await _seo.RanksAsync(Site(args)), Str(args, "town"));
                case "seo_progress":
                    if (_progress == null) return BoardToolResult.Fail("Progress is not available here.");
                    return Progress(await _progress.ProgressAsync(Site(args), Str(args, "town")));
                case "seo_site_health": return Health(await _seo.HealthAsync(Site(args)), Str(args, "kind"));
                case "seo_ai_search":
                    var ai = await _seo.AiAsync(Site(args));
                    return Json("AI search: crawlers allowed by robots.txt, llms.txt, AI visits (Google Analytics), questions to check (least recent first) and answers checked.",
                        new { ai.Crawlers, ai.RobotsError, ai.LlmsTxt, ai.Visits, ai.VisitsProblem, Questions = ai.Questions.Take(15), ai.Checked, ai.Mentioned, ai.Cited, Recent = ai.Checks.Take(20) });
                case "seo_weekly_report":
                    var reports = await _seo.ReportsAsync(Site(args));
                    return reports.Count == 0 ? BoardToolResult.Ok("No weekly report yet: the first is made on Monday once Search Console has a week of figures.")
                        : BoardToolResult.Ok(string.Join("\n\n---\n\n", reports.Take(2).Select(r => r.Text)));
                case "condition_names":
                    var names = await _seo.ConditionNamesAsync();
                    if (Bool(args, "only_missing")) names = names.Where(n => !n.BuiltIn && n.Hindi == null).ToList();
                    return Json("Doctor Dekho condition pages (BuiltIn: the site has a Hindi name in its code). Impressions are Google showings in 28 days.", names.Take(150));
                case "seo_ai_record":
                    var r = await _seo.SaveAiCheckAsync(Actor(u), new AiCheckSave
                    {
                        Site = Site(args), Question = Need(args, "question"), Engine = Need(args, "engine"), Mentioned = Bool(args, "mentioned"), Cited = Bool(args, "cited"),
                        CitedUrl = Str(args, "cited_url"), Others = Str(args, "others"), Note = Str(args, "note"),
                    }, true);
                    return r.Ok ? BoardToolResult.Ok($"Recorded: {SeoRules.EngineName(r.Data!.Engine)} {(r.Data.Mentioned ? "named" : "did not name")} the site for \"{r.Data.Question}\".")
                        : BoardToolResult.Fail(r.Message ?? "Not recorded.");
                case "condition_name_save":
                    var c = await _seo.SaveConditionNameAsync(Actor(u), Need(args, "slug"), new ConditionNameSave { Hindi = Str(args, "hindi"), Hinglish = Str(args, "hinglish") });
                    return c.Ok ? BoardToolResult.Ok($"Saved for {c.Data!.Slug}: {c.Data.Hindi ?? "(no Hindi name)"}; Hinglish: {c.Data.Hinglish ?? "-"}. Doctor Dekho picks it up within the hour.")
                        : BoardToolResult.Fail(c.Message ?? "Not saved.");
                default: return BoardToolResult.Fail("There is no SEO tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static BoardToolResult Ranks(RanksDto r, string? town)
    {
        if (r.Problem != null) return BoardToolResult.Ok(r.Problem);
        var t = town?.Trim();
        bool Match(string? x) => string.IsNullOrEmpty(t) || string.Equals(x, t, StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine($"Week {r.From:d MMM} to {r.To:d MMM} against {r.PreviousFrom:d MMM} to {r.PreviousTo:d MMM} (Search Console).");
        foreach (var x in r.Towns.Where(x => Match(x.Town)))
            sb.AppendLine($"{x.Town}: {x.Searches} searches, shown {x.Impressions:N0} (was {x.PreviousImpressions:N0}), {x.Clicks:N0} clicks, average place {SeoRules.Fmt(x.Position)} (was {SeoRules.Fmt(x.PreviousPosition)}), top 3: {x.Top3}, page one: {x.Top10}, page two: {x.PageTwo}, drops {x.Drops}, gains {x.Gains}.");
        var drops = r.Drops.Where(d => Match(d.Town)).Take(20).ToList();
        if (drops.Count > 0) { sb.AppendLine("Drops:"); foreach (var d in drops) sb.AppendLine($"- \"{d.Query}\" ({d.Town ?? "no town"}) {d.Plain} Page: {d.PageLabel ?? d.Page ?? "-"}"); }
        var gains = r.Gains.Where(d => Match(d.Town)).Take(15).ToList();
        if (gains.Count > 0) { sb.AppendLine("Gains:"); foreach (var g in gains) sb.AppendLine($"- \"{g.Query}\" ({g.Town ?? "no town"}) {g.Plain}"); }
        return BoardToolResult.Ok(sb.ToString().Trim());
    }

    private static BoardToolResult Health(SiteHealthDto h, string? kind)
    {
        var issues = h.Issues.Where(i => string.IsNullOrEmpty(kind) || i.Kind == kind).Take(60);
        return Json($"{h.PagesRead} of {h.SitemapPages} sitemap pages read (oldest {h.OldestRead:d MMM}). Uptime and Core Web Vitals included; issues busiest first.",
            new { h.Uptime, h.IndexNow, h.Counts, Vitals = h.Vitals.Take(15), Issues = issues });
    }

    private static BoardToolResult Progress(ProgressDto p)
    {
        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"Progress for {(p.Site == "nexeagle" ? "nexeagle.com" : "Doctor Dekho")}{(p.Town != null ? $", {p.Town}" : string.Empty)}; the work began {p.Since:d MMM yyyy}.");
        if (p.SearchProblem != null) sb.AppendLine(p.SearchProblem);
        else
        {
            var h = p.Headline;
            sb.AppendLine($"Week {p.From:d MMM} to {p.To:d MMM}: clicks {h.Clicks} (was {h.PreviousClicks}), shown {h.Impressions} (was {h.PreviousImpressions}), searches on page one {h.PageOne} (was {h.PreviousPageOne}), top 3: {h.Top3}.");
            sb.AppendLine("Appointments from Google: " + (h.Appointments?.ToString() ?? $"not counted yet. {h.AppointmentsNote}"));
            sb.AppendLine("Week by week (oldest first): " + string.Join("; ", p.Weeks.Select(w =>
                $"{w.To:d MMM} shown {w.Towns.Sum(t => t.Impressions)}, clicks {w.Towns.Sum(t => t.Clicks)}, page one {w.Towns.Sum(t => t.PageOne)}" +
                (w.PagesInGoogle != null ? $", in Google {w.PagesInGoogle}" : string.Empty) + (w.HealthProblems != null ? $", problems {w.HealthProblems}" : string.Empty))));
            foreach (var t in p.Towns) sb.AppendLine($"- {t.Town}: shown {t.Impressions} (was {t.PreviousImpressions}), clicks {t.Clicks}, average place {t.Position?.ToString() ?? "-"} (was {t.PreviousPosition?.ToString() ?? "-"}), page one {t.Top10}, drops {t.Drops}, gains {t.Gains}.");
            if (p.DropNote != null) sb.AppendLine(p.DropNote);
        }
        sb.AppendLine("Site health:");
        foreach (var a in p.Health) sb.AppendLine($"- {a.Title}: {(a.State == "good" ? "healthy" : a.State == "work" ? "needs work" : "not measured")}, {a.Big}. {string.Join("; ", a.Lines)}.");
        if (p.NotInGoogle != null) sb.AppendLine($"Not in Google: {p.NotInGoogle}. " + string.Join("; ", p.NotInGoogleWhy.Select(r => $"{r.Label}: {r.Count}")));
        sb.AppendLine("Team, last 7 days: " + string.Join("; ", p.Work.Select(w => $"{w.Label} {w.Done}{(w.Of != null ? $" of {w.Of}" : string.Empty)}")));
        if (p.Gaps.Count > 0) sb.AppendLine("Not measured yet: " + string.Join("; ", p.Gaps.Select(g => $"{g.Title} ({g.Detail})")));
        return BoardToolResult.Ok(sb.ToString());
    }
}
