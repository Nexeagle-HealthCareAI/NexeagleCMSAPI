using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// The lead funnel for hospitals and doctors (script 68). People move stages (with a reason for Lost or for going back),
/// set the next step and demo time, link a lead to the hospital or doctor it became, and sort chats into patients and
/// hospitals. Every 5 minutes <see cref="WorkAsync"/> reads every channel into touches, guesses who is writing on new
/// chats, keeps first and last touch, and moves leads on where the CMS can see it: a reply (Talking), a link
/// (Onboarding), the first patient or a verified listing (Live) and an approved payment (Paying). It only moves forward
/// and never out of Lost.
/// </summary>
public class LeadFunnelService : ILeadFunnelService
{
    private readonly CmsDbContext _db;
    private readonly AppDbContext? _product;
    private readonly IRadHospitalsService? _rad;
    private readonly IRadSubscriptionsService? _radPay;
    private readonly ILogger<LeadFunnelService>? _logger;
    private readonly Func<DateTime> _now;

    private const string Robot = "CMS (automatic)";

    public LeadFunnelService(CmsDbContext db, AppDbContext? product = null, ILogger<LeadFunnelService>? logger = null, Func<DateTime>? now = null,
        IRadHospitalsService? rad = null, IRadSubscriptionsService? radPay = null)
    {
        _db = db;
        _product = product;
        _rad = rad;
        _radPay = radPay;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
    }

    private static WorkResult<T> Fail<T>(int status, string message) => WorkResult<T>.Fail(status, message);
    private static string? T(string? s, int max) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Length <= max ? s.Trim() : s.Trim()[..max];
    private const string NeedEdit = "Changing leads needs the marketing.manage permission.";

    private Task<CmsSalesLead?> LeadAsync(Guid id, CancellationToken ct) =>
        _db.CmsSalesLeads.Include(l => l.AssignedTo).FirstOrDefaultAsync(l => l.LeadId == id && !l.IsDeleted, ct);

    // ───────────────────────────── One lead ─────────────────────────────

    public async Task<WorkResult<LeadDetailDto>> GetAsync(Guid leadId, CancellationToken ct = default)
    {
        var lead = await LeadAsync(leadId, ct);
        return lead == null ? Fail<LeadDetailDto>(404, "There is no such lead.") : WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct));
    }

    private async Task<LeadDetailDto> DetailAsync(CmsSalesLead l, CancellationToken ct)
    {
        var now = _now();
        var stage = LeadStages.Normalize(l.Stage) ?? l.Stage;
        var d = new LeadDetailDto
        {
            LeadId = l.LeadId, Name = l.HospitalName, ContactName = l.ContactName, Phone = l.Mobile, Email = l.Email,
            Town = string.Join(", ", new[] { l.City, l.State }.Where(x => !string.IsNullOrWhiteSpace(x))) is { Length: > 0 } t ? t : null,
            Kind = l.Kind, Products = Split(l.Products), Beds = l.BedCount > 0 ? l.BedCount : null,
            Stage = stage, StageAt = l.StageAt, DaysInStage = l.StageAt == null ? 0 : Math.Max(0, (int)(now - l.StageAt.Value).TotalDays),
            LostReason = LeadStages.IsLost(stage) ? l.LostReason : null,
            Owner = l.AssignedTo?.FullName, OwnerId = l.AssignedToUserId,
            FirstTouch = l.FirstTouchChannel == null ? null : new LeadTouchInfo { Channel = l.FirstTouchChannel, Label = LeadRules.Label(l.FirstTouchChannel), Detail = l.FirstTouchDetail, At = l.FirstTouchAt ?? l.CreatedAt },
            LastTouch = l.LastTouchChannel == null ? null : new LeadTouchInfo { Channel = l.LastTouchChannel, Label = LeadRules.Label(l.LastTouchChannel), Detail = l.LastTouchDetail, At = l.LastTouchAt ?? l.CreatedAt },
            LastContactAt = l.LastContactAt, GoneQuiet = l.GoneQuietAt != null,
            HospitalId = l.HospitalId, DoctorId = l.DoctorId, RadCentreId = l.RadCentreId, DemoAt = l.DemoAt, NextStep = l.NextStep, NextStepAt = l.NextStepAt,
        };
        if (_product != null && (l.HospitalId != null || l.DoctorId != null))
        {
            try
            {
                if (l.HospitalId is { } h) d.HospitalName = await _product.Hospitals.AsNoTracking().Where(x => x.HospitalID == h).Select(x => x.Name).FirstOrDefaultAsync(ct);
                if (l.DoctorId is { } doc)
                    d.DoctorName = await (from x in _product.Doctors.AsNoTracking()
                                          join p in _product.UserProfiles.AsNoTracking() on x.UserID equals p.UserID
                                          where x.DoctorID == doc
                                          select p.FullName).FirstOrDefaultAsync(ct);
            }
            catch (Exception ex) { _logger?.LogWarning(ex, "Leads: could not read the product database for {Lead}.", l.LeadId); }
        }
        if (l.RadCentreId is { } rc && _rad != null)
        {
            try { d.RadCentreName = (await _rad.GetAllAsync()).FirstOrDefault(c => c.HospitalId == rc)?.HospitalName; }
            catch (Exception ex) { _logger?.LogWarning(ex, "Leads: could not read 1Rad for {Lead}.", l.LeadId); }
        }

        var touches = await _db.LeadTouches.AsNoTracking().Where(x => x.LeadId == l.LeadId).OrderByDescending(x => x.At).Take(200).ToListAsync(ct);
        var events = await _db.LeadStageEvents.AsNoTracking().Where(x => x.LeadId == l.LeadId).OrderByDescending(x => x.At).Take(100).ToListAsync(ct);
        d.Timeline = touches.Select(x => new LeadTimelineItem
        {
            At = x.At, Kind = x.Kind, Channel = x.Channel, ChannelLabel = LeadRules.Label(x.Channel), Title = TouchTitle(x), Detail = x.Detail,
        }).Concat(events.Select(e => new LeadTimelineItem
        {
            At = e.At, Kind = "stage",
            Title = e.FromStage == null ? $"Lead made · {e.ToStage}" : $"Moved to {e.ToStage}",
            Detail = string.Join(" · ", new[] { e.Rule != null ? $"Automatic: {RuleWords(e.Rule)}" : $"By {e.ByName}", e.Reason }.Where(x => !string.IsNullOrWhiteSpace(x))),
        })).OrderByDescending(x => x.At).ToList();

        d.Chats.AddRange((await _db.WaContacts.AsNoTracking().Where(c => c.LeadId == l.LeadId).Select(c => c.ContactId).ToListAsync(ct)).Select(id => $"whatsapp:{id}"));
        d.Chats.AddRange((await _db.SocialContacts.AsNoTracking().Where(c => c.LeadId == l.LeadId).Select(c => c.ContactId).ToListAsync(ct)).Select(id => $"social:{id}"));
        return d;
    }

    private static List<string> Split(string? s) =>
        (s ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private static string TouchTitle(LeadTouch t)
    {
        var area = t.Channel.Split('.')[0] switch
        {
            "whatsapp" => "WhatsApp", "instagram" => "Instagram", "facebook" => "Facebook", "website" => "Website", "google" => "Google",
            "field" => "Field", _ => "Other",
        };
        return t.Kind switch
        {
            "in" => t.Channel == "whatsapp.ad" ? "WhatsApp in · from a click-to-WhatsApp ad" : t.Channel == "whatsapp.broadcast" ? "WhatsApp in · reply to a broadcast" : $"{area} in",
            "out" => t.Channel == "whatsapp.broadcast" ? "WhatsApp broadcast out" : $"{area} out",
            "auto" => $"{area} auto-reply",
            "form" => $"{LeadRules.Label(t.Channel)} sent",
            "call" => "Call logged",
            "visit" => "Visit or meeting logged",
            "join" => "Joined the 1,000-doctor drive",
            "created" => $"Lead made · {LeadRules.Label(t.Channel)}",
            _ => LeadRules.Label(t.Channel),
        };
    }

    public static string RuleWords(string rule) => rule switch
    {
        "replied" => "two-way contact (they replied to the team)",
        "call" => "a call or visit was logged",
        "demo-set" => "a demo time was set",
        "linked" => "linked to the hospital or doctor it became",
        "phone-match" => "matched to a hospital or doctor by phone",
        "first-patient" => "the hospital registered its first patient",
        "listed" => "the doctor's Doctor Dekho profile is listed and verified",
        "paid" => "a subscription payment was approved",
        "rad-live" => "the diagnostic centre is running on 1Rad (on trial or on a plan)",
        "rad-paid" => "the diagnostic centre is paying on 1Rad",
        "who-is" => "the chat was marked hospital or doctor",
        "not-a-fit" => "the chat was marked patient or other",
        "renamed" => "the new stage names",
        "edited" => "changed in Sales leads",
        _ => rule,
    };

    // ───────────────────────────── Moves ─────────────────────────────

    public async Task<WorkResult<LeadDetailDto>> MoveAsync(LeadActor actor, Guid leadId, LeadMoveRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadDetailDto>(403, NeedEdit);
        var lead = await LeadAsync(leadId, ct);
        if (lead == null) return Fail<LeadDetailDto>(404, "There is no such lead.");
        var to = LeadStages.Normalize(request.Stage);
        if (to == null) return Fail<LeadDetailDto>(400, $"\"{request.Stage}\" is not a stage. Stages: {string.Join(", ", LeadStages.All)}.");
        var from = LeadStages.Normalize(lead.Stage) ?? lead.Stage;
        if (from == to) return Fail<LeadDetailDto>(409, $"The lead is already in {to}.");
        var reason = T(request.Reason, 200);
        string? lostReason = null;
        if (to == LeadStages.Lost)
        {
            lostReason = LeadStages.LostReasons.FirstOrDefault(r => string.Equals(r, reason, StringComparison.OrdinalIgnoreCase));
            if (lostReason == null) return Fail<LeadDetailDto>(400, $"Say why it was lost: {string.Join(", ", LeadStages.LostReasons)}.");
        }
        else if (!LeadStages.IsForward(from, to) && string.IsNullOrWhiteSpace(request.Note) && reason == null)
            return Fail<LeadDetailDto>(400, "Moving a lead back, or out of Lost, needs a note saying why.");

        var now = _now();
        Apply(lead, to, now);
        if (lostReason != null) lead.LostReason = T(lostReason + (string.IsNullOrWhiteSpace(request.Note) ? "" : ": " + request.Note!.Trim()), 500);
        Event(lead.LeadId, from, to, actor.ByName, null, T(string.Join(" · ", new[] { lostReason ?? (to == LeadStages.Lost ? null : reason), request.Note?.Trim() }.Where(x => !string.IsNullOrWhiteSpace(x))), 500), now);
        await _db.SaveChangesAsync(ct);
        return WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct), $"{lead.HospitalName} moved from {from} to {to}.");
    }

    private static void Apply(CmsSalesLead lead, string to, DateTime now)
    {
        lead.Stage = to;
        lead.StageAt = now;
        lead.UpdatedAt = now;
        lead.GoneQuietAt = null;
        if (to != LeadStages.Lost) lead.LostReason = null;
    }

    private void Event(Guid leadId, string? from, string to, string byName, string? rule, string? reason, DateTime at) =>
        _db.LeadStageEvents.Add(new LeadStageEvent
        {
            EventId = Guid.NewGuid(), LeadId = leadId, FromStage = from, ToStage = to, At = at, ByName = T(byName, 200) ?? Robot, Rule = rule, Reason = T(reason, 500),
        });

    /// <summary>An automatic move: only forward, never out of Lost.</summary>
    private bool AutoMove(CmsSalesLead lead, string to, string rule, string? reason, DateTime now)
    {
        var from = LeadStages.Normalize(lead.Stage);
        if (!LeadStages.IsForward(from, to)) return false;
        Apply(lead, to, now);
        Event(lead.LeadId, from, to, Robot, rule, reason, now);
        return true;
    }

    public async Task RecordAsync(Guid leadId, string? from, string to, string byName, string? rule, string? reason, CancellationToken ct = default)
    {
        var f = LeadStages.Normalize(from) ?? from;
        var t = LeadStages.Normalize(to) ?? to;
        if (f == t) return;
        Event(leadId, f, t, byName, rule, reason, _now());
        await _db.SaveChangesAsync(ct);
    }

    public async Task<WorkResult<LeadDetailDto>> SetNextAsync(LeadActor actor, Guid leadId, LeadNextRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadDetailDto>(403, NeedEdit);
        var lead = await LeadAsync(leadId, ct);
        if (lead == null) return Fail<LeadDetailDto>(404, "There is no such lead.");
        var now = _now();
        if (request.Kind != null)
        {
            var k = request.Kind.Trim().ToLowerInvariant();
            if (k.Length > 0 && !LeadRules.Kinds.Contains(k)) return Fail<LeadDetailDto>(400, $"Kind is one of {string.Join(", ", LeadRules.Kinds)}.");
            lead.Kind = k.Length == 0 ? null : k;
        }
        if (request.Products != null)
        {
            var bad = request.Products.Where(p => !LeadRules.ProductNames.Contains(p, StringComparer.OrdinalIgnoreCase)).ToList();
            if (bad.Count > 0) return Fail<LeadDetailDto>(400, $"Products are {string.Join(", ", LeadRules.ProductNames)}.");
            lead.Products = request.Products.Count == 0 ? null
                : string.Join(", ", LeadRules.ProductNames.Where(n => request.Products.Contains(n, StringComparer.OrdinalIgnoreCase)));
        }
        if (request.ClearOwner) lead.AssignedToUserId = null;
        else if (request.OwnerId is { } owner)
        {
            if (!await _db.CmsUsers.AnyAsync(u => u.UserId == owner, ct)) return Fail<LeadDetailDto>(404, "There is no such person in the CMS.");
            lead.AssignedToUserId = owner;
        }
        if (request.Channel != null)
        {
            var ch = request.Channel.Trim();
            if (!LeadRules.IsChannel(ch)) return Fail<LeadDetailDto>(400, "That is not one of the channels.");
            await SetChannelAsync(actor, lead, ch, ct);
        }
        if (request.NextStep != null) lead.NextStep = T(request.NextStep, 300);
        if (request.NextStepAt != null || request.NextStep == "") lead.NextStepAt = request.NextStepAt;
        var message = "Saved.";
        if (request.ClearDemo) lead.DemoAt = null;
        else if (request.DemoAt is { } demo)
        {
            if (LeadStages.IsLost(lead.Stage)) return Fail<LeadDetailDto>(409, "This lead is Lost: move it back first.");
            lead.DemoAt = demo;
            if (AutoMove(lead, LeadStages.DemoBooked, "demo-set", $"Demo on {demo.AddHours(5.5):d MMM, HH:mm} IST, set by {actor.ByName}.", now))
                message = "Saved, and the lead moved to Demo booked.";
        }
        lead.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct), message);
    }

    /// <summary>
    /// A person says where the lead came from: kept as the lead's own "added" touch (RefType manual), which counts as an
    /// origin, so the background run keeps it as the first touch unless something earlier came from them.
    /// </summary>
    private async Task SetChannelAsync(LeadActor actor, CmsSalesLead lead, string channel, CancellationToken ct)
    {
        var at = lead.FirstTouchAt is { } f && f < lead.CreatedAt ? f : lead.CreatedAt;
        var touch = await _db.LeadTouches.FirstOrDefaultAsync(t => t.RefType == "manual" && t.RefId == lead.LeadId, ct);
        if (touch == null)
        {
            touch = new LeadTouch { TouchId = Guid.NewGuid(), LeadId = lead.LeadId, Kind = "created", RefType = "manual", RefId = lead.LeadId, At = at };
            _db.LeadTouches.Add(touch);
        }
        touch.Channel = channel;
        touch.Detail = T($"Came from {LeadRules.Label(channel)}, set by {actor.ByName}", 300);
        await _db.SaveChangesAsync(ct);
        var ts = await _db.LeadTouches.AsNoTracking().Where(t => t.LeadId == lead.LeadId).OrderBy(t => t.At).ToListAsync(ct);
        var (first, last) = FirstAndLast(ts);
        lead.FirstTouchChannel = first.Channel; lead.FirstTouchDetail = T(first.Detail, 300); lead.FirstTouchAt = first.At;
        lead.LastTouchChannel = last.Channel; lead.LastTouchDetail = T(last.Detail, 300); lead.LastTouchAt = last.At;
    }

    public async Task<WorkResult<LeadDetailDto>> LinkAsync(LeadActor actor, Guid leadId, LeadLinkRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadDetailDto>(403, NeedEdit);
        if (request.HospitalId == null && request.DoctorId == null && request.RadCentreId == null)
            return Fail<LeadDetailDto>(400, "Give the hospital, the doctor or the 1Rad diagnostic centre to link.");
        var lead = await LeadAsync(leadId, ct);
        if (lead == null) return Fail<LeadDetailDto>(404, "There is no such lead.");
        if (_product != null)
        {
            if (request.HospitalId is { } h && !await _product.Hospitals.AsNoTracking().AnyAsync(x => x.HospitalID == h, ct))
                return Fail<LeadDetailDto>(404, "There is no such hospital in 1HMS.");
            if (request.DoctorId is { } d && !await _product.Doctors.AsNoTracking().AnyAsync(x => x.DoctorID == d, ct))
                return Fail<LeadDetailDto>(404, "There is no such doctor.");
        }
        if (request.RadCentreId is { } rc)
        {
            var centres = _rad == null ? new List<RadHospitalItem>() : await _rad.GetAllAsync();
            if (centres.Count == 0) return Fail<LeadDetailDto>(503, "1Rad can't be reached right now, so the centre can't be checked. Try again later.");
            if (centres.All(c => c.HospitalId != rc)) return Fail<LeadDetailDto>(404, "There is no such diagnostic centre on 1Rad.");
        }
        var other = await _db.CmsSalesLeads.AsNoTracking()
            .Where(x => x.LeadId != leadId && !x.IsDeleted && ((request.HospitalId != null && x.HospitalId == request.HospitalId) || (request.DoctorId != null && x.DoctorId == request.DoctorId)
                        || (request.RadCentreId != null && x.RadCentreId == request.RadCentreId)))
            .Select(x => x.HospitalName).FirstOrDefaultAsync(ct);
        if (other != null) return Fail<LeadDetailDto>(409, $"That hospital or doctor is already linked to the lead \"{other}\".");
        var now = _now();
        if (request.HospitalId != null) lead.HospitalId = request.HospitalId;
        if (request.DoctorId != null) lead.DoctorId = request.DoctorId;
        if (request.RadCentreId != null) { lead.RadCentreId = request.RadCentreId; lead.Kind ??= "diagnostic"; }
        lead.UpdatedAt = now;
        var moved = AutoMove(lead, LeadStages.Onboarding, "linked", $"Linked by {actor.ByName}.", now);
        await _db.SaveChangesAsync(ct);
        return WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct), moved ? "Linked, and the lead moved to Onboarding." : "Linked.");
    }

    public async Task<WorkResult<LeadDetailDto>> LogAsync(LeadActor actor, Guid leadId, LeadLogRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadDetailDto>(403, NeedEdit);
        var kind = request.Kind?.Trim().ToLowerInvariant();
        if (kind is not ("call" or "visit" or "note")) return Fail<LeadDetailDto>(400, "Log a call, a visit or a note.");
        var text = T(request.Text, 2000);
        if (text == null) return Fail<LeadDetailDto>(400, "Write what happened.");
        var lead = await LeadAsync(leadId, ct);
        if (lead == null) return Fail<LeadDetailDto>(404, "There is no such lead.");
        var now = _now();
        var f = new CmsSalesLeadFollowUp
        {
            FollowUpId = Guid.NewGuid(), LeadId = lead.LeadId, AuthorUserId = actor.UserId, AuthorName = T(actor.ByName, 150),
            ActivityType = kind switch { "call" => "Call", "visit" => "Meeting", _ => "Note" }, Notes = text, Direction = "OUTBOUND", Status = "DELIVERED", CreatedAt = now,
        };
        _db.CmsSalesLeadFollowUps.Add(f);
        var message = "Logged.";
        if (kind != "note")
        {
            _db.LeadTouches.Add(new LeadTouch
            {
                TouchId = Guid.NewGuid(), LeadId = lead.LeadId, Channel = kind == "call" ? "field.call" : "field.visit", Kind = kind,
                Detail = LeadRules.Short($"{actor.ByName}: {text}", 300), RefType = "followup", RefId = f.FollowUpId, At = now,
            });
            lead.LastContactAt = now;
            lead.GoneQuietAt = null;
            if (AutoMove(lead, LeadStages.Talking, "call", LeadRules.Short(text), now)) message = "Logged, and the lead moved to Talking.";
        }
        lead.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct), message);
    }

    public async Task<WorkResult<LeadDetailDto>> DemoOutcomeAsync(LeadActor actor, Guid leadId, LeadDemoOutcomeRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadDetailDto>(403, NeedEdit);
        var lead = await LeadAsync(leadId, ct);
        if (lead == null) return Fail<LeadDetailDto>(404, "There is no such lead.");
        var now = _now();
        var outcome = request.Outcome?.Trim().ToLowerInvariant();
        string message;
        switch (outcome)
        {
            case "done":
            {
                var from = LeadStages.Normalize(lead.Stage);
                if (!LeadStages.IsForward(from, LeadStages.DemoDone)) return Fail<LeadDetailDto>(409, $"The lead is in {from}, so the demo can't be marked done.");
                Apply(lead, LeadStages.DemoDone, now);
                Event(lead.LeadId, from, LeadStages.DemoDone, actor.ByName, null, "The demo was done.", now);
                message = "The lead moved to Demo done.";
                break;
            }
            case "moved":
                if (request.DemoAt is not { } at || at <= now) return Fail<LeadDetailDto>(400, "Give the new demo time, later than now.");
                lead.DemoAt = at;
                message = $"The demo moved to {at.AddHours(5.5):d MMM, HH:mm} IST.";
                break;
            case "no-show":
                lead.DemoAt = null;
                lead.NextStep = "Book the demo again (no-show)";
                lead.NextStepAt = now.AddDays(1);
                message = "Marked no-show: the demo time is cleared and the next step is to book it again.";
                break;
            default:
                return Fail<LeadDetailDto>(400, "The demo was done, moved or a no-show.");
        }
        lead.UpdatedAt = now;
        await _db.SaveChangesAsync(ct);
        return WorkResult<LeadDetailDto>.Success(await DetailAsync(lead, ct), message);
    }

    // ───────────────────────────── Who is this ─────────────────────────────

    public async Task<WorkResult<LeadWhoResult>> WhoAsync(LeadActor actor, LeadWhoRequest request, CancellationToken ct = default)
    {
        if (!actor.CanEdit) return Fail<LeadWhoResult>(403, NeedEdit);
        var who = request.Who?.Trim().ToLowerInvariant();
        if (!LeadRules.WhoValues.Contains(who)) return Fail<LeadWhoResult>(400, "Who is patient, hospital (a hospital or doctor) or other.");
        var now = _now();
        Guid? leadId;
        string name, source;
        string? phone;
        Action<Guid> setLead;
        if (request.Channel == "whatsapp")
        {
            var c = await _db.WaContacts.FirstOrDefaultAsync(x => x.ContactId == request.ContactId, ct);
            if (c == null) return Fail<LeadWhoResult>(404, "There is no such WhatsApp chat.");
            c.WhoIs = who; c.WhoIsBy = T(actor.ByName, 200); c.WhoIsAt = now;
            leadId = c.LeadId; name = c.Name ?? c.ProfileName ?? "+" + c.Phone; phone = "+" + c.Phone; source = "WhatsApp";
            setLead = id => c.LeadId = id;
        }
        else if (request.Channel == "social")
        {
            var c = await _db.SocialContacts.FirstOrDefaultAsync(x => x.ContactId == request.ContactId, ct);
            if (c == null) return Fail<LeadWhoResult>(404, "There is no such Facebook or Instagram chat.");
            c.WhoIs = who; c.WhoIsBy = T(actor.ByName, 200); c.WhoIsAt = now;
            leadId = c.LeadId; name = c.Name ?? (c.Username != null ? "@" + c.Username : "Facebook or Instagram contact"); phone = null;
            source = c.Channel == "instagram" ? "Instagram" : "Facebook";
            setLead = id => c.LeadId = id;
        }
        else return Fail<LeadWhoResult>(400, "Channel is whatsapp or social.");

        var result = new LeadWhoResult { Who = who! };
        CmsSalesLead? lead = leadId is { } lid ? await _db.CmsSalesLeads.FirstOrDefaultAsync(l => l.LeadId == lid && !l.IsDeleted, ct) : null;
        if (who == "hospital")
        {
            if (lead == null && LeadRules.PhoneKey(phone) is { } key)
            {
                var tail = key[^4..];
                var candidates = await _db.CmsSalesLeads.Where(l => !l.IsDeleted && l.Mobile != null && l.Mobile.EndsWith(tail)).ToListAsync(ct);
                lead = candidates.FirstOrDefault(l => LeadRules.PhoneKey(l.Mobile) == key);
            }
            if (lead == null)
            {
                lead = new CmsSalesLead
                {
                    LeadId = Guid.NewGuid(), LeadNumber = $"LEAD-{now:MMdd}-{Guid.NewGuid().ToString("N")[..6].ToUpperInvariant()}",
                    HospitalName = T(name, 200) ?? "New lead", ContactName = T(name, 150), Mobile = T(phone, 20), Source = source,
                    Stage = LeadStages.Enquiry, StageAt = now, Priority = "Medium", FacilityType = "HOSPITAL", CreatedByUserId = actor.UserId,
                    CreatedAt = now, UpdatedAt = now,
                };
                _db.CmsSalesLeads.Add(lead);
                Event(lead.LeadId, null, LeadStages.Enquiry, actor.ByName, "who-is", $"From a {source} chat.", now);
                result.LeadCreated = true;
            }
            setLead(lead.LeadId);
        }
        else if (lead != null && LeadStages.Normalize(lead.Stage) == LeadStages.Enquiry)
        {
            // Marked a patient (or other) while still only an enquiry: it was never a hospital lead.
            var from = LeadStages.Normalize(lead.Stage);
            lead.Stage = LeadStages.Lost; lead.StageAt = now; lead.LostReason = "Not a fit: " + (who == "patient" ? "a patient" : "not a hospital or doctor"); lead.UpdatedAt = now;
            Event(lead.LeadId, from, LeadStages.Lost, actor.ByName, "not-a-fit", lead.LostReason, now);
        }
        await _db.SaveChangesAsync(ct);
        result.LeadId = lead?.LeadId;
        result.LeadStage = lead == null ? null : LeadStages.Normalize(lead.Stage);
        return WorkResult<LeadWhoResult>.Success(result,
            who == "hospital" ? (result.LeadCreated ? $"Marked hospital or doctor: a lead \"{lead!.HospitalName}\" was made in Enquiry." : "Marked hospital or doctor.")
                              : $"Marked {LeadRules.WhoLabel(who).ToLowerInvariant()}.");
    }

    // ───────────────────────────── The background run ─────────────────────────────

    public async Task<LeadWorkResult> WorkAsync(CancellationToken ct = default)
    {
        var r = new LeadWorkResult();
        var now = _now();
        r.Suggested = await SuggestAsync(now, ct);
        var touched = await TouchesAsync(now, r, ct);
        await DriftAsync(now, ct);
        await RemapAsync(ct);
        await AttributionAsync(touched, now, ct);
        r.Moved += await ContactMovesAsync(touched, now, ct);
        if (_product != null)
        {
            try { await ProductAsync(now, r, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger?.LogWarning(ex, "Leads: the product database could not be read; Onboarding, Live and Paying wait."); }
        }
        if (_rad != null)
        {
            try { await RadAsync(now, r, ct); }
            catch (Exception ex) when (ex is not OperationCanceledException) { _logger?.LogWarning(ex, "Leads: 1Rad could not be read; its centres' Onboarding, Live and Paying wait."); }
        }
        r.GoneQuiet = await QuietAsync(now, ct);
        await _db.SaveChangesAsync(ct);
        r.Asked = await AskedAsync(now, ct);
        return r;
    }

    /// <summary>
    /// Sorts leads' WhatsApp, Facebook and Instagram messages into what they ask and object to (LeadAskedRules), once each.
    /// Reads the messages again from a day before the newest one sorted, so late arrivals are not missed.
    /// </summary>
    private async Task<int> AskedAsync(DateTime now, CancellationToken ct)
    {
        var last = await _db.LeadAsked.AsNoTracking().MaxAsync(a => (DateTime?)a.At, ct);
        var since = last?.AddDays(-1) ?? now.AddDays(-180);
        var touches = await _db.LeadTouches.AsNoTracking()
            .Where(t => t.Kind == "in" && (t.RefType == "wa" || t.RefType == "social") && t.At >= since)
            .OrderBy(t => t.At).Take(5000)
            .Select(t => new { t.LeadId, t.Channel, t.RefType, t.RefId, t.At }).ToListAsync(ct);
        if (touches.Count == 0) return 0;
        var refIds = touches.Select(t => t.RefId).ToList();
        var done = new HashSet<Guid>();
        var texts = new Dictionary<Guid, string?>();
        foreach (var chunk in refIds.Chunk(1000))
        {
            var c = chunk.ToList();
            done.UnionWith(await _db.LeadAsked.AsNoTracking().Where(a => c.Contains(a.RefId)).Select(a => a.RefId).Distinct().ToListAsync(ct));
            foreach (var m in await _db.WaMessages.AsNoTracking().Where(m => c.Contains(m.MessageId)).Select(m => new { m.MessageId, m.Body }).ToListAsync(ct)) texts[m.MessageId] = m.Body;
            foreach (var m in await _db.SocialMessages.AsNoTracking().Where(m => c.Contains(m.MessageId)).Select(m => new { m.MessageId, m.Text }).ToListAsync(ct)) texts[m.MessageId] = m.Text;
        }
        var leadIds = touches.Select(t => t.LeadId).Distinct().ToList();
        var names = new Dictionary<Guid, (string Hospital, string? Contact)>();
        foreach (var chunk in leadIds.Chunk(1000))
        {
            var c = chunk.ToList();
            foreach (var l in await _db.CmsSalesLeads.AsNoTracking().Where(l => c.Contains(l.LeadId)).Select(l => new { l.LeadId, l.HospitalName, l.ContactName }).ToListAsync(ct))
                names[l.LeadId] = (l.HospitalName, l.ContactName);
        }
        var n = 0;
        foreach (var t in touches)
        {
            if (done.Contains(t.RefId) || !texts.TryGetValue(t.RefId, out var text) || text == null) continue;
            var topics = LeadAskedRules.Classify(text);
            if (topics.Count == 0) continue;
            var who = names.GetValueOrDefault(t.LeadId);
            var q = LeadAskedRules.Clean(text, who.Hospital, who.Contact);
            if (q.Length < 4) continue;
            foreach (var topic in topics)
            {
                _db.LeadAsked.Add(new LeadAsked { AskedId = Guid.NewGuid(), LeadId = t.LeadId, Channel = t.Channel, Topic = topic, Question = q, RefType = t.RefType, RefId = t.RefId, At = t.At });
                n++;
            }
            done.Add(t.RefId);
        }
        if (n > 0) await _db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>Leads' own "added" touches stored as Other, whose saved source now maps to a channel (e.g. Manual → added by hand).</summary>
    private async Task RemapAsync(CancellationToken ct)
    {
        var rows = await (from t in _db.LeadTouches
                          join l in _db.CmsSalesLeads on t.LeadId equals l.LeadId
                          where t.RefType == "lead" && t.Channel == "other"
                          select new { Touch = t, l.Source, l.UtmSource, l.UtmMedium, l.UtmCampaign, Lead = l }).Take(500).ToListAsync(ct);
        foreach (var r in rows)
        {
            var ch = LeadRules.ChannelFromLead(r.Source, r.UtmSource, r.UtmMedium, r.UtmCampaign);
            if (ch == "other") continue;
            r.Touch.Channel = ch;
            if (r.Lead.FirstTouchChannel is null or "other") r.Lead.FirstTouchChannel = ch;
            if (r.Lead.LastTouchChannel is null or "other") r.Lead.LastTouchChannel = ch;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>A guess at who is writing on new chats, from their first messages.</summary>
    private async Task<int> SuggestAsync(DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-30);
        var n = 0;
        var wa = await _db.WaContacts.Where(c => c.WhoIs == null && c.WhoIsSuggested == null && c.Stage != null && c.LastInboundAt != null && c.LastInboundAt > since)
            .OrderByDescending(c => c.LastInboundAt).Take(300).ToListAsync(ct);
        if (wa.Count > 0)
        {
            var ids = wa.Select(c => c.ContactId).ToList();
            var texts = (await _db.WaMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.Direction == "In" && m.Body != null)
                .Select(m => new { m.ContactId, m.Body, m.CreatedAt }).ToListAsync(ct))
                .GroupBy(m => m.ContactId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.CreatedAt).Take(5).Select(m => m.Body).ToList());
            foreach (var c in wa) { c.WhoIsSuggested = LeadRules.SuggestWho(texts.GetValueOrDefault(c.ContactId) ?? new List<string?>()) ?? "none"; n++; }
        }
        var so = await _db.SocialContacts.Where(c => c.WhoIs == null && c.WhoIsSuggested == null && c.Stage != null && c.LastInboundAt != null && c.LastInboundAt > since)
            .OrderByDescending(c => c.LastInboundAt).Take(300).ToListAsync(ct);
        if (so.Count > 0)
        {
            var ids = so.Select(c => c.ContactId).ToList();
            var texts = (await _db.SocialMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.Direction == "In" && m.Text != null)
                .Select(m => new { m.ContactId, m.Text, m.CreatedAt }).ToListAsync(ct))
                .GroupBy(m => m.ContactId).ToDictionary(g => g.Key, g => g.OrderBy(m => m.CreatedAt).Take(5).Select(m => m.Text).ToList());
            foreach (var c in so) { c.WhoIsSuggested = LeadRules.SuggestWho(texts.GetValueOrDefault(c.ContactId) ?? new List<string?>()) ?? "none"; n++; }
        }
        return n;
    }

    /// <summary>When the last run read this kind of touch, less a day; everything the first time.</summary>
    private async Task<DateTime> SinceAsync(string refType, DateTime now, CancellationToken ct)
    {
        var last = await _db.LeadTouches.AsNoTracking().Where(t => t.RefType == refType).MaxAsync(t => (DateTime?)t.At, ct);
        return last?.AddDays(-1) ?? now.AddYears(-3);
    }

    private sealed class NewTouch
    {
        public Guid LeadId; public string Channel = ""; public string Kind = ""; public string? Detail; public string RefType = ""; public Guid RefId; public DateTime At;
    }

    /// <summary>Reads every channel into LeadTouches (once each). Returns the leads that got new touches.</summary>
    private async Task<HashSet<Guid>> TouchesAsync(DateTime now, LeadWorkResult r, CancellationToken ct)
    {
        var list = new List<NewTouch>();

        // Leads themselves: one "made" row each.
        var leadSince = await SinceAsync("lead", now, ct);
        foreach (var l in await _db.CmsSalesLeads.AsNoTracking().Where(l => !l.IsDeleted && l.CreatedAt >= leadSince)
                     .Select(l => new { l.LeadId, l.Source, l.UtmSource, l.UtmMedium, l.UtmCampaign, l.CreatedAt }).ToListAsync(ct))
            list.Add(new NewTouch { LeadId = l.LeadId, Channel = LeadRules.ChannelFromLead(l.Source, l.UtmSource, l.UtmMedium, l.UtmCampaign), Kind = "created", Detail = T(l.UtmCampaign, 200), RefType = "lead", RefId = l.LeadId, At = l.CreatedAt });

        // WhatsApp messages of chats that are leads.
        var waSince = await SinceAsync("wa", now, ct);
        var waContacts = await _db.WaContacts.AsNoTracking().Where(c => c.LeadId != null).Select(c => new { c.ContactId, c.LeadId }).ToListAsync(ct);
        if (waContacts.Count > 0)
        {
            var byContact = waContacts.ToDictionary(c => c.ContactId, c => c.LeadId!.Value);
            var ids = byContact.Keys.ToList();
            var msgs = await _db.WaMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.CreatedAt >= waSince)
                .Select(m => new { m.MessageId, m.ContactId, m.Direction, m.Body, m.TemplateName, m.BroadcastId, m.IsAuto, m.ReferralJson, m.CreatedAt }).ToListAsync(ct);
            var broadcastsTo = (await _db.WaMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.BroadcastId != null && m.CreatedAt >= waSince.AddDays(-LeadRules.BroadcastReplyDays))
                .Select(m => new { m.ContactId, m.CreatedAt }).ToListAsync(ct)).GroupBy(m => m.ContactId).ToDictionary(g => g.Key, g => g.Select(x => x.CreatedAt).ToList());
            foreach (var m in msgs)
            {
                string channel, kind;
                string? detail = LeadRules.Short(m.Body) ?? (m.TemplateName != null ? $"Template {m.TemplateName}" : null);
                if (m.Direction == "In")
                {
                    kind = "in";
                    var referral = Referral(m.ReferralJson);
                    var lastBroadcast = broadcastsTo.GetValueOrDefault(m.ContactId)?.Where(b => b <= m.CreatedAt).DefaultIfEmpty().Max();
                    if (referral != null) { channel = "whatsapp.ad"; detail = LeadRules.Short($"{referral} · \"{m.Body}\"", 300); }
                    else if (lastBroadcast is { } b && b != default && m.CreatedAt - b <= TimeSpan.FromDays(LeadRules.BroadcastReplyDays)) channel = "whatsapp.broadcast";
                    else channel = "whatsapp.direct";
                }
                else
                {
                    kind = m.IsAuto ? "auto" : "out";
                    channel = m.BroadcastId != null ? "whatsapp.broadcast" : "whatsapp.direct";
                }
                list.Add(new NewTouch { LeadId = byContact[m.ContactId], Channel = channel, Kind = kind, Detail = detail, RefType = "wa", RefId = m.MessageId, At = m.CreatedAt });
            }
        }

        // Facebook and Instagram messages of chats that are leads.
        var soSince = await SinceAsync("social", now, ct);
        var soContacts = await _db.SocialContacts.AsNoTracking().Where(c => c.LeadId != null).Select(c => new { c.ContactId, c.LeadId, c.Channel }).ToListAsync(ct);
        if (soContacts.Count > 0)
        {
            var byContact = soContacts.ToDictionary(c => c.ContactId);
            var ids = byContact.Keys.ToList();
            foreach (var m in await _db.SocialMessages.AsNoTracking().Where(m => ids.Contains(m.ContactId) && m.CreatedAt >= soSince)
                         .Select(m => new { m.MessageId, m.ContactId, m.Direction, m.Text, m.IsAuto, m.CreatedAt }).ToListAsync(ct))
            {
                var c = byContact[m.ContactId];
                var area = c.Channel == "instagram" ? "instagram" : "facebook";
                list.Add(new NewTouch
                {
                    LeadId = c.LeadId!.Value, Channel = area + ".dm", Kind = m.Direction == "In" ? "in" : m.IsAuto ? "auto" : "out",
                    Detail = LeadRules.Short(m.Text), RefType = "social", RefId = m.MessageId, At = m.CreatedAt,
                });
            }
        }

        // Meta lead forms and comments.
        var slSince = await SinceAsync("sociallead", now, ct);
        foreach (var s in await _db.SocialLeads.AsNoTracking().Where(s => s.ReceivedAt >= slSince).ToListAsync(ct))
        {
            var area = (s.Platform ?? string.Empty).Contains("instagram", StringComparison.OrdinalIgnoreCase) || s.Platform == "ig" ? "instagram" : "facebook";
            list.Add(new NewTouch
            {
                LeadId = s.LeadId, Channel = area + (s.Source == "comment" ? ".comment" : ".form"), Kind = "form",
                Detail = LeadRules.Short(string.Join(" · ", new[] { s.FormName, s.CampaignName, s.AdName }.Where(x => !string.IsNullOrWhiteSpace(x))), 300),
                RefType = "sociallead", RefId = s.SocialLeadId, At = s.ReceivedAt,
            });
        }

        // Google lead forms and website forms read by Google.
        var gSince = await SinceAsync("google", now, ct);
        foreach (var g in await _db.GoogleLeads.AsNoTracking().Where(g => g.ReceivedAt >= gSince).ToListAsync(ct))
        {
            var channel = g.Source == "form" ? "google.form"
                : LeadRules.WebsiteChannel(g.UtmSource, g.UtmMedium, null, g.Gclid != null || g.Gbraid != null || g.Wbraid != null);
            list.Add(new NewTouch
            {
                LeadId = g.LeadId, Channel = channel, Kind = "form",
                Detail = LeadRules.Short(string.Join(" · ", new[] { g.FormName, g.CampaignName, g.Keyword != null ? $"keyword \"{g.Keyword}\"" : null, g.LandingPage }.Where(x => !string.IsNullOrWhiteSpace(x))), 300),
                RefType = "google", RefId = g.GoogleLeadId, At = g.ReceivedAt,
            });
        }

        // The 1,000-doctor drive.
        var dSince = await SinceAsync("drive", now, ct);
        foreach (var j in await _db.DriveJoins.AsNoTracking().Where(j => j.LeadId != null && j.JoinedAt >= dSince).ToListAsync(ct))
            list.Add(new NewTouch
            {
                LeadId = j.LeadId!.Value, Channel = j.Via == "whatsapp" ? "whatsapp.drive" : "website.direct", Kind = "join",
                Detail = LeadRules.Short(string.Join(" · ", new[] { j.Platform != null ? DriveRules.Label(j.Platform) : null, j.Code }.Where(x => !string.IsNullOrWhiteSpace(x)))),
                RefType = "drive", RefId = j.JoinId, At = j.JoinedAt,
            });

        // Calls and meetings logged on leads.
        var fSince = await SinceAsync("followup", now, ct);
        foreach (var f in await _db.CmsSalesLeadFollowUps.AsNoTracking().Where(f => (f.ActivityType == "Call" || f.ActivityType == "Meeting") && f.CreatedAt >= fSince).ToListAsync(ct))
            list.Add(new NewTouch
            {
                LeadId = f.LeadId, Channel = f.ActivityType == "Call" ? "field.call" : "field.visit", Kind = f.ActivityType == "Call" ? "call" : "visit",
                Detail = LeadRules.Short((f.AuthorName != null ? f.AuthorName + ": " : "") + f.Notes, 300), RefType = "followup", RefId = f.FollowUpId, At = f.CreatedAt,
            });

        if (list.Count == 0) return new HashSet<Guid>();
        var refIds = list.Select(t => t.RefId).Distinct().ToList();
        var have = new HashSet<(string, Guid)>();
        foreach (var chunk in refIds.Chunk(1000))
        {
            var ids = chunk.ToList();
            foreach (var x in await _db.LeadTouches.AsNoTracking().Where(t => ids.Contains(t.RefId)).Select(t => new { t.RefType, t.RefId }).ToListAsync(ct))
                have.Add((x.RefType, x.RefId));
        }
        var liveLeads = (await _db.CmsSalesLeads.AsNoTracking().Where(l => !l.IsDeleted).Select(l => l.LeadId).ToListAsync(ct)).ToHashSet();
        var touched = new HashSet<Guid>();
        foreach (var t in list)
        {
            if (!liveLeads.Contains(t.LeadId) || !have.Add((t.RefType, t.RefId))) continue;
            _db.LeadTouches.Add(new LeadTouch { TouchId = Guid.NewGuid(), LeadId = t.LeadId, Channel = t.Channel, Kind = t.Kind, Detail = T(t.Detail, 500), RefType = t.RefType, RefId = t.RefId, At = t.At });
            touched.Add(t.LeadId);
            r.Touches++;
        }
        await _db.SaveChangesAsync(ct);
        return touched;
    }

    /// <summary>"Ad: One system for your hospital (ad 1234)" from Meta's referral, or null when the message had none.</summary>
    internal static string? Referral(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            string? Get(string n) => r.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var kind = Get("source_type") == "post" ? "Post" : "Ad";
            var headline = Get("headline");
            var id = Get("source_id");
            return $"{kind}{(headline != null ? $": {headline}" : "")}{(id != null ? $" ({kind.ToLowerInvariant()} {id})" : "")}";
        }
        catch (JsonException) { return "Ad"; }
    }

    /// <summary>Stage changes made elsewhere (Sales leads, webhooks): names put right and the move kept in the history.</summary>
    private async Task DriftAsync(DateTime now, CancellationToken ct)
    {
        var since = now.AddDays(-2);
        var leads = await _db.CmsSalesLeads.Where(l => !l.IsDeleted && (l.UpdatedAt >= since || !_db.LeadStageEvents.Any(e => e.LeadId == l.LeadId))).Take(2000).ToListAsync(ct);
        if (leads.Count == 0) return;
        var ids = leads.Select(l => l.LeadId).ToList();
        var last = (await _db.LeadStageEvents.AsNoTracking().Where(e => ids.Contains(e.LeadId)).Select(e => new { e.LeadId, e.ToStage, e.At }).ToListAsync(ct))
            .GroupBy(e => e.LeadId).ToDictionary(g => g.Key, g => g.OrderByDescending(e => e.At).First().ToStage);
        foreach (var l in leads)
        {
            var norm = LeadStages.Normalize(l.Stage);
            if (norm != null && norm != l.Stage) l.Stage = norm;
            var stage = norm ?? l.Stage;
            if (!last.TryGetValue(l.LeadId, out var was))
            {
                l.StageAt ??= l.CreatedAt;
                Event(l.LeadId, null, stage, "CMS", "edited", "The first stage the lead had.", l.StageAt.Value);
            }
            else if (was != stage)
            {
                l.StageAt = l.UpdatedAt;
                Event(l.LeadId, was, stage, "Someone in Sales leads", "edited", null, l.UpdatedAt);
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>First touch, last touch and last contact for leads with new touches (or none set yet).</summary>
    private async Task AttributionAsync(HashSet<Guid> touched, DateTime now, CancellationToken ct)
    {
        var missing = await _db.CmsSalesLeads.AsNoTracking().Where(l => !l.IsDeleted && l.FirstTouchChannel == null).Select(l => l.LeadId).Take(500).ToListAsync(ct);
        var ids = touched.Concat(missing).Distinct().ToList();
        foreach (var chunk in ids.Chunk(500))
        {
            var c = chunk.ToList();
            var leads = await _db.CmsSalesLeads.Where(l => c.Contains(l.LeadId)).ToListAsync(ct);
            var all = (await _db.LeadTouches.AsNoTracking().Where(t => c.Contains(t.LeadId)).ToListAsync(ct)).GroupBy(t => t.LeadId).ToDictionary(g => g.Key, g => g.OrderBy(t => t.At).ToList());
            foreach (var l in leads)
            {
                if (!all.TryGetValue(l.LeadId, out var ts) || ts.Count == 0) continue;
                var (first, lastTouch) = FirstAndLast(ts);
                l.FirstTouchChannel = first.Channel; l.FirstTouchDetail = T(first.Detail, 300); l.FirstTouchAt = first.At;
                l.LastTouchChannel = lastTouch.Channel; l.LastTouchDetail = T(lastTouch.Detail, 300); l.LastTouchAt = lastTouch.At;
                var contact = ts.Where(t => t.Kind is "in" or "out" or "call" or "visit" or "form" or "join").Select(t => (DateTime?)t.At).Max();
                if (contact != null && (l.LastContactAt == null || contact > l.LastContactAt)) l.LastContactAt = contact;
            }
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// First touch: the earliest thing that came from them (a message, form, drive join, call or visit); the lead's own
    /// "made" row only when there is nothing else. Last touch: the latest form, drive join, ad click or broadcast reply;
    /// the first touch when there is none.
    /// </summary>
    internal static (LeadTouch First, LeadTouch Last) FirstAndLast(IReadOnlyList<LeadTouch> ordered)
    {
        var origins = ordered.Where(t => t.Kind is "in" or "form" or "join" or "call" or "visit" || (t.Kind == "created" && t.RefType == "manual")).ToList();
        var first = origins.FirstOrDefault() ?? ordered.FirstOrDefault(t => t.Kind == "created") ?? ordered[0];
        var last = ordered.Where(t => t.Kind is "form" or "join" || (t.Kind == "in" && t.Channel is "whatsapp.ad" or "whatsapp.broadcast" or "whatsapp.drive")).LastOrDefault() ?? first;
        return (first, last);
    }

    /// <summary>Enquiry → Talking when they replied to the team, or a call or visit was logged.</summary>
    private async Task<int> ContactMovesAsync(HashSet<Guid> touched, DateTime now, CancellationToken ct)
    {
        if (touched.Count == 0) return 0;
        var ids = touched.ToList();
        var leads = await _db.CmsSalesLeads.Where(l => ids.Contains(l.LeadId) && !l.IsDeleted && l.Stage == LeadStages.Enquiry).ToListAsync(ct);
        var n = 0;
        foreach (var l in leads)
        {
            var ts = await _db.LeadTouches.AsNoTracking().Where(t => t.LeadId == l.LeadId && (t.Kind == "in" || t.Kind == "out" || t.Kind == "call" || t.Kind == "visit"))
                .OrderBy(t => t.At).ToListAsync(ct);
            var firstOut = ts.FirstOrDefault(t => t.Kind == "out");
            var call = ts.FirstOrDefault(t => t.Kind is "call" or "visit");
            var reply = firstOut == null ? null : ts.FirstOrDefault(t => t.Kind == "in" && t.At > firstOut.At);
            if (call != null && AutoMove(l, LeadStages.Talking, "call", call.Detail, now)) n++;
            else if (reply != null && AutoMove(l, LeadStages.Talking, "replied", reply.Detail, now)) n++;
        }
        await _db.SaveChangesAsync(ct);
        return n;
    }

    /// <summary>Links by phone, then Onboarding, Live and Paying from the product database.</summary>
    private async Task ProductAsync(DateTime now, LeadWorkResult r, CancellationToken ct)
    {
        var open = await _db.CmsSalesLeads.Where(l => !l.IsDeleted && l.Stage != LeadStages.Lost && l.Stage != LeadStages.Paying).ToListAsync(ct);
        if (open.Count == 0) return;

        // Link by phone: a hospital's contact numbers or a doctor's public number.
        var unlinked = open.Where(l => l.HospitalId == null && l.DoctorId == null && l.RadCentreId == null && LeadRules.PhoneKey(l.Mobile) != null).ToList();
        if (unlinked.Count > 0)
        {
            var linkedH = (await _db.CmsSalesLeads.AsNoTracking().Where(l => l.HospitalId != null).Select(l => l.HospitalId!.Value).ToListAsync(ct)).ToHashSet();
            var linkedD = (await _db.CmsSalesLeads.AsNoTracking().Where(l => l.DoctorId != null).Select(l => l.DoctorId!.Value).ToListAsync(ct)).ToHashSet();
            var hospitals = await _product!.Hospitals.AsNoTracking().Where(h => !h.IsArchived).Select(h => new { h.HospitalID, h.Contact, h.AlternateContact }).ToListAsync(ct);
            var byPhone = new Dictionary<string, Guid>();
            foreach (var h in hospitals)
                foreach (var p in new[] { h.Contact, h.AlternateContact })
                    if (LeadRules.PhoneKey(p) is { } k && !linkedH.Contains(h.HospitalID)) byPhone.TryAdd(k, h.HospitalID);
            var doctors = await _product.Doctors.AsNoTracking().Where(d => d.PublicContactPhone != null).Select(d => new { d.DoctorID, d.PublicContactPhone }).ToListAsync(ct);
            var docByPhone = new Dictionary<string, Guid>();
            foreach (var d in doctors) if (LeadRules.PhoneKey(d.PublicContactPhone) is { } k && !linkedD.Contains(d.DoctorID)) docByPhone.TryAdd(k, d.DoctorID);
            foreach (var l in unlinked)
            {
                var key = LeadRules.PhoneKey(l.Mobile)!;
                if (byPhone.Remove(key, out var hid)) { l.HospitalId = hid; r.Linked++; if (AutoMove(l, LeadStages.Onboarding, "phone-match", null, now)) r.Moved++; }
                else if (docByPhone.Remove(key, out var did)) { l.DoctorId = did; r.Linked++; if (AutoMove(l, LeadStages.Onboarding, "phone-match", null, now)) r.Moved++; }
            }
        }

        foreach (var l in open.Where(l => (l.HospitalId != null || l.DoctorId != null) && LeadStages.Index(l.Stage) < LeadStages.Index(LeadStages.Onboarding)))
            if (AutoMove(l, LeadStages.Onboarding, "linked", null, now)) r.Moved++;

        var hIds = open.Where(l => l.HospitalId != null).Select(l => l.HospitalId!.Value).Distinct().ToList();
        if (hIds.Count > 0)
        {
            var withPatients = (await _product!.PatientRegistrations.AsNoTracking().Where(p => hIds.Contains(p.HospitalID)).Select(p => p.HospitalID).Distinct().ToListAsync(ct)).ToHashSet();
            var paid = (await _product.HospitalSubscriptionPayments.AsNoTracking().Where(p => hIds.Contains(p.HospitalId) && p.Status == "Approved").Select(p => p.HospitalId).Distinct().ToListAsync(ct)).ToHashSet();
            foreach (var l in open.Where(l => l.HospitalId != null))
            {
                if (paid.Contains(l.HospitalId!.Value)) { if (AutoMove(l, LeadStages.Paying, "paid", null, now)) r.Moved++; }
                else if (withPatients.Contains(l.HospitalId.Value) && AutoMove(l, LeadStages.Live, "first-patient", null, now)) r.Moved++;
            }
        }
        var dIds = open.Where(l => l.DoctorId != null).Select(l => l.DoctorId!.Value).Distinct().ToList();
        if (dIds.Count > 0)
        {
            var listed = (await _product!.Doctors.AsNoTracking().Where(d => dIds.Contains(d.DoctorID) && d.IsPubliclyListed && d.IsRegistrationVerified && !d.IsDelistedByAdmin)
                .Select(d => d.DoctorID).ToListAsync(ct)).ToHashSet();
            foreach (var l in open.Where(l => l.DoctorId != null && listed.Contains(l.DoctorId.Value)))
                if (AutoMove(l, LeadStages.Live, "listed", null, now)) r.Moved++;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// 1Rad diagnostic centres (read through 1RadAPI, a separate product): a lead is linked by a staff member's mobile,
    /// Live once the centre is running on trial or on a plan, and Paying once it is on a paid plan or a payment request
    /// is approved. 1Rad's own words: subscription "active" is paying, "trial" is on trial.
    /// </summary>
    private async Task RadAsync(DateTime now, LeadWorkResult r, CancellationToken ct)
    {
        var open = await _db.CmsSalesLeads.Where(l => !l.IsDeleted && l.Stage != LeadStages.Lost && l.Stage != LeadStages.Paying).ToListAsync(ct);
        if (open.Count == 0) return;
        var centres = await _rad!.GetAllAsync();
        if (centres.Count == 0) return;                       // not configured or not reachable: nothing to say

        var unlinked = open.Where(l => l.HospitalId == null && l.DoctorId == null && l.RadCentreId == null && LeadRules.PhoneKey(l.Mobile) != null).ToList();
        if (unlinked.Count > 0)
        {
            var taken = (await _db.CmsSalesLeads.AsNoTracking().Where(l => l.RadCentreId != null).Select(l => l.RadCentreId!.Value).ToListAsync(ct)).ToHashSet();
            var byPhone = new Dictionary<string, Guid>();
            foreach (var c in centres.Where(c => !taken.Contains(c.HospitalId)))
                foreach (var s in c.Staff)
                    if (LeadRules.PhoneKey(s.Mobile) is { } k) byPhone.TryAdd(k, c.HospitalId);
            foreach (var l in unlinked)
                if (byPhone.Remove(LeadRules.PhoneKey(l.Mobile)!, out var cid))
                {
                    l.RadCentreId = cid; l.Kind ??= "diagnostic"; r.Linked++;
                    if (AutoMove(l, LeadStages.Onboarding, "phone-match", null, now)) r.Moved++;
                }
        }

        var linked = open.Where(l => l.RadCentreId != null).ToList();
        if (linked.Count == 0) { await _db.SaveChangesAsync(ct); return; }
        foreach (var l in linked.Where(l => LeadStages.Index(l.Stage) < LeadStages.Index(LeadStages.Onboarding)))
            if (AutoMove(l, LeadStages.Onboarding, "linked", null, now)) r.Moved++;
        var paid = new HashSet<Guid>();
        if (_radPay != null && await _radPay.GetPaymentRequestsAsync() is { } pays)
            foreach (var p in pays.Where(p => string.Equals(p.Status, "Approved", StringComparison.OrdinalIgnoreCase))) paid.Add(p.HospitalId);
        var byId = centres.ToDictionary(c => c.HospitalId);
        foreach (var l in linked)
        {
            if (!byId.TryGetValue(l.RadCentreId!.Value, out var c)) continue;
            var sub = (c.SubscriptionStatus ?? string.Empty).Trim().ToLowerInvariant();
            if (paid.Contains(c.HospitalId) || sub == "active") { if (AutoMove(l, LeadStages.Paying, "rad-paid", c.HospitalName, now)) r.Moved++; }
            else if (sub is "trial" or "expiring" && AutoMove(l, LeadStages.Live, "rad-live", c.HospitalName, now)) r.Moved++;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Gone quiet: Enquiry or Talking with no contact for 14 days; cleared by the next contact.</summary>
    private async Task<int> QuietAsync(DateTime now, CancellationToken ct)
    {
        var cut = now.AddDays(-LeadRules.GoneQuietDays);
        var n = 0;
        foreach (var l in await _db.CmsSalesLeads.Where(l => !l.IsDeleted && (l.Stage == LeadStages.Enquiry || l.Stage == LeadStages.Talking)).ToListAsync(ct))
        {
            var lastContact = l.LastContactAt ?? l.CreatedAt;
            if (lastContact < cut) { if (l.GoneQuietAt == null) { l.GoneQuietAt = now; n++; } }
            else l.GoneQuietAt = null;
        }
        foreach (var l in await _db.CmsSalesLeads.Where(l => l.GoneQuietAt != null && l.Stage != LeadStages.Enquiry && l.Stage != LeadStages.Talking).ToListAsync(ct))
            l.GoneQuietAt = null;
        return n;
    }
}
