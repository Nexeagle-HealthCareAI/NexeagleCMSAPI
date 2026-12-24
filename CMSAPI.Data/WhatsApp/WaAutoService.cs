using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.WhatsApp;

/// <summary>
/// Enquiries and auto-replies. See IWaAutoService; the rules themselves are WaAuto (no database).
/// The worker calls RunAsync every few seconds: it reads each new incoming message once, keeps the enquiry's stage,
/// marks chats that need a person, and sends the team's set texts when the rules say so. Everything is logged.
/// </summary>
public class WaAutoService : IWaAutoService
{
    /// <summary>Messages sent in a burst are answered once, after the person pauses this long.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan India = TimeSpan.FromMinutes(330);

    private readonly CmsDbContext _db;
    private readonly IWaMeta _meta;
    private readonly Func<DateTime> _now;

    public WaAutoService(CmsDbContext db, IWaMeta meta) : this(db, meta, () => DateTime.UtcNow) { }

    internal WaAutoService(CmsDbContext db, IWaMeta meta, Func<DateTime> now)
    {
        _db = db;
        _meta = meta;
        _now = now;
    }

    private DateTime TodayStart() { var n = _now() + India; return n.Date - India; }
    private DateTime MonthStart() { var n = _now() + India; return new DateTime(n.Year, n.Month, 1, 0, 0, 0, DateTimeKind.Utc) - India; }

    private async Task<WaAutoRulesRow> RowAsync()
    {
        var row = await _db.WaAutoRules.FirstOrDefaultAsync(r => r.RulesId == 1);
        if (row != null) return row;
        row = new WaAutoRulesRow { RulesId = 1, UpdatedAt = _now() };
        _db.WaAutoRules.Add(row);
        await _db.SaveChangesAsync();
        return row;
    }

    private static WaAuto.Texts TextsOf(WaAutoRulesRow r) => new()
    {
        IsOn = r.IsOn, Welcome = r.WelcomeText, Hours = r.HoursText, Address = r.AddressText, Booking = r.BookingText,
        Handover = r.HandoverText, Emergency = r.EmergencyText, FollowUp = r.FollowUpText, Drive = r.DriveText,
        FollowUpAfterHours = r.FollowUpAfterHours, MaxPerDay = r.MaxPerDay,
    };

    // ── Rules ───────────────────────────────────────────────────────────────

    public async Task<WorkResult<WaAutoRulesDto>> RulesAsync(WaActor actor)
    {
        var row = await RowAsync();
        return WorkResult<WaAutoRulesDto>.Success(await DtoAsync(row, actor));
    }

    private async Task<WaAutoRulesDto> DtoAsync(WaAutoRulesRow r, WaActor actor)
    {
        var today = TodayStart();
        var actions = await _db.WaAutoLogs.AsNoTracking().Where(l => l.CreatedAt >= today).Select(l => l.Action).ToListAsync();
        var names = await WaShared.NamesAsync(_db, new[] { r.UpdatedByUserId });
        var texts = TextsOf(r);
        return new WaAutoRulesDto
        {
            IsOn = r.IsOn, OnSince = r.OnSince, WelcomeText = r.WelcomeText, HoursText = r.HoursText, AddressText = r.AddressText,
            BookingText = r.BookingText, HandoverText = r.HandoverText, EmergencyText = r.EmergencyText, FollowUpText = r.FollowUpText, DriveText = r.DriveText,
            FollowUpAfterHours = r.FollowUpAfterHours, MaxPerDay = r.MaxPerDay,
            UpdatedBy = r.UpdatedByUserId is { } u && names.TryGetValue(u, out var n) ? n : null, UpdatedAt = r.UpdatedAt,
            RepliedToday = actions.Count(a => a == "Replied"),
            HandedOverToday = actions.Count(a => a == "HandedOver"),
            FollowedUpToday = actions.Count(a => a == "FollowedUp"),
            Ready = WaAuto.SendableKinds.Where(k => texts.For(k) != null).ToList(),
            CanEdit = actor.CanSettings,
        };
    }

    public async Task<WorkResult<WaAutoRulesDto>> SaveRulesAsync(WaActor actor, WaAutoRulesSave request)
    {
        if (!actor.CanSettings) return WorkResult<WaAutoRulesDto>.Fail(403, "Only people with \"Change WhatsApp settings\" can change the auto-replies.");
        foreach (var (kind, text) in new[]
                 {
                     ("welcome", request.WelcomeText), ("hours", request.HoursText), ("address", request.AddressText), ("booking", request.BookingText),
                     ("handover", request.HandoverText), ("emergency", request.EmergencyText), ("followup", request.FollowUpText),
                     ("drive", request.DriveText),
                 })
        {
            var problem = WaAuto.CheckText(kind, text);
            if (problem != null) return WorkResult<WaAutoRulesDto>.Fail(400, problem);
        }
        static string? Clean(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        var row = await RowAsync();
        var now = _now();
        if (request.IsOn && !row.IsOn) row.OnSince = now;
        if (!request.IsOn) row.OnSince = null;
        row.IsOn = request.IsOn;
        row.WelcomeText = Clean(request.WelcomeText);
        row.HoursText = Clean(request.HoursText);
        row.AddressText = Clean(request.AddressText);
        row.BookingText = Clean(request.BookingText);
        row.HandoverText = Clean(request.HandoverText);
        row.EmergencyText = Clean(request.EmergencyText);
        row.FollowUpText = Clean(request.FollowUpText);
        if (request.DriveText != null) row.DriveText = Clean(request.DriveText);
        if (request.FollowUpAfterHours is { } h) row.FollowUpAfterHours = Math.Clamp(h, 1, 20);
        if (request.MaxPerDay is { } m) row.MaxPerDay = Math.Clamp(m, 1, 10);
        row.UpdatedByUserId = actor.UserId;
        row.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<WaAutoRulesDto>.Success(await DtoAsync(row, actor));
    }

    public async Task<WorkResult<List<WaAutoLogDto>>> LogAsync(WaActor actor, Guid? contactId, int take)
    {
        var q = _db.WaAutoLogs.AsNoTracking().AsQueryable();
        if (contactId is { } id) q = q.Where(l => l.ContactId == id);
        var rows = await q.OrderByDescending(l => l.CreatedAt).Take(Math.Clamp(take, 1, 200)).ToListAsync();
        var ids = rows.Select(r => r.ContactId).Distinct().ToList();
        var who = await _db.WaContacts.AsNoTracking().Where(c => ids.Contains(c.ContactId))
            .Select(c => new { c.ContactId, c.Name, c.ProfileName, c.Phone }).ToListAsync();
        var names = who.ToDictionary(c => c.ContactId, c => c.Name ?? c.ProfileName ?? WaRules.Display(c.Phone));
        return WorkResult<List<WaAutoLogDto>>.Success(rows.Select(l => new WaAutoLogDto
        {
            LogId = l.LogId, ContactId = l.ContactId, Who = names.TryGetValue(l.ContactId, out var n) ? n : "Someone",
            Intent = l.Intent, Action = l.Action, Reason = l.Reason, ReplyText = l.ReplyText, CreatedAt = l.CreatedAt,
        }).ToList());
    }

    // ── Enquiries ───────────────────────────────────────────────────────────

    public async Task<WaEnquiryCounts> CountsAsync()
    {
        var month = MonthStart();
        var q = _db.WaContacts.AsNoTracking();
        return new WaEnquiryCounts
        {
            NeedsPerson = await q.CountAsync(c => c.NeedsPerson),
            Urgent = await q.CountAsync(c => c.NeedsPerson && c.NeedsPersonUrgent),
            New = await q.CountAsync(c => c.Stage == "New"),
            Talking = await q.CountAsync(c => c.Stage == "Talking"),
            Converted = await q.CountAsync(c => c.Stage == "Converted" && c.StageAt >= month),
        };
    }

    public async Task<WorkResult<WaEnquiriesDto>> EnquiriesAsync(WaActor actor, string? view, string? search)
    {
        var q = _db.WaContacts.AsNoTracking().Where(c => c.Stage != null);
        var v = (view ?? "person").ToLowerInvariant();
        q = v switch
        {
            "person" => q.Where(c => c.NeedsPerson),
            "new" => q.Where(c => c.Stage == "New"),
            "talking" => q.Where(c => c.Stage == "Talking"),
            "converted" => q.Where(c => c.Stage == "Converted"),
            "closed" => q.Where(c => c.Stage == "Closed"),
            _ => q,
        };
        if (!string.IsNullOrWhiteSpace(search))
        {
            var s = search.Trim();
            var digits = new string(s.Where(char.IsDigit).ToArray());
            q = q.Where(c => (c.Name != null && c.Name.Contains(s)) || (c.ProfileName != null && c.ProfileName.Contains(s))
                             || (digits.Length >= 3 && c.Phone.Contains(digits)));
        }
        q = v == "person"
            ? q.OrderByDescending(c => c.NeedsPersonUrgent).ThenBy(c => c.NeedsPersonAt)
            : q.OrderByDescending(c => c.LastMessageAt);
        var list = await q.Take(100).ToListAsync();

        var ids = list.Select(c => c.ContactId).ToList();
        var since = _now().AddDays(-30);
        var lastIn = await _db.WaMessages.AsNoTracking()
            .Where(m => ids.Contains(m.ContactId) && m.Direction == "In" && m.Type != "reaction" && m.CreatedAt >= since)
            .GroupBy(m => m.ContactId)
            .Select(g => g.OrderByDescending(m => m.CreatedAt).Select(m => new { m.ContactId, m.Type, m.Body }).First())
            .ToListAsync();
        var lastText = lastIn.ToDictionary(x => x.ContactId, x => WaRules.Preview(x.Type, x.Body));
        var names = await WaShared.NamesAsync(_db, list.Select(c => c.AssignedUserId));
        var now = _now();
        var items = list.Select(c =>
        {
            var chat = WaShared.Chat(c, names, now);
            return new WaEnquiryDto
            {
                ContactId = chat.ContactId, Phone = chat.Phone, DisplayPhone = chat.DisplayPhone, Name = chat.Name, ProfileName = chat.ProfileName,
                Source = chat.Source, OptIn = chat.OptIn, Tags = chat.Tags, LastMessageAt = chat.LastMessageAt, LastMessagePreview = chat.LastMessagePreview,
                UnreadCount = chat.UnreadCount, ChatStatus = chat.ChatStatus, AssignedUserId = chat.AssignedUserId, AssignedName = chat.AssignedName,
                WindowClosesAt = chat.WindowClosesAt, Stage = chat.Stage, NeedsPerson = chat.NeedsPerson, NeedsPersonReason = chat.NeedsPersonReason,
                NeedsPersonUrgent = chat.NeedsPersonUrgent, StageAt = c.StageAt, NeedsPersonAt = c.NeedsPerson ? c.NeedsPersonAt : null,
                LastInboundAt = c.LastInboundAt, LastInboundText = lastText.TryGetValue(c.ContactId, out var t) ? t : null,
            };
        }).ToList();
        var rules = await _db.WaAutoRules.AsNoTracking().FirstOrDefaultAsync(r => r.RulesId == 1);
        return WorkResult<WaEnquiriesDto>.Success(new WaEnquiriesDto { Counts = await CountsAsync(), Items = items, AutoOn = rules?.IsOn == true });
    }

    private static WorkResult<T> NoReply<T>() => WorkResult<T>.Fail(403, "You can read chats but not change them. Ask an administrator for \"Reply to WhatsApp chats\".");

    public async Task<WorkResult<WaChatDto>> SetStageAsync(WaActor actor, Guid contactId, string stage)
    {
        if (!actor.CanReply) return NoReply<WaChatDto>();
        var s = WaAuto.Stages.FirstOrDefault(x => string.Equals(x, stage?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (s == null) return WorkResult<WaChatDto>.Fail(400, "The stage is New, Talking, Converted or Closed.");
        var contact = await _db.WaContacts.FirstOrDefaultAsync(c => c.ContactId == contactId);
        if (contact == null) return WorkResult<WaChatDto>.Fail(404, "This chat does not exist.");
        if (contact.Stage != s)
        {
            contact.Stage = s;
            contact.StageAt = _now();
        }
        if (s is "Converted" or "Closed") contact.NeedsPerson = contact.NeedsPersonUrgent = false;
        contact.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return await ChatAsync(contact);
    }

    public async Task<WorkResult<WaChatDto>> HandledAsync(WaActor actor, Guid contactId)
    {
        if (!actor.CanReply) return NoReply<WaChatDto>();
        var contact = await _db.WaContacts.FirstOrDefaultAsync(c => c.ContactId == contactId);
        if (contact == null) return WorkResult<WaChatDto>.Fail(404, "This chat does not exist.");
        contact.NeedsPerson = contact.NeedsPersonUrgent = false;
        contact.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return await ChatAsync(contact);
    }

    private async Task<WorkResult<WaChatDto>> ChatAsync(WaContact contact)
    {
        var names = await WaShared.NamesAsync(_db, new[] { contact.AssignedUserId });
        return WorkResult<WaChatDto>.Success(WaShared.Chat(contact, names, _now()));
    }

    public async Task<WorkResult<WaMessageDto>> SendSetAnswerAsync(WaActor actor, Guid contactId, string kind)
    {
        if (!actor.CanReply) return NoReply<WaMessageDto>();
        var k = (kind ?? string.Empty).Trim().ToLowerInvariant();
        if (!WaAuto.SendableKinds.Contains(k)) return WorkResult<WaMessageDto>.Fail(400, "Choose welcome, hours, address, booking or followup.");
        var rules = await RowAsync();
        var text = TextsOf(rules).For(k);
        if (text == null) return WorkResult<WaMessageDto>.Fail(409, $"No text is written for {WaAuto.KindName(k)} yet: add it in WhatsApp → Auto-replies.");
        var contact = await _db.WaContacts.FirstOrDefaultAsync(c => c.ContactId == contactId);
        if (contact == null) return WorkResult<WaMessageDto>.Fail(404, "This chat does not exist.");
        var now = _now();
        if (!WaRules.WindowOpen(contact.LastInboundAt, now))
            return WorkResult<WaMessageDto>.Fail(409, "More than 24 hours since they last wrote: WhatsApp only allows a template now.");
        if (!_meta.IsConfigured) return WorkResult<WaMessageDto>.Fail(503, "The WhatsApp marketing number is not connected on this environment yet.");

        var row = new WaMessage { MessageId = Guid.NewGuid(), Type = "text", Body = text, SentByUserId = actor.UserId, CreatedAt = now };
        await WaSender.SendAsync(_db, _meta, contact, row, TextPayload(text));
        if (row.Status != "failed")
        {
            if (contact.AssignedUserId == null && actor.UserId != null) contact.AssignedUserId = actor.UserId;
            if (contact.Stage is null or "New") { contact.Stage = "Talking"; contact.StageAt = now; }
            if (k == "followup") contact.FollowUpSentAt = now;
        }
        _db.WaAutoLogs.Add(new WaAutoLog
        {
            LogId = Guid.NewGuid(), ContactId = contact.ContactId, Intent = k, Action = row.Status == "failed" ? "Skipped" : "Replied",
            Reason = row.Status == "failed" ? "Not sent: " + row.ErrorText : $"Sent by {actor.Name}", ReplyMessageId = row.MessageId,
            ReplyText = Cut(text, 2000), Kinds = k, CreatedAt = now,
        });
        await _db.SaveChangesAsync();
        var names = await WaShared.NamesAsync(_db, new[] { row.SentByUserId });
        return row.Status == "failed"
            ? WorkResult<WaMessageDto>.Fail(502, row.ErrorText ?? "WhatsApp could not send this.")
            : WorkResult<WaMessageDto>.Success(WaShared.Message(row, names));
    }

    private static JsonObject TextPayload(string text) => new()
    {
        ["type"] = "text",
        ["text"] = new JsonObject { ["body"] = text, ["preview_url"] = text.Contains("https://") },
    };

    private static string Cut(string s, int max) => s.Length <= max ? s : s[..max];

    // ── The run ─────────────────────────────────────────────────────────────

    public async Task<int> RunAsync(CancellationToken ct)
    {
        var handled = 0;
        var rules = await RowAsync();
        var texts = TextsOf(rules);
        var now = _now();

        var pending = await _db.WaMessages.Where(m => m.Direction == "In" && m.AutoCheckedAt == null)
            .OrderBy(m => m.CreatedAt).Take(200).ToListAsync(ct);
        foreach (var group in pending.GroupBy(m => m.ContactId))
        {
            if (ct.IsCancellationRequested) break;
            var messages = group.OrderBy(m => m.CreatedAt).ToList();
            // Wait for a burst to finish, unless it has waited long enough already.
            if (now - messages[^1].CreatedAt < Settle && now - messages[0].CreatedAt < TimeSpan.FromMinutes(1)) continue;
            await HandleAsync(group.Key, messages, texts, now, ct);
            handled += messages.Count;
        }

        if (rules.IsOn) handled += await FollowUpsAsync(texts, now, ct);
        return handled;
    }

    private async Task HandleAsync(Guid contactId, List<WaMessage> messages, WaAuto.Texts texts, DateTime now, CancellationToken ct)
    {
        // Claim the messages first, so nothing is answered twice.
        foreach (var m in messages) m.AutoCheckedAt = now;
        await _db.SaveChangesAsync(ct);

        var contact = await _db.WaContacts.FirstOrDefaultAsync(c => c.ContactId == contactId, ct);
        if (contact == null) return;

        // Everyone who writes is an enquiry; someone closed earlier who writes again is open again.
        if (contact.Stage is null or "Closed")
        {
            contact.Stage = "New";
            contact.StageAt = now;
        }

        var reading = WaAuto.Merge(messages.Select(m => WaAuto.Read(m.Type, m.Body)));
        var first = messages[0].CreatedAt;
        var earlier = await _db.WaMessages.AsNoTracking()
            .AnyAsync(m => m.ContactId == contactId && m.CreatedAt < first && m.CreatedAt >= first - WaAuto.NewAgain && m.Type != "reaction", ct);
        var today = TodayStart();
        var autoToday = await _db.WaMessages.AsNoTracking().CountAsync(m => m.ContactId == contactId && m.IsAuto && m.CreatedAt >= today, ct);
        var personTalking = await _db.WaMessages.AsNoTracking()
            .AnyAsync(m => m.ContactId == contactId && m.Direction == "Out" && m.SentByUserId != null && m.CreatedAt >= now - WaAuto.PersonTalking, ct);
        var recentKinds = (await _db.WaAutoLogs.AsNoTracking()
                .Where(l => l.ContactId == contactId && l.Kinds != null && l.CreatedAt >= now - WaAuto.NoRepeat && l.Action != "Skipped")
                .Select(l => l.Kinds!).ToListAsync(ct))
            .SelectMany(k => k.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToHashSet();

        var situation = new WaAuto.Situation
        {
            IsNew = !earlier,
            WindowOpen = WaRules.WindowOpen(contact.LastInboundAt, now),
            PersonTalking = personTalking,
            OptedOut = contact.OptIn == "OptedOut",
            TooOld = now - messages[^1].CreatedAt > WaAuto.TooLate,
            AutoSentToday = autoToday,
            SentRecently = recentKinds,
        };
        // A doctor writing JOIN (the 1,000-doctor drive): recorded with its link code, a lead made, a person calls.
        var join = messages.Select(m => DriveRules.ReadJoin(m.Body)).FirstOrDefault(j => j.IsJoin);
        WaAuto.Decision decision;
        if (join.IsJoin)
        {
            var joined = await CMSAPI.Data.Marketing.DriveShared.WhatsAppAsync(_db, contact, join.Code, now, ct);
            decision = WaAuto.DecideJoin(texts, situation, join.Code, joined != null);
        }
        else decision = WaAuto.Decide(reading, texts, situation);

        if (decision.NeedsPerson)
        {
            if (!contact.NeedsPerson) contact.NeedsPersonAt = now;
            contact.NeedsPerson = true;
            contact.NeedsPersonUrgent = contact.NeedsPersonUrgent || decision.Urgent;
            contact.NeedsPersonReason = Cut(decision.Reason ?? "Needs a person", 200);
        }
        contact.UpdatedAt = now;

        WaMessage? reply = null;
        var action = decision.Action;
        var reason = decision.Reason;
        if (decision.Reply != null)
        {
            if (!_meta.IsConfigured)
            {
                reason = (reason == null ? string.Empty : reason + " ") + "Not sent: the number is not connected here.";
            }
            else
            {
                reply = new WaMessage { MessageId = Guid.NewGuid(), Type = "text", Body = decision.Reply, IsAuto = true, CreatedAt = now };
                await WaSender.SendAsync(_db, _meta, contact, reply, TextPayload(decision.Reply), ct);
                if (reply.Status == "failed")
                {
                    reason = (reason == null ? string.Empty : reason + " ") + "Not sent: " + reply.ErrorText;
                    if (!contact.NeedsPerson) contact.NeedsPersonAt = now;
                    contact.NeedsPerson = true;
                    contact.NeedsPersonReason = Cut("The automatic reply could not be sent: " + reply.ErrorText, 200);
                    if (action == "Replied") action = "Skipped";
                }
            }
        }

        if (action != "None")
            _db.WaAutoLogs.Add(new WaAutoLog
            {
                LogId = Guid.NewGuid(), ContactId = contactId, InboundMessageId = messages[^1].MessageId,
                Intent = join.IsJoin ? "join" : reading.Intent == "ask" ? string.Join("+", reading.Asks) : reading.Intent,
                Action = action, Reason = reason == null ? null : Cut(reason, 300), ReplyMessageId = reply?.MessageId,
                ReplyText = reply != null && reply.Status != "failed" ? Cut(reply.Body ?? string.Empty, 2000) : null,
                Kinds = reply != null && reply.Status != "failed" && decision.Kinds.Count > 0 ? string.Join(",", decision.Kinds) : null,
                CreatedAt = now,
            });
        await _db.SaveChangesAsync(ct);
    }

    private async Task<int> FollowUpsAsync(WaAuto.Texts texts, DateTime now, CancellationToken ct)
    {
        if (texts.For("followup") == null || !_meta.IsConfigured) return 0;
        var since = now - WaRules.ReplyWindow;
        var candidates = await _db.WaContacts
            .Where(c => (c.Stage == "New" || c.Stage == "Talking") && !c.NeedsPerson && c.OptIn != "OptedOut"
                        && c.LastInboundAt != null && c.LastInboundAt >= since
                        && (c.FollowUpSentAt == null || c.FollowUpSentAt < c.LastInboundAt))
            .Take(50).ToListAsync(ct);
        var sent = 0;
        var today = TodayStart();
        foreach (var c in candidates)
        {
            if (ct.IsCancellationRequested) break;
            var lastOut = await _db.WaMessages.AsNoTracking().Where(m => m.ContactId == c.ContactId && m.Direction == "Out")
                .OrderByDescending(m => m.CreatedAt).Select(m => (DateTime?)m.CreatedAt).FirstOrDefaultAsync(ct);
            if (!WaAuto.FollowUpDue(texts, c.Stage, c.NeedsPerson, c.OptIn == "OptedOut", c.LastInboundAt, lastOut, c.FollowUpSentAt, now)) continue;
            var autoToday = await _db.WaMessages.AsNoTracking().CountAsync(m => m.ContactId == c.ContactId && m.IsAuto && m.CreatedAt >= today, ct);
            if (autoToday >= Math.Max(1, texts.MaxPerDay)) continue;
            // Nothing new from them is waiting to be read by the auto-replies.
            if (await _db.WaMessages.AsNoTracking().AnyAsync(m => m.ContactId == c.ContactId && m.Direction == "In" && m.AutoCheckedAt == null, ct)) continue;

            var text = texts.For("followup")!;
            var row = new WaMessage { MessageId = Guid.NewGuid(), Type = "text", Body = text, IsAuto = true, CreatedAt = now };
            c.FollowUpSentAt = now;   // once per quiet spell, even if Meta refuses it
            await WaSender.SendAsync(_db, _meta, c, row, TextPayload(text), ct);
            _db.WaAutoLogs.Add(new WaAutoLog
            {
                LogId = Guid.NewGuid(), ContactId = c.ContactId, Intent = "followup", Action = row.Status == "failed" ? "Skipped" : "FollowedUp",
                Reason = row.Status == "failed" ? "Not sent: " + row.ErrorText : $"No reply for {texts.FollowUpAfterHours} hours after our last message.",
                ReplyMessageId = row.MessageId, ReplyText = row.Status == "failed" ? null : Cut(text, 2000),
                Kinds = row.Status == "failed" ? null : "followup", CreatedAt = now,
            });
            await _db.SaveChangesAsync(ct);
            if (row.Status != "failed") sent++;
        }
        return sent;
    }
}
