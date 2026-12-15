#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// The SEO monitor: rank moves per town, what a page read finds, site problems, uptime, Core Web Vitals, AI crawlers and
// visits, Hindi condition names, the weekly report and the one ranked to-do list.
public class SeoMonitorTests
{
    private static readonly DateOnly Last = new(2026, 12, 12);
    private static readonly Dictionary<string, string> CityIds = new() { ["purnea-bihar"] = "Purnea", ["kishanganj-bihar"] = "Kishanganj" };

    private static IEnumerable<RankRow> Week(string q, string? city, int daysBack, int imp, decimal pos, string page = "/specialties/urology/purnea-bihar") =>
        Enumerable.Range(0, 7).Select(i => new RankRow { Query = q, City = city, Day = Last.AddDays(-daysBack - i), Impressions = imp, Clicks = 0, Position = pos, Page = "https://doctordekho.nexeagle.com" + page });

    [Fact]
    public void Rank_moves_are_found_per_search_and_counted_per_town()
    {
        var rows = new List<RankRow>();
        rows.AddRange(Week("urologist in purnia", "Purnea", 7, 10, 6));   // was on page one
        rows.AddRange(Week("urologist in purnia", "Purnea", 0, 10, 13));  // now page two
        rows.AddRange(Week("kidney stone doctor purnia", "Purnea", 7, 5, 18));
        rows.AddRange(Week("kidney stone doctor purnia", "Purnea", 0, 5, 9));
        rows.AddRange(Week("child doctor near me", null, 7, 10, 4, "/specialties/pediatrics/kishanganj-bihar"));
        rows.AddRange(Week("child doctor near me", null, 0, 1, 4, "/specialties/pediatrics/kishanganj-bihar"));   // showings vanished
        rows.AddRange(Week("gynae kishanganj", "Kishanganj", 7, 1, 8));    // too few showings (7 a week) to call a drop
        rows.AddRange(Week("gynae kishanganj", "Kishanganj", 0, 1, 30));

        var r = SeoRules.Ranks("doctordekho", rows, CityIds);

        Assert.Equal(Last.AddDays(-6), r.From);
        var fell = r.Drops.Single(d => d.Query == "urologist in purnia");
        Assert.Equal("fell-off-page-one", fell.Kind);
        Assert.Equal(1, fell.Priority);
        Assert.Equal("/specialties/urology/purnea-bihar", fell.Page);
        var gone = r.Drops.Single(d => d.Query == "child doctor near me");
        Assert.Equal("vanished", gone.Kind);
        Assert.Equal("Kishanganj", gone.Town);   // from the page address: the search names no town
        Assert.DoesNotContain(r.Drops, d => d.Query == "gynae kishanganj");
        Assert.Equal("page-one", r.Gains.Single().Kind);

        var purnea = r.Towns.Single(t => t.Town == "Purnea");
        Assert.Equal(2, purnea.Searches);
        Assert.Equal(1, purnea.Top10);
        Assert.Equal(1, purnea.PageTwo);
        Assert.Equal(1, purnea.Drops);
        Assert.Equal(1, purnea.Gains);

        Assert.NotNull(SeoRules.Ranks("doctordekho", new List<RankRow>(), CityIds).Problem);
    }

    private const string Page = """
        <html><head><title>Urologists in Purnia: Timings, Fees and Booking</title>
        <link rel="canonical" href="https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar">
        <script type="application/ld+json">{"@context":"https://schema.org","@type":"ItemList","itemListElement":[{"@type":"ListItem","position":1,
          "item":{"@type":"Physician","name":"Dr A (example)","aggregateRating":{"@type":"AggregateRating","ratingValue":4.5,"ratingCount":0}}}]}</script>
        <script type="application/ld+json">{"@type":"FAQPage","mainEntity":[{"@type":"Question","name":"How do I book?"}]}</script>
        <script type="application/ld+json">{"@type":"MedicalClinic","name":"Example Clinic"</script>
        </head><body><nav><a href="/">Home</a></nav><main>
        <h1>Urologists in Purnia</h1>
        <a href="/doctors/dr-a--1?x=1#top">Dr A</a> <a href="https://doctordekho.nexeagle.com/specialties/urology">All</a>
        <a href="https://example.com/x">Out</a> <a href="/api/badge?d=1">Badge</a> <a href="tel:+919000000000">Call</a>
        <p>WORDS</p></main></body></html>
        """;

    private static string Words(int n, int seed = 0) => string.Join(" ", Enumerable.Range(0, n).Select(i => $"w{(i * 7 + seed) % 97}x{i % 13}"));

    [Fact]
    public void A_page_read_finds_structured_data_problems_links_and_a_fingerprint()
    {
        var read = SeoRules.ReadPage("https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar", 200, Page.Replace("WORDS", Words(200)), 420);
        Assert.Contains(read.SchemaProblems, p => p.Contains("AggregateRating: the number of ratings"));
        Assert.Contains(read.SchemaProblems, p => p.StartsWith("FAQPage"));
        Assert.Contains(read.SchemaProblems, p => p.Contains("not valid JSON"));
        Assert.Equal(new[] { "/", "/doctors/dr-a--1", "/specialties/urology" }, read.LinksOut);
        Assert.NotNull(read.TextPrint);
        Assert.Null(SeoRules.Fingerprint("too few words"));
        var same = SeoRules.Fingerprint(Words(200));
        Assert.Equal(0, SeoRules.Distance(same!, SeoRules.Fingerprint(Words(200))!));
        Assert.True(SeoRules.Distance(same!, SeoRules.Fingerprint(Words(200, 31))!) > 3);
    }

    [Fact]
    public void Site_problems_are_found_and_orphans_only_once_most_pages_are_read()
    {
        var print = SeoRules.Fingerprint(Words(200))!;
        SeoRules.PageFacts P(string path, int status = 200, string[]? links = null, string? text = null, int words = 300) =>
            new(path, status, false, "https://doctordekho.nexeagle.com" + path, Array.Empty<string>(), words, links ?? Array.Empty<string>(), text, true, null);
        var pages = new List<SeoRules.PageFacts>
        {
            P("/", links: new[] { "/x/a", "/gone" }),
            P("/x/a", text: print),
            P("/x/b", text: print),       // reads the same as /x/a
            P("/gone", 404),
        };
        var imp = new Dictionary<string, long> { ["/x/a"] = 500, ["/x/b"] = 20 };
        var issues = SeoRules.Issues("https://doctordekho.nexeagle.com", pages, pages.Select(p => p.Path).ToList(), imp);
        Assert.Equal("page-error", issues[0].Kind);
        Assert.Contains(issues, i => i.Kind == "broken-link" && i.OtherPath == "/gone");
        var copy = issues.Single(i => i.Kind == "near-copy");
        Assert.Equal("/x/b", copy.Path);
        Assert.Equal("/x/a", copy.OtherPath);
        Assert.Contains(issues, i => i.Kind == "orphan" && i.Path == "/x/b");
        Assert.DoesNotContain(issues, i => i.Kind == "orphan" && i.Path == "/x/a");

        var fewRead = SeoRules.Issues("https://doctordekho.nexeagle.com", pages.Take(2).ToList(), Enumerable.Range(0, 10).Select(i => "/p" + i).ToList(), imp);
        Assert.DoesNotContain(fewRead, i => i.Kind == "orphan");
    }

    [Fact]
    public void An_outage_is_two_failed_checks_in_a_row()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0);
        var checks = Enumerable.Range(0, 20).Select(i => new SeoRules.UptimeFact(now.AddMinutes(-10 * (20 - i)), i is not (5 or 6 or 12), 300)).ToList();
        var up = SeoRules.Uptime(checks, now);
        Assert.True(up.Up);
        Assert.Equal(1, up.Outages);
        Assert.Equal(85m, up.UpPercent);
        var down = SeoRules.Uptime(checks.Append(new(now.AddMinutes(1), false, 0)).Append(new(now.AddMinutes(2), false, 0)).ToList(), now.AddMinutes(3));
        Assert.False(down.Up);
        Assert.Equal(2, down.Outages);
    }

    [Fact]
    public void PageSpeed_answers_are_read_real_users_first()
    {
        var page = """{"loadingExperience":{"overall_category":"SLOW","metrics":{"LARGEST_CONTENTFUL_PAINT_MS":{"percentile":4100},"INTERACTION_TO_NEXT_PAINT":{"percentile":180},"CUMULATIVE_LAYOUT_SHIFT_SCORE":{"percentile":12}}},"lighthouseResult":{"categories":{"performance":{"score":0.42}}}}""";
        var v = SeoRules.ReadPageSpeed(page);
        Assert.Equal(("page", 4100, 180, 0.12m, 42), (v.Source, v.LcpMs, v.InpMs, v.Cls, v.Score));
        var (good, plain) = SeoRules.VitalsPlain(v.LcpMs, v.InpMs, v.Cls, v.Source);
        Assert.False(good);
        Assert.Contains("4.1 s", plain);
        Assert.Contains("jumps", plain);

        var lab = SeoRules.ReadPageSpeed("""{"loadingExperience":{},"lighthouseResult":{"categories":{"performance":{"score":0.9}},"audits":{"largest-contentful-paint":{"numericValue":1800.4},"cumulative-layout-shift":{"numericValue":0.01}}}}""");
        Assert.Equal(("lab", 1800, 90), (lab.Source, lab.LcpMs, lab.Score));
        Assert.True(SeoRules.VitalsPlain(lab.LcpMs, lab.InpMs, lab.Cls, lab.Source).Good);
        Assert.NotNull(SeoRules.ReadPageSpeed("""{"error":{"message":"Quota exceeded"}}""").Error);
        Assert.NotNull(SeoRules.ReadPageSpeed(null).Error);
    }

    [Fact]
    public void Robots_txt_is_read_the_way_crawlers_read_it()
    {
        var dd = "User-Agent: *\nAllow: /\nDisallow: /admin\n\nUser-Agent: ChatGPT-User\nUser-Agent: OAI-SearchBot\nAllow: /\nDisallow: /requests\n\nUser-agent: GPTBot\nDisallow: /\n";
        var bots = SeoRules.AiCrawlers(dd);
        Assert.True(bots.Single(b => b.Bot == "OAI-SearchBot").Allowed);
        Assert.Equal("OAI-SearchBot", bots.Single(b => b.Bot == "OAI-SearchBot").Group);
        Assert.False(bots.Single(b => b.Bot == "GPTBot").Allowed);
        Assert.True(bots.Single(b => b.Bot == "PerplexityBot").Allowed);
        Assert.Equal("*", bots.Single(b => b.Bot == "PerplexityBot").Group);
        Assert.All(SeoRules.AiCrawlers("User-agent: *\nDisallow: /"), b => Assert.False(b.Allowed));
        Assert.All(SeoRules.AiCrawlers(null), b => Assert.True(b.Allowed));

        Assert.Equal("ChatGPT", SeoRules.AiEngine("chatgpt.com"));
        Assert.Equal("Perplexity", SeoRules.AiEngine("www.perplexity.ai"));
        Assert.Equal("Gemini", SeoRules.AiEngine("gemini.google.com"));
        Assert.Null(SeoRules.AiEngine("google"));
    }

    [Fact]
    public void Condition_names_are_checked_and_condition_pages_found_in_the_sitemap()
    {
        Assert.Null(SeoRules.CheckConditionName(new ConditionNameSave { Hindi = "किडनी की पथरी", Hinglish = "pathri, Gurde ki Pathri , pathri" }));
        Assert.Equal(new[] { "pathri", "gurde ki pathri" }, SeoRules.HinglishParts("pathri, Gurde ki Pathri , pathri"));
        Assert.NotNull(SeoRules.CheckConditionName(new ConditionNameSave { Hindi = "kidney stones" }));
        Assert.NotNull(SeoRules.CheckConditionName(new ConditionNameSave { Hinglish = "पथरी" }));
        var slugs = SeoRules.ConditionSlugs(new[] { "/conditions/kidney-stones/purnea-bihar", "/conditions/kidney-stones/purnea-bihar/line-bazar", "/hi/conditions/kidney-stones/purnea-bihar", "/conditions/vertigo/purnea-bihar", "/specialties/urology" });
        Assert.Equal(2, slugs["kidney-stones"]);
        Assert.Equal(1, slugs["vertigo"]);
        Assert.Contains("kidney-stones", SeoRules.BuiltInHindi);
    }

    [Fact]
    public void The_weekly_report_reads_plainly()
    {
        var rows = new List<RankRow>();
        rows.AddRange(Week("urologist in purnia", "Purnea", 7, 10, 6));
        rows.AddRange(Week("urologist in purnia", "Purnea", 0, 10, 13));
        var ranks = SeoRules.Ranks("doctordekho", rows, CityIds);
        var text = SeoRules.WeeklyText(new SeoRules.WeekFacts("Doctor Dekho", ranks, 30, 20, new UptimeDto { UpPercent = 99.9m }, 1, 2, 0,
            new List<AiVisitsDto> { new() { Engine = "ChatGPT", Sessions = 4, PreviousSessions = 1 } }, 3, 1, 2, 5, 7));
        Assert.StartsWith("Doctor Dekho: Google search, week to 12 Dec", text);
        Assert.Contains("30 clicks (up 50%)", text);
        Assert.Contains("- Purnea:", text);
        Assert.Contains("\"urologist in purnia\": Fell off Google's first page: from 6 to 13.", text);
        Assert.Contains("ChatGPT 4", text);
        Assert.Contains("Doctors whose Google listing links to their page: 7", text);
        Assert.DoesNotContain("best", text, StringComparison.OrdinalIgnoreCase);

        var monday = new DateTime(2026, 12, 14, 9, 0, 0);
        Assert.True(SeoRules.ReportDue(monday, new DateOnly(2026, 12, 5), new DateOnly(2026, 12, 12)));
        Assert.False(SeoRules.ReportDue(monday, new DateOnly(2026, 12, 12), new DateOnly(2026, 12, 12)));
        Assert.False(SeoRules.ReportDue(monday.AddDays(1), null, new DateOnly(2026, 12, 12)));
    }

    [Fact]
    public void Today_is_one_list_most_urgent_first_then_busiest()
    {
        var items = new List<FixItemDto>
        {
            new() { Kind = "orphan", Priority = 3, Impressions = 9000, Path = "/a" },
            new() { Kind = "rank-drop", Priority = 2, Impressions = 50, Path = "/b" },
            new() { Kind = "rank-drop", Priority = 2, Impressions = 500, Path = "/c" },
            new() { Kind = "rank-drop", Priority = 2, Impressions = 500, Path = "/c" },
            new() { Kind = "page-error", Priority = 1, Impressions = 0, Path = "/d" },
        };
        Assert.Equal(new[] { "/d", "/c", "/b", "/a" }, SeoRules.Rank(items, 10).Select(i => i.Path));
        Assert.Equal(2, SeoRules.Rank(items, 2).Count);
    }

    [Fact]
    public void Claude_reads_the_monitor_and_records_only_what_it_saw()
    {
        var view = new ConnectedUser { FullName = "Asha (example)", Permissions = new HashSet<string> { "website.view" } };
        var edit = new ConnectedUser { FullName = "Asha (example)", Permissions = new HashSet<string> { "website.view", "website.edit" } };
        var tools = new SeoTools(null!);
        var read = tools.List(view).Select(t => t.Name).ToList();
        Assert.Contains("seo_ranks", read);
        Assert.DoesNotContain("seo_ai_record", read);
        var all = tools.List(edit).ToList();
        Assert.Contains(all, t => t.Name == "seo_ai_record" && t.Description.Contains("never guess"));
        Assert.Contains(all, t => t.Name == "condition_name_save");
        Assert.Empty(tools.List(new ConnectedUser { Permissions = new HashSet<string>() }));
    }

    [Fact]
    public void Bing_is_told_only_about_live_new_or_changed_indexable_pages()
    {
        Assert.True(SeoRules.IsLiveBase("https://doctordekho.nexeagle.com"));
        Assert.False(SeoRules.IsLiveBase("https://doctordekho-dev.nexeagle.com"));
        Assert.False(SeoRules.IsLiveBase("http://nexeagle.com"));
        Assert.True(SeoRules.ValidIndexNowKey(SeoRules.NewIndexNowKey()));
        Assert.False(SeoRules.ValidIndexNowKey("short"));

        var print = SeoRules.ContentPrint("abc", "Title");
        Assert.NotEqual(print, SeoRules.ContentPrint("abc", "Other title"));
        var pages = new[]
        {
            new SeoRules.IndexNowPage("/b", 200, true, false, null, print, print),                       // unchanged
            new SeoRules.IndexNowPage("/c", 200, true, false, null, print, "old"),                       // changed
            new SeoRules.IndexNowPage("/a", 200, true, false, "https://x/a", print, null),               // new
            new SeoRules.IndexNowPage("/gone", 404, true, false, null, print, null),
            new SeoRules.IndexNowPage("/hidden", 200, true, true, null, print, null),
            new SeoRules.IndexNowPage("/dup", 200, true, false, "https://x/a", print, null),             // canonical elsewhere
            new SeoRules.IndexNowPage("/old", 200, false, false, null, print, null),                     // left the sitemap
        };
        Assert.Equal(new[] { "/a", "/c" }, SeoRules.IndexNowDue(pages));

        using var body = JsonDocument.Parse(SeoRules.IndexNowBody("https://doctordekho.nexeagle.com/", "k1234567", new[] { "/", "/a" }));
        Assert.Equal("doctordekho.nexeagle.com", body.RootElement.GetProperty("host").GetString());
        Assert.Equal("https://doctordekho.nexeagle.com/indexnow-key.txt", body.RootElement.GetProperty("keyLocation").GetString());
        Assert.Equal("https://doctordekho.nexeagle.com/a", body.RootElement.GetProperty("urlList")[1].GetString());
        Assert.True(SeoRules.IndexNowAnswer(202, null).Ok);
        Assert.Contains("indexnow-key.txt", SeoRules.IndexNowAnswer(403, null).Plain);
    }

    [Fact]
    public void Missing_Google_set_up_is_named_worst_first()
    {
        Assert.Equal(1, SeoRules.GoogleGaps(false, false, false, false)!.Value.Priority);
        Assert.Contains("not connected", SeoRules.GoogleGaps(true, false, false, false)!.Value.Title);
        Assert.Contains("Search Console", SeoRules.GoogleGaps(true, true, false, true)!.Value.Title);
        var ga = SeoRules.GoogleGaps(true, true, true, false)!.Value;
        Assert.Equal(2, ga.Priority);
        Assert.Contains("Analytics", ga.Title);
        Assert.Null(SeoRules.GoogleGaps(true, true, true, true));
    }

    [Fact]
    public void Progress_counts_each_town_week_by_week_and_judges_health_areas_on_their_own()
    {
        var last = new DateOnly(2026, 12, 12);
        var cityIds = new Dictionary<string, string> { ["purnea-bihar"] = "Purnea", ["kishanganj-bihar"] = "Kishanganj" };
        var rows = new List<RankRow>
        {
            new() { Query = "urologist purnia (example)", City = "Purnea", Day = last, Impressions = 40, Clicks = 2, Position = 8m },
            new() { Query = "urologist purnia (example)", City = "Purnea", Day = last.AddDays(-7), Impressions = 60, Clicks = 1, Position = 14m },
            new() { Query = "child doctor kishanganj (example)", Page = "/specialties/pediatrics/kishanganj-bihar", Day = last.AddDays(-1), Impressions = 10, Clicks = 1, Position = 6m },
        };
        var weeks = ProgressRules.Weeks(rows, cityIds, last, 2);
        Assert.Equal(2, weeks.Count);
        Assert.Equal(last.AddDays(-13), weeks[0].From);
        var now = weeks[1];
        Assert.Equal(40, now.Towns.Single(t => t.Town == "Purnea").Impressions);
        Assert.Equal(1, now.Towns.Single(t => t.Town == "Purnea").PageOne);
        Assert.Equal(0, weeks[0].Towns.Single(t => t.Town == "Purnea").PageOne);
        Assert.Equal("Kishanganj", now.Towns[1].Town);
        Assert.Single(ProgressRules.Weeks(rows, cityIds, last, 2, "Kishanganj")[1].Towns);

        var h = ProgressRules.Headline(weeks, Array.Empty<TownRankDto>());
        Assert.Equal(3, h.Clicks);
        Assert.Equal(1, h.PreviousClicks);
        Assert.Equal(2, h.PageOne);
        Assert.Null(h.Appointments);
        Assert.Contains("do not record yet", h.AppointmentsNote);

        var drops = Enumerable.Range(0, 4).Select(n => new RankMoveDto { Query = $"q{n}", Page = "/doctors/dr-a-urology-purnea", PageLabel = "Dr A (example)" }).ToList();
        Assert.Contains("All 4 drops", ProgressRules.DropNote(drops));
        Assert.Null(ProgressRules.DropNote(drops.Take(2).ToList()));

        var why = ProgressRules.NotInGoogleWhy(new[] { ("not-indexed", "The address redirects. List the final address."), ("not-indexed", "The address redirects. Fix it."), ("indexed", "Fine.") });
        Assert.Equal("The address redirects", Assert.Single(why).Label);
        Assert.Equal(2, why[0].Count);

        var health = new SiteHealthDto
        {
            SitemapPages = 92, PagesRead = 92, Uptime = new UptimeDto { Up = true, UpPercent = 100, LastMs = 208 },
            Counts = new Dictionary<string, int> { ["orphan"] = 20, ["near-copy"] = 6 },
            Vitals = new List<VitalDto> { new() { Path = "/", Error = "Quota exceeded for quota metric 'Queries'" } },
            IndexNow = new IndexNowDto { Enabled = true, Total = 92 },
        };
        var areas = ProgressRules.Areas(health, (63, 25, 22, true), new List<(string, int)> { ("https://example.com/sitmap.xml", 1) },
            new AiSearchDto { LlmsTxt = true, Crawlers = new() { new AiCrawlerDto { Bot = "GPTBot", Allowed = true } } });
        Assert.Equal("good", areas.Single(a => a.Key == "uptime").State);
        Assert.Equal("good", areas.Single(a => a.Key == "read").State);
        var index = areas.Single(a => a.Key == "index");
        Assert.Equal("work", index.State);
        Assert.Contains("47 not indexed (reasons below)", index.Lines);
        Assert.Contains(index.Lines, l => l.Contains("sitmap.xml"));
        Assert.Equal("26 to fix", areas.Single(a => a.Key == "links").Big);
        Assert.Equal("none", areas.Single(a => a.Key == "speed").State);
        Assert.Equal("good", areas.Single(a => a.Key == "bing-ai").State);
        Assert.Equal(26, ProgressRules.HealthProblems(health.Counts));
        Assert.Equal("none", ProgressRules.Areas(health, (0, 0, 0, false), new List<(string, int)>(), new AiSearchDto()).Single(a => a.Key == "index").State);
    }
}
