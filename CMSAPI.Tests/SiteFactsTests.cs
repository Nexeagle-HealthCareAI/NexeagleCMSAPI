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
using CMSAPI.Data;
using CMSAPI.Data.Website;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Moq;
using Xunit;

// Manage Website → Facts (script 67): reading a page's words, whether it shows each fact, misses it or contradicts it,
// recording directory listings, the weekly read, Today, and Claude's tools.
public class SiteFactsTests
{
    private DateTime _now = new(2027, 1, 5, 6, 0, 0, DateTimeKind.Utc);

    private static SiteFactDto Fact(string key, string kind, string value, string? product = null, params string[] also) =>
        new() { Key = key, Label = key, Kind = kind, Value = value, Product = product, AlsoAccept = also.ToList(), IsActive = true };

    [Fact]
    public void Words_drop_scripts_styles_and_tags()
    {
        var w = FactRules.Words("<html><head><style>a{color:red}</style><script>var phone='9999999999'</script></head><body><h1>NexEagle</h1><p>Call&nbsp;+91 80749 06808</p></body></html>");
        Assert.Equal("NexEagle Call +91 80749 06808", w);
    }

    [Fact]
    public void Phones_prices_and_text()
    {
        var phone = Fact("phone", "phone", "+91 80749 06808");
        Assert.Equal("found", FactRules.Check(phone, "Call 080749 06808 or WhatsApp 8074906808").State);
        var clash = FactRules.Check(phone, "Call +91 80749 06808 or 98765 43210");
        Assert.Equal("clash", clash.State);
        Assert.Contains("98765 43210", clash.Seen);
        Assert.Equal("missing", FactRules.Check(phone, "Write to info@nexeagle.com").State);

        var hms = Fact("price-1hms", "price", "12000", "1HMS");
        Assert.Equal("found", FactRules.Check(hms, "1HMS ₹12,000 a year and 1Rad ₹25,000 a year").State);
        var wrong = FactRules.Check(hms, "1HMS costs ₹15,000 a year");
        Assert.Equal("clash", wrong.State);
        Assert.Contains("₹15,000", wrong.Seen);
        // 1Rad's price is not 1HMS's: the amount must be the first after the product.
        Assert.Equal("missing", FactRules.Check(hms, "1Rad ₹25,000 a year").State);

        Assert.Equal("found", FactRules.Check(Fact("name", "text", "Doctor Dekho", null, "DoctorDekho"), "Welcome to DOCTORDEKHO").State);
        Assert.Equal("missing", FactRules.Check(Fact("office", "text", "Kolkata"), "Purnia").State);
    }

    [Fact]
    public void Fact_rules()
    {
        Assert.Null(FactRules.FactProblem(new SiteFactSave { Key = "phone", Kind = "phone", Value = "+91 80749 06808" }));
        Assert.Contains("not an Indian phone", FactRules.FactProblem(new SiteFactSave { Key = "phone", Kind = "phone", Value = "12345" }));
        Assert.Contains("which product", FactRules.FactProblem(new SiteFactSave { Key = "price-x", Kind = "price", Value = "12000" }));
        Assert.Contains("short key", FactRules.FactProblem(new SiteFactSave { Key = "Phone Number!", Value = "x" }));
    }

    private (CmsDbContext Db, Mock<IWebsiteFetcher> Fetch, FactsService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.SiteFacts.AddRange(
            new SiteFact { FactId = Guid.NewGuid(), Site = "nexeagle", Key = "phone", Label = "Phone", Kind = "phone", Value = "+91 80749 06808", SortOrder = 1, UpdatedAt = _now },
            new SiteFact { FactId = Guid.NewGuid(), Site = "nexeagle", Key = "price-1hms", Label = "1HMS price", Kind = "price", Value = "12000", Product = "1HMS", SortOrder = 2, UpdatedAt = _now });
        db.SiteFactSources.AddRange(
            new SiteFactSource { SourceId = Guid.NewGuid(), Site = "nexeagle", Kind = "page", Name = "Home page", Url = "https://nexeagle.com/", Status = "live", UpdatedAt = _now },
            new SiteFactSource { SourceId = Guid.NewGuid(), Site = "nexeagle", Kind = "directory", Name = "G2", Status = "not-listed", UpdatedAt = _now },
            new SiteFactSource { SourceId = Guid.NewGuid(), Site = "nexeagle", Kind = "directory", Name = "SoftwareSuggest", Url = "https://www.softwaresuggest.com/nexeagle", Status = "live", UpdatedAt = _now });
        db.SaveChanges();
        var fetch = new Mock<IWebsiteFetcher>();
        fetch.Setup(f => f.PageAsync("https://nexeagle.com/", It.IsAny<CancellationToken>())).ReturnsAsync((200, "<p>Call +91 80749 06808. 1HMS ₹12,000 a year.</p>", 300L, (string?)null));
        fetch.Setup(f => f.PageAsync("https://www.softwaresuggest.com/nexeagle", It.IsAny<CancellationToken>())).ReturnsAsync((200, "<p>NexEagle 1HMS pricing: 1HMS starts at ₹15,000. Phone 033 4000 0000</p>", 300L, (string?)null));
        return (db, fetch, new FactsService(db, fetch.Object, null, () => _now));
    }

    private static readonly WebsiteActor Editor = new() { Name = "Tasquil", CanEdit = true };

    [Fact]
    public async Task The_check_reads_every_listed_source_and_Today_flags_clashes()
    {
        var (db, fetch, svc) = World();
        var r = await svc.CheckAsync("nexeagle", onlyDue: false);
        Assert.True(r.Ok);
        var home = r.Data!.Pages.Single();
        Assert.All(home.Findings, f => Assert.Equal("found", f.State));
        var ss = r.Data.Directories.Single(d => d.Name == "SoftwareSuggest");
        Assert.Equal(1, ss.Clashes);
        Assert.Equal("clash", ss.Findings.Single(f => f.Key == "price-1hms").State);
        fetch.Verify(f => f.PageAsync(It.Is<string>(u => u.Contains("g2")), It.IsAny<CancellationToken>()), Times.Never);   // not listed: nothing to read
        var t = Assert.Single(await svc.TasksAsync("nexeagle"));
        Assert.Equal("fact-clash", t.Kind);
        Assert.Contains("SoftwareSuggest", t.Title);
        Assert.Contains("₹15,000", t.Detail);

        // Only what is due (not read in a week) on the weekly round.
        _now = _now.AddDays(3);
        await svc.CheckAsync("nexeagle", onlyDue: true);
        fetch.Verify(f => f.PageAsync("https://nexeagle.com/", It.IsAny<CancellationToken>()), Times.Once);
    }

    [Fact]
    public async Task A_page_that_cannot_be_read_says_so()
    {
        var (db, fetch, svc) = World();
        fetch.Setup(f => f.PageAsync("https://nexeagle.com/", It.IsAny<CancellationToken>())).ReturnsAsync((403, "", 100L, (string?)null));
        var home = (await svc.CheckAsync("nexeagle", false)).Data!.Pages.Single();
        Assert.Contains("403", home.ReadProblem);
        Assert.Empty(home.Findings);
    }

    [Fact]
    public async Task Listings_and_facts_are_saved_by_editors_only()
    {
        var (db, _, svc) = World();
        Assert.Equal(403, (await svc.SaveSourceAsync(new WebsiteActor { Name = "V" }, new FactSourceSave { Site = "nexeagle", Name = "G2", Status = "submitted" })).Status);
        Assert.Contains("needs its address", (await svc.SaveSourceAsync(Editor, new FactSourceSave { Site = "nexeagle", Name = "G2", Status = "live" })).Message);
        var g2 = await svc.SaveSourceAsync(Editor, new FactSourceSave { Site = "nexeagle", Name = "G2", Status = "live", Url = "https://www.g2.com/products/nexeagle" });
        Assert.True(g2.Ok, g2.Message);
        Assert.Equal(400, (await svc.SaveSourceAsync(Editor, new FactSourceSave { Site = "nexeagle", Name = "Capterra", Url = "not a url" })).Status);
        var made = await svc.SaveSourceAsync(Editor, new FactSourceSave { Site = "nexeagle", Name = "Capterra", Status = "submitted", Note = "Waiting for review" });
        Assert.Equal("directory", made.Data!.Kind);

        var f = await svc.SaveFactAsync(Editor, new SiteFactSave { Site = "nexeagle", Key = "email", Label = "Email", Value = "info@nexeagle.com" });
        Assert.True(f.Ok);
        Assert.Equal(3, (await svc.GetAsync("nexeagle")).Facts.Count);
        Assert.Equal(400, (await svc.SaveFactAsync(Editor, new SiteFactSave { Site = "nexeagle", Key = "phone", Kind = "phone", Value = "123" })).Status);
    }

    [Fact]
    public async Task Claude_reads_facts_and_records_listings_with_edit()
    {
        var (db, _, svc) = World();
        var tools = new FactTools(svc);
        var viewer = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "V", Permissions = new HashSet<string> { "website.view" } };
        var editor = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "website.view", "website.edit" } };
        Assert.Equal(new[] { "site_facts" }, tools.List(viewer).Select(t => t.Name));
        Assert.Equal(4, tools.List(editor).Count());
        JsonElement A(object o) => JsonSerializer.SerializeToElement(o);
        var read = await tools.CallAsync(viewer, "site_facts", A(new { site = "nexeagle" }));
        Assert.Contains("price-1hms: 1HMS price = 1HMS ₹12000", read.Text);
        Assert.True((await tools.CallAsync(viewer, "site_listing_save", A(new { site = "nexeagle", name = "G2", status = "submitted" }))).IsError);
        var saved = await tools.CallAsync(editor, "site_listing_save", A(new { site = "nexeagle", name = "G2", status = "submitted", note = "Sent 5 Jan" }));
        Assert.False(saved.IsError, saved.Text);
        Assert.Equal("Md Tasquil Noori (via Claude)", (await db.SiteFactSources.SingleAsync(x => x.Name == "G2")).UpdatedBy);
        var checkedNow = await tools.CallAsync(editor, "site_facts_check", A(new { site = "nexeagle" }));
        Assert.Contains("1HMS price clash", checkedNow.Text);
    }
}
