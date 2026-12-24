#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Xunit;

// Content Planner publishing, results and consent (script 61): the guardrails stop approval of a piece that names a
// partner without consent, shows patient details or promises; posts due by hand come up on the day; Facebook goes to
// Social → Compose and comes back as posted; results are typed for hand posts; Claude records an agreement only with its letter.
public class ContentOpsTests
{
    private static readonly DateTime Now = new(2027, 1, 11, 3, 0, 0, DateTimeKind.Utc);   // 08:30 in India

    private sealed class FakeCompose : ISocialComposeService
    {
        public SocialDraftSave? Last;
        public Guid DraftId = Guid.NewGuid();
        public Task<WorkResult<SocialDraftDto>> SaveAsync(SocialActor actor, Guid? draftId, SocialDraftSave request)
        { Last = request; return Task.FromResult(WorkResult<SocialDraftDto>.Success(new SocialDraftDto { DraftId = DraftId })); }
        public Task<WorkResult<SocialMediaRef>> UploadAsync(SocialActor actor, Stream content, string fileName, string mime, long size) => throw new NotSupportedException();
        public Task<(Stream Content, string Mime)?> MediaAsync(string key) => throw new NotSupportedException();
        public Task<WorkResult<List<SocialDraftDto>>> ListAsync(Guid accountId, string? status) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> GetAsync(Guid draftId) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> SubmitAsync(SocialActor actor, Guid draftId) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> ApproveAsync(SocialActor actor, Guid draftId) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> SendBackAsync(SocialActor actor, Guid draftId, string note) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> CancelAsync(SocialActor actor, Guid draftId) => throw new NotSupportedException();
        public Task<WorkResult<SocialDraftDto>> RetryAsync(SocialActor actor, Guid draftId) => throw new NotSupportedException();
        public Task<WorkResult<List<SocialCalendarItem>>> CalendarAsync(Guid accountId, DateTime from, DateTime to) => throw new NotSupportedException();
        public Task<List<SocialSlotDto>> SlotsAsync(Guid accountId) => throw new NotSupportedException();
        public Task<WorkResult<List<SocialSlotDto>>> SaveSlotsAsync(SocialActor actor, Guid accountId, List<SocialSlotDto> slots) => throw new NotSupportedException();
        public Task<List<SocialApprover>> ApproversAsync() => throw new NotSupportedException();
        public Task<int> PublishDueAsync(CancellationToken ct) => throw new NotSupportedException();
    }

    private static (CmsDbContext Db, ContentOpsService Ops, ContentPlannerService Planner, FakeCompose Compose) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var planner = new ContentPlannerService(db, () => Now);
        var compose = new FakeCompose();
        return (db, new ContentOpsService(db, compose, planner, () => Now), planner, compose);
    }

    private static readonly ContentActor Editor = new() { UserId = Guid.NewGuid(), CanEdit = true };
    private static readonly ContentOpsActor Ops = new() { UserId = Guid.NewGuid(), Name = "Md Tasquil Noori", CanEdit = true };
    private static readonly DateOnly Today = new(2027, 1, 11);

    private static ContentGuardrails.Consent C(string name, string status, string covers = "name", DateOnly? until = null) => new(name, new List<string>(), status, covers, until);

    [Fact]
    public void Guardrails_stop_names_without_consent_patient_details_and_promises()
    {
        var consents = new[] { C("Example City Hospital", "asked"), C("Example Diagnostics", "agreed", "name,logo", Today.AddDays(30)), C("Example Nursing Home", "agreed", "logo"), C("Old Partner", "agreed", "name", Today.AddDays(-1)) };
        Assert.True(ContentGuardrails.Check("Vita now runs in four hospitals in Bihar.", consents, Today).Ok);
        Assert.Contains("not given yet", ContentGuardrails.Check("Thank you, Example City Hospital!", consents, Today).Must.Single());
        Assert.True(ContentGuardrails.Check("Thank you, Example Diagnostics!", consents, Today).Ok);
        Assert.Contains("not to being named", ContentGuardrails.Check("Example Nursing Home went live.", consents, Today).Must.Single());
        Assert.Contains("until", ContentGuardrails.Check("With Old Partner.", consents, Today).Must.Single());
        Assert.Contains(ContentGuardrails.Check("Call 98765 43210", consents, Today).Must, m => m.Contains("phone"));
        Assert.Contains(ContentGuardrails.Check("UHID 4411 was admitted", consents, Today).Must, m => m.Contains("patient details"));
        Assert.Contains(ContentGuardrails.Check("The No. 1 hospital software, guaranteed.", consents, Today).Must, m => m.Contains("promises"));
        Assert.Contains(ContentGuardrails.Check("Reports are 40% faster now.", consents, Today).Should, s => s.Contains("measured"));
        Assert.Empty(ContentGuardrails.Check("In my opinion reports are 40% faster now.", consents, Today).Should);
        Assert.Contains(ContentGuardrails.Check("A Vita demo of admission.", consents, Today).Should, s => s.Contains("Test patient"));
        Assert.Empty(ContentGuardrails.Check("A Vita demo of admission (test patient).", consents, Today).Should);
    }

    [Fact]
    public async Task Approval_is_refused_while_a_check_fails_and_hand_posts_are_due_on_their_day()
    {
        var (db, ops, planner, _) = World();
        db.ContentConsents.Add(new ContentConsent { ConsentId = Guid.NewGuid(), Name = "Example City Hospital", Kind = "hospital", Covers = "name", Status = "asked", CreatedAt = Now, UpdatedAt = Now });
        await db.SaveChangesAsync();
        var bad = await planner.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "Year one", MainText = "Thank you, Example City Hospital.", Channels = new() { new() { Platform = "linkedin", When = "2027-01-11T10:30", Status = "approved" } },
        });
        Assert.False(bad.Ok);
        Assert.Contains("Not approved", bad.Message);

        var ok = await planner.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "Year one", MainText = "Four hospitals and one diagnostic centre.", Channels = new() { new() { Platform = "linkedin", When = "2027-01-11T10:30" }, new() { Platform = "x", When = "2027-01-12T10:30" } },
        });
        Assert.True(ok.Ok, ok.Message);
        var due = await ops.DueAsync(Today);
        var d = Assert.Single(due);
        Assert.Equal("linkedin", d.Platform);
        Assert.Equal("hand", d.Action);
        Assert.False(d.Overdue);
        Assert.Equal(2, (await ops.DueAsync(Today.AddDays(1))).Count);
        Assert.Empty((await ops.ChecksAsync(ok.Data!.ContentId)).Must);
    }

    [Fact]
    public async Task Facebook_goes_to_Compose_scheduled_at_its_time_and_comes_back_posted_with_its_results()
    {
        var (db, ops, planner, compose) = World();
        var account = Guid.NewGuid();
        db.BrandChannels.Add(new BrandChannel { Channel = "facebook", Brand = "nexeagle", ChannelRef = account.ToString(), UpdatedAt = Now });
        await db.SaveChangesAsync();
        var piece = (await planner.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "The year in 30 seconds", MainText = "A year of NexEagle.", Channels = new() { new() { Platform = "facebook", When = "2027-01-11T19:00", Mode = "direct" }, new() { Platform = "linkedin", When = "2027-01-11T10:30" } },
        })).Data!;
        var fb = piece.Channels.Single(c => c.Platform == "facebook");
        Assert.Equal("compose", (await ops.DueAsync(Today)).Single(x => x.Platform == "facebook").Action);
        Assert.False((await ops.ToComposeAsync(Ops, piece.Channels.Single(c => c.Platform == "linkedin").ChannelId)).Ok);

        var sent = await ops.ToComposeAsync(Ops, fb.ChannelId);
        Assert.True(sent.Ok, sent.Message);
        Assert.Equal(account, compose.Last!.AccountId);
        Assert.Equal("schedule", compose.Last.WhenMode);
        Assert.True(compose.Last.ToFacebook);
        Assert.Equal("A year of NexEagle.", compose.Last.FacebookCaption);
        Assert.Equal("review", sent.Data!.Channels.Single(c => c.Platform == "facebook").Status);
        Assert.DoesNotContain(await ops.DueAsync(Today), x => x.Platform == "facebook");

        db.SocialDrafts.Add(new SocialDraft { DraftId = compose.DraftId, AccountId = account, Title = "x", Status = "Published", PublishedAt = Now.AddHours(10), CreatedAt = Now, UpdatedAt = Now });
        db.SocialPosts.Add(new SocialPost { PostId = Guid.NewGuid(), AccountId = account, Channel = "facebook", MetaId = "1", DraftId = compose.DraftId, Permalink = "https://facebook.com/p/1", PublishedAt = Now.AddHours(10), Views = 900, Likes = 40, Comments = 5, CreatedAt = Now });
        await db.SaveChangesAsync();
        Assert.Equal(1, await ops.SyncComposeAsync());
        var after = (await planner.PieceAsync(piece.ContentId)).Data!.Channels.Single(c => c.Platform == "facebook");
        Assert.Equal("posted", after.Status);
        Assert.Equal("https://facebook.com/p/1", after.PostUrl);

        var results = await ops.ResultsAsync(2027, 1);
        var row = results.Posts.Single();
        Assert.Equal(900, row.Views);
        Assert.Equal("social", row.Source);
        Assert.False((await ops.SaveResultsAsync(Ops, fb.ChannelId, new ContentResultSave { Views = 1 })).Ok);
    }

    [Fact]
    public async Task Hand_posts_get_typed_results_counted_by_platform_with_drive_joins_and_the_consent_register_needs_a_letter_from_Claude()
    {
        var (db, ops, planner, _) = World();
        var piece = (await planner.SavePieceAsync(Editor, null, new PlannerPieceSave
        {
            Title = "Drive announcement", Pillar = "doctors", MainText = "Doctor Dekho free for life.", Channels = new() { new() { Platform = "linkedin", When = "2027-01-11T10:30" } },
        })).Data!;
        var li = piece.Channels.Single();
        Assert.False((await ops.SaveResultsAsync(Ops, li.ChannelId, new ContentResultSave { Views = 10 })).Ok);
        await planner.MarkPostedAsync(Editor, li.ChannelId, "https://www.linkedin.com/feed/update/example");
        var saved = await ops.SaveResultsAsync(Ops, li.ChannelId, new ContentResultSave { Views = 1200, Likes = 50, Comments = 8, DoctorComments = 3 });
        Assert.True(saved.Ok, saved.Message);
        db.DriveJoins.Add(new DriveJoin { JoinId = Guid.NewGuid(), Via = "whatsapp", Platform = "linkedin", JoinedAt = Now.AddHours(6) });
        await db.SaveChangesAsync();
        var r = await ops.ResultsAsync(2027, 1);
        var t = r.ByPlatform.Single(x => x.Key == "linkedin");
        Assert.Equal(1200, t.Views);
        Assert.Equal(58, t.Engagement);
        Assert.Equal(3, t.DoctorComments);
        Assert.Equal(1, t.Joined);
        Assert.Equal("doctors", r.ByPillar.Single().Key);
        Assert.Equal(0, r.Missing);

        var claude = new ContentOpsActor { Name = "Md Tasquil Noori", CanEdit = true, ViaClaude = true };
        Assert.False((await ops.SaveConsentAsync(claude, null, new ContentConsentSave { Name = "Example City Hospital", Kind = "hospital", Status = "agreed" })).Ok);
        var asked = await ops.SaveConsentAsync(claude, null, new ContentConsentSave { Name = "Example City Hospital", Kind = "hospital", Status = "asked" });
        Assert.True(asked.Ok, asked.Message);
        Assert.False(asked.Data!.MayName);
        var agreed = await ops.SaveConsentAsync(Ops, asked.Data.ConsentId, new ContentConsentSave { Name = "Example City Hospital", Kind = "hospital", Status = "agreed", Covers = new() { "name", "logo" }, Until = Today.AddYears(1) });
        Assert.True(agreed.Data!.MayName);
        Assert.False((await ops.SaveConsentAsync(Ops, null, new ContentConsentSave { Name = "Example City Hospital", Kind = "hospital", Status = "asked" })).Ok);
    }
}
