#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Marketing → Content Planner: the week shows pieces by platform and day in India time, empty slots from the weekly
// rhythm until a piece fills them, the pillar mix counts each piece once, a posted platform stays, and Claude can plan
// but never post, approve or publish.
public class ContentPlannerTests
{
    // Monday 4 January 2027, 10:00 in India.
    private static readonly DateTime Now = new(2027, 1, 4, 4, 30, 0, DateTimeKind.Utc);
    private static readonly DateOnly Monday = new(2027, 1, 4);

    private static (CmsDbContext Db, ContentPlannerService Svc) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        db.ContentSlots.AddRange(
            new ContentSlot { SlotId = Guid.NewGuid(), DayOfWeek = 1, Time = new TimeOnly(10, 30), Platform = "linkedin", Format = "Story post", Voice = "founder", IsActive = true },
            new ContentSlot { SlotId = Guid.NewGuid(), DayOfWeek = 2, Time = new TimeOnly(19, 0), Platform = "instagram", Format = "Reel", Voice = "nexeagle", IsActive = true },
            new ContentSlot { SlotId = Guid.NewGuid(), DayOfWeek = 3, Time = new TimeOnly(11, 0), Platform = "linkedin", Format = "Carousel", IsActive = false });
        db.SaveChanges();
        return (db, new ContentPlannerService(db, () => Now));
    }

    private static readonly ContentActor Editor = new() { UserId = Guid.NewGuid(), CanEdit = true };

    [Fact]
    public void Weeks_start_on_Monday_and_times_are_India_time()
    {
        Assert.Equal(Monday, ContentPlannerRules.WeekStartOf(new DateOnly(2027, 1, 10)));
        Assert.Equal(Monday, ContentPlannerRules.WeekStartOf(Monday));
        Assert.Equal(new DateTime(2027, 1, 4, 5, 0, 0, DateTimeKind.Utc), ContentPlannerRules.ParseIndia("2027-01-04T10:30"));
        Assert.Equal("2027-01-04T10:30", ContentPlannerRules.IndiaText(new DateTime(2027, 1, 4, 5, 0, 0, DateTimeKind.Utc)));
        Assert.Throws<FormatException>(() => ContentPlannerRules.ParseIndia("next monday"));
        Assert.Equal(1, ContentPlannerRules.IsoDay(Monday));
        Assert.Equal(7, ContentPlannerRules.IsoDay(new DateOnly(2027, 1, 10)));
    }

    [Fact]
    public async Task An_empty_week_shows_the_rhythm_as_empty_slots_and_a_piece_fills_its_slot()
    {
        var (_, svc) = World();
        var empty = await svc.WeekAsync(Monday, null, null);
        Assert.Equal(2, empty.Slots);
        Assert.Equal(0, empty.SlotsFilled);
        var li = empty.Rows.Single(r => r.Platform == "linkedin");
        Assert.Equal("Story post", li.Cells[0].EmptySlots.Single().Format);
        Assert.Empty(li.Cells[2].EmptySlots); // the Wednesday slot is switched off

        var saved = await svc.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "Why we built one agent, not five products", Pillar = "vita", Voice = "founder",
            Channels = new() { new PlannerChannelSave { Platform = "linkedin", When = "2027-01-04T10:30" }, new PlannerChannelSave { Platform = "x", When = "2027-01-04T10:30" } },
        });
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(Monday, saved.Data!.WeekStart);
        Assert.Equal("hand", saved.Data.Channels.Single(c => c.Platform == "linkedin").Mode);

        var week = await svc.WeekAsync(new DateOnly(2027, 1, 7), null, null);
        Assert.Equal(1, week.SlotsFilled);
        var monday = week.Rows.Single(r => r.Platform == "linkedin").Cells[0];
        Assert.Empty(monday.EmptySlots);
        var card = monday.Pieces.Single();
        Assert.Equal("10:30", card.Time);
        Assert.Equal("Story post", card.Format);
        Assert.Equal("vita", card.Pillar);

        var filtered = await svc.WeekAsync(Monday, null, "proof");
        Assert.Empty(filtered.Rows.Single(r => r.Platform == "linkedin").Cells[0].Pieces);
        Assert.Empty(filtered.Rows.Single(r => r.Platform == "linkedin").Cells[0].EmptySlots); // still filled, only hidden
    }

    [Fact]
    public async Task A_piece_with_no_time_shows_as_unscheduled_in_its_week()
    {
        var (_, svc) = World();
        var r = await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "Channel trailer", WeekStart = new DateOnly(2027, 1, 6) });
        Assert.True(r.Ok, r.Message);
        Assert.Equal(Monday, r.Data!.WeekStart);
        var w = await svc.WeekAsync(Monday, null, null);
        Assert.Equal("Channel trailer", w.Unscheduled.Single().Title);
    }

    [Fact]
    public async Task Bad_input_is_refused_in_plain_words()
    {
        var (_, svc) = World();
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = " " })).Ok);
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "x", Pillar = "sales" })).Ok);
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "x", Channels = new() { new() { Platform = "tiktok" } } })).Ok);
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "x", Channels = new() { new() { Platform = "x" }, new() { Platform = "x" } } })).Ok);
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "x", Channels = new() { new() { Platform = "x", When = "tomorrow" } } })).Ok);
        Assert.False((await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "x", Channels = new() { new() { Platform = "x", Status = "posted" } } })).Ok);
        Assert.False((await svc.SavePieceAsync(new ContentActor { CanEdit = false }, null, new PlannerPieceSave { Title = "x" })).Ok);
    }

    [Fact]
    public async Task Posting_by_hand_keeps_the_link_and_a_posted_platform_stays()
    {
        var (_, svc) = World();
        var p = (await svc.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "Year one", Channels = new() { new() { Platform = "linkedin", When = "2026-12-28T10:30" } },
        })).Data!;
        var ch = p.Channels.Single();
        Assert.False((await svc.MarkPostedAsync(Editor, ch.ChannelId, "not a link")).Ok);
        var posted = await svc.MarkPostedAsync(Editor, ch.ChannelId, "https://www.linkedin.com/posts/x");
        Assert.True(posted.Ok, posted.Message);
        Assert.Equal("published", posted.Data!.Stage);
        Assert.Equal("https://www.linkedin.com/posts/x", posted.Data.Url);

        var removed = await svc.SavePieceAsync(Editor, p.ContentId, new PlannerPieceSave { Title = "Year one", Channels = new() });
        Assert.False(removed.Ok);
        Assert.Contains("already posted", removed.Message);
    }

    [Fact]
    public async Task The_mix_counts_each_piece_once_against_the_playbook()
    {
        var (_, svc) = World();
        await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "A", Pillar = "vita", Voice = "founder", Channels = new() { new() { Platform = "linkedin", When = "2027-01-04T10:30" }, new() { Platform = "instagram", When = "2027-01-05T19:00" } } });
        await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "B", Pillar = "proof", WeekStart = new DateOnly(2027, 1, 11) });
        await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "C" , WeekStart = new DateOnly(2027, 1, 18) });
        var mix = await svc.MixAsync(2027, 1);
        Assert.Equal(3, mix.Pieces);
        Assert.Equal(1, mix.WithoutPillar);
        Assert.Equal(50, mix.Pillars.Single(x => x.Key == "vita").Share);
        Assert.Equal(25, mix.Pillars.Single(x => x.Key == "vita").Target);
        Assert.Equal(1, mix.ByFounder);
        Assert.True(mix.SlotsInMonth > 0);
        Assert.Equal(2, mix.SlotsFilled);
    }

    [Fact]
    public async Task Slots_series_and_weeks_are_kept()
    {
        var (_, svc) = World();
        Assert.False((await svc.SaveSlotAsync(Editor, null, new PlannerSlotSave { DayOfWeek = 8, Time = "10:00", Platform = "x", Format = "Thread" })).Ok);
        Assert.True((await svc.SaveSlotAsync(Editor, null, new PlannerSlotSave { DayOfWeek = 5, Time = "12:00", Platform = "gbp", Format = "Update", Voice = "doctordekho" })).Ok);
        var s = await svc.SaveSeriesAsync(Editor, null, new PlannerSeriesSave { Name = "A day with Vita", Pillar = "vita", Platforms = "Reels, Shorts, LinkedIn", Rhythm = "Weekly" });
        Assert.True(s.Ok, s.Message);
        Assert.False((await svc.SaveSeriesAsync(Editor, null, new PlannerSeriesSave { Name = "A day with Vita" })).Ok);
        var p = await svc.SavePieceAsync(Editor, null, new PlannerPieceSave { Title = "Ep 1", SeriesId = s.Data!.SeriesId });
        Assert.Equal("A day with Vita", p.Data!.SeriesName);
        Assert.Equal(1, (await svc.SeriesAsync()).Single().Planned);

        var w = await svc.SaveWeekAsync(Editor, new DateOnly(2027, 1, 7), new PlannerWeekSave { Theme = "Meet Vita", RecordingAt = "2027-01-02T10:00", RecordingNote = "Long video and 5 clips" });
        Assert.True(w.Ok, w.Message);
        Assert.Equal(Monday, w.Data!.WeekStart);
        Assert.Equal("2027-01-02T10:00", w.Data.RecordingAt);
    }

    // ── Claude ──────────────────────────────────────────────────────────────────────────────────

    private static ConnectedUser Person(params string[] p) => new() { ConnectionId = Guid.NewGuid(), UserId = Guid.NewGuid(), FullName = "Tasquil Noori", Permissions = new HashSet<string>(p.Append("work.claude")) };
    private static JsonElement Args(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement.Clone();

    [Fact]
    public async Task Claude_plans_pieces_but_cannot_publish_and_readers_cannot_write()
    {
        var (db, svc) = World();
        var tools = new ContentPlannerTools(svc);
        Assert.Empty(tools.List(Person("work.view")));
        Assert.DoesNotContain(tools.List(Person("keywords.view")), t => t.Name == "content_piece_save");
        var names = tools.List(Person("keywords.view", "keywords.edit")).Select(t => t.Name).ToList();
        Assert.Contains("content_piece_save", names);
        Assert.DoesNotContain(names, n => n.Contains("delete") || n.Contains("approve") || n.Contains("publish"));

        var u = Person("keywords.view", "keywords.edit");
        var r = await tools.CallAsync(u, "content_piece_save", Args(new
        {
            title = "A day with Vita, ep 1", pillar = "vita", voice = "nexeagle",
            channels = new[] { new { platform = "instagram", when = "2027-01-05T19:00" }, new { platform = "youtube", when = "2027-01-05T19:00" } },
        }));
        Assert.False(r.IsError, r.Text);
        Assert.Contains("Nothing is posted", r.Text);
        var piece = db.KeywordContent.Single();
        Assert.Equal(2, db.ContentChannels.Count(c => c.ContentId == piece.ContentId));

        // Changing the title without channels keeps the platforms.
        var again = await tools.CallAsync(u, "content_piece_save", Args(new { id = piece.ContentId, title = "A day with Vita, episode 1" }));
        Assert.False(again.IsError, again.Text);
        Assert.Equal(2, db.ContentChannels.Count());

        Assert.True((await tools.CallAsync(u, "content_piece_save", Args(new { title = "x", stage = "published" }))).IsError);
        Assert.True((await tools.CallAsync(Person("keywords.view"), "content_week_save", Args(new { date = "2027-01-04", theme = "x" }))).IsError);

        var week = await tools.CallAsync(Person("keywords.view"), "content_week", Args(new { date = "2027-01-05" }));
        Assert.False(week.IsError, week.Text);
        Assert.Contains("A day with Vita, episode 1", week.Text);
        Assert.Contains("Story post", week.Text);
    }
}
