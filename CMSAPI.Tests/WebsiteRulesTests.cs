#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// Marketing → Manage Website: Doctor Dekho's addresses, coverage of the places served, the fix list, the page check,
// and Claude's tools (drafts only, never live).
public class WebsiteRulesTests
{
    [Fact]
    public void Addresses_are_built_as_Doctor_Dekho_builds_them()
    {
        Assert.Equal("purnea-bihar", WebsiteRules.CityId("Purnea", "Bihar"));
        Assert.Equal("khazanchi-haat", WebsiteRules.Slug("Khazanchi Haat"));
        Assert.Equal("t-nagar", WebsiteRules.Slug("T. Nagar"));
        Assert.Equal("/specialties/urology/purnea-bihar", WebsiteRules.NormalizePath("https://doctordekho.nexeagle.com/specialties/Urology/purnea-bihar/?x=1#top"));
        Assert.Equal("/", WebsiteRules.NormalizePath("https://doctordekho.nexeagle.com"));
        Assert.Equal("dr-asif-iqbal-neurology-purnea", WebsiteRules.DoctorBase("/doctors/dr-asif-iqbal-neurology-purnea--9b82c587-060b"));
        Assert.Equal("dr-asif-iqbal-neurology-purnea", WebsiteRules.DoctorBase("/doctors/dr-asif-iqbal-neurology-purnea"));
        Assert.Null(WebsiteRules.DoctorBase("/specialties/urology"));
        Assert.Equal("Dr Md Taquedis Noori Urology Purnea", WebsiteRules.CleanName("Dr Md Taquedis Noori Urology Purnea  F7445125 Df8b 45D9 9441 Fc2a47208caa"));
    }

    [Fact]
    public void A_sitemap_and_a_sitemap_index_are_read()
    {
        var xml = "<urlset><url><loc>https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar</loc></url><url><loc> https://doctordekho.nexeagle.com/a?b=1&amp;c=2 </loc></url></urlset>";
        Assert.Equal(new[] { "https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar", "https://doctordekho.nexeagle.com/a?b=1&c=2" }, WebsiteRules.SitemapLocs(xml));
        Assert.False(WebsiteRules.IsSitemapIndex(xml));
        Assert.True(WebsiteRules.IsSitemapIndex("<sitemapindex><sitemap><loc>x</loc></sitemap></sitemapindex>"));
    }

    private static readonly List<WebsiteRules.Place> Seemanchal = new()
    {
        new() { City = "Purnea", State = "Bihar" },
        new() { City = "Purnea", State = "Bihar", Area = "Line Bazar" },
        new() { City = "Purnea", State = "Bihar", Area = "Madhubani" },
        new() { City = "Katihar", State = "Bihar" },
    };

    [Fact]
    public void Coverage_shows_each_place_its_pages_doctors_and_what_to_do()
    {
        var sitemap = new List<string>
        {
            "/specialties/urology", "/specialties/urology/purnea-bihar", "/specialties/urology/purnea-bihar/line-bazar",
            "/specialties/neurology/purnea-bihar", "/conditions/kidney-stones/purnea-bihar",
            "/doctors/dr-md-taquedis-noori-urology-purnea--f744", "/doctors/dr-asif-iqbal-neurology-purnea--9b82",
        };
        var stats = new Dictionary<string, PageStat>
        {
            ["/specialties/urology/purnea-bihar"] = new() { Impressions = 300, Clicks = 1, Position = 18m },
            ["/doctors/dr-md-taquedis-noori-urology-purnea--f744"] = new() { Impressions = 600, Clicks = 2, Position = 19m },
            ["/doctors/dr-asif-iqbal-neurology-purnea"] = new() { Impressions = 40, Clicks = 6, Position = 3m },
        };
        var c = WebsiteRules.Coverage("doctordekho", Seemanchal, sitemap, stats, new HashSet<string> { "/specialties/urology/purnea-bihar" });

        Assert.Equal(new[] { "urology", "neurology" }, c.Specialties);
        var purnea = c.Rows[0];
        Assert.Equal(2, purnea.Pages);
        Assert.Equal(1, purnea.ConditionPages);
        Assert.Equal(2, purnea.Doctors);   // two distinct doctors name Purnea (the Asif Iqbal pages are one doctor)
        Assert.Equal(940, purnea.Impressions);
        Assert.Equal("page-two", purnea.Status);
        Assert.True(purnea.Cells.Single(x => x.Specialty == "urology").HasPageText);

        var lineBazar = c.Rows[1];
        Assert.Null(lineBazar.Doctors);
        Assert.Equal(1, lineBazar.Pages);
        Assert.Equal("not-shown", lineBazar.Status);

        Assert.Equal("no-pages", c.Rows[2].Status);           // Madhubani: no address names it yet
        Assert.Contains("Madhubani", c.Rows[2].Advice);
        Assert.Equal("no-doctors", c.Rows[3].Status);         // Katihar
        Assert.Contains("Unclaimed doctors", c.Rows[3].Advice);
    }

    [Fact]
    public void An_old_doctor_address_that_now_redirects_is_not_a_duplicate()
    {
        var stats = new Dictionary<string, PageStat>
        {
            ["/doctors/dr-asif-iqbal-neurology-purnea--9b82"] = new() { Impressions = 80, Clicks = 8, Position = 7.6m },
            ["/doctors/dr-asif-iqbal-neurology-purnea"] = new() { Impressions = 34, Clicks = 1, Position = 31.6m },
            ["/doctors/dr-b-ent-purnea--77aa"] = new() { Impressions = 40, Clicks = 1, Position = 12m },
            ["/doctors/dr-b-ent-purnea"] = new() { Impressions = 40, Clicks = 1, Position = 12m },
        };
        // Dr B: both addresses are in the sitemap (an unclaimed listing beside the partner page), so still two pages.
        var sitemap = new List<string> { "/doctors/dr-asif-iqbal-neurology-purnea", "/doctors/dr-b-ent-purnea", "/doctors/dr-b-ent-purnea--77aa" };
        var fixes = WebsiteRules.Fixes(sitemap, stats, Array.Empty<(Guid, string)>(), Array.Empty<(string, string?)>(), null);
        var dup = fixes.Single(f => f.Kind == "duplicate-doctor");
        Assert.Contains("Dr B", dup.Title);
    }

    [Fact]
    public void The_fix_list_puts_drafts_and_duplicate_doctors_first()
    {
        var stats = new Dictionary<string, PageStat>
        {
            ["/doctors/dr-asif-iqbal-neurology-purnea--9b82"] = new() { Impressions = 80, Clicks = 8, Position = 7.6m },
            ["/doctors/dr-asif-iqbal-neurology-purnea"] = new() { Impressions = 34, Clicks = 1, Position = 31.6m },
            ["/doctors/dr-md-taquedis-noori-urology-purnea--f744"] = new() { Impressions = 926, Clicks = 3, Position = 18.3m },
            ["/"] = new() { Impressions = 60, Clicks = 0, Position = 4.5m },
            ["/tiny"] = new() { Impressions = 5, Clicks = 0, Position = 15m },
        };
        var fixes = WebsiteRules.Fixes(new List<string>(), stats,
            new[] { (Guid.NewGuid(), "Dr Md Taquedis Noori Urology Purnea  F7445125 Df8b"), (Guid.NewGuid(), "Kidney stones") },
            new[] { ("/specialties/urology/purnea-bihar", (string?)"Tasquil Noori (via Claude)") }, null);

        Assert.Equal("draft-waiting", fixes[0].Kind);
        var dup = fixes.Single(f => f.Kind == "duplicate-doctor");
        Assert.Equal(1, dup.Priority);
        Assert.Equal("/doctors/dr-asif-iqbal-neurology-purnea--9b82", dup.Path);
        Assert.Contains("Dr Asif Iqbal", dup.Title);
        Assert.Contains(fixes, f => f.Kind == "page-two" && f.Path == "/doctors/dr-md-taquedis-noori-urology-purnea--f744");
        Assert.Contains(fixes, f => f.Kind == "low-clicks" && f.Path == "/");
        Assert.DoesNotContain(fixes, f => f.Path == "/tiny");
        Assert.Equal(1, fixes.Count(f => f.Kind == "topic-name"));
    }

    [Fact]
    public void The_page_check_reads_title_description_headings_schema_and_links()
    {
        var words = string.Join(" ", Enumerable.Repeat("Urologists in Purnia treat kidney stones and prostate problems.", 50));
        var html = "<html><head><title>Best Urologist in Purnia | Book on Doctor Dekho</title>" +
                   "<meta content=\"Find the best urologist in Purnia: kidney stones, prostate and urine problems. See timings, fees and book an appointment on Doctor Dekho.\" name=\"description\">" +
                   "<link rel=\"canonical\" href=\"https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar\"/>" +
                   "<script type=\"application/ld+json\">{\"@context\":\"https://schema.org\",\"@graph\":[{\"@type\":\"ItemList\"},{\"@type\":[\"Physician\",\"MedicalBusiness\"]}]}</script>" +
                   "<script>var x = 'not words';</script></head><body><h1>Urologists in Purnia</h1><h2>Questions</h2><p>" + words + "</p>" +
                   string.Concat(Enumerable.Range(0, 6).Select(i => $"<a href=\"/doctors/d{i}\">d</a>")) + "<a href=\"https://example.com\">x</a></body></html>";
        var c = WebsiteRules.CheckHtml("https://doctordekho.nexeagle.com/specialties/urology/purnea-bihar", 200, html, 900, "urologist in purnia");

        Assert.Equal("Best Urologist in Purnia | Book on Doctor Dekho", c.Title);
        Assert.StartsWith("Find the best urologist in Purnia", c.Description);
        Assert.Equal(new[] { "ItemList", "Physician", "MedicalBusiness" }, c.SchemaTypes);
        Assert.Equal(6, c.InternalLinks);
        Assert.False(c.NoIndex);
        Assert.True(c.Words > 300);
        Assert.Equal(c.Checks.Count, c.Passed);

        var bad = WebsiteRules.CheckHtml("https://doctordekho.nexeagle.com/x", 200,
            "<title>X</title><meta name=\"robots\" content=\"noindex\"><link rel=\"canonical\" href=\"https://doctordekho.nexeagle.com/y\"><h1>a</h1><h1>b</h1>", 3000, null);
        Assert.True(bad.NoIndex);
        Assert.False(bad.Checks.Single(x => x.Name == "Canonical address").Pass);
        Assert.False(bad.Checks.Single(x => x.Name == "One main heading").Pass);
        Assert.False(bad.Checks.Single(x => x.Name == "Loads quickly").Pass);
    }

    [Fact]
    public void Page_text_drafts_are_checked_and_questions_kept_tidy()
    {
        Assert.NotNull(WebsiteRules.DraftProblem(new PageTextSave { Path = "/x" }));
        Assert.NotNull(WebsiteRules.DraftProblem(new PageTextSave { Path = "/x", Intro = "<script>alert(1)</script>" }));
        Assert.Null(WebsiteRules.DraftProblem(new PageTextSave { Path = "/x", Title = "Urologist in Purnia" }));
        var json = WebsiteRules.WriteFaq(new List<FaqItem> { new() { Q = " Where? ", A = " Line Bazar " }, new() { Q = "Empty", A = "" } });
        var faq = WebsiteRules.ReadFaq(json);
        Assert.Single(faq);
        Assert.Equal("Where?", faq[0].Q);
        Assert.Empty(WebsiteRules.ReadFaq("not json"));

        var parsed = WebsiteTools.ParseFaq("Q: Is a kidney stone dangerous?\nA: Most pass on their own.\nSee a doctor if there is fever.\nQ: Fee?\nA: Ask the clinic.");
        Assert.Equal(2, parsed.Count);
        Assert.Equal("Most pass on their own. See a doctor if there is fever.", parsed[0].A);
    }

    private static readonly List<WebsiteRules.Place> Named = new()
    {
        new() { City = "Purnea", State = "Bihar", AlsoKnownAs = "Purnia" },
        new() { City = "Purnea", State = "Bihar", Area = "Line Bazar" },
        new() { City = "Purnea", State = "Bihar", Area = "Madhubani" },
        new() { City = "Kishanganj", State = "Bihar" },
    };

    [Fact]
    public void Pages_are_named_as_people_would_name_them()
    {
        Assert.Equal("Urologists in Purnia", WebsiteRules.Label("/specialties/urology/purnea-bihar", Named));
        Assert.Equal("Child specialists in Line Bazar, Purnia", WebsiteRules.Label("/specialties/pediatrics/purnea-bihar/line-bazar", Named));
        Assert.Equal("Kidney Stones in Kishanganj", WebsiteRules.Label("/conditions/kidney-stones/kishanganj-bihar", Named));
        Assert.Equal("Dr Md Taquedis Noori · Urology · Purnia", WebsiteRules.Label("/doctors/dr-md-taquedis-noori-urology-purnea--f7445125-df8b", Named));
        Assert.Equal("Dr Md Khalid · Paediatrician Child Specialist · Kishanganj", WebsiteRules.Label("/doctors/dr-md-khalid-paediatrician-child-specialist-kishanganj--1260003d", Named));
        Assert.Equal("Home page", WebsiteRules.Label("https://doctordekho.nexeagle.com/", Named));
        Assert.Equal("R K Multispeciality Hospital", WebsiteRules.Label("/hospitals/r-k-multispeciality-hospital", Named));
        Assert.Equal("Katihar", WebsiteRules.PlaceName("katihar-bihar", null, Named));
    }

    [Fact]
    public void The_CMS_suggests_careful_page_text_from_the_searches_and_the_towns_name()
    {
        var s = WebsiteRules.Suggest("doctordekho", "/specialties/urology/purnea-bihar", Named,
            new List<(string, long)> { ("best urology near me purnia", 86), ("urology purnia", 74) }, new PageStat { Impressions = 320, Position = 18.3m })!;
        Assert.Equal("best urology near me purnia", s.MainKeyword);
        Assert.True(s.Title!.Length <= 60, s.Title);
        Assert.Contains("Urologists in Purnia", s.Title);
        Assert.InRange(s.Description!.Length, 60, 160);
        Assert.Contains("Line Bazar", s.Intro);
        Assert.StartsWith("How do I find a urologist near me in Purnia?", s.Faq![0].Q);
        Assert.Contains("position 18.3", s.Note);
        Assert.Null(WebsiteRules.DraftProblem(s));
        Assert.DoesNotContain("best", s.Title!.ToLowerInvariant());   // no claims about who is best

        var doctor = WebsiteRules.Suggest("doctordekho", "/doctors/dr-md-taquedis-noori-urology-purnea--f744", Named, new List<(string, long)>(), null)!;
        Assert.StartsWith("Dr Md Taquedis Noori, Urology in Purnia", doctor.Title);
        Assert.True(doctor.Title!.Length <= 60);
        Assert.Null(WebsiteRules.Suggest("doctordekho", "/labs", Named, new List<(string, long)>(), null));
    }

    // ── Claude's tools ──────────────────────────────────────────────────────

    private static ConnectedUser Person(params string[] permissions) => new()
    {
        ConnectionId = Guid.NewGuid(), UserId = Guid.NewGuid(), FullName = "Tasquil Noori", Permissions = new HashSet<string>(permissions.Append("work.claude")),
    };

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public async Task Claude_drafts_page_text_and_puts_it_live_only_with_publish()
    {
        var fake = new FakeWebsite();
        var tools = new WebsiteTools(fake);
        Assert.Empty(tools.List(Person("work.view")));
        Assert.DoesNotContain(tools.List(Person("website.view")), t => t.Name == "page_text_suggest");
        var names = tools.List(Person("website.view", "website.edit")).Select(t => t.Name).ToList();
        Assert.Contains("page_text_suggest", names);
        Assert.DoesNotContain(names, n => n.Contains("apply") || n.Contains("publish") || n.Contains("delete") || n.Contains("place_add"));
        // "All automatic" (26 Dec 2026): someone who may publish in the CMS can have Claude put page text live, after the content check.
        Assert.Contains("page_text_apply", tools.List(Person("website.view", "website.edit", "website.publish")).Select(t => t.Name));

        var refused = await tools.CallAsync(Person("website.view"), "page_text_suggest", Args(new { path = "/x", title = "T" }));
        Assert.True(refused.IsError);

        var r = await tools.CallAsync(Person("website.view", "website.edit", "website.publish"), "page_text_suggest", Args(new
        {
            path = "/specialties/urology/purnea-bihar", title = "Urologist in Purnia: Book a Visit", faq = "Q: Where?\nA: Line Bazar.",
        }));
        Assert.False(r.IsError, r.Text);
        var (actor, save) = fake.Drafts.Single();
        Assert.True(actor.CanPublish);                          // the person may publish, so Claude may too (page_text_apply)
        Assert.Equal("Tasquil Noori (via Claude)", actor.Name);
        Assert.Single(save.Faq!);
        Assert.Contains("Nothing is live yet", r.Text);
    }

    private sealed class FakeWebsite : IWebsiteService
    {
        public readonly List<(WebsiteActor, PageTextSave)> Drafts = new();

        public Task<WorkResult<PageTextDto>> SaveDraftAsync(WebsiteActor actor, PageTextSave save, CancellationToken ct = default)
        {
            Drafts.Add((actor, save));
            return Task.FromResult(WorkResult<PageTextDto>.Success(new PageTextDto { Path = WebsiteRules.NormalizePath(save.Path) }));
        }

        public Task<List<SitePlaceDto>> PlacesAsync(string? site, CancellationToken ct = default) => Task.FromResult(new List<SitePlaceDto>());
        public Task<WorkResult<SitePlaceDto>> CreatePlaceAsync(WebsiteActor actor, SitePlaceSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<SitePlaceDto>> UpdatePlaceAsync(WebsiteActor actor, Guid placeId, SitePlaceSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<PageTextDto>> PageTextsAsync(string? site, CancellationToken ct = default) => Task.FromResult(new List<PageTextDto>());
        public Task<WorkResult<PageTextDto>> PageTextAsync(string? site, string? path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<PageTextDto>> ApplyDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<PageTextDto>> DiscardDraftAsync(WebsiteActor actor, PageTextRef page, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<PublicPlaceDto>> PublicPlacesAsync(string site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<PublicPageTextDto>> PublicPageTextsAsync(string site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<string?> PublicReviewLinkAsync(string site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<CoverageDto> CoverageAsync(string? site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<FixItemDto>> FixListAsync(string? site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WebsiteTodayDto> TodayAsync(string? site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<PageCheckDto>> CheckPageAsync(PageCheckRequest request, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<WorkPageDto>> WorkPagesAsync(string? site, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<PageTextSave>> SuggestAsync(string? site, string? path, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> AutoSuggestAsync(string site, int max, CancellationToken ct = default) => throw new NotSupportedException();
        public Task WarmAsync(string site, CancellationToken ct = default) => throw new NotSupportedException();
    }

    [Fact]
    public void Hindi_pages_are_named_as_Hindi_and_get_no_English_suggestion()
    {
        var places = new List<WebsiteRules.Place>();
        Assert.Equal("Hindi · Home page", WebsiteRules.Label("/hi", places));
        Assert.StartsWith("Hindi · ", WebsiteRules.Label("/hi/specialties/urology/purnea-bihar", places));
        Assert.Null(WebsiteRules.Suggest("doctordekho", "/hi/specialties/urology/purnea-bihar", places, new List<(string, long)>(), null));
    }
}
