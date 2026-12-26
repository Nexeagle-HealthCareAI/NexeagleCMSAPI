#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Xunit;

// Manage Website → more content live from the CMS (script 65): sections, links, a Hindi intro and structured-data
// extras on page text, the /llms.txt lines, the content check before anything goes live, and Claude's tools.
public class PageTextSlotsTests
{
    private readonly DateTime _now = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);

    private (CmsDbContext Db, WebsiteService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var svc = new WebsiteService(db, null!, null!, new MemoryCache(new MemoryCacheOptions()), new ConfigurationBuilder().Build(), () => _now);
        return (db, svc);
    }

    private static readonly WebsiteActor Editor = new() { Name = "Tasquil", CanEdit = true, CanPublish = true };
    private const string Path = "/specialties/urology/purnea-bihar";

    private static PageTextSave Full() => new()
    {
        Site = "doctordekho", Path = Path, Title = "Urologists in Purnia", Intro = "Kidney stone and prostate doctors in Purnia.",
        Sections = new() { new PageSection { Heading = "When to see a urologist", Body = "Pain while passing urine, blood in urine or a stone on a scan." } },
        Links = new() { new PageLink { Text = "Kidney stone doctors in Purnia", Path = "/conditions/kidney-stones/purnea-bihar/" } },
        IntroHi = "पूर्णिया में मूत्र रोग विशेषज्ञ।",
        About = new PageAbout { About = new() { "Urology", "Kidney stones" }, AlternateNames = new() { "पथरी का डॉक्टर" } },
    };

    [Fact]
    public void Draft_rules_for_the_new_slots()
    {
        Assert.Null(WebsiteRules.DraftProblem(Full()));
        var s = Full(); s.Sections = Enumerable.Range(0, 5).Select(i => new PageSection { Heading = "H" + i, Body = "B" }).ToList();
        Assert.Contains("Up to 4 sections", WebsiteRules.DraftProblem(s));
        s = Full(); s.Sections = new() { new PageSection { Heading = "Only a heading", Body = "" } };
        Assert.Contains("both a heading and its text", WebsiteRules.DraftProblem(s));
        s = Full(); s.Links = new() { new PageLink { Text = "Elsewhere", Path = "https://example.com" } };
        Assert.Contains("not a page of this site", WebsiteRules.DraftProblem(s));
        s = Full(); s.Links = new() { new PageLink { Text = "Sneaky", Path = "//evil.com" } };
        Assert.Contains("not a page of this site", WebsiteRules.DraftProblem(s));
        s = Full(); s.IntroHi = "Not Hindi at all";
        Assert.Contains("Devanagari", WebsiteRules.DraftProblem(s));
        s = Full(); s.Sections = new() { new PageSection { Heading = "x", Body = "<script>alert(1)</script>" } };
        Assert.Contains("plain text", WebsiteRules.DraftProblem(s));
        // Only new slots is enough to save.
        Assert.Null(WebsiteRules.DraftProblem(new PageTextSave { Path = Path, Links = new() { new PageLink { Text = "Doctors in Purnia", Path = "/doctors" } } }));
    }

    [Fact]
    public void Llms_page_takes_only_lines()
    {
        Assert.Null(WebsiteRules.DraftProblem(new PageTextSave { Path = "/llms.txt", Intro = "Doctor Dekho is free for life for doctors.\nIt started in Seemanchal, Bihar." }));
        Assert.Contains("only the intro", WebsiteRules.DraftProblem(new PageTextSave { Path = "/llms.txt", Intro = "x", Title = "No" }));
        Assert.Contains("not headings", WebsiteRules.DraftProblem(new PageTextSave { Path = "/llms.txt", Intro = "# Heading" }));
        Assert.Contains("40 lines", WebsiteRules.DraftProblem(new PageTextSave { Path = "/llms.txt", Intro = string.Join("\n", Enumerable.Range(0, 41).Select(i => "line " + i)) }));
    }

    [Fact]
    public void Writing_cleans_and_reading_drops_what_is_not_allowed()
    {
        var links = WebsiteRules.ReadLinks(WebsiteRules.WriteLinks(new() {
            new PageLink { Text = "  Kidney   stones ", Path = "/Conditions/Kidney-Stones/" },
            new PageLink { Text = "Again", Path = "/conditions/kidney-stones" },
            new PageLink { Text = "Off site", Path = "https://x.com" } }));
        var l = Assert.Single(links);
        Assert.Equal("Kidney stones", l.Text);
        Assert.Equal("/conditions/kidney-stones", l.Path);
        Assert.Null(WebsiteRules.WriteSections(new() { new PageSection { Heading = " ", Body = "x" } }));
        var about = WebsiteRules.ReadAbout(WebsiteRules.WriteAbout(new PageAbout { About = new() { "Urology", "urology", "" }, AlternateNames = new() }));
        Assert.Equal(new[] { "Urology" }, about.About);
        Assert.Null(WebsiteRules.WriteAbout(new PageAbout()));
    }

    [Fact]
    public async Task Save_apply_and_the_public_feed_carry_the_new_slots()
    {
        var (db, svc) = World();
        Assert.True((await svc.SaveDraftAsync(Editor, Full())).Ok);
        var applied = await svc.ApplyDraftAsync(Editor, new PageTextRef { Site = "doctordekho", Path = Path });
        Assert.True(applied.Ok, applied.Message);
        var pub = Assert.Single(await svc.PublicPageTextsAsync("doctordekho"));
        Assert.Equal("When to see a urologist", Assert.Single(pub.Sections).Heading);
        Assert.Equal("/conditions/kidney-stones/purnea-bihar", Assert.Single(pub.Links).Path);
        Assert.Equal("पूर्णिया में मूत्र रोग विशेषज्ञ।", pub.IntroHi);
        Assert.Equal(new[] { "Urology", "Kidney stones" }, pub.About.About);

        // A later save that leaves the new slots out (an older screen, or a title-only change) keeps them.
        Assert.True((await svc.SaveDraftAsync(Editor, new PageTextSave { Site = "doctordekho", Path = Path, Title = "Urologists in Purnia, Bihar", Intro = "Kidney stone and prostate doctors in Purnia." })).Ok);
        var draft = (await svc.PageTextAsync("doctordekho", Path)).Data!.Draft!;
        Assert.Single(draft.Sections);
        Assert.Single(draft.Links);
        Assert.Equal("पूर्णिया में मूत्र रोग विशेषज्ञ।", draft.IntroHi);
        // An empty list clears.
        Assert.True((await svc.SaveDraftAsync(Editor, new PageTextSave { Site = "doctordekho", Path = Path, Title = "Urologists in Purnia", Links = new() })).Ok);
        Assert.Empty((await svc.PageTextAsync("doctordekho", Path)).Data!.Draft!.Links);
    }

    [Fact]
    public async Task Apply_runs_the_content_check_on_added_text_only()
    {
        var (db, svc) = World();
        var bad = Full();
        bad.Sections = new() { new PageSection { Heading = "Why us", Body = "The best urologists in Purnia, guaranteed." } };
        await svc.SaveDraftAsync(Editor, bad);
        var r = await svc.ApplyDraftAsync(Editor, new PageTextRef { Site = "doctordekho", Path = Path });
        Assert.Equal(422, r.Status);
        Assert.Contains("best urologists", r.Message);
        Assert.Null((await svc.PageTextAsync("doctordekho", Path)).Data!.LiveAt);   // still a draft

        // Text already live is not judged again: a page whose live intro says "cure" can still get a new link.
        db.SitePageTexts.Add(new SitePageText { PageTextId = Guid.NewGuid(), Site = "doctordekho", Path = "/old", Intro = "Old copy that says cure.", LiveAt = _now, CreatedAt = _now, UpdatedAt = _now });
        await db.SaveChangesAsync();
        await svc.SaveDraftAsync(Editor, new PageTextSave { Site = "doctordekho", Path = "/old", Intro = "Old copy that says cure.", Links = new() { new PageLink { Text = "Urologists", Path = "/specialties/urology/purnea-bihar" } } });
        Assert.True((await svc.ApplyDraftAsync(Editor, new PageTextRef { Site = "doctordekho", Path = "/old" })).Ok);

        // Prices: 1HMS is never free.
        await svc.SaveDraftAsync(Editor, new PageTextSave { Site = "nexeagle", Path = "/solutions/1hms", Intro = "1HMS is free for small clinics." });
        Assert.Equal(422, (await svc.ApplyDraftAsync(Editor, new PageTextRef { Site = "nexeagle", Path = "/solutions/1hms" })).Status);
    }

    [Fact]
    public async Task Claude_can_save_every_slot_and_put_it_live_with_publish()
    {
        var (db, svc) = World();
        var tools = new WebsiteTools(svc);
        var editor = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.edit" } };
        var publisher = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.edit", "website.publish" } };
        Assert.DoesNotContain(tools.List(editor), t => t.Name == "page_text_apply");
        Assert.Contains(tools.List(publisher), t => t.Name == "page_text_apply");

        JsonElement A(object o) => JsonSerializer.SerializeToElement(o);
        var saved = await tools.CallAsync(publisher, "page_text_suggest", A(new
        {
            site = "doctordekho", path = Path, title = "Urologists in Purnia",
            sections = new[] { new { heading = "When to see a urologist", body = "Blood in urine or a stone on a scan." } },
            links = new[] { new { text = "Kidney stone doctors in Purnia", path = "/conditions/kidney-stones/purnea-bihar" } },
            intro_hi = "पूर्णिया में मूत्र रोग विशेषज्ञ।", about = new[] { "Urology" }, alternate_names = new[] { "पथरी का डॉक्टर" },
        }));
        Assert.False(saved.IsError, saved.Text);
        Assert.Contains("page_text_apply", saved.Text);
        Assert.True((await tools.CallAsync(editor, "page_text_apply", A(new { site = "doctordekho", path = Path }))).IsError);
        var live = await tools.CallAsync(publisher, "page_text_apply", A(new { site = "doctordekho", path = Path }));
        Assert.False(live.IsError, live.Text);
        var row = await db.SitePageTexts.SingleAsync();
        Assert.Equal("Md Tasquil Noori (via Claude)", row.LiveByName);
        Assert.Equal(new[] { "पथरी का डॉक्टर" }, WebsiteRules.ReadAbout(row.AboutJson).AlternateNames);
    }
}
