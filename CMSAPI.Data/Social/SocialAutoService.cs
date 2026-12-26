using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.WhatsApp;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Social;

/// <summary>
/// Facebook & Instagram enquiries and auto-replies. The rules are WaAuto (the same as WhatsApp) and the texts are
/// the ones the team writes in WhatsApp → Auto-replies. The worker calls RunAsync: each new message and comment is
/// read once, kept as an enquiry, marked for a person when needed, and answered with a set text only when the
/// switch is on and the rules allow it. Comments only ever get a private message, never a public reply.
/// </summary>
public class SocialAutoService : ISocialAutoService
{
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan India = TimeSpan.FromMinutes(330);
    /// <summary>A comment older than this when first seen is not answered automatically (the 3-hourly sync brings old ones).</summary>
    private static readonly TimeSpan FreshComment = TimeSpan.FromHours(2);
    private static readonly TimeSpan PrivateReplyLimit = TimeSpan.FromDays(7);

    private readonly CmsDbContext _db;
    private readonly IMetaSocial _meta;
    private readonly SocialKeys _keys;
    private readonly Func<DateTime> _now;

    public SocialAutoService(CmsDbContext db, IMetaSocial meta, SocialKeys keys) : this(db, meta, keys, () => DateTime.UtcNow) { }

    internal SocialAutoService(CmsDbContext db, IMetaSocial meta, SocialKeys keys, Func<DateTime> now)
    {
        _db = db;
        _meta = meta;
        _keys = keys;
        _now = now;
    }

    private DateTime TodayStart() { var n = _now() + India; return n.Date - India; }

    private async Task<WaAutoRulesRow> RulesAsync()
    {
        var row = await _db.WaAutoRules.FirstOrDefaultAsync(r => r.RulesId == 1);
        if (row != null) return row;
        row = new WaAutoRulesRow { RulesId = 1, UpdatedAt = _now() };
        _db.WaAutoRules.Add(row);
        await _db.SaveChangesAsync();
        return row;
    }

    private static WaAuto.Texts TextsOf(WaAutoRulesRow r, bool on) => new()
    {
        IsOn = on, Welcome = r.WelcomeText, Hours = r.HoursText, Address = r.AddressText, Booking = r.BookingText,
        Handover = r.HandoverText, Emergency = r.EmergencyText, FollowUp = r.FollowUpText,
        FollowUpAfterHours = r.FollowUpAfterHours, MaxPerDay = r.MaxPerDay,
    };

    private static string Who(SocialContact c) => c.Name ?? (c.Username != null ? "@" + c.Username : SocialShared.Channel(c.Channel) + " user");
    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    private static string? TypeOf(SocialMessage m)
    {
        if (!string.IsNullOrWhiteSpace(m.Text)) return "text";
        var first = SocialShared.Read<List<SocialAttachment>>(m.AttachmentsJson)?.FirstOrDefault();
        return first?.Type switch { "image" => "image", "audio" => "audio", "video" => "video", null => "text", _ => "document" };
    }

    // ── Enquiries ───────────────────────────────────────────────────────────

    public async Task<SocialEnquiryCounts> CountsAsync()
    {
        var since = _now().AddDays(-7);
        var forms = await FormLeadsToCallAsync(null, since);
        return new SocialEnquiryCounts
        {
            NeedsPerson = await _db.SocialContacts.AsNoTracking().CountAsync(c => c.NeedsPerson)
                          + await _db.SocialComments.AsNoTracking().CountAsync(c => c.NeedsPerson && c.Status == "Open" && !c.Deleted),
            Urgent = await _db.SocialContacts.AsNoTracking().CountAsync(c => c.NeedsPerson && c.NeedsPersonUrgent)
                     + await _db.SocialComments.AsNoTracking().CountAsync(c => c.NeedsPerson && c.NeedsPersonUrgent && c.Status == "Open" && !c.Deleted),
            ToCall = forms.Count,
            New = await _db.SocialContacts.AsNoTracking().CountAsync(c => c.Stage == "New"),
            Talking = await _db.SocialContacts.AsNoTracking().CountAsync(c => c.Stage == "Talking"),
        };
    }

    private async Task<List<SocialEnquiryDto>> FormLeadsToCallAsync(Guid? accountId, DateTime since)
    {
        var q = _db.SocialLeads.AsNoTracking().Where(l => l.Source == "form" && l.ReceivedAt >= since);
        if (accountId is { } a) q = q.Where(l => l.AccountId == a);
        var leads = await q.OrderByDescending(l => l.ReceivedAt).Take(200).ToListAsync();
        var ids = leads.Select(l => l.LeadId).ToList();
        var crm = await _db.CmsSalesLeads.AsNoTracking().Where(x => ids.Contains(x.LeadId) && !x.IsDeleted && x.Stage == LeadStages.Enquiry).ToListAsync();
        return leads.Where(l => crm.Any(c => c.LeadId == l.LeadId)).Select(l =>
        {
            var c = crm.First(x => x.LeadId == l.LeadId);
            return new SocialEnquiryDto
            {
                Kind = "form", Id = l.SocialLeadId, AccountId = l.AccountId, Channel = l.Platform ?? "facebook", Who = c.ContactName ?? "Someone",
                Phone = c.Mobile, Text = l.FormName ?? "Lead form", At = l.ReceivedAt, Stage = "New", NeedsPerson = true,
                Reason = "New lead from a form: call them.", LeadId = l.LeadId,
            };
        }).ToList();
    }

    public async Task<WorkResult<SocialEnquiriesDto>> EnquiriesAsync(SocialActor actor, Guid? accountId, string? view)
    {
        var v = (view ?? "person").ToLowerInvariant();
        var now = _now();
        var items = new List<SocialEnquiryDto>();

        if (v != "forms")
        {
            var dms = _db.SocialContacts.AsNoTracking().Where(c => c.Stage != null);
            if (accountId is { } a) dms = dms.Where(c => c.AccountId == a);
            dms = v switch
            {
                "person" => dms.Where(c => c.NeedsPerson),
                "new" => dms.Where(c => c.Stage == "New"),
                "talking" => dms.Where(c => c.Stage == "Talking"),
                "converted" => dms.Where(c => c.Stage == "Converted"),
                "closed" => dms.Where(c => c.Stage == "Closed"),
                _ => dms,
            };
            var list = await dms.OrderByDescending(c => c.LastMessageAt).Take(100).ToListAsync();
            var ids = list.Select(c => c.ContactId).ToList();
            var lastIn = (await _db.SocialMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.Direction == "In")
                    .Select(m => new { m.ContactId, m.Text, m.CreatedAt }).ToListAsync())
                .GroupBy(m => m.ContactId).ToDictionary(g => g.Key, g => g.OrderByDescending(m => m.CreatedAt).First().Text);
            items.AddRange(list.Select(c => new SocialEnquiryDto
            {
                Kind = "dm", Id = c.ContactId, AccountId = c.AccountId, Channel = c.Channel, Who = Who(c), Handle = c.Username != null ? "@" + c.Username : null,
                Text = lastIn.TryGetValue(c.ContactId, out var t) ? t ?? c.LastMessagePreview : c.LastMessagePreview, At = c.LastInboundAt ?? c.LastMessageAt ?? c.CreatedAt,
                Stage = c.Stage, NeedsPerson = c.NeedsPerson, Reason = c.NeedsPerson ? c.NeedsPersonReason : null, Urgent = c.NeedsPerson && c.NeedsPersonUrgent,
                WindowClosesAt = c.LastInboundAt is { } li && now - li < WaRules.ReplyWindow ? li + WaRules.ReplyWindow : null, LeadId = c.LeadId,
            }));
        }

        if (v is "person" or "all")
        {
            var comments = _db.SocialComments.AsNoTracking().Where(c => c.NeedsPerson && c.Status == "Open" && !c.Deleted && !c.FromUs);
            if (accountId is { } a) comments = comments.Where(c => c.AccountId == a);
            var list = await comments.OrderByDescending(c => c.CreatedAt).Take(100).ToListAsync();
            var posts = list.Select(c => c.PostMetaId).Distinct().ToList();
            var links = await _db.SocialPosts.AsNoTracking().Where(p => posts.Contains(p.MetaId)).Select(p => new { p.MetaId, p.Permalink }).ToListAsync();
            items.AddRange(list.Select(c => new SocialEnquiryDto
            {
                Kind = "comment", Id = c.CommentId, AccountId = c.AccountId, Channel = c.Channel, Who = c.AuthorName ?? "Someone",
                Handle = c.Channel == "instagram" && c.AuthorName != null ? "@" + c.AuthorName : null, Text = c.Text, At = c.CreatedAt,
                NeedsPerson = true, Reason = c.NeedsPersonReason, Urgent = c.NeedsPersonUrgent,
                PostPermalink = links.FirstOrDefault(p => p.MetaId == c.PostMetaId)?.Permalink,
            }));
        }

        if (v is "person" or "forms" or "all")
            items.AddRange(await FormLeadsToCallAsync(accountId, now.AddDays(-7)));

        items = v is "person" or "forms"
            ? items.OrderByDescending(i => i.Urgent).ThenByDescending(i => i.At).ToList()
            : items.OrderByDescending(i => i.At).ToList();

        var rules = await _db.WaAutoRules.AsNoTracking().FirstOrDefaultAsync(r => r.RulesId == 1);
        var texts = rules == null ? new WaAuto.Texts() : TextsOf(rules, rules.SocialIsOn);
        return WorkResult<SocialEnquiriesDto>.Success(new SocialEnquiriesDto
        {
            Counts = await CountsAsync(), Items = items.Take(150).ToList(), AutoOn = rules?.SocialIsOn == true, CommentRepliesOn = rules?.CommentRepliesOn == true,
            Ready = WaAuto.SendableKinds.Where(k => texts.For(k) != null).ToList(),
        });
    }

    private const string NoReply = "Changing this needs \"Reply to comments and messages\".";

    public async Task<WorkResult<SocialConversationDto>> SetStageAsync(SocialActor actor, Guid contactId, string stage)
    {
        if (!actor.CanReply) return WorkResult<SocialConversationDto>.Fail(403, NoReply);
        var s = WaAuto.Stages.FirstOrDefault(x => string.Equals(x, stage?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (s == null) return WorkResult<SocialConversationDto>.Fail(400, "The stage is New, Talking, Converted or Closed.");
        var c = await _db.SocialContacts.FirstOrDefaultAsync(x => x.ContactId == contactId);
        if (c == null) return WorkResult<SocialConversationDto>.Fail(404, "This conversation does not exist.");
        if (c.Stage != s) { c.Stage = s; c.StageAt = _now(); }
        if (s is "Converted" or "Closed") c.NeedsPerson = c.NeedsPersonUrgent = false;
        await _db.SaveChangesAsync();
        var names = await WaShared.NamesAsync(_db, new[] { c.AssignedUserId });
        return WorkResult<SocialConversationDto>.Success(SocialInboxService.Conversation(c, names, _now()));
    }

    public async Task<WorkResult<bool>> HandledAsync(SocialActor actor, string kind, Guid id)
    {
        if (!actor.CanReply) return WorkResult<bool>.Fail(403, NoReply);
        if (kind == "dm")
        {
            var c = await _db.SocialContacts.FirstOrDefaultAsync(x => x.ContactId == id);
            if (c == null) return WorkResult<bool>.Fail(404, "This conversation does not exist.");
            c.NeedsPerson = c.NeedsPersonUrgent = false;
        }
        else if (kind == "comment")
        {
            var c = await _db.SocialComments.FirstOrDefaultAsync(x => x.CommentId == id);
            if (c == null) return WorkResult<bool>.Fail(404, "This comment does not exist.");
            c.NeedsPerson = c.NeedsPersonUrgent = false;
            c.Status = "Done";
        }
        else return WorkResult<bool>.Fail(400, "Mark a message thread or a comment.");
        await _db.SaveChangesAsync();
        return WorkResult<bool>.Success(true);
    }

    public async Task<WorkResult<SocialMessageDto>> SendSetAnswerAsync(SocialActor actor, Guid contactId, string kind)
    {
        if (!actor.CanReply) return WorkResult<SocialMessageDto>.Fail(403, NoReply);
        var k = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (!WaAuto.SendableKinds.Contains(k)) return WorkResult<SocialMessageDto>.Fail(400, "Choose welcome, hours, address, booking or followup.");
        var rules = await RulesAsync();
        var text = TextsOf(rules, true).For(k);
        if (text == null) return WorkResult<SocialMessageDto>.Fail(409, $"No text is written for {WaAuto.KindName(k)} yet: add it in WhatsApp → Auto-replies.");
        var c = await _db.SocialContacts.FirstOrDefaultAsync(x => x.ContactId == contactId);
        if (c == null) return WorkResult<SocialMessageDto>.Fail(404, "This conversation does not exist.");
        var now = _now();
        if (c.LastInboundAt is not { } li || now - li >= WaRules.ReplyWindow)
            return WorkResult<SocialMessageDto>.Fail(409, "More than 24 hours since they last wrote: write to them yourself from the inbox.");
        var loaded = await _keys.LoadAsync(c.AccountId);
        if (loaded is not { } keys) return WorkResult<SocialMessageDto>.Fail(503, "This account is not connected (Facebook & Instagram → Setup).");
        var m = new SocialMessage { MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = "Out", Text = text, Status = "sent", SentByUserId = actor.UserId, CreatedAt = now };
        try { m.MetaId = await _meta.SendMessageAsync(keys.Creds, c.Channel, c.ExternalId, text, false); }
        catch (MetaSocialException ex) { return WorkResult<SocialMessageDto>.Fail(502, ex.Message); }
        _db.SocialMessages.Add(m);
        c.LastMessageAt = now;
        c.LastMessagePreview = SocialShared.Preview(text, 200);
        c.AssignedUserId ??= actor.UserId;
        if (c.Stage is null or "New") { c.Stage = "Talking"; c.StageAt = now; }
        if (k == "followup") c.FollowUpSentAt = now;
        _db.SocialAutoLogs.Add(new SocialAutoLog
        {
            LogId = Guid.NewGuid(), AccountId = c.AccountId, Channel = c.Channel, ContactId = c.ContactId, Who = Who(c), Intent = k, Action = "Replied",
            Reason = $"Sent by {actor.Name}", ReplyText = Cut(text, 2000), Kinds = k, CreatedAt = now,
        });
        await _db.SaveChangesAsync();
        var names = await WaShared.NamesAsync(_db, new Guid?[] { actor.UserId });
        return WorkResult<SocialMessageDto>.Success(new SocialMessageDto
        {
            MessageId = m.MessageId, Direction = "Out", Text = text, Status = m.Status, CreatedAt = now, SentBy = names.GetValueOrDefault(actor.UserId),
        });
    }

    public async Task<WorkResult<SocialAutoSwitch>> SwitchAsync(SocialActor actor, bool canSwitch, SocialAutoSwitch request)
    {
        if (!canSwitch) return WorkResult<SocialAutoSwitch>.Fail(403, "Switching the auto-replies needs \"Connect Meta\" or \"Change WhatsApp settings\".");
        var row = await RulesAsync();
        var now = _now();
        if (request.AutoOn && !row.SocialIsOn) row.SocialOnSince = now;
        if (!request.AutoOn) row.SocialOnSince = null;
        row.SocialIsOn = request.AutoOn;
        row.CommentRepliesOn = request.CommentRepliesOn;
        row.UpdatedByUserId = actor.UserId;
        row.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<SocialAutoSwitch>.Success(new SocialAutoSwitch { AutoOn = row.SocialIsOn, CommentRepliesOn = row.CommentRepliesOn });
    }

    public async Task<WorkResult<List<SocialAutoLogDto>>> LogAsync(Guid? contactId, int take)
    {
        var q = _db.SocialAutoLogs.AsNoTracking().AsQueryable();
        if (contactId is { } id) q = q.Where(l => l.ContactId == id);
        var rows = await q.OrderByDescending(l => l.CreatedAt).Take(Math.Clamp(take, 1, 200)).ToListAsync();
        return WorkResult<List<SocialAutoLogDto>>.Success(rows.Select(l => new SocialAutoLogDto
        {
            LogId = l.LogId, Channel = l.Channel, ContactId = l.ContactId, CommentId = l.CommentId, Who = l.Who ?? "Someone", Intent = l.Intent,
            Action = l.Action, Reason = l.Reason, ReplyText = l.ReplyText, CreatedAt = l.CreatedAt,
        }).ToList());
    }

    // ── The run ─────────────────────────────────────────────────────────────

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var rules = await RulesAsync();
        var texts = TextsOf(rules, rules.SocialIsOn);
        var now = _now();
        var handled = 0;

        var pending = await _db.SocialMessages.Where(m => m.Direction == "In" && m.AutoCheckedAt == null).OrderBy(m => m.CreatedAt).Take(200).ToListAsync(ct);
        foreach (var group in pending.GroupBy(m => m.ContactId))
        {
            if (ct.IsCancellationRequested) break;
            var messages = group.OrderBy(m => m.CreatedAt).ToList();
            if (now - messages[^1].CreatedAt < Settle && now - messages[0].CreatedAt < TimeSpan.FromMinutes(1)) continue;
            await MessagesAsync(group.Key, messages, texts, now, ct);
            handled += messages.Count;
        }

        var comments = await _db.SocialComments.Where(c => c.AutoCheckedAt == null).OrderBy(c => c.CreatedAt).Take(200).ToListAsync(ct);
        foreach (var c in comments)
        {
            if (ct.IsCancellationRequested) break;
            await CommentAsync(c, texts, rules.CommentRepliesOn, now, ct);
            handled++;
        }

        if (rules.SocialIsOn) handled += await FollowUpsAsync(texts, now, ct);
        return handled;
    }

    private async Task MessagesAsync(Guid contactId, List<SocialMessage> messages, WaAuto.Texts texts, DateTime now, CancellationToken ct)
    {
        foreach (var m in messages) m.AutoCheckedAt = now;
        await _db.SaveChangesAsync(ct);
        var c = await _db.SocialContacts.FirstOrDefaultAsync(x => x.ContactId == contactId, ct);
        if (c == null) return;
        if (c.Stage is null or "Closed") { c.Stage = "New"; c.StageAt = now; }

        var reading = WaAuto.Merge(messages.Select(m => WaAuto.Read(TypeOf(m), m.Text)));
        var first = messages[0].CreatedAt;
        var earlier = await _db.SocialMessages.AsNoTracking().AnyAsync(m => m.ContactId == contactId && m.CreatedAt < first && m.CreatedAt >= first - WaAuto.NewAgain, ct);
        var today = TodayStart();
        var autoToday = await _db.SocialMessages.AsNoTracking().CountAsync(m => m.ContactId == contactId && m.IsAuto && m.CreatedAt >= today, ct);
        // Anything we sent that the auto-replies did not (from the CMS inbox or Meta Business Suite) means a person is talking.
        var personTalking = await _db.SocialMessages.AsNoTracking()
            .AnyAsync(m => m.ContactId == contactId && m.Direction == "Out" && !m.IsAuto && m.CreatedAt >= now - WaAuto.PersonTalking, ct);
        var recent = (await _db.SocialAutoLogs.AsNoTracking()
                .Where(l => l.ContactId == contactId && l.Kinds != null && l.CreatedAt >= now - WaAuto.NoRepeat && l.Action != "Skipped")
                .Select(l => l.Kinds!).ToListAsync(ct))
            .SelectMany(k => k.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToHashSet();

        var d = WaAuto.Decide(reading, texts, new WaAuto.Situation
        {
            IsNew = !earlier,
            WindowOpen = c.LastInboundAt is { } li && now - li < WaRules.ReplyWindow,
            PersonTalking = personTalking,
            TooOld = now - messages[^1].CreatedAt > WaAuto.TooLate,
            AutoSentToday = autoToday,
            SentRecently = recent,
        });

        if (d.NeedsPerson) MarkPerson(c, d.Reason, d.Urgent, now);
        var action = d.Action;
        var reason = d.Reason;
        string? sent = null;
        if (d.Reply != null)
        {
            var (ok, error) = await SendAsync(c, d.Reply, now, ct);
            if (ok) sent = d.Reply;
            else
            {
                reason = (reason == null ? string.Empty : reason + " ") + "Not sent: " + error;
                MarkPerson(c, "The automatic reply could not be sent: " + error, false, now);
                if (action == "Replied") action = "Skipped";
            }
        }
        if (action != "None")
            _db.SocialAutoLogs.Add(new SocialAutoLog
            {
                LogId = Guid.NewGuid(), AccountId = c.AccountId, Channel = c.Channel, ContactId = c.ContactId, Who = Who(c),
                Intent = reading.Intent == "ask" ? string.Join("+", reading.Asks) : reading.Intent, Action = action,
                Reason = reason == null ? null : Cut(reason, 300), ReplyText = sent == null ? null : Cut(sent, 2000),
                Kinds = sent != null && d.Kinds.Count > 0 ? string.Join(",", d.Kinds) : null, CreatedAt = now,
            });
        await _db.SaveChangesAsync(ct);
    }

    private static void MarkPerson(SocialContact c, string? reason, bool urgent, DateTime now)
    {
        if (!c.NeedsPerson) c.NeedsPersonAt = now;
        c.NeedsPerson = true;
        c.NeedsPersonUrgent = c.NeedsPersonUrgent || urgent;
        c.NeedsPersonReason = Cut(reason ?? "Needs a person", 200);
    }

    private async Task<(bool Ok, string? Error)> SendAsync(SocialContact c, string text, DateTime now, CancellationToken ct)
    {
        var loaded = await _keys.LoadAsync(c.AccountId);
        if (loaded is not { } keys) return (false, "the account is not connected here.");
        var m = new SocialMessage { MessageId = Guid.NewGuid(), ContactId = c.ContactId, Direction = "Out", Text = text, Status = "sent", IsAuto = true, CreatedAt = now };
        try { m.MetaId = await _meta.SendMessageAsync(keys.Creds, c.Channel, c.ExternalId, text, false, ct); }
        catch (MetaSocialException ex) { return (false, ex.Message); }
        _db.SocialMessages.Add(m);
        c.LastMessageAt = now;
        c.LastMessagePreview = SocialShared.Preview(text, 200);
        return (true, null);
    }

    private async Task CommentAsync(SocialComment c, WaAuto.Texts texts, bool repliesOn, DateTime now, CancellationToken ct)
    {
        c.AutoCheckedAt = now;
        if (c.FromUs || c.Deleted || now - c.CreatedAt >= PrivateReplyLimit || string.IsNullOrWhiteSpace(c.Text))
        {
            await _db.SaveChangesAsync(ct);
            return;
        }
        var reading = WaAuto.Read("text", c.Text);
        var d = WaAuto.DecideComment(reading, texts, repliesOn, c.PrivateReplyAt == null, now - c.CreatedAt < FreshComment);
        if (d.NeedsPerson)
        {
            c.NeedsPerson = true;
            c.NeedsPersonUrgent = c.NeedsPersonUrgent || d.Urgent;
            c.NeedsPersonReason = Cut(d.Reason ?? "Needs a person", 200);
        }
        var action = d.Action;
        var reason = d.Reason;
        string? sent = null;
        if (d.Reply != null)
        {
            var loaded = await _keys.LoadAsync(c.AccountId);
            try
            {
                if (loaded is not { } keys) throw new MetaSocialException("the account is not connected here.");
                await _meta.PrivateReplyAsync(keys.Creds, c.MetaId, d.Reply, ct);
                c.PrivateReplyAt = now;
                sent = d.Reply;
                if (!d.NeedsPerson) c.Status = "Done";
            }
            catch (MetaSocialException ex)
            {
                reason = (reason == null ? string.Empty : reason + " ") + "Not sent: " + ex.Message;
                c.NeedsPerson = true;
                c.NeedsPersonReason = Cut("The private reply could not be sent: " + ex.Message, 200);
                if (action == "Replied") action = "Skipped";
            }
        }
        if (action != "None")
            _db.SocialAutoLogs.Add(new SocialAutoLog
            {
                LogId = Guid.NewGuid(), AccountId = c.AccountId, Channel = c.Channel, CommentId = c.CommentId, Who = c.AuthorName ?? "Someone",
                Intent = reading.Intent == "ask" ? string.Join("+", reading.Asks) : reading.Intent, Action = action,
                Reason = reason == null ? null : Cut(reason, 300), ReplyText = sent == null ? null : Cut(sent, 2000),
                Kinds = sent != null && d.Kinds.Count > 0 ? string.Join(",", d.Kinds) : null, CreatedAt = now,
            });
        await _db.SaveChangesAsync(ct);
    }

    private async Task<int> FollowUpsAsync(WaAuto.Texts texts, DateTime now, CancellationToken ct)
    {
        if (texts.For("followup") == null) return 0;
        var since = now - WaRules.ReplyWindow;
        var candidates = await _db.SocialContacts
            .Where(c => (c.Stage == "New" || c.Stage == "Talking") && !c.NeedsPerson && c.LastInboundAt != null && c.LastInboundAt >= since
                        && (c.FollowUpSentAt == null || c.FollowUpSentAt < c.LastInboundAt))
            .Take(50).ToListAsync(ct);
        var today = TodayStart();
        var sent = 0;
        foreach (var c in candidates)
        {
            var lastOut = await _db.SocialMessages.AsNoTracking().Where(m => m.ContactId == c.ContactId && m.Direction == "Out")
                .OrderByDescending(m => m.CreatedAt).Select(m => (DateTime?)m.CreatedAt).FirstOrDefaultAsync(ct);
            if (!WaAuto.FollowUpDue(texts, c.Stage, c.NeedsPerson, false, c.LastInboundAt, lastOut, c.FollowUpSentAt, now)) continue;
            if (await _db.SocialMessages.AsNoTracking().CountAsync(m => m.ContactId == c.ContactId && m.IsAuto && m.CreatedAt >= today, ct) >= Math.Max(1, texts.MaxPerDay)) continue;
            if (await _db.SocialMessages.AsNoTracking().AnyAsync(m => m.ContactId == c.ContactId && m.Direction == "In" && m.AutoCheckedAt == null, ct)) continue;
            var text = texts.For("followup")!;
            c.FollowUpSentAt = now;
            var (ok, error) = await SendAsync(c, text, now, ct);
            _db.SocialAutoLogs.Add(new SocialAutoLog
            {
                LogId = Guid.NewGuid(), AccountId = c.AccountId, Channel = c.Channel, ContactId = c.ContactId, Who = Who(c), Intent = "followup",
                Action = ok ? "FollowedUp" : "Skipped", Reason = ok ? $"No reply for {texts.FollowUpAfterHours} hours after the last message." : "Not sent: " + error,
                ReplyText = ok ? Cut(text, 2000) : null, Kinds = ok ? "followup" : null, CreatedAt = now,
            });
            await _db.SaveChangesAsync(ct);
            if (ok) sent++;
        }
        return sent;
    }
}
