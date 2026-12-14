#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Xunit;

// The CMS areas beyond the board: each lists tools only for a role that has them, the Health Wiki writes drafts
// and sends them for review but can never approve or publish, and the SEO check gives plain advice.
public class ClaudeConnectorAreasTests
{
    private static ConnectedUser Person(params string[] permissions) => new ConnectedUser
    {
        ConnectionId = Guid.NewGuid(), UserId = Guid.NewGuid(), FullName = "Tasquil Noori",
        Permissions = new HashSet<string>(permissions.Append("work.claude")),
    };

    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    // ── Who may connect, and what the Connect page says ─────────────────────────────────────────

    [Fact]
    public void A_role_with_any_area_may_connect_and_the_page_says_what_it_may_never_do()
    {
        Assert.True(ClaudeConnectRules.MayConnect(new HashSet<string> { "work.claude", "health-wiki.manage" }));
        Assert.False(ClaudeConnectRules.MayConnect(new HashSet<string> { "health-wiki.manage" }));
        Assert.False(ClaudeConnectRules.MayConnect(new HashSet<string> { "work.claude" }));

        var (can, never) = ClaudeConnectRules.Describe(new HashSet<string> { "work.claude", "health-wiki.manage", "keywords.view" }, new string[0]);
        Assert.Contains(can, c => c.StartsWith("Write and edit Health Wiki drafts"));
        Assert.Contains(can, c => c.StartsWith("See keywords"));
        Assert.DoesNotContain(can, c => c.Contains("boards"));
        Assert.Contains(never, n => n.StartsWith("Approve, publish or take down a Health Wiki article"));
        Assert.Contains(never, n => n.StartsWith("Send WhatsApp messages"));
    }

    [Fact]
    public void Each_area_lists_tools_only_for_a_role_that_has_it_and_none_approve_publish_send_or_delete()
    {
        var wiki = new HealthWikiTools(new FakeWiki(), new FakeKeywords());
        var keywords = new KeywordTools(new FakeKeywords());
        Assert.Empty(wiki.List(Person("work.view")));
        Assert.Empty(keywords.List(Person("work.view")));

        var names = wiki.List(Person("health-wiki.manage")).Select(t => t.Name)
            .Concat(keywords.List(Person("keywords.view", "keywords.edit")).Select(t => t.Name)).ToList();
        Assert.Contains("wiki_save_draft", names);
        Assert.Contains("wiki_send_for_review", names);
        Assert.Contains("add_to_content_plan", names);
        Assert.DoesNotContain(names, n => n.Contains("approve") || n.Contains("publish") || n.Contains("delete") || n.Contains("send_message"));
        Assert.DoesNotContain("add_to_content_plan", keywords.List(Person("keywords.view")).Select(t => t.Name));
    }

    private static WorkBoardTools Board() { var w = new ClaudeConnectorTests.FakeWork(); return new WorkBoardTools(w, new ClaudeConnectorTests.FakeAccess(), new ClaudeConnectorTests.FakeMentions(w)); }

    // tools/list builds every tool's schema into one answer; a field shared between tools must not break it.
    [Fact]
    public void The_whole_tool_list_builds_for_a_role_with_every_area()
    {
        var everyone = Person("work.view", "work.edit", "health-wiki.manage", "keywords.view", "keywords.edit", "google.view", "marketing.view", "whatsapp.view", "whatsapp.reply");
        var areas = new ICmsToolSet[]
        {
            Board(),
            new HealthWikiTools(new FakeWiki(), new FakeKeywords()),
            new KeywordTools(new FakeKeywords()),
            new GoogleTools(null!, null!, null!),
            new MarketingTools(null!, null!),
            new WhatsAppTools(null!),
        };
        var list = new JsonArray();
        foreach (var t in areas.SelectMany(a => a.List(everyone)))
            list.Add(new JsonObject { ["name"] = t.Name, ["inputSchema"] = JsonNode.Parse(t.InputSchema.ToJsonString()) });
        var names = list.Select(n => n!["name"]!.GetValue<string>()).ToList();
        Assert.Equal(names.Count, names.Distinct().Count());
        Assert.Contains("google_overview", names);
        Assert.Contains("google_pages", names);
        Assert.Contains("whatsapp_broadcasts", names);
        Assert.Contains("whatsapp_enquiries", names);
        Assert.True(names.Count > 30, string.Join(", ", names));
    }

    [Fact]
    public async Task Conditions_are_listed_by_their_address()
    {
        var r = await new HealthWikiTools(new FakeWiki(), new FakeKeywords()).CallAsync(Person("health-wiki.manage"), "wiki_conditions", Args(new { }));
        Assert.False(r.IsError, r.Text);
        Assert.Contains("- kidney-stones", r.Text);
        Assert.Contains("- piles", r.Text);
        Assert.DoesNotContain("- ·", r.Text);
    }

    // ── Health Wiki ─────────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_new_draft_is_saved_as_a_draft_by_the_team_with_nothing_published()
    {
        var fake = new FakeWiki();
        var tools = new HealthWikiTools(fake, new FakeKeywords());
        var r = await tools.CallAsync(Person("health-wiki.manage"), "wiki_save_draft", Args(new
        {
            slug = "kidney-stones-symptoms", type = "MEDICAL", title = "Kidney stone symptoms", description = "d", content = "## Symptoms\ntext",
            related_condition = "kidney-stones",
        }));
        Assert.False(r.IsError, r.Text);
        var (method, path, body, actor) = fake.Sent.Single();
        Assert.Equal(HttpMethod.Post, method);
        Assert.Equal("internal/health-articles", path);
        Assert.Equal("DRAFT", body!["status"]!.GetValue<string>());
        Assert.Null(body["authorContributorId"]);
        Assert.Equal("kidney-stones", body["relatedConditionSlug"]!.GetValue<string>());
        Assert.Equal("Tasquil Noori (via Claude)", actor);
        Assert.Contains("Nothing is published", r.Text);
    }

    [Fact]
    public async Task Articles_in_review_or_published_cannot_be_changed_from_Claude()
    {
        var fake = new FakeWiki();
        fake.Articles["live-article"] = Article("live-article", "PUBLISHED");
        fake.Articles["waiting"] = Article("waiting", "IN_REVIEW");
        var tools = new HealthWikiTools(fake, new FakeKeywords());
        var u = Person("health-wiki.manage");

        Assert.True((await tools.CallAsync(u, "wiki_save_draft", Args(new { slug = "live-article", title = "x" }))).IsError);
        Assert.True((await tools.CallAsync(u, "wiki_save_draft", Args(new { slug = "waiting", title = "x" }))).IsError);
        Assert.True((await tools.CallAsync(u, "wiki_send_for_review", Args(new { slug = "live-article" }))).IsError);
        Assert.True((await tools.CallAsync(u, "wiki_save_draft", Args(new { slug = "Bad Slug", type = "MEDICAL", title = "t", content = "c" }))).IsError);
        Assert.Empty(fake.Sent);
    }

    [Fact]
    public async Task A_medical_draft_goes_for_review_only_to_a_verified_doctor()
    {
        var fake = new FakeWiki();
        fake.Articles["kidney-stones"] = Article("kidney-stones", "DRAFT");
        var tools = new HealthWikiTools(fake, new FakeKeywords());
        var u = Person("health-wiki.manage");

        var none = await tools.CallAsync(u, "wiki_send_for_review", Args(new { slug = "kidney-stones" }));
        Assert.True(none.IsError);
        Assert.Contains("verified doctor", none.Text);

        var reviewers = await tools.CallAsync(u, "wiki_reviewers", Args(new { }));
        Assert.Contains("Dr Taquedis Noori", reviewers.Text);
        Assert.DoesNotContain("9999900011", reviewers.Text);
        Assert.DoesNotContain("Pending Doctor", reviewers.Text);

        var sent = await tools.CallAsync(u, "wiki_send_for_review", Args(new { slug = "kidney-stones", reviewer = "taquedis" }));
        Assert.False(sent.IsError, sent.Text);
        var (method, path, body, _) = fake.Sent.Single();
        Assert.Equal(HttpMethod.Patch, method);
        Assert.Equal("internal/health-articles/kidney-stones", path);
        Assert.Equal("IN_REVIEW", body!["status"]!.GetValue<string>());
        Assert.Equal("c-1", body["reviewerContributorId"]!.GetValue<string>());
    }

    [Fact]
    public async Task Without_the_Health_Wiki_permission_nothing_runs_even_when_asked_directly()
    {
        var fake = new FakeWiki();
        var r = await new HealthWikiTools(fake, new FakeKeywords()).CallAsync(Person("work.view"), "wiki_save_draft", Args(new { slug = "x", type = "MEDICAL", title = "t", content = "c" }));
        Assert.True(r.IsError);
        Assert.Empty(fake.Sent);
    }

    // ── SEO check ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void The_SEO_check_rewards_a_clear_well_linked_article_and_explains_the_gaps()
    {
        var para = string.Join(" ", Enumerable.Repeat("Kidney stones form when minerals in urine crystallise. Drinking water helps prevent them.", 60));
        var good = new HealthWikiSeo.Article
        {
            Slug = "kidney-stone-symptoms",
            Type = "MEDICAL",
            Title = "Kidney stone symptoms: signs to watch for",
            Description = "Kidney stone symptoms include sharp side pain, blood in urine and nausea. Learn the early signs and when to see a urologist near you.",
            Content = "Kidney stone symptoms often start with sudden pain. " + para +
                      "\n## Common kidney stone symptoms\n" + para + "\n## Causes\n" + para + "\n## Frequently asked questions\nWhat helps?\n" +
                      "See a [urologist in Purnea](/doctors?speciality=urology&city=purnea) or [book on Doctor Dekho](https://doctordekho.nexeagle.com/doctors).",
            References = "ICMR guideline",
        };
        var checks = HealthWikiSeo.Run(good, "kidney stone symptoms");
        Assert.Equal(2, HealthWikiSeo.DoctorDekhoLinks(good.Content));
        // The whole article is counted, not only its opening (about 2,000 words in sentences of about 7).
        Assert.True(HealthWikiSeo.Words(good.Content) > 1500, HealthWikiSeo.Words(good.Content).ToString());
        Assert.True(checks.Single(c => c.Name == "Depth").Pass, checks.Single(c => c.Name == "Depth").Advice);
        Assert.True(checks.Single(c => c.Name == "Easy to read").Pass, checks.Single(c => c.Name == "Easy to read").Advice);
        Assert.All(new[] { "Keyword in the title", "Keyword in the description", "Keyword early", "Links to Doctor Dekho", "Sources", "Questions answered", "Keyword in the address" },
            n => Assert.True(checks.Single(c => c.Name == n).Pass, n));

        var thin = new HealthWikiSeo.Article { Slug = "stones", Type = "MEDICAL", Title = "Stones", Description = "Short.", Content = "Some text with no headings." };
        var weak = HealthWikiSeo.Run(thin, "kidney stone symptoms");
        Assert.False(weak.Single(c => c.Name == "Keyword in the title").Pass);
        Assert.False(weak.Single(c => c.Name == "Sources").Pass);
        Assert.False(weak.Single(c => c.Name == "Links to Doctor Dekho").Pass);
        Assert.Contains("kidney-stone-symptoms", weak.Single(c => c.Name == "Keyword in the address").Advice);
        Assert.Equal(1, HealthWikiSeo.Count("Pathri ke lakshan: pathri ke lakshan kya hai", "pathri ke lakshan") - 1);
    }

    // ── Fakes ───────────────────────────────────────────────────────────────────────────────────

    private static JsonObject Article(string slug, string status) => new JsonObject
    {
        ["slug"] = slug, ["type"] = "MEDICAL", ["title"] = "Kidney stones", ["description"] = "d", ["content"] = "## A\ntext", ["status"] = status,
    };

    private sealed class FakeWiki : IHealthWikiService
    {
        public readonly Dictionary<string, JsonObject> Articles = new Dictionary<string, JsonObject>();
        public readonly List<(HttpMethod Method, string Path, JsonObject? Body, string Actor)> Sent = new List<(HttpMethod, string, JsonObject?, string)>();

        public Task<HealthWikiProxyResponse> GetAsync(string path, string? query, string actor, HealthWikiShape shape = HealthWikiShape.Whole)
        {
            if (path.StartsWith("internal/health-articles/", StringComparison.Ordinal))
            {
                var slug = Uri.UnescapeDataString(path.Substring("internal/health-articles/".Length));
                return Task.FromResult(Articles.TryGetValue(slug, out var a)
                    ? new HealthWikiProxyResponse { Success = true, Data = JsonNode.Parse(a.ToJsonString()) }
                    : HealthWikiProxyResponse.Fail(404, "Article not found."));
            }
            if (path == "internal/health-wiki/conditions")
                return Task.FromResult(new HealthWikiProxyResponse { Success = true, Data = JsonNode.Parse("""["kidney-stones","piles"]""") });
            if (path == "internal/health-wiki/contributors")
                return Task.FromResult(new HealthWikiProxyResponse
                {
                    Success = true,
                    Data = JsonNode.Parse("""{"contributors":[{"contributorId":"c-1","type":"HOSPITAL_DOCTOR","fullName":"Dr Taquedis Noori","speciality":"Urology","mobile":"9999900011","status":"VERIFIED"},{"contributorId":"c-2","type":"INDEPENDENT_DOCTOR","fullName":"Pending Doctor","status":"PENDING"}]}"""),
                });
            return Task.FromResult(new HealthWikiProxyResponse { Success = true, Data = new JsonObject { ["articles"] = new JsonArray() } });
        }

        public Task<HealthWikiProxyResponse> SendAsync(HttpMethod method, string path, JsonElement? body, string actor, HealthWikiShape shape)
        {
            Sent.Add((method, path, body.HasValue ? JsonNode.Parse(body.Value.GetRawText()) as JsonObject : null, actor));
            return Task.FromResult(new HealthWikiProxyResponse { Success = true, Data = new JsonObject() });
        }

        public Task<HealthWikiProxyResponse> UploadImageAsync(string fileName, string contentType, Stream content, string actor) => throw new NotSupportedException();
    }

    private sealed class FakeKeywords : IKeywordsService
    {
        public Task<KeywordOverviewDto> OverviewAsync(string? site, CancellationToken ct = default) => Task.FromResult(new KeywordOverviewDto());
        public Task<KeywordPage> ListAsync(KeywordQuery query, CancellationToken ct = default) => Task.FromResult(new KeywordPage());
        public Task<WorkResult<KeywordDetailDto>> DetailAsync(Guid keywordId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordDetailDto>> UpdateAsync(KeywordActor actor, Guid keywordId, KeywordUpdate update, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<KeywordTopicRowDto>> TopicsAsync(string? site, string? kind, CancellationToken ct = default) => Task.FromResult(new List<KeywordTopicRowDto>());
        public Task<WorkResult<KeywordTopicDetailDto>> TopicAsync(Guid topicId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordTopicDetailDto>> CreateTopicAsync(KeywordActor actor, KeywordTopicSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordTopicDetailDto>> UpdateTopicAsync(KeywordActor actor, Guid topicId, KeywordTopicSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordTopicDetailDto>> MergeTopicAsync(KeywordActor actor, Guid topicId, Guid intoTopicId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<List<KeywordContentDto>> ContentAsync(string? site, string? kind, CancellationToken ct = default) => Task.FromResult(new List<KeywordContentDto>());
        public Task<WorkResult<KeywordContentDto>> CreateContentAsync(KeywordActor actor, KeywordContentSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordContentDto>> UpdateContentAsync(KeywordActor actor, Guid contentId, KeywordContentSave save, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<bool>> DeleteContentAsync(KeywordActor actor, Guid contentId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<KeywordSetupDto> SetupAsync(KeywordActor actor, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<KeywordSetupDto>> SaveSetupAsync(KeywordActor actor, KeywordSetupSave save, CancellationToken ct = default) => throw new NotSupportedException();
    }
}
