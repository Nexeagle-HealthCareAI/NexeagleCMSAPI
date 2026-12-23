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
        public StudioAddRequest? Added;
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
        public Task<WorkResult<StudioQuestionDto>> AddAsync(StudioActor actor, StudioAddRequest request)
        {
            Last = actor;
            Added = request;
            return Task.FromResult(WorkResult<StudioQuestionDto>.Success(new StudioQuestionDto
            {
                Question = request.Kind == "idea" ? StudioRules.DisplayIdea(request.Question) : StudioRules.Display(request.Question),
                Kind = request.Kind ?? "question", Pillar = request.Pillar, Voice = request.Voice, WeekStart = request.WeekStart,
            }, "Added."));
        }
        public Task<WorkResult<StudioDetailDto>> SavePlanAsync(StudioActor actor, Guid questionId, StudioPlanFields fields) => throw new NotSupportedException();
        public Task<WorkResult<StudioDetailDto>> ToPlannerAsync(StudioActor actor, Guid questionId, IContentPlannerService planner) => throw new NotSupportedException();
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

    [Fact]
    public void The_four_new_channels_are_NexEagle_only_and_keep_their_limits()
    {
        var nex = StudioRules.ChannelsFor("nexeagle").Select(c => c.Id).ToList();
        var dd = StudioRules.ChannelsFor("doctordekho").Select(c => c.Id).ToList();
        foreach (var id in new[] { "x", "wachannel", "ytvideo", "reel" }) { Assert.Contains(id, nex); Assert.DoesNotContain(id, dd); }
        Assert.Equal(9, dd.Count);

        Assert.True(StudioRules.CheckPiece("x", new StudioRules.Piece { Body = "A short post." }, false).Ok);
        var longX = StudioRules.CheckPiece("x", new StudioRules.Piece { Body = new string('a', 300) }, false);
        Assert.Contains(longX.Must, m => m.Contains("thread"));
        var thread = string.Join("\n---\n", Enumerable.Range(1, 7).Select(i => $"Post {i}."));
        Assert.Equal(7, StudioRules.ThreadPosts(thread).Count);
        Assert.Contains(StudioRules.CheckPiece("x", new StudioRules.Piece { Body = thread }, false).Must, m => m.Contains("at most 6"));

        var wa = StudioRules.CheckPiece("wachannel", new StudioRules.Piece { Body = "https://nexeagle.com/free\nNamaste doctors" }, false);
        Assert.Contains(wa.Must, m => m.Contains("first line"));
        Assert.True(StudioRules.CheckPiece("wachannel", new StudioRules.Piece { Body = "Namaste doctors\nhttps://nexeagle.com/free" }, false).Ok);

        var yt = StudioRules.CheckPiece("ytvideo", new StudioRules.Piece { Title = "Is 1HMS free?", Body = "Description.", Tags = Enumerable.Range(1, 16).Select(i => "tag" + i).ToList() }, false);
        Assert.Contains(yt.Must, m => m.Contains("15 tags"));
        Assert.Contains(StudioRules.CheckPiece("ytvideo", new StudioRules.Piece { Body = "Description." }, false).Must, m => m.Contains("title"));

        var reel = StudioRules.CheckPiece("reel", new StudioRules.Piece { Title = "Free for a year. Then what?", Body = "One\nTwo", Caption = "" }, false);
        Assert.Contains(reel.Must, m => m.Contains("caption"));
        Assert.Contains(reel.Should, m => m.Contains("3 to 5 beats"));
        Assert.True(StudioRules.CheckPiece("reel", new StudioRules.Piece { Title = "Hook", Body = "One\nTwo\nThree", Caption = "Free for your first year." }, false).Ok);

        var extra = StudioRules.WriteExtra(new StudioRules.Piece { Tags = new() { "#hms ", "clinic" }, Caption = " Cap " });
        var back = StudioRules.ReadAll(extra);
        Assert.Equal(new[] { "hms", "clinic" }, back.Tags);
        Assert.Equal("Cap", back.Caption);

        Assert.Equal("instagram", StudioRules.PlannerPlatform("reel"));
        Assert.Equal("youtube", StudioRules.PlannerPlatform("ytvideo"));
        Assert.Null(StudioRules.PlannerPlatform("googleads"));
        Assert.Equal("Why we built one agent, not five products", StudioRules.DisplayIdea("  why we built   one agent, not five products"));
    }

    [Fact]
    public async Task Claude_adds_ideas_with_pillar_and_week_and_sends_to_the_planner_only_with_keywords_edit()
    {
        var fake = new FakeStudio();
        var tools = new StudioTools(fake);
        var u = User("brand.view", "brand.write");
        var names = tools.List(u).Select(t => t.Name).ToList();
        Assert.Contains("studio_plan", names);
        Assert.DoesNotContain("studio_to_planner", names);
        Assert.Contains("studio_to_planner", tools.List(User("brand.view", "brand.write", "keywords.edit")).Select(t => t.Name));

        var r = await tools.CallAsync(u, "studio_add_question", Args(new
        {
            brand = "nexeagle", question = "is 1HMS really free for a year", kind = "idea", pillar = "doctors", voice = "founder", week = "2027-01-13",
        }));
        Assert.False(r.IsError, r.Text);
        Assert.Equal("idea", fake.Added!.Kind);
        Assert.Equal("doctors", fake.Added.Pillar);
        Assert.Equal(new DateOnly(2027, 1, 13), fake.Added.WeekStart);
        Assert.Contains("Idea \"Is 1HMS really free for a year\"", r.Text);
        Assert.True(fake.Last!.ViaClaude);

        var bad = await tools.CallAsync(u, "studio_add_question", Args(new { brand = "nexeagle", question = "an idea here", week = "13 Jan" }));
        Assert.True(bad.IsError);
        var denied = await tools.CallAsync(u, "studio_to_planner", Args(new { id = Guid.Empty.ToString() }));
        Assert.True(denied.IsError);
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
