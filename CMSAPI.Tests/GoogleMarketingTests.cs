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

// Google: review replies that sound like the reviewer and go out on their own only for plain praise; indexing in
// plain words; Ads suggestions; and Claude only drafting.
public class GoogleMarketingTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Reviews_are_read_in_the_reviewers_language()
    {
        Assert.Equal("hi", ReviewRules.Read(5, "बहुत अच्छी सेवा, जल्दी काम हुआ।").Language);
        Assert.Equal("hinglish", ReviewRules.Read(5, "Bahut accha experience tha, staff bhi helpful hai").Language);
        Assert.Equal("en", ReviewRules.Read(5, "Very good service and helpful staff").Language);
        Assert.Equal("other", ReviewRules.Read(5, "খুব ভালো পরিষেবা").Language);
        Assert.Equal("Great place", ReviewRules.Original("(Translated by Google) Great place\n\n(Original)\nGreat place"));
        Assert.Equal("बहुत बढ़िया", ReviewRules.Original("(Translated by Google) Very nice\n\n(Original)\nबहुत बढ़िया"));
    }

    [Fact]
    public void Only_plain_praise_may_go_out_on_its_own()
    {
        Assert.Equal(ReviewRules.Kind.Praise, ReviewRules.Read(5, "Booking was easy and the staff were friendly").Kind);
        Assert.Equal(ReviewRules.Kind.Praise, ReviewRules.Read(4, null).Kind);
        Assert.Equal(ReviewRules.Kind.LowRating, ReviewRules.Read(2, "ok").Kind);
        Assert.Equal(ReviewRules.Kind.Complaint, ReviewRules.Read(4, "Good but we had to wait two hours").Kind);
        Assert.Equal(ReviewRules.Kind.Health, ReviewRules.Read(5, "My father's surgery went well, thank you").Kind);
        Assert.Equal(ReviewRules.Kind.Money, ReviewRules.Read(5, "Good doctors, fees are reasonable").Kind);
        Assert.Equal(ReviewRules.Kind.Question, ReviewRules.Read(5, "Nice! Are you open on Sunday?").Kind);
        var death = ReviewRules.Read(1, "Patient died because of negligence");
        Assert.Equal(ReviewRules.Kind.Emergency, death.Kind);
        Assert.True(death.Urgent);

        var praise = ReviewRules.Read(5, "Booking was easy and the staff were friendly");
        var on = Now.AddDays(-1);
        Assert.Null(ReviewRules.WhyNotAuto(praise, 5, 4, Now.AddHours(-1), on, Now, 0, 20, false));
        Assert.NotNull(ReviewRules.WhyNotAuto(praise, 5, 4, Now.AddDays(-2), on, Now, 0, 20, false));    // before the switch
        Assert.NotNull(ReviewRules.WhyNotAuto(praise, 4, 5, Now.AddHours(-1), on, Now, 0, 20, false));   // below the setting
        Assert.NotNull(ReviewRules.WhyNotAuto(praise, 5, 4, Now.AddHours(-1), on, Now, 20, 20, false));  // daily limit
        Assert.NotNull(ReviewRules.WhyNotAuto(praise, 5, 4, Now.AddHours(-1), on, Now, 0, 20, true));    // already replied
        Assert.NotNull(ReviewRules.WhyNotAuto(ReviewRules.Read(5, "surgery went well"), 5, 4, Now.AddHours(-1), on, Now, 0, 20, false));
    }

    [Fact]
    public void Thanks_mirror_the_review_language_length_name_and_what_was_praised()
    {
        var en = ReviewRules.Thanks(ReviewRules.Read(5, "Booking was easy and the staff were very friendly and caring."), "Ravi", "Team Doctor Dekho", "r1");
        Assert.Contains("Ravi", en);
        Assert.Contains("We're glad you found the team helpful and booking simple.", en);
        Assert.EndsWith("– Team Doctor Dekho", en);

        var hl = ReviewRules.Thanks(ReviewRules.Read(5, "Doctor se milna bahut aasaan tha, staff ka vyavhar bhi accha tha."), "Priya", "Team Doctor Dekho", "r2");
        Assert.Contains("Priya ji", hl);
        Assert.Contains("Doctor aur team ke vyavhar ke baare mein aapke shabd padh kar khushi hui.", hl);

        var hi = ReviewRules.Thanks(ReviewRules.Read(5, "बहुत अच्छी सेवा, जल्दी काम हुआ।"), "अमित", "", "r3");
        Assert.Contains("अमित जी", hi);
        Assert.Contains("जल्दी काम के बारे में आपके शब्द पढ़कर खुशी हुई।", hi);
        Assert.DoesNotContain("–", hi);

        var stars = ReviewRules.Thanks(ReviewRules.Read(4, null), null, "Team NexEagle", "r4");
        Assert.StartsWith("Thank you for the rating!", stars);
        var shortOne = ReviewRules.Thanks(ReviewRules.Read(5, "Great"), "Sana", "", "r5");
        Assert.DoesNotContain("always here", shortOne);
        Assert.DoesNotContain("mean a lot", shortOne);

        Assert.Null(ReviewRules.FirstName("A Google User", false));
        Assert.Null(ReviewRules.FirstName("Ravi Kumar", true));
        Assert.Equal("Ravi", ReviewRules.FirstName("ravi kumar", false));
        Assert.Null(ReviewRules.FirstName("1234", false));
    }

    [Fact]
    public void Drafts_say_sorry_privately_and_never_talk_about_health()
    {
        var low = ReviewRules.Draft(ReviewRules.Read(2, "Had to wait two hours"), "Imran", "Team Doctor Dekho", "98765 43210 (example)", null, "x");
        Assert.StartsWith("Imran, we're sorry your experience was not good.", low);
        Assert.Contains("98765 43210 (example)", low);
        var hinglish = ReviewRules.Draft(ReviewRules.Read(1, "Bahut der lagi, koi jawab nahi mila"), null, "", null, "help@example.test", "y");
        Assert.StartsWith("Hamein afsos hai", hinglish);
        var health = ReviewRules.Draft(ReviewRules.Read(5, "Doctor ne operation bahut accha kiya"), "Neha", "Team Doctor Dekho", null, null, "z");
        Assert.DoesNotContain("operation", health, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("doctor", health.Split('–')[0], StringComparison.OrdinalIgnoreCase);
        Assert.Empty(ReviewRules.Check(health).Must);

        Assert.NotEmpty(ReviewRules.Check("We guarantee the best results").Must);
        Assert.NotEmpty(ReviewRules.Check("Glad your surgery went well").Should);
        Assert.NotEmpty(ReviewRules.Check("").Must);
    }

    [Fact]
    public void Index_states_read_as_plain_words_and_the_day_is_picked_sensibly()
    {
        Assert.Equal("indexed", GoogleAdviceRules.Explain("PASS", "Submitted and indexed", null, null).State);
        var crawled = GoogleAdviceRules.Explain("NEUTRAL", "Crawled - currently not indexed", null, null);
        Assert.Equal("not-indexed", crawled.State);
        Assert.Contains("useful text", crawled.Plain);
        Assert.Equal("problem", GoogleAdviceRules.Explain("FAIL", "Excluded by ‘noindex’ tag", null, null).State);
        Assert.Contains("https://a.test/x", GoogleAdviceRules.Explain("NEUTRAL", "Duplicate, Google chose different canonical than user", "https://a.test/x", "https://a.test/y").Plain);
        Assert.StartsWith("https://search.google.com/search-console/inspect?resource_id=", GoogleAdviceRules.InspectLink("sc-domain:example.test", "https://example.test/a"));

        var all = new[]
        {
            new GoogleAdviceRules.Candidate("a", "sitemap", 5, null, "unchecked"),
            new GoogleAdviceRules.Candidate("b", "busy", 500, null, "unchecked"),
            new GoogleAdviceRules.Candidate("c", "busy", 900, Now.AddDays(-5), "not-indexed"),
            new GoogleAdviceRules.Candidate("d", "busy", 900, Now.AddDays(-5), "indexed"),
            new GoogleAdviceRules.Candidate("e", "busy", 10, Now.AddDays(-20), "indexed"),
            new GoogleAdviceRules.Candidate("f", "new", 0, null, "unchecked"),
        };
        Assert.Equal(new[] { "f", "b", "a", "c" }, GoogleAdviceRules.Pick(all, 4, Now).Select(x => x.Url));
        Assert.Equal(new[] { "f", "b", "a", "c", "e" }, GoogleAdviceRules.Pick(all, 10, Now).Select(x => x.Url));
    }

    [Fact]
    public void Ads_suggestions_block_wasted_terms_and_find_uncovered_searches()
    {
        var wasted = GoogleAdviceRules.Wasted(new[]
        {
            new GoogleAdviceRules.TermRow("nurse jobs purnia", "Doctors", "Purnia", 150, 6, 0, "NONE"),
            new GoogleAdviceRules.TermRow("hospital jobs katihar", "Doctors", "Katihar", 90, 3, 0, "NONE"),
            new GoogleAdviceRules.TermRow("urologist purnia", "Doctors", "Purnia", 900, 20, 3, "NONE"),
            new GoogleAdviceRules.TermRow("skin doctor purnia", "Doctors", "Purnia", 450, 12, 0, "NONE"),
            new GoogleAdviceRules.TermRow("dentist purnia", "Doctors", "Purnia", 50, 2, 0, "NONE"),
            new GoogleAdviceRules.TermRow("eye doctor purnia", "Doctors", "Purnia", 800, 9, 0, "EXCLUDED"),
        }, 200);
        Assert.Equal("jobs", wasted[0].Term);
        Assert.Equal("phrase", wasted[0].Match);
        Assert.Equal(240, wasted[0].Cost);
        Assert.Contains(wasted, w => w.Term == "skin doctor purnia" && w.Match == "exact");
        Assert.DoesNotContain(wasted, w => w.Term is "urologist purnia" or "dentist purnia" or "eye doctor purnia");

        var fresh = GoogleAdviceRules.NewKeywords(new[]
        {
            new GoogleAdviceRules.KeywordRow("urologist in purnia", 400, "Purnia", "doctor", 35),
            new GoogleAdviceRules.KeywordRow("child specialist kishanganj", 300, "Kishanganj", "doctor", 20),
            new GoogleAdviceRules.KeywordRow("what is dengue", 5000, null, "info", null),
            new GoogleAdviceRules.KeywordRow("eye doctor katihar", 10, "Katihar", "doctor", null),
        }, new[] { "urologist purnia", "+dentist" });
        Assert.Equal(new[] { "child specialist kishanganj" }, fresh.Select(k => k.Text));

        var hints = GoogleAdviceRules.Hints(new[]
        {
            new GoogleAdviceRules.CampaignRow("Purnia doctors", 500, 3500, 5, 2000, 5, 0.35, 0.1, 5500, 10),
            new GoogleAdviceRules.CampaignRow("Katihar", 300, 900, 0, 800, 0, 0.0, 0.5, 1700, 0),
        });
        Assert.Contains(hints, h => h.Campaign == "Purnia doctors" && h.Kind == "budget");
        Assert.Contains(hints, h => h.Campaign == "Purnia doctors" && h.Kind == "cost" && h.Text.Contains("₹400") && h.Text.Contains("₹700"));
        Assert.Contains(hints, h => h.Campaign == "Katihar" && h.Kind == "noleads");
        Assert.Contains(hints, h => h.Campaign == "Katihar" && h.Kind == "rank");
        Assert.Equal("Kidney care Purnia", GoogleAdviceRules.Fits("Kidney stone ka ilaj kya hai?", new[] { "Dengue", "Kidney care Purnia" }));
    }

    private sealed class FakeReviews : IGoogleReviewsService
    {
        public GoogleActor? Last;
        public Task<WorkResult<GoogleReviewsDto>> ListAsync(GoogleActor actor, string? brand, string? view) => Task.FromResult(WorkResult<GoogleReviewsDto>.Success(new GoogleReviewsDto
        {
            Counts = new GoogleReviewCounts { Total = 1, Waiting = 1 },
            Items = { new GoogleReviewDto { ReviewId = Guid.Empty, Brand = "doctordekho", Stars = 2, ReviewerName = "Imran (example)", Comment = "Long wait", Status = "NeedsPerson", Reason = "2-star review.", Draft = "Sorry (example)", DraftBy = "CMS" } },
        }));
        public Task<GoogleReviewCounts> CountsAsync() => Task.FromResult(new GoogleReviewCounts());
        public Task<WorkResult<GoogleReviewSettingsDto>> SaveSettingsAsync(GoogleActor actor, GoogleReviewSettingsDto settings) => throw new NotSupportedException();
        public Task<WorkResult<GoogleReviewDto>> SaveDraftAsync(GoogleActor actor, Guid reviewId, string text)
        {
            Last = actor;
            var (must, should) = ReviewRules.Check(text);
            return Task.FromResult(WorkResult<GoogleReviewDto>.Success(new GoogleReviewDto { Draft = text, Must = must, Should = should }));
        }
        public Task<WorkResult<GoogleReviewDto>> PostAsync(GoogleActor actor, Guid reviewId, string text) => throw new NotSupportedException("Claude never posts");
        public Task<WorkResult<GoogleReviewDto>> SkipAsync(GoogleActor actor, Guid reviewId) => throw new NotSupportedException();
        public Task<int> SyncAsync(CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class FakeIndex : IGoogleIndexService
    {
        public Task<WorkResult<GoogleIndexDto>> OverviewAsync(Guid accountId, string? view) => Task.FromResult(WorkResult<GoogleIndexDto>.Success(new GoogleIndexDto { Site = "sc-domain:example.test", ExpectedSitemap = "https://example.test/sitemap.xml" }));
        public Task<WorkResult<GoogleIndexItem>> InspectAsync(GoogleActor actor, Guid accountId, string url) =>
            Task.FromResult(WorkResult<GoogleIndexItem>.Success(new GoogleIndexItem { Url = url, Plain = "In Google.", InspectLink = GoogleAdviceRules.InspectLink("sc-domain:example.test", url) }));
        public Task<WorkResult<GoogleIndexDto>> SubmitSitemapAsync(GoogleActor actor, Guid accountId, string? url) => throw new NotSupportedException();
        public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
    }

    private sealed class FakeAdvice : IGoogleAdsAdviceService
    {
        public Task<WorkResult<GoogleAdsAdviceDto>> AdviceAsync(Guid accountId, CancellationToken ct = default) =>
            Task.FromResult(WorkResult<GoogleAdsAdviceDto>.Success(new GoogleAdsAdviceDto { Wasted = { new AdsWastedTerm { Term = "jobs", Match = "phrase", Cost = 240, Why = "not patients" } }, WastedTotal = 240 }));
    }

    private sealed class FakeSetup : IGoogleSetupService
    {
        public Task<List<GoogleAccountDto>> AccountsAsync() => Task.FromResult(new List<GoogleAccountDto> { new() { AccountId = Guid.NewGuid(), Site = "doctordekho" } });
        public Task<WorkResult<GoogleSetupDto>> CreateAsync(GoogleActor actor, GoogleAccountCreate request) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> SetupAsync(GoogleActor actor, Guid accountId, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> SaveClientAsync(GoogleActor actor, Guid accountId, GoogleClientSave request, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<string>> SignInUrlAsync(GoogleActor actor, Guid accountId, string returnUrl, string redirectUrl) => throw new NotSupportedException();
        public Task<(bool Ok, string ReturnUrl, string? Error)> CompleteSignInAsync(string code, string state, string redirectUrl, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<WorkResult<GoogleDiscovery>> DiscoverAsync(GoogleActor actor, Guid accountId) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> ChooseAsync(GoogleActor actor, Guid accountId, GoogleChoice request, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> SaveTagAsync(GoogleActor actor, Guid accountId, GoogleTagSave request, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> NewLeadKeyAsync(GoogleActor actor, Guid accountId, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<GoogleSetupDto>> SaveOutcomesAsync(GoogleActor actor, Guid accountId, List<GoogleOutcome> outcomes, string redirectUrl, string leadWebhookUrl) => throw new NotSupportedException();
        public Task<WorkResult<GoogleChecks>> ChecksAsync(Guid accountId) => throw new NotSupportedException();
        public Task<GoogleSiteTagDto?> SiteTagAsync(string site) => throw new NotSupportedException();
    }

    private static ConnectedUser User(params string[] p) => new() { UserId = Guid.NewGuid(), FullName = "Asha (example)", Permissions = new HashSet<string>(p) };
    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Claude_reads_and_drafts_but_never_posts_or_changes_ads()
    {
        var reviews = new FakeReviews();
        var tools = new GoogleMarketingTools(reviews, new FakeIndex(), new FakeAdvice(), new FakeSetup());
        Assert.Empty(tools.List(User("work.view")));
        Assert.Equal(new[] { "google_reviews", "google_indexing", "google_check_page" }, tools.List(User("google.view")).Select(t => t.Name));
        var all = tools.List(User("google.view", "google.reviews", "google.ads", "google.connect")).Select(t => t.Name).ToList();
        Assert.Contains("google_review_draft", all);
        Assert.Contains("google_ads_suggestions", all);
        Assert.DoesNotContain(all, n => n.Contains("post") || n.Contains("sitemap") || n.Contains("switch"));

        var list = await tools.CallAsync(User("google.view"), "google_reviews", Args(new { }));
        Assert.Contains("2-star review.", list.Text);
        Assert.True((await tools.CallAsync(User("google.view"), "google_review_draft", Args(new { id = Guid.Empty.ToString(), text = "x" }))).IsError);

        var draft = await tools.CallAsync(User("google.view", "google.reviews"), "google_review_draft", Args(new { id = Guid.Empty.ToString(), text = "Imran, we're sorry (example)." }));
        Assert.False(draft.IsError);
        Assert.Contains("Nothing is posted", draft.Text);
        Assert.True(reviews.Last!.ViaClaude);

        var ads = await tools.CallAsync(User("google.view", "google.ads"), "google_ads_suggestions", Args(new { }));
        Assert.Contains("\"jobs\" (phrase match)", ads.Text);
        var page = await tools.CallAsync(User("google.view"), "google_check_page", Args(new { url = "https://example.test/a" }));
        Assert.Contains("Request indexing", page.Text);

        var (can, never) = ClaudeConnectRules.Describe(new HashSet<string> { "google.view", "google.reviews" }, Array.Empty<string>());
        Assert.Contains(can, c => c.Contains("Draft replies to Google reviews"));
        Assert.Contains(never, n => n.StartsWith("Post a reply to a Google review"));
    }
}
