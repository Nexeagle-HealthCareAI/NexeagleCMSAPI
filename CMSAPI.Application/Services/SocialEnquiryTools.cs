using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Facebook & Instagram enquiries for Claude (social.view): message threads, comments and form leads, which wait for
/// a person and why, and what the auto-replies did. With social.reply Claude can move a thread to its stage, mark a
/// thread or comment handled, and send one of the team's set texts in a Messenger or Instagram thread. Claude never
/// writes its own messages and never posts publicly.
/// </summary>
public class SocialEnquiryTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "social_enquiries", "social_auto_replies", "social_enquiry_stage", "social_mark_handled", "social_send_set_answer",
    };

    private static readonly string[] Views = { "person", "new", "talking", "converted", "closed", "forms", "all" };

    private readonly ISocialAutoService _auto;

    public SocialEnquiryTools(ISocialAutoService auto) => _auto = auto;

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "social.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("social_enquiries", "Facebook & Instagram enquiries", "Messenger and Instagram message threads, comments and lead-form leads: who, what they wrote, " +
                 "the stage, and whether they wait for a person and why (medical, price, complaint, emergency, a question, a new form lead to call).", true,
                ("view", E("person: waiting for a person and form leads to call (the default); new; talking; converted; closed; forms; all.", Views), false)),
            Tool("social_auto_replies", "Facebook & Instagram auto-replies", "Whether the message auto-replies and the private replies to comments are on, and the latest things they did or chose not to do, with reasons.", true),
        };
        if (Has(u, "social.reply"))
        {
            tools.Add(Tool("social_enquiry_stage", "Move a message thread", "Sets a Messenger or Instagram thread's stage. Converted or Closed also means it no longer waits for a person.", false,
                ("id", S("The thread's id (kind dm) from social_enquiries."), true), ("stage", E("New, Talking, Converted or Closed.", WaAuto.Stages), true)));
            tools.Add(Tool("social_mark_handled", "Mark handled", "A thread or comment no longer waits for a person: use only when the person tells you it was dealt with.", false,
                ("kind", E("dm or comment.", new[] { "dm", "comment" }), true), ("id", S("The id from social_enquiries."), true)));
            tools.Add(Tool("social_send_set_answer", "Send a set answer", "Sends one of the team's set texts (written in WhatsApp → Auto-replies) in a Messenger or Instagram thread, inside Meta's 24-hour window. " +
                 "Ask the person first, naming who it goes to and which text. Never use it to answer a medical, price or complaint question.", false,
                ("id", S("The thread's id (kind dm) from social_enquiries."), true), ("kind", E("welcome, hours, address, booking or followup.", WaAuto.SendableKinds), true)));
        }
        return tools;
    }

    private static SocialActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanReply = Has(u, "social.reply"),
    };

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "social.view")) return BoardToolResult.Fail("Your role does not include Facebook & Instagram.");
        if (name is "social_enquiry_stage" or "social_mark_handled" or "social_send_set_answer" && !Has(u, "social.reply"))
            return BoardToolResult.Fail("Your role can read Facebook & Instagram messages but not change them.");
        try
        {
            switch (name)
            {
                case "social_enquiries":
                {
                    var view = Str(args, "view")?.Trim().ToLowerInvariant();
                    if (view != null && !Views.Contains(view)) throw new InputException("view is person, new, talking, converted, closed, forms or all.");
                    var r = await _auto.EnquiriesAsync(Actor(u), null, view);
                    return r.Ok ? Enquiries(r.Data!, view ?? "person") : BoardToolResult.Fail(r.Message ?? "The enquiries could not be read.");
                }
                case "social_auto_replies":
                {
                    var r = await _auto.EnquiriesAsync(Actor(u), null, "person");
                    var log = await _auto.LogAsync(null, 30);
                    return Auto(r.Ok ? r.Data! : new SocialEnquiriesDto(), log.Ok ? log.Data! : new List<SocialAutoLogDto>());
                }
                case "social_enquiry_stage":
                {
                    var r = await _auto.SetStageAsync(Actor(u), NeedId(args, "id"), Need(args, "stage"));
                    return r.Ok ? BoardToolResult.Ok($"{r.Data!.Name} is now {r.Data.Stage}.") : BoardToolResult.Fail(r.Message ?? "Not changed.");
                }
                case "social_mark_handled":
                {
                    var kind = Need(args, "kind").Trim().ToLowerInvariant();
                    var r = await _auto.HandledAsync(Actor(u), kind, NeedId(args, "id"));
                    return r.Ok ? BoardToolResult.Ok("It no longer waits for a person.") : BoardToolResult.Fail(r.Message ?? "Not changed.");
                }
                case "social_send_set_answer":
                {
                    var kind = Need(args, "kind").Trim().ToLowerInvariant();
                    var r = await _auto.SendSetAnswerAsync(Actor(u), NeedId(args, "id"), kind);
                    return r.Ok
                        ? BoardToolResult.Ok($"Sent {WaAuto.KindName(kind)} text: \"{r.Data!.Text}\". It shows in the thread as sent by {u.FullName}.")
                        : BoardToolResult.Fail(r.Message ?? "Not sent.");
                }
                default: return BoardToolResult.Fail("There is no Facebook & Instagram tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static string Place(SocialEnquiryDto e) => e.Kind switch
    {
        "dm" => e.Channel == "instagram" ? "Instagram message" : "Messenger",
        "comment" => (e.Channel == "instagram" ? "Instagram" : "Facebook") + " comment",
        _ => "Lead form",
    };

    private static BoardToolResult Enquiries(SocialEnquiriesDto d, string view)
    {
        var c = d.Counts;
        var sb = new StringBuilder();
        sb.AppendLine($"Facebook & Instagram: {c.NeedsPerson} waiting for a person ({c.Urgent} urgent), {c.ToCall} form leads to call, {c.New} new and {c.Talking} talking threads. " +
                      $"Message auto-replies are {(d.AutoOn ? "on" : "off")}; private replies to comments are {(d.CommentRepliesOn ? "on" : "off")}.");
        if (d.Items.Count == 0) { sb.AppendLine($"Nothing in \"{view}\"."); return BoardToolResult.Ok(sb.ToString()); }
        sb.AppendLine($"{view} (kind · id · where · who · stage · waiting for a person · what they wrote · when IST):");
        foreach (var e in d.Items)
        {
            var waiting = e.NeedsPerson ? (e.Urgent ? "URGENT: " : "yes: ") + e.Reason : "no";
            sb.AppendLine($"- {e.Kind} · {e.Id} · {Place(e)} · {e.Who}{(e.Phone != null ? " (" + e.Phone + ")" : string.Empty)} · {e.Stage ?? "-"} · {waiting} · \"{e.Text}\" · {e.At.AddHours(5.5):dd MMM HH:mm}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Auto(SocialEnquiriesDto d, List<SocialAutoLogDto> log)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Message auto-replies are {(d.AutoOn ? "ON" : "OFF")}; private replies to comments are {(d.CommentRepliesOn ? "ON" : "OFF")}. " +
                      $"Set texts written: {(d.Ready.Count == 0 ? "none" : string.Join(", ", d.Ready.Select(WaAuto.KindName)))} (in WhatsApp → Auto-replies).");
        sb.AppendLine("Nothing is posted publicly. Medical, price and complaint messages, emergencies, photos and voice notes always go to a person.");
        if (log.Count > 0)
        {
            sb.AppendLine("Latest (IST · where · who · about · what happened · why):");
            foreach (var l in log)
                sb.AppendLine($"- {l.CreatedAt.AddHours(5.5):dd MMM HH:mm} · {l.Channel}{(l.CommentId != null ? " comment" : string.Empty)} · {l.Who} · {l.Intent} · {l.Action} · {l.Reason}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }
}
