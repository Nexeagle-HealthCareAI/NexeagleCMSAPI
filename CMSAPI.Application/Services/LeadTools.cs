using System.Globalization;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The lead funnel for hospitals and doctors, for Claude (script 68). marketing.view: one lead with its stage, where it
/// came from, the hospital or doctor it became and its timeline across WhatsApp, Instagram, Facebook, forms and calls.
/// marketing.manage: move a lead (Lost needs a reason), set the next step and demo time, link it, and say who is
/// writing on a chat. Claude never messages a lead from here.
/// </summary>
public class LeadTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "lead", "lead_stage", "lead_next", "lead_link", "lead_who" };
    private readonly ILeadFunnelService _funnel;

    public LeadTools(ILeadFunnelService funnel) => _funnel = funnel;

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "marketing.view")) return Array.Empty<BoardTool>();
        var id = ("lead_id", S("The lead's id (from sales_leads)."), true);
        var tools = new List<BoardTool>
        {
            Tool("lead", "One lead in the funnel", "A hospital or doctor lead: its stage (Enquiry → Talking → Demo booked → Demo done → Onboarding → Live → Paying, or Lost) " +
                "and how long it has been there, where it first came from and what made it act last, the hospital or doctor it became, the demo time and next step, " +
                "Gone quiet, and its timeline of messages, forms, calls and stage moves, newest first.", true, id),
        };
        if (Has(u, "marketing.manage"))
        {
            tools.Add(Tool("lead_stage", "Move a lead", "Moves a lead to another stage. Lost needs a reason: " + string.Join(", ", LeadStages.LostReasons) + ". " +
                "Moving back, or out of Lost, needs a note saying why. Onboarding, Live and Paying usually move by themselves once the hospital, doctor or 1Rad centre is linked, " +
                "starts using 1HMS or 1Rad or is listed, and pays.", false,
                id, ("stage", E("The stage to move to.", LeadStages.All), true), ("reason", S("For Lost: one of the lost reasons."), false), ("note", S("Why, in a line."), false)));
            tools.Add(Tool("lead_next", "Set a lead's next step", "The next step and when, the demo time (setting one moves the lead to Demo booked), what kind of place it is and what it wants.", false,
                id, ("next_step", S("What happens next, in a line."), false), ("next_step_at", S("When, as yyyy-MM-dd or yyyy-MM-ddTHH:mm (India time)."), false),
                ("demo_at", S("The demo time, yyyy-MM-ddTHH:mm (India time)."), false),
                ("kind", E("What it is.", LeadRules.Kinds), false), ("products", S("Comma separated: 1HMS, 1Rad, Doctor Dekho."), false)));
            tools.Add(Tool("lead_link", "Link a lead to its hospital, doctor or diagnostic centre", "Links the lead to the hospital (1HMS), doctor or diagnostic centre (1Rad) it became; it moves to Onboarding, " +
                "then to Live and Paying by itself as the product shows it.", false,
                id, ("hospital_id", S("The hospital's id in 1HMS."), false), ("doctor_id", S("The doctor's id."), false), ("rad_centre_id", S("The diagnostic centre's id on 1Rad."), false)));
            tools.Add(Tool("lead_who", "Say who is writing on a chat", "Marks a WhatsApp, Facebook or Instagram chat as a patient, a hospital or doctor, or other. " +
                "A hospital or doctor chat becomes a lead in Enquiry (or joins the lead with the same phone). Only mark a chat whose messages make it clear.", false,
                ("channel", E("Where the chat is.", "whatsapp", "social"), true), ("contact_id", S("The chat's contact id."), true),
                ("who", E("Who is writing.", LeadRules.WhoValues), true)));
        }
        return tools;
    }

    private static DateTime? IndiaTime(JsonElement args, string name)
    {
        var s = Str(args, name);
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (!DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var local)) throw new InputException($"{name} is a date like 2027-01-05 or 2027-01-05T11:00.");
        return DateTime.SpecifyKind(local.AddHours(-5.5), DateTimeKind.Utc);
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "marketing.view")) return BoardToolResult.Fail("Your role does not include Marketing.");
        var actor = new LeadActor { UserId = u.UserId, Name = u.FullName, CanEdit = Has(u, "marketing.manage"), ViaClaude = true };
        try
        {
            switch (name)
            {
                case "lead":
                {
                    var r = await _funnel.GetAsync(NeedId(args, "lead_id"));
                    return r.Ok ? BoardToolResult.Ok(Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
                }
                case "lead_stage":
                {
                    var r = await _funnel.MoveAsync(actor, NeedId(args, "lead_id"), new LeadMoveRequest { Stage = Need(args, "stage"), Reason = Str(args, "reason"), Note = Str(args, "note") });
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "lead_next":
                {
                    var products = Str(args, "products");
                    var r = await _funnel.SetNextAsync(actor, NeedId(args, "lead_id"), new LeadNextRequest
                    {
                        NextStep = Str(args, "next_step"), NextStepAt = IndiaTime(args, "next_step_at"), DemoAt = IndiaTime(args, "demo_at"), Kind = Str(args, "kind"),
                        Products = products == null ? null : products.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList(),
                    });
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "lead_link":
                {
                    Guid? G(string n) => Str(args, n) is { } s ? (Guid.TryParse(s, out var g) ? g : throw new InputException($"{n} is not an id.")) : null;
                    var r = await _funnel.LinkAsync(actor, NeedId(args, "lead_id"), new LeadLinkRequest { HospitalId = G("hospital_id"), DoctorId = G("doctor_id"), RadCentreId = G("rad_centre_id") });
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "lead_who":
                {
                    var r = await _funnel.WhoAsync(actor, new LeadWhoRequest { Channel = Need(args, "channel"), ContactId = NeedId(args, "contact_id"), Who = Need(args, "who") });
                    return r.Ok ? BoardToolResult.Ok(r.Message! + (r.Data?.LeadId is { } lid ? $" Lead id: {lid}." : "")) : BoardToolResult.Fail(r.Message!);
                }
            }
            return BoardToolResult.Fail("There is no lead tool called " + name + ".");
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string Ist(DateTime utc) => utc.AddHours(5.5).ToString("d MMM yyyy HH:mm", CultureInfo.InvariantCulture) + " IST";

    private static string Text(LeadDetailDto d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{d.Name} [{d.LeadId}] · {d.Stage}{(d.StageAt != null ? $" for {d.DaysInStage} days" : "")}{(d.LostReason != null ? $" ({d.LostReason})" : "")}{(d.GoneQuiet ? " · GONE QUIET" : "")}");
        sb.AppendLine($"Kind: {d.Kind ?? "not set"} · wants: {(d.Products.Count > 0 ? string.Join(", ", d.Products) : "not set")} · town: {d.Town ?? "-"} · owner: {d.Owner ?? "nobody"}");
        if (d.ContactName != null || d.Phone != null) sb.AppendLine($"Contact: {d.ContactName ?? "-"} · {d.Phone ?? "no phone"}");
        if (d.FirstTouch != null) sb.AppendLine($"First touch: {d.FirstTouch.Label}{(d.FirstTouch.Detail != null ? $" · {d.FirstTouch.Detail}" : "")} · {Ist(d.FirstTouch.At)}");
        if (d.LastTouch != null) sb.AppendLine($"Last touch: {d.LastTouch.Label}{(d.LastTouch.Detail != null ? $" · {d.LastTouch.Detail}" : "")} · {Ist(d.LastTouch.At)}");
        if (d.HospitalId != null) sb.AppendLine($"Became hospital: {d.HospitalName ?? "?"} [{d.HospitalId}]");
        if (d.DoctorId != null) sb.AppendLine($"Became doctor: {d.DoctorName ?? "?"} [{d.DoctorId}]");
        if (d.RadCentreId != null) sb.AppendLine($"Became 1Rad diagnostic centre: {d.RadCentreName ?? "?"} [{d.RadCentreId}]");
        if (d.DemoAt != null) sb.AppendLine($"Demo: {Ist(d.DemoAt.Value)}");
        if (d.NextStep != null) sb.AppendLine($"Next step: {d.NextStep}{(d.NextStepAt != null ? $" by {Ist(d.NextStepAt.Value)}" : "")}");
        sb.AppendLine();
        sb.AppendLine("Timeline (newest first):");
        foreach (var t in d.Timeline.Take(40))
            sb.AppendLine($"- {Ist(t.At)} · {t.Title}{(t.Detail != null ? $": {t.Detail}" : "")}");
        var text = sb.ToString();
        return text.Length > MaxAnswer ? text[..MaxAnswer] + "\n…(cut short)" : text;
    }
}
