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

// Facebook & Instagram: comments are never answered in public; a comment asking for timings, the address or booking
// can get one private message with the team's text; medical, price and complaint comments wait for a person.
// Claude's tools send only the team's set texts.
public class SocialAutoTests
{
    private static readonly WaAuto.Texts Texts = new()
    {
        IsOn = true, Hours = "We are open 9 to 6 (example).", Address = "Example Road, Purnia (example).", Booking = "Book: https://example.test/book",
        Handover = "A person will reply soon (example).",
    };

    private static WaAuto.Decision Comment(string text, bool on = true, bool canPrivate = true, bool fresh = true, WaAuto.Texts? texts = null) =>
        WaAuto.DecideComment(WaAuto.Read("text", text), texts ?? Texts, on, canPrivate, fresh);

    [Fact]
    public void A_comment_asking_timings_or_booking_gets_one_private_message()
    {
        var d = Comment("What are your timings?");
        Assert.Equal("Replied", d.Action);
        Assert.Equal(Texts.Hours, d.Reply);
        Assert.False(d.NeedsPerson);
        var both = Comment("timing and how to book appointment");
        Assert.Equal(Texts.Booking + "\n\n" + Texts.Hours, both.Reply);
    }

    [Fact]
    public void Comments_wait_for_a_person_when_the_switch_is_off_or_a_private_reply_is_not_possible()
    {
        foreach (var d in new[] { Comment("timings?", on: false), Comment("timings?", canPrivate: false), Comment("timings?", fresh: false) })
        {
            Assert.Equal("HandedOver", d.Action);
            Assert.True(d.NeedsPerson);
            Assert.Null(d.Reply);
        }
        var noText = Comment("where are you located?", texts: new WaAuto.Texts { IsOn = true, Hours = Texts.Hours });
        Assert.True(noText.NeedsPerson);
        Assert.Contains("no answer is set", noText.Reason);
    }

    [Fact]
    public void Medical_price_and_complaint_comments_go_to_a_person_and_nothing_is_sent()
    {
        foreach (var text in new[] { "mujhe dard hai kya karu", "price kitna hai", "worst service, refund" })
        {
            var d = Comment(text);
            Assert.True(d.NeedsPerson, text);
            Assert.Null(d.Reply);
        }
        var urgent = Comment("emergency, ambulance chahiye");
        Assert.True(urgent.Urgent);
        Assert.Null(urgent.Reply);
    }

    [Fact]
    public void Praise_and_emoji_need_nothing_but_other_questions_go_to_a_person()
    {
        Assert.Equal("None", Comment("Great work 👍").Action);
        Assert.Equal("None", Comment("Nice").Action);
        Assert.Equal("None", Comment("thank you").Action);
        var q = Comment("Do you work with clinics in Katihar?");
        Assert.Equal("HandedOver", q.Action);
        Assert.Null(q.Reply);
        Assert.True(Comment("kya ye Araria me bhi milega").NeedsPerson);
    }

    private static ConnectedUser Person(params string[] p) => new() { UserId = Guid.NewGuid(), FullName = "Aquib", Permissions = new HashSet<string>(p) };
    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public async Task Claude_sends_only_set_texts_and_never_posts_publicly()
    {
        var fake = new FakeSocialAuto();
        var tools = new SocialEnquiryTools(fake);
        Assert.Empty(tools.List(Person("whatsapp.view")));
        var viewOnly = tools.List(Person("social.view")).Select(t => t.Name).ToList();
        Assert.Equal(new[] { "social_enquiries", "social_auto_replies" }, viewOnly);
        var all = tools.List(Person("social.view", "social.reply")).ToList();
        Assert.Contains(all, t => t.Name == "social_send_set_answer" && t.Description.Contains("Never use it to answer a medical"));
        Assert.DoesNotContain(all, t => t.InputSchema.ToJsonString().Contains("\"text\""));

        var refused = await tools.CallAsync(Person("social.view"), "social_send_set_answer", Args(new { id = Guid.NewGuid(), kind = "hours" }));
        Assert.True(refused.IsError);
        var sent = await tools.CallAsync(Person("social.view", "social.reply"), "social_send_set_answer", Args(new { id = Guid.NewGuid(), kind = "hours" }));
        Assert.False(sent.IsError, sent.Text);
        Assert.Equal("Aquib (via Claude)", fake.Actor!.Name);

        var list = await tools.CallAsync(Person("social.view"), "social_enquiries", Args(new { }));
        Assert.Contains("Lead form", list.Text);
        Assert.Contains("URGENT", list.Text);
    }

    public sealed class FakeSocialAuto : ISocialAutoService
    {
        public SocialActor? Actor;
        private static WorkResult<T> Ok<T>(T v) => WorkResult<T>.Success(v);

        public Task<WorkResult<SocialEnquiriesDto>> EnquiriesAsync(SocialActor actor, Guid? accountId, string? view) => Task.FromResult(Ok(new SocialEnquiriesDto
        {
            Counts = new SocialEnquiryCounts { NeedsPerson = 1, Urgent = 1, ToCall = 1 },
            Items =
            {
                new SocialEnquiryDto { Kind = "comment", Id = Guid.NewGuid(), Channel = "facebook", Who = "Example Person", Text = "ambulance chahiye", NeedsPerson = true, Urgent = true, Reason = "Emergency", At = DateTime.UtcNow },
                new SocialEnquiryDto { Kind = "form", Id = Guid.NewGuid(), Channel = "facebook", Who = "Example Lead", Phone = "+91 90000 00001", Text = "Demo form", NeedsPerson = true, Reason = "New lead from a form: call them.", At = DateTime.UtcNow },
            },
        }));
        public Task<SocialEnquiryCounts> CountsAsync() => Task.FromResult(new SocialEnquiryCounts());
        public Task<WorkResult<SocialConversationDto>> SetStageAsync(SocialActor actor, Guid contactId, string stage) => Task.FromResult(Ok(new SocialConversationDto { Id = contactId, Name = "Example", Stage = stage }));
        public Task<WorkResult<bool>> HandledAsync(SocialActor actor, string kind, Guid id) => Task.FromResult(Ok(true));
        public Task<WorkResult<SocialMessageDto>> SendSetAnswerAsync(SocialActor actor, Guid contactId, string kind)
        {
            Actor = actor;
            return Task.FromResult(Ok(new SocialMessageDto { Text = "We are open 9 to 6 (example)." }));
        }
        public Task<WorkResult<SocialAutoSwitch>> SwitchAsync(SocialActor actor, bool canSwitch, SocialAutoSwitch request) => Task.FromResult(Ok(request));
        public Task<WorkResult<List<SocialAutoLogDto>>> LogAsync(Guid? contactId, int take) => Task.FromResult(Ok(new List<SocialAutoLogDto>()));
        public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
    }
}
