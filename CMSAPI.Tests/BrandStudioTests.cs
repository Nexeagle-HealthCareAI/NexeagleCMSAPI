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

// Brand Studio: which searches become questions, how enquiries are counted by words, the checks on answers and
// channel posts (no promises, no doses, Google limits), and that Claude only writes drafts.
public class BrandStudioTests
{
    [Fact]
    public void Questions_are_searches_phrased_as_questions_or_asking_for_information()
    {
        Assert.True(StudioRules.IsQuestion("kidney stone ka ilaj", "other"));
        Assert.True(StudioRules.IsQuestion("what is typhoid", null));
        Assert.True(StudioRules.IsQuestion("dengue platelet count normal range", "info"));
        Assert.False(StudioRules.IsQuestion("best doctor in purnia", "nearme"));
        Assert.False(StudioRules.IsQuestion("purnia", "other"));
        Assert.Equal("Kidney stone ka ilaj?", StudioRules.Display("kidney stone ka ilaj"));
        Assert.Equal("kidney stone ka ilaj", StudioRules.Normalize("  Kidney   stone ka ilaj?"));
        Assert.True(StudioRules.IsHealth("doctordekho", "typhoid symptoms"));
        Assert.False(StudioRules.IsHealth("doctordekho", "doctor dekho app login"));
        Assert.False(StudioRules.IsHealth("nexeagle", "what is a hospital management system"));
    }

    [Fact]
    public void Enquiries_match_by_the_telling_words_not_the_town_or_question_words()
    {
        var words = StudioRules.MatchWords(StudioRules.Normalize("Kidney stone ka ilaj Purnia mein kaise hota hai"));
        Assert.Contains("kidney", words);
        Assert.Contains("stone", words);
        Assert.DoesNotContain("purnia", words);
        Assert.DoesNotContain("kaise", words);
        Assert.True(StudioRules.Matches(words, "sir mujhe kidney mein stone hai, kya karu"));
        Assert.False(StudioRules.Matches(words, "stone ke liye doctor chahiye"));
        Assert.False(StudioRules.Matches(new List<string>(), "anything"));
        Assert.True(StudioRules.Score(1000, 3) > StudioRules.Score(1000, 0));
    }

    [Fact]
    public void Answers_must_not_promise_or_give_doses_and_health_answers_say_when_to_see_a_doctor()
    {
        var good = "Kidney stones are small hard deposits. Drinking enough water helps many people. See a doctor if the pain is severe, there is fever or blood in the urine.";
        Assert.True(StudioRules.CheckAnswer(good, true).Ok);
        Assert.Empty(StudioRules.CheckAnswer(good, true).Should);

        var promise = StudioRules.CheckAnswer(good + " We guarantee a permanent cure.", true);
        Assert.False(promise.Ok);
        var dose = StudioRules.CheckAnswer(good + " Take 500 mg twice a day.", true);
        Assert.Contains(dose.Must, m => m.Contains("500 mg"));
        Assert.True(StudioRules.CheckAnswer(good + " Take 500 mg twice a day.", false).Ok);
        Assert.False(StudioRules.CheckAnswer("Too short.", false).Ok);
        Assert.Contains(StudioRules.CheckAnswer(good.Replace("See a doctor", "Get help"), true).Should, s => s.Contains("doctor"));
    }

    [Fact]
    public void Channel_posts_keep_to_each_channels_limits()
    {
        var gbp = StudioRules.CheckPiece("gbp", new StudioRules.Piece { Body = "Kidney stone pain? Read when to see a doctor. Call 98765 43210." }, true);
        Assert.Contains(gbp.Must, m => m.Contains("phone number"));
        var ads = StudioRules.CheckPiece("googleads", new StudioRules.Piece
        {
            Headlines = new() { "Kidney Stone Doctors in Purnia", "Book Online", "This headline is far too long for Google Ads" },
            Descriptions = new() { "Find a urologist near you on Doctor Dekho (example).", "Short." },
        }, true);
        Assert.Contains(ads.Must, m => m.Contains("allows 30"));
        var reddit = StudioRules.CheckPiece("reddit", new StudioRules.Piece { Body = "A helpful answer." }, false);
        Assert.Contains(reddit.Must, m => m.Contains("title"));
        var ig = StudioRules.CheckPiece("instagram", new StudioRules.Piece { Body = "Answer https://example.test" }, false);
        Assert.True(ig.Ok);
        Assert.Contains(ig.Should, s => s.Contains("link in bio"));
        Assert.False(StudioRules.CheckPiece("tiktok", new StudioRules.Piece { Body = "x" }, false).Ok);

        var extra = StudioRules.WriteExtra(new StudioRules.Piece { Headlines = new() { "A " }, Descriptions = new() { "B" } });
        var (h, d) = StudioRules.ReadExtra(extra);
        Assert.Equal(new[] { "A" }, h);
        Assert.Equal(new[] { "B" }, d);
        Assert.Empty(StudioRules.ReadExtra("not json").Headlines);
    }

    private sealed class FakeStudio : IBrandStudioService
    {
        public StudioActor? Last;
        public StudioAnswerSave? Answer;
        public StudioPieceSave? Piece;
        private static StudioDetailDto Detail() => new()
        {
            Question = new StudioQuestionDto { QuestionId = Guid.Empty, Brand = "doctordekho", Question = "Kidney stone ka ilaj?", IsHealth = true, Status = "Writing" },
            Answer = new StudioAnswerDto { Body = "x", Status = "Draft", Should = new() { "Say when to see a doctor." } },
            Pieces = StudioRules.Channels.Select(c => new StudioPieceDto { Channel = c.Id, Label = c.Label, Max = c.Max }).ToList(),
            Guidance = StudioRules.Guidance(true),
        };
        public Task<WorkResult<StudioListDto>> QuestionsAsync(StudioActor actor, string brand, string? status, string? search)
        {
            Last = actor;
            return Task.FromResult(WorkResult<StudioListDto>.Success(new StudioListDto
            {
                Items = new() { new StudioQuestionDto { QuestionId = Guid.Empty, Question = "Kidney stone ka ilaj?", Searches = 1900, Asked = 4, IsHealth = true, Status = "New" } },
                Counts = new() { ["New"] = 1 },
            }));
        }
        public Task<WorkResult<StudioDetailDto>> QuestionAsync(StudioActor actor, Guid questionId) => Task.FromResult(WorkResult<StudioDetailDto>.Success(Detail()));
        public Task<WorkResult<StudioQuestionDto>> AddAsync(StudioActor actor, StudioAddRequest request) =>
            Task.FromResult(WorkResult<StudioQuestionDto>.Success(new StudioQuestionDto { Question = StudioRules.Display(request.Question) }, "Added."));
        public Task<WorkResult<StudioQuestionDto>> SkipAsync(StudioActor actor, Guid questionId, string? reason, bool skip) => throw new NotSupportedException();
        public Task<WorkResult<StudioDetailDto>> SaveAnswerAsync(StudioActor actor, Guid questionId, StudioAnswerSave request)
        {
            Last = actor;
            Answer = request;
            return Task.FromResult(WorkResult<StudioDetailDto>.Success(Detail()));
        }
        public Task<WorkResult<StudioDetailDto>> ReviewAsync(StudioActor actor, Guid questionId, StudioReviewRequest request) => throw new NotSupportedException();
        public Task<WorkResult<StudioDetailDto>> SavePieceAsync(StudioActor actor, Guid questionId, string channel, StudioPieceSave request)
        {
            Last = actor;
            Piece = request;
            return Task.FromResult(WorkResult<StudioDetailDto>.Success(Detail()));
        }
        public Task<WorkResult<StudioDetailDto>> SendAsync(StudioActor actor, Guid questionId, string channel) => throw new NotSupportedException();
        public Task<WorkResult<StudioDetailDto>> MarkAsync(StudioActor actor, Guid questionId, string channel, string? url, bool skip) => throw new NotSupportedException();
        public Task<WorkResult<List<StudioPostedItem>>> PostedAsync(string? brand, int take) => throw new NotSupportedException();
        public Task<int> RefreshAsync(CancellationToken ct) => Task.FromResult(0);
    }

    private static ConnectedUser User(params string[] permissions) => new() { UserId = Guid.NewGuid(), FullName = "Asha (example)", Permissions = new HashSet<string>(permissions) };
    private static JsonElement Args(object o) => JsonSerializer.SerializeToElement(o);

    [Fact]
    public async Task Claude_reads_the_bank_and_writes_drafts_but_has_no_approve_or_post_tool()
    {
        var fake = new FakeStudio();
        var tools = new StudioTools(fake);
        Assert.Empty(tools.List(User("work.view")));
        Assert.Equal(new[] { "studio_questions", "studio_brief" }, tools.List(User("brand.view")).Select(t => t.Name));
        var all = tools.List(User("brand.view", "brand.write", "brand.approve", "brand.health")).Select(t => t.Name).ToList();
        Assert.DoesNotContain(all, n => n.Contains("approve") || n.Contains("post") || n.Contains("send"));

        var list = await tools.CallAsync(User("brand.view"), "studio_questions", Args(new { }));
        Assert.False(list.IsError);
        Assert.Contains("Kidney stone ka ilaj?", list.Text);
        Assert.True(fake.Last!.ViaClaude);

        var denied = await tools.CallAsync(User("brand.view"), "studio_save_answer", Args(new { id = Guid.Empty.ToString(), body = "x" }));
        Assert.True(denied.IsError);

        var u = User("brand.view", "brand.write", "brand.approve", "brand.health");
        var saved = await tools.CallAsync(u, "studio_save_answer", Args(new { id = Guid.Empty.ToString(), body = "An answer.", sources = "Health Wiki" }));
        Assert.False(saved.IsError);
        Assert.False(fake.Answer!.Submit);
        Assert.False(fake.Last!.CanApprove);
        Assert.False(fake.Last.CanApproveHealth);
        Assert.Contains("via Claude", saved.Text);

        var ads = await tools.CallAsync(u, "studio_save_piece", Args(new { id = Guid.Empty.ToString(), channel = "googleads", headlines = "One\nTwo\nThree", descriptions = "A\nB" }));
        Assert.False(ads.IsError);
        Assert.Equal(3, fake.Piece!.Headlines.Count);
        Assert.Contains("Nothing is posted", ads.Text);

        var brief = await tools.CallAsync(u, "studio_brief", Args(new { id = Guid.Empty.ToString() }));
        Assert.Contains("no page chosen yet", brief.Text);
        Assert.Contains("gbp", brief.Text);
    }

    [Fact]
    public void The_connect_page_says_Claude_never_approves_or_posts_Brand_Studio_work()
    {
        var (can, never) = ClaudeConnectRules.Describe(new HashSet<string> { "brand.view", "brand.write" }, Array.Empty<string>());
        Assert.Contains(can, c => c.Contains("Brand Studio"));
        Assert.Contains(never, n => n.Contains("Approve a Brand Studio answer or post anything"));
    }
}
