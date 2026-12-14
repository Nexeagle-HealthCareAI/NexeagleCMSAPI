using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// WhatsApp enquiries for Claude (whatsapp.view): who wrote, which chats wait for a person and why, what the
/// auto-replies did. With whatsapp.reply Claude can move an enquiry to its stage, mark a chat handled, and send one
/// of the team's set texts inside the 24-hour window. Claude never writes a WhatsApp message of its own: medical,
/// price and complaint questions are for a person.
/// </summary>
public class WhatsAppTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "whatsapp_enquiries", "whatsapp_auto_replies", "whatsapp_enquiry_stage", "whatsapp_mark_handled", "whatsapp_send_set_answer",
    };

    private readonly IWaAutoService _auto;

    public WhatsAppTools(IWaAutoService auto) => _auto = auto;

    public bool Handles(string name) => Names.Contains(name);

    private static readonly string[] Views = { "person", "new", "talking", "converted", "closed", "all" };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "whatsapp.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("whatsapp_enquiries", "WhatsApp enquiries", "People who wrote to the WhatsApp marketing number, with their stage (New, Talking, Converted, Closed), " +
                 "whether the chat waits for a person and why (medical, price, complaint, emergency, a question no rule covers), and what they last wrote.", true,
                ("view", E("person: waiting for a person, urgent first (the default); new; talking; converted; closed; all.", Views), false),
                ("search", S("A name or part of a phone number."), false)),
            Tool("whatsapp_auto_replies", "WhatsApp auto-replies", "Whether the auto-replies are on, the team's set texts, today's counts, and the latest things they did or chose not to do, with reasons.", true,
                ("contact_id", S("Only this person's log (from whatsapp_enquiries)."), false)),
        };
        if (Has(u, "whatsapp.reply"))
        {
            var contact = ("contact_id", S("The person's id from whatsapp_enquiries."), true);
            tools.Add(Tool("whatsapp_enquiry_stage", "Move an enquiry", "Sets an enquiry's stage. Converted or Closed also means it no longer waits for a person.", false,
                contact, ("stage", E("New, Talking, Converted or Closed.", WaAuto.Stages), true)));
            tools.Add(Tool("whatsapp_mark_handled", "Mark a chat handled", "The chat no longer waits for a person: use only when the person tells you it was dealt with (for example by phone).", false,
                contact));
            tools.Add(Tool("whatsapp_send_set_answer", "Send a set answer", "Sends one of the team's set texts, exactly as written in WhatsApp → Auto-replies, inside WhatsApp's 24-hour window. " +
                 "Ask the person first, naming who it goes to and which text. Never use it to answer a medical, price or complaint question.", false,
                contact, ("kind", E("welcome, hours, address, booking or followup.", WaAuto.SendableKinds), true)));
        }
        return tools;
    }

    private static WaActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanReply = Has(u, "whatsapp.reply"),
    };

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "whatsapp.view")) return BoardToolResult.Fail("Your role does not include WhatsApp.");
        if (name is "whatsapp_enquiry_stage" or "whatsapp_mark_handled" or "whatsapp_send_set_answer" && !Has(u, "whatsapp.reply"))
            return BoardToolResult.Fail("Your role can read WhatsApp chats but not change them.");
        try
        {
            switch (name)
            {
                case "whatsapp_enquiries":
                {
                    var view = Str(args, "view")?.Trim().ToLowerInvariant();
                    if (view != null && !Views.Contains(view)) throw new InputException("view is person, new, talking, converted, closed or all.");
                    var r = await _auto.EnquiriesAsync(Actor(u), view, Str(args, "search"));
                    return r.Ok ? Enquiries(r.Data!, view ?? "person") : BoardToolResult.Fail(r.Message ?? "The enquiries could not be read.");
                }
                case "whatsapp_auto_replies":
                {
                    var actor = Actor(u);
                    var rules = await _auto.RulesAsync(actor);
                    if (!rules.Ok) return BoardToolResult.Fail(rules.Message ?? "The auto-replies could not be read.");
                    Guid? id = Str(args, "contact_id") is { Length: > 0 } ? NeedId(args, "contact_id") : null;
                    var log = await _auto.LogAsync(actor, id, 30);
                    return Auto(rules.Data!, log.Ok ? log.Data! : new List<WaAutoLogDto>());
                }
                case "whatsapp_enquiry_stage":
                {
                    var r = await _auto.SetStageAsync(Actor(u), NeedId(args, "contact_id"), Need(args, "stage"));
                    return r.Ok ? BoardToolResult.Ok($"{Who(r.Data!)} is now {r.Data!.Stage}.") : BoardToolResult.Fail(r.Message ?? "Not changed.");
                }
                case "whatsapp_mark_handled":
                {
                    var r = await _auto.HandledAsync(Actor(u), NeedId(args, "contact_id"));
                    return r.Ok ? BoardToolResult.Ok($"{Who(r.Data!)} no longer waits for a person.") : BoardToolResult.Fail(r.Message ?? "Not changed.");
                }
                case "whatsapp_send_set_answer":
                {
                    var kind = Need(args, "kind").Trim().ToLowerInvariant();
                    var r = await _auto.SendSetAnswerAsync(Actor(u), NeedId(args, "contact_id"), kind);
                    return r.Ok
                        ? BoardToolResult.Ok($"Sent {WaAuto.KindName(kind)} text: \"{r.Data!.Body}\". It shows in the chat as sent by {u.FullName}.")
                        : BoardToolResult.Fail(r.Message ?? "Not sent.");
                }
                default: return BoardToolResult.Fail("There is no WhatsApp tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static string Who(WaChatDto c) => c.Name ?? c.ProfileName ?? c.DisplayPhone;

    private static BoardToolResult Enquiries(WaEnquiriesDto d, string view)
    {
        var c = d.Counts;
        var sb = new StringBuilder();
        sb.AppendLine($"Enquiries: {c.NeedsPerson} waiting for a person ({c.Urgent} urgent), {c.New} new, {c.Talking} talking, {c.Converted} converted this month. Auto-replies are {(d.AutoOn ? "on" : "off")}.");
        if (d.Items.Count == 0) { sb.AppendLine($"Nothing in \"{view}\"."); return BoardToolResult.Ok(sb.ToString()); }
        sb.AppendLine($"{view} (contact_id · who · stage · waiting for a person · last wrote · reply window):");
        foreach (var e in d.Items)
        {
            var waiting = e.NeedsPerson ? (e.NeedsPersonUrgent ? "URGENT: " : "yes: ") + e.NeedsPersonReason : "no";
            var window = e.WindowClosesAt is { } w ? $"open until {w.AddHours(5.5):dd MMM HH:mm} IST" : "closed (template only)";
            sb.AppendLine($"- {e.ContactId} · {Who(e)} ({e.DisplayPhone}) · {e.Stage} · {waiting} · \"{e.LastInboundText}\" {(e.LastInboundAt is { } at ? at.AddHours(5.5).ToString("dd MMM HH:mm") + " IST" : string.Empty)} · {window}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Auto(WaAutoRulesDto r, List<WaAutoLogDto> log)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Auto-replies are {(r.IsOn ? "ON" : "OFF")}. Today: {r.RepliedToday} answered, {r.HandedOverToday} handed to a person, {r.FollowedUpToday} follow-ups. " +
                      $"At most {r.MaxPerDay} automatic messages per person a day; follow-up after {r.FollowUpAfterHours} hours of silence.");
        void Line(string label, string? text) => sb.AppendLine($"- {label}: {(string.IsNullOrWhiteSpace(text) ? "(not written: this case goes to a person)" : "\"" + text + "\"")}");
        Line("Welcome", r.WelcomeText);
        Line("Timings", r.HoursText);
        Line("Address", r.AddressText);
        Line("Booking", r.BookingText);
        Line("Hand-over", r.HandoverText);
        Line("Emergency", r.EmergencyText);
        Line("Follow-up", r.FollowUpText);
        sb.AppendLine("Medical, price and complaint messages, photos and voice notes always go to a person.");
        if (log.Count > 0)
        {
            sb.AppendLine("Latest (IST · who · about · what happened · why):");
            foreach (var l in log)
                sb.AppendLine($"- {l.CreatedAt.AddHours(5.5):dd MMM HH:mm} · {l.Who} · {l.Intent} · {l.Action} · {l.Reason}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }
}
