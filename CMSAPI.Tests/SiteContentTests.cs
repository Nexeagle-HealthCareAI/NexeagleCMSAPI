#nullable enable
using System;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Data.Website;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Manage Website → Site content for nexeagle.com (script 57): drafts stay in the CMS until a person publishes them.
public class SiteContentTests
{
    private static SiteContentService Make() =>
        new(new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options));

    private static readonly WebsiteActor Editor = new() { Name = "Tasquil", CanEdit = true };
    private static readonly WebsiteActor Publisher = new() { Name = "Tasquil", CanEdit = true, CanPublish = true };

    [Fact]
    public async Task Starts_with_the_sites_own_text_and_nothing_public()
    {
        var svc = Make();
        var all = (await svc.GetAsync("nexeagle")).Data!;
        Assert.Equal(new[] { "numbers", "customers", "contact", "faqs", "notice" }, all.Sections.Select(s => s.Key));
        Assert.All(all.Sections, s => { Assert.False(s.Changed); Assert.True(s.FromSiteCode); });
        Assert.Equal(5, all.Sections.Single(s => s.Key == "customers").Draft.GetProperty("items").GetArrayLength());
        Assert.Empty(await svc.PublishedAsync("nexeagle"));
        Assert.Equal(400, (await svc.GetAsync("doctordekho")).Status);
    }

    [Fact]
    public async Task A_draft_reaches_the_site_only_when_published()
    {
        var svc = Make();
        var numbers = JsonSerializer.SerializeToElement(new { items = new[] { new { value = "12,000+", label = "patients served on 1HMS" } }, liveSitesFromCustomers = true });
        var saved = await svc.SaveDraftAsync(Editor, "nexeagle", "numbers", numbers);
        Assert.True(saved.Data!.Changed);
        Assert.Empty(await svc.PublishedAsync("nexeagle"));

        Assert.Equal(403, (await svc.PublishAsync(Editor, "nexeagle", null)).Status);
        var published = await svc.PublishAsync(Publisher, "nexeagle", null);
        Assert.Contains("Numbers on the homepage", published.Message);
        var site = await svc.PublishedAsync("nexeagle");
        Assert.Equal("12,000+", Assert.Single(site).Value.GetProperty("items")[0].GetProperty("value").GetString());
    }

    [Fact]
    public async Task Refuses_content_the_site_cannot_show()
    {
        var svc = Make();
        Assert.Equal(400, (await svc.SaveDraftAsync(Editor, "nexeagle", "contact",
            JsonSerializer.SerializeToElement(new { phone = "123", whatsapp = "+91 80749 06808", email = "info@nexeagle.com", office = "Kolkata" }))).Status);
        Assert.Equal(400, (await svc.SaveDraftAsync(Editor, "nexeagle", "notice", JsonSerializer.SerializeToElement(new { on = true, text = "" }))).Status);
        Assert.Equal(400, (await svc.SaveDraftAsync(Editor, "nexeagle", "customers",
            JsonSerializer.SerializeToElement(new { items = new[] { new { name = "Example Hospital", type = "Hospital", url = "javascript:alert(1)" } } }))).Status);
        Assert.Equal(404, (await svc.SaveDraftAsync(Editor, "nexeagle", "team", JsonSerializer.SerializeToElement(new { }))).Status);
    }
}
