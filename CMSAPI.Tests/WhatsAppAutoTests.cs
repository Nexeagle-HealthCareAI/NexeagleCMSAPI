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

// WhatsApp enquiries and auto-replies: what a message is about, what the CMS does with it (only the team's set texts,
// only inside the 24-hour window; medical, price, complaint and emergencies go to a person), follow-ups, and Claude's
// tools (set texts only, never its own words).
public class WhatsAppAutoTests
{
    private static readonly WaAuto.Texts AllSet = new()
    {
        IsOn = true, Welcome = "Welcome to NexEagle.", Hours = "We are open 9 to 6, Monday to Saturday.", Address = "Line Bazar, Purnia.",
        Booking = "Book here: https://example.test/book", Handover = "Thank you. A member of the team will reply soon.",
        Emergency = "For an emergency, call 112 now.", FollowUp = "Can we help with anything else?", FollowUpAfterHours = 4, MaxPerDay = 3,
    };

    private static WaAuto.Decision Decide(string text, WaAuto.Texts? texts = null, WaAuto.Situation? s = null) =>
        WaAuto.Decide(WaAuto.Read("text", text), texts ?? AllSet, s ?? new WaAuto.Situation());

    [Fact]
    public void Messages_are_read_in_English_Hinglish_and_Hindi()
    {
        Assert.Equal(new[] { "hours" }, WaAuto.Read("text", "What are your timings?").Asks);
        Assert.Equal(new[] { "hours" }, WaAuto.Read("text", "kal kitne baje khulta hai").Asks);
        Assert.Equal(new[] { "hours", "address" }, WaAuto.Read("text", "timing and address please").Asks);
        Assert.Equal(new[] { "booking" }, WaAuto.Read("text", "appointment chahiye").Asks);
        Assert.Equal(new[] { "address" }, WaAuto.Read("text", "पता क्या है").Asks);
        Assert.Equal("medical", WaAuto.Read("text", "mujhe pet me dard hai, kab aaun?").Intent);
        Assert.Equal("medical", WaAuto.Read("text", "मुझे बुखार है").Intent);
        Assert.Equal("price", WaAuto.Read("text", "fees kitna hai").Intent);
        Assert.Equal("price", WaAuto.Read("text", "Is it Rs 500?").Intent);
        Assert.Equal("complaint", WaAuto.Read("text", "Very bad experience, I want a refund").Intent);
        Assert.Equal("emergency", WaAuto.Read("text", "emergency hai jaldi ambulance bhejo").Intent);
        Assert.Equal("greeting", WaAuto.Read("text", "Hello").Intent);
        Assert.Equal("thanks", WaAuto.Read("text", "ok thanks").Intent);
        Assert.Equal("stop", WaAuto.Read("text", "STOP").Intent);
        Assert.Equal("media", WaAuto.Read("audio", null).Intent);
        Assert.Equal("media", WaAuto.Read("image", null).Intent);
        Assert.Equal("medical", WaAuto.Read("image", "my report").Intent);
        Assert.Equal("thanks", WaAuto.Read("reaction", "👍").Intent);
        Assert.Equal("other", WaAuto.Read("text", "We run a 40 bed hospital and want to know more about your software").Intent);
        // "pata" alone means "know" in Hindi: not an address question.
        Assert.Equal("other", WaAuto.Read("text", "mujhe pata nahi tha ye kya hai").Intent);
    }

    [Fact]
    public void Medical_price_and_complaint_messages_go_to_a_person_with_only_the_holding_text()
    {
        foreach (var text in new[] { "mujhe pet me dard hai", "fees kitna hai", "worst service, refund please" })
        {
            var d = Decide(text);
            Assert.Equal("HandedOver", d.Action);
            Assert.True(d.NeedsPerson, text);
            Assert.False(d.Urgent);
            Assert.Equal(AllSet.Handover, d.Reply);
            Assert.DoesNotContain(AllSet.Hours!, d.Reply!);
        }
        // Someone new also gets the welcome first.
        var first = Decide("fees kitna hai", s: new WaAuto.Situation { IsNew = true });
        Assert.Equal(AllSet.Welcome + "\n\n" + AllSet.Handover, first.Reply);
    }

    [Fact]
    public void An_emergency_is_urgent_and_gets_only_the_emergency_text()
    {
        var d = Decide("emergency, ambulance chahiye", s: new WaAuto.Situation { IsNew = true });
        Assert.True(d.NeedsPerson);
        Assert.True(d.Urgent);
        Assert.Equal(AllSet.Emergency, d.Reply);
        Assert.StartsWith("Emergency:", d.Reason);
    }

    [Fact]
    public void Questions_with_a_set_answer_are_answered_and_the_rest_go_to_a_person()
    {
        var d = Decide("timing and address please");
        Assert.Equal("Replied", d.Action);
        Assert.False(d.NeedsPerson);
        Assert.Equal(AllSet.Hours + "\n\n" + AllSet.Address, d.Reply);
        Assert.Equal(new[] { "hours", "address" }, d.Kinds);

        // No address written yet: the timings go out, and a person answers the address.
        var noAddress = new WaAuto.Texts { IsOn = true, Hours = AllSet.Hours, Handover = AllSet.Handover };
        var partly = Decide("timing and address please", noAddress);
        Assert.Equal("HandedOver", partly.Action);
        Assert.Contains("the address", partly.Reason);
        Assert.Equal(AllSet.Hours, partly.Reply);

        // Nothing written at all: the holding text, and a person.
        var none = Decide("where are you located?", new WaAuto.Texts { IsOn = true, Handover = AllSet.Handover });
        Assert.True(none.NeedsPerson);
        Assert.Equal(AllSet.Handover, none.Reply);

        // A long message with a question in it: answer the question, a person reads the rest.
        var longer = Decide("We are a 40 bed hospital in Kishanganj looking for a software for billing and pharmacy, can we book a demo next week please");
        Assert.True(longer.NeedsPerson);
        Assert.Equal(AllSet.Booking, longer.Reply);
    }

    [Fact]
    public void Hello_gets_the_welcome_once_and_thanks_gets_nothing()
    {
        Assert.Equal(AllSet.Welcome, Decide("Hi", s: new WaAuto.Situation { IsNew = true }).Reply);
        Assert.Equal("None", Decide("Hi").Action);
        Assert.Equal("None", Decide("ok thanks", s: new WaAuto.Situation { IsNew = true }).Action);
        // A question no rule covers goes to a person.
        var other = Decide("Do you work with clinics in Araria?");
        Assert.True(other.NeedsPerson);
        Assert.Equal(AllSet.Handover, other.Reply);
    }

    [Fact]
    public void Nothing_is_sent_when_off_outside_the_window_when_a_person_is_talking_or_over_the_daily_limit()
    {
        var off = new WaAuto.Texts { IsOn = false, Hours = AllSet.Hours, Handover = AllSet.Handover, Welcome = AllSet.Welcome };
        var medicalOff = Decide("dard hai", off);
        Assert.True(medicalOff.NeedsPerson);
        Assert.Null(medicalOff.Reply);
        var hoursOff = Decide("timings?", off);
        Assert.True(hoursOff.NeedsPerson);
        Assert.Null(hoursOff.Reply);
        Assert.Null(Decide("Hi", off, new WaAuto.Situation { IsNew = true }).Reply);

        Assert.Null(Decide("timings?", s: new WaAuto.Situation { WindowOpen = false }).Reply);
        Assert.Null(Decide("timings?", s: new WaAuto.Situation { TooOld = true }).Reply);
        Assert.Equal("None", Decide("timings?", s: new WaAuto.Situation { PersonTalking = true }).Action);
        Assert.Equal("None", Decide("Do you work with clinics in Araria?", s: new WaAuto.Situation { PersonTalking = true }).Action);
        // A medical question while a person is talking still shows as waiting for a person, with no automatic text.
        var talking = Decide("dard hai", s: new WaAuto.Situation { PersonTalking = true });
        Assert.True(talking.NeedsPerson);
        Assert.Null(talking.Reply);

        var limit = Decide("timings?", s: new WaAuto.Situation { AutoSentToday = 3 });
        Assert.True(limit.NeedsPerson);
        Assert.Null(limit.Reply);
        Assert.Equal("None", Decide("Hi", s: new WaAuto.Situation { IsNew = true, OptedOut = true }).Action);
        Assert.Equal("Skipped", Decide("STOP").Action);
    }

    [Fact]
    public void The_same_answer_is_not_sent_twice_in_a_row()
    {
        var d = Decide("address?", s: new WaAuto.Situation { SentRecently = new[] { "address" } });
        Assert.True(d.NeedsPerson);
        Assert.Contains("again", d.Reason);
        Assert.Equal(AllSet.Handover, d.Reply);
        var held = Decide("fees?", s: new WaAuto.Situation { SentRecently = new[] { "handover" } });
        Assert.True(held.NeedsPerson);
        Assert.Null(held.Reply);
    }

    [Fact]
    public void Messages_sent_together_are_answered_once()
    {
        var merged = WaAuto.Merge(new[] { WaAuto.Read("text", "Hi"), WaAuto.Read("text", "timings?"), WaAuto.Read("text", "and address") });
        Assert.Equal("ask", merged.Intent);
        Assert.Equal(new[] { "hours", "address" }, merged.Asks);
        Assert.False(merged.AlsoMore);
        Assert.Equal("medical", WaAuto.Merge(new[] { WaAuto.Read("text", "timings?"), WaAuto.Read("text", "pet me dard hai") }).Intent);
        Assert.True(WaAuto.Merge(new[] { WaAuto.Read("text", "I run a clinic in Katihar"), WaAuto.Read("text", "timings?") }).AlsoMore);
    }

    [Fact]
    public void One_follow_up_goes_after_a_quiet_spell_inside_the_window()
    {
        var now = new DateTime(2026, 12, 14, 12, 0, 0, DateTimeKind.Utc);
        bool Due(string? stage = "Talking", bool person = false, double inAgo = 6, double outAgo = 5, double? followAgo = null, WaAuto.Texts? t = null) =>
            WaAuto.FollowUpDue(t ?? AllSet, stage, person, false, now.AddHours(-inAgo), now.AddHours(-outAgo), followAgo is { } f ? now.AddHours(-f) : null, now);

        Assert.True(Due());
        Assert.False(Due(outAgo: 2));                       // not quiet long enough
        Assert.False(Due(inAgo: 5, outAgo: 6));             // they wrote last: a person answers
        Assert.False(Due(person: true));
        Assert.False(Due(stage: "Converted"));
        Assert.False(Due(followAgo: 1));                    // already followed up since they wrote
        Assert.False(Due(inAgo: 23.5, outAgo: 20));         // the window is about to close
        Assert.False(Due(t: new WaAuto.Texts { IsOn = true }));
        Assert.False(Due(t: new WaAuto.Texts { IsOn = false, FollowUp = "x" }));
    }

    [Fact]
    public void Texts_are_checked_before_saving()
    {
        Assert.Null(WaAuto.CheckText("hours", "9 to 6"));
        Assert.NotNull(WaAuto.CheckText("hours", new string('a', 1001)));
        Assert.NotNull(WaAuto.CheckText("booking", "Hi {{1}}, book here"));
    }

    // ── Claude's tools ──────────────────────────────────────────────────────────────────────────

    private static ConnectedUser Person(params string[] p) => new() { UserId = Guid.NewGuid(), FullName = "Aquib", Permissions = new HashSet<string>(p) };
    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public async Task Claude_sends_only_the_teams_set_texts_and_only_with_reply_permission()
    {
        var fake = new FakeAuto();
        var tools = new WhatsAppTools(fake);
        Assert.Empty(tools.List(Person("work.view")));
        var viewOnly = tools.List(Person("whatsapp.view")).Select(t => t.Name).ToList();
        Assert.Contains("whatsapp_enquiries", viewOnly);
        Assert.DoesNotContain("whatsapp_send_set_answer", viewOnly);
        var all = tools.List(Person("whatsapp.view", "whatsapp.reply")).ToList();
        Assert.Contains(all, t => t.Name == "whatsapp_send_set_answer" && t.Description.Contains("Never use it to answer a medical"));
        // There is no tool that sends free text.
        Assert.DoesNotContain(all, t => t.InputSchema.ToJsonString().Contains("\"text\""));

        var refused = await tools.CallAsync(Person("whatsapp.view"), "whatsapp_send_set_answer", Args(new { contact_id = Guid.NewGuid(), kind = "hours" }));
        Assert.True(refused.IsError);
        Assert.Null(fake.SentKind);

        var id = Guid.NewGuid();
        var sent = await tools.CallAsync(Person("whatsapp.view", "whatsapp.reply"), "whatsapp_send_set_answer", Args(new { contact_id = id, kind = "hours" }));
        Assert.False(sent.IsError, sent.Text);
        Assert.Equal("hours", fake.SentKind);
        Assert.Equal("Aquib (via Claude)", fake.Actor!.Name);

        var list = await tools.CallAsync(Person("whatsapp.view"), "whatsapp_enquiries", Args(new { }));
        Assert.Contains("URGENT: Emergency", list.Text);
        var auto = await tools.CallAsync(Person("whatsapp.view"), "whatsapp_auto_replies", Args(new { }));
        Assert.Contains("(not written: this case goes to a person)", auto.Text);
    }

    public sealed class FakeAuto : IWaAutoService
    {
        public string? SentKind;
        public WaActor? Actor;
        private static WorkResult<T> Ok<T>(T v) => WorkResult<T>.Success(v);

        public Task<WorkResult<WaAutoRulesDto>> RulesAsync(WaActor actor) => Task.FromResult(Ok(new WaAutoRulesDto { IsOn = true, HoursText = "9 to 6", MaxPerDay = 3, FollowUpAfterHours = 4 }));
        public Task<WorkResult<WaAutoRulesDto>> SaveRulesAsync(WaActor actor, WaAutoRulesSave request) => RulesAsync(actor);
        public Task<WorkResult<List<WaAutoLogDto>>> LogAsync(WaActor actor, Guid? contactId, int take) =>
            Task.FromResult(Ok(new List<WaAutoLogDto> { new() { Who = "Ravi", Intent = "hours", Action = "Replied", Reason = "Asked about timings", CreatedAt = DateTime.UtcNow } }));
        public Task<WorkResult<WaEnquiriesDto>> EnquiriesAsync(WaActor actor, string? view, string? search) => Task.FromResult(Ok(new WaEnquiriesDto
        {
            AutoOn = true, Counts = new WaEnquiryCounts { NeedsPerson = 1, Urgent = 1 },
            Items = { new WaEnquiryDto { ContactId = Guid.NewGuid(), DisplayPhone = "+91 90000 00001", Name = "Ravi", Stage = "New", NeedsPerson = true, NeedsPersonUrgent = true, NeedsPersonReason = "Emergency: ambulance", LastInboundText = "ambulance chahiye" } },
        }));
        public Task<WorkResult<WaChatDto>> SetStageAsync(WaActor actor, Guid contactId, string stage) => Task.FromResult(Ok(new WaChatDto { ContactId = contactId, Stage = stage, DisplayPhone = "+91 90000 00001" }));
        public Task<WorkResult<WaChatDto>> HandledAsync(WaActor actor, Guid contactId) => Task.FromResult(Ok(new WaChatDto { ContactId = contactId, DisplayPhone = "+91 90000 00001" }));
        public Task<WorkResult<WaMessageDto>> SendSetAnswerAsync(WaActor actor, Guid contactId, string kind)
        {
            Actor = actor;
            SentKind = kind;
            return Task.FromResult(Ok(new WaMessageDto { Body = "9 to 6" }));
        }
        public Task<WaEnquiryCounts> CountsAsync() => Task.FromResult(new WaEnquiryCounts());
        public Task<int> RunAsync(CancellationToken ct) => Task.FromResult(0);
    }
}
