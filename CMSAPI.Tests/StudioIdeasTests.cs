#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CMSAPI.Application.Models;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Brand Studio ideas (script 59): an idea keeps its wording and carries pillar, series, voice and week; the four new
// channels exist for NexEagle only; "Send to Content Planner" makes one planner piece, updates the same one later and
// keeps the times and posted platforms set in the planner.
public class StudioIdeasTests
{
    private static readonly DateTime Now = new(2026, 12, 23, 9, 0, 0, DateTimeKind.Utc);

    private static (CmsDbContext Db, BrandStudioService Studio, ContentPlannerService Planner, Guid Series) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var series = Guid.NewGuid();
        db.ContentSeries.Add(new ContentSeries { SeriesId = series, Name = "A day with Vita", Pillar = "vita", IsActive = true, CreatedAt = Now, UpdatedAt = Now });
        db.SaveChanges();
        return (db, new BrandStudioService(db, null!, null!, null!, () => Now), new ContentPlannerService(db, () => Now), series);
    }

    private static readonly StudioActor Writer = new() { UserId = Guid.NewGuid(), Name = "Md Tasquil Noori", CanWrite = true, CanPlan = true };

    [Fact]
    public async Task An_idea_keeps_its_words_and_its_place_in_the_playbook()
    {
        var (db, studio, _, series) = World();
        var r = await studio.AddAsync(Writer, new StudioAddRequest
        {
            Brand = "nexeagle", Kind = "idea", Question = "why we built one agent, not five products",
            Pillar = "VITA", SeriesId = series, Voice = "founder", WeekStart = new DateOnly(2027, 1, 7),
        });
        Assert.True(r.Ok, r.Message);
        Assert.Equal("Why we built one agent, not five products", r.Data!.Question);
        Assert.Equal("idea", r.Data.Kind);
        Assert.Equal("vita", r.Data.Pillar);
        Assert.Equal("A day with Vita", r.Data.SeriesName);
        Assert.Equal(new DateOnly(2027, 1, 4), r.Data.WeekStart);

        Assert.False((await studio.AddAsync(Writer, new StudioAddRequest { Brand = "nexeagle", Kind = "post", Question = "something long enough" })).Ok);
        Assert.False((await studio.AddAsync(Writer, new StudioAddRequest { Brand = "nexeagle", Kind = "idea", Question = "something long enough", Pillar = "fun" })).Ok);
        Assert.False((await studio.AddAsync(Writer, new StudioAddRequest { Brand = "nexeagle", Kind = "idea", Question = "something long enough", SeriesId = Guid.NewGuid() })).Ok);

        var q = await studio.AddAsync(Writer, new StudioAddRequest { Brand = "nexeagle", Question = "how much does hospital software cost" });
        Assert.Equal("question", q.Data!.Kind);
        Assert.EndsWith("?", q.Data.Question);
        Assert.Equal(2, await db.BrandQuestions.CountAsync());
    }

    [Fact]
    public async Task New_channels_are_for_NexEagle_and_keep_tags_and_captions()
    {
        var (_, studio, _, _) = World();
        var nex = (await studio.AddAsync(Writer, new StudioAddRequest { Brand = "nexeagle", Kind = "idea", Question = "is 1HMS really free for a year" })).Data!;
        var dd = (await studio.AddAsync(Writer, new StudioAddRequest { Brand = "doctordekho", Question = "kidney stone ka ilaj" })).Data!;

        var detail = (await studio.QuestionAsync(Writer, dd.QuestionId)).Data!;
        Assert.DoesNotContain(detail.Pieces, p => p.Channel is "x" or "reel");
        Assert.False((await studio.SavePieceAsync(Writer, dd.QuestionId, "x", new StudioPieceSave { Body = "A post." })).Ok);

        var yt = await studio.SavePieceAsync(Writer, nex.QuestionId, "ytvideo", new StudioPieceSave { Title = "Is 1HMS free?", Body = "What is free and what happens after.", Tags = new() { "1HMS", "#clinic software" } });
        Assert.True(yt.Ok, yt.Message);
        var ytPiece = yt.Data!.Pieces.Single(p => p.Channel == "ytvideo");
        Assert.Equal(new[] { "1HMS", "clinic software" }, ytPiece.Tags);
        Assert.Equal("Is 1HMS free?", ytPiece.Title);

        var reel = await studio.SavePieceAsync(Writer, nex.QuestionId, "reel", new StudioPieceSave { Title = "Free for a year. Then what?", Body = "What is free\nThree choices after\nNothing renews", Caption = "Free for your first year." });
        var reelPiece = reel.Data!.Pieces.Single(p => p.Channel == "reel");
        Assert.Equal("Free for your first year.", reelPiece.Caption);
        Assert.Empty(reelPiece.Must);
    }

    [Fact]
    public async Task Send_to_Content_Planner_makes_one_piece_and_keeps_what_the_planner_set()
    {
        var (db, studio, planner, series) = World();
        var idea = (await studio.AddAsync(Writer, new StudioAddRequest
        {
            Brand = "nexeagle", Kind = "idea", Question = "Is 1HMS really free for a year? What happens after?", Pillar = "doctors", Voice = "founder", WeekStart = new DateOnly(2027, 1, 11),
        })).Data!;
        await studio.SaveAnswerAsync(Writer, idea.QuestionId, new StudioAnswerSave { Body = "Yes. The first 1,000 doctors get 1HMS and a Doctor Dekho profile free for their first year. After the year you choose: a paid plan, the free profile only, or leave with your data." });
        await studio.SavePieceAsync(Writer, idea.QuestionId, "linkedin", new StudioPieceSave { Body = "Every doctor asks this." });
        await studio.SavePieceAsync(Writer, idea.QuestionId, "reel", new StudioPieceSave { Title = "Hook", Body = "a\nb\nc", Caption = "c" });
        await studio.SavePieceAsync(Writer, idea.QuestionId, "googleads", new StudioPieceSave { Headlines = new() { "A", "B", "C" }, Descriptions = new() { "D", "E" } });

        var noPlan = await studio.ToPlannerAsync(new StudioActor { CanWrite = true, Name = "x" }, idea.QuestionId, planner);
        Assert.False(noPlan.Ok);

        var first = await studio.ToPlannerAsync(Writer, idea.QuestionId, planner);
        Assert.True(first.Ok, first.Message);
        var contentId = first.Data!.Question.ContentId!.Value;
        var piece = (await planner.PieceAsync(contentId)).Data!;
        Assert.Equal("doctors", piece.Pillar);
        Assert.Equal("founder", piece.Voice);
        Assert.Equal(new DateOnly(2027, 1, 11), piece.WeekStart);
        Assert.Equal("writing", piece.Stage);
        Assert.StartsWith("Yes. The first 1,000 doctors", piece.MainText);
        Assert.Equal(new[] { "instagram", "linkedin" }, piece.Channels.Select(c => c.Platform).OrderBy(p => p));

        // The planner sets a time and LinkedIn gets posted; Studio adds X later.
        var li = piece.Channels.Single(c => c.Platform == "linkedin");
        await planner.SavePieceAsync(new ContentActor { CanEdit = true }, contentId, new PlannerPieceSave
        {
            Title = piece.Title, Pillar = piece.Pillar, Voice = piece.Voice, WeekStart = piece.WeekStart, MainText = piece.MainText, RecordingNote = "Sat 2 Jan session",
            Channels = new() { new() { Platform = "linkedin", When = "2027-01-11T10:30" }, new() { Platform = "instagram" } },
        });
        await planner.MarkPostedAsync(new ContentActor { CanEdit = true }, li.ChannelId, "https://www.linkedin.com/feed/update/example");
        await studio.SavePieceAsync(Writer, idea.QuestionId, "x", new StudioPieceSave { Body = "Free for a year." });

        var second = await studio.ToPlannerAsync(Writer, idea.QuestionId, planner);
        Assert.True(second.Ok, second.Message);
        Assert.Equal(contentId, second.Data!.Question.ContentId);
        Assert.Equal(1, await db.KeywordContent.CountAsync());
        var after = (await planner.PieceAsync(contentId)).Data!;
        Assert.Equal("Sat 2 Jan session", after.RecordingNote);
        Assert.Equal(new[] { "instagram", "linkedin", "x" }, after.Channels.Select(c => c.Platform).OrderBy(p => p));
        var liAfter = after.Channels.Single(c => c.Platform == "linkedin");
        Assert.Equal("posted", liAfter.Status);
        Assert.Equal("2027-01-11T10:30", liAfter.When);
    }
}
