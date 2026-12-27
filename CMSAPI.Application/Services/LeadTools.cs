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
    private static readonly HashSet<string> Names = new() { "lead", "lead_stage", "lead_next", "lead_link", "lead_who", "lead_log", "lead_funnel", "lead_channels", "leads_board", "lead_asked", "lead_ads_results" };
    private readonly ILeadFunnelService _funnel;
    private readonly ILeadReports _reports;
    private readonly IMetaOutcomes? _meta;

    public LeadTools(ILeadFunnelService funnel, ILeadReports reports, IMetaOutcomes? meta = null)
    {
        _funnel = funnel;
        _reports = reports;
        _meta = meta;
    }

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "marketing.view")) return Array.Empty<BoardTool>();
        var id = ("lead_id", S("The lead's id (from sales_leads)."), true);
        var period = new (string Name, System.Text.Json.Nodes.JsonObject Schema, bool Required)[]
        {
            ("from", S("First day, yyyy-MM-dd (India). Default: 90 days ago."), false), ("to", S("Last day, yyyy-MM-dd. Default: today."), false),
            ("credit", E("Count a lead under where it first came from, or what made it act last.", "first", "last"), false),
            ("channel", S("Only this channel or area, e.g. whatsapp, whatsapp.ad, website.ads."), false),
            ("kind", E("Only this kind.", LeadRules.Kinds), false), ("product", E("Only leads wanting this.", LeadRules.ProductNames), false),
        };
        var tools = new List<BoardTool>
        {
            Tool("lead_funnel", "The lead funnel", "For hospital and doctor leads that first came in during a period: how many reached each stage, the % that moved on from " +
                "each step and the biggest drop, the stage each lost lead left and the top reason, median days between stages, and the same count for the period before.", true, period),
            Tool("lead_channels", "Leads by channel", "For the same leads: what each channel (or campaign, ad, link or page) brought to each stage, and what Meta ads, Google Ads and " +
                "WhatsApp broadcasts cost per demo and per paying customer.", true, period.Append(("group_by", E("Rows by channel, or by campaign within a channel.", "channel", "campaign"), false)).ToArray()),
            Tool("lead_asked", "What hospitals and doctors ask", "Questions and objections in hospital and doctor leads' WhatsApp, Facebook and Instagram messages, " +
                "sorted into topics (price, ABDM, moving old data, training, hardware, Hindi, demo time, features, support, data safety, already using another system, trial, " +
                "not now, Doctor Dekho listing, other): messages and leads per topic this period against the period before, how many of those leads are now Lost, by " +
                "channel, and example lines with names, phones and links taken out. Default: the last 7 days.", true,
                ("from", S("First day, yyyy-MM-dd (India). Default: 6 days before to."), false), ("to", S("Last day, yyyy-MM-dd. Default: today."), false),
                ("channel", S("Only this channel or area, e.g. whatsapp, instagram, whatsapp.ad."), false),
                ("topic", E("Only this topic, with up to 30 examples.", LeadAskedRules.Topics.Select(t => t.Key).ToArray()), false)),
            Tool("lead_ads_results", "Lead results sent back to ads", "Whether hospital and doctor lead results go back to Meta (click-to-WhatsApp ads, ads that open a Messenger or " +
                "Instagram chat, and Facebook/Instagram lead forms), what was sent, skipped or failed in the last 30 days by stage, and the errors. Google's own results upload is in " +
                "Google → Setup. Read only: switching it on or off is done by a person in Leads → Channels.", true),
            Tool("leads_board", "Open leads and Today", "Open leads by stage (who, where from, days in stage, next step, owner, gone quiet, waiting for a reply) and the Today items: " +
                "messages waiting over 15 minutes for the team, demos today and tomorrow, demos to confirm, gone quiet, payments to approve.", true,
                ("search", S("Name, phone or town."), false), ("owner", S("me, none, or a user id."), false), ("needs_reply", B("Only leads waiting for a reply."), false),
                ("gone_quiet", B("Only leads that went quiet."), false), ("show_lost", B("Also show Lost."), false)),
            Tool("lead", "One lead in the funnel", "A hospital or doctor lead: its stage (Enquiry → Talking → Demo booked → Demo done → Onboarding → Live → Paying, or Lost) " +
                "and how long it has been there, where it first came from and what made it act last, the hospital or doctor it became, the demo time and next step, " +
                "Gone quiet, and its timeline of messages, forms, calls and stage moves, newest first.", true, id),
        };
        if (Has(u, "marketing.manage"))
        {
            tools.Add(Tool("lead_stage", "Move a lead", "Moves a lead to another stage. Lost needs a reason: " + string.Join(", ", LeadStages.LostReasons) + ". " +
                "Moving back, or out of Lost, needs a note saying why. Onboarding, Live and Paying usually move by themselves once the hospital, doctor or 1Rad centre is linked, " +
                "starts using 1HMS or 1Rad or is listed, and pays. NexMarket runs on its own servers, so a NexMarket lead moves to Onboarding, Live and Paying by hand.", false,
                id, ("stage", E("The stage to move to.", LeadStages.All), true), ("reason", S("For Lost: one of the lost reasons."), false), ("note", S("Why, in a line."), false)));
            tools.Add(Tool("lead_next", "Set a lead's next step", "The next step and when, the demo time (setting one moves the lead to Demo booked), what kind of place it is and what it wants.", false,
                id, ("next_step", S("What happens next, in a line."), false), ("next_step_at", S("When, as yyyy-MM-dd or yyyy-MM-ddTHH:mm (India time)."), false),
                ("demo_at", S("The demo time, yyyy-MM-ddTHH:mm (India time)."), false),
                ("kind", E("What it is.", LeadRules.Kinds), false), ("products", S("Comma separated: " + string.Join(", ", LeadRules.ProductNames) + "."), false)));
            tools.Add(Tool("lead_link", "Link a lead to its hospital, doctor or diagnostic centre", "Links the lead to the hospital (1HMS), doctor or diagnostic centre (1Rad) it became; it moves to Onboarding, " +
                "then to Live and Paying by itself as the product shows it.", false,
                id, ("hospital_id", S("The hospital's id in 1HMS."), false), ("doctor_id", S("The doctor's id."), false), ("rad_centre_id", S("The diagnostic centre's id on 1Rad."), false)));
            tools.Add(Tool("lead_log", "Log a call, visit or note on a lead", "Records what happened on a call or visit (a call or visit moves Enquiry to Talking), or a note. " +
                "Only what the person tells you happened.", false, id, ("kind", E("What it was.", "call", "visit", "note"), true), ("text", S("What happened, in a line or two."), true)));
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
                case "lead_log":
                {
                    var r = await _funnel.LogAsync(actor, NeedId(args, "lead_id"), new LeadLogRequest { Kind = Need(args, "kind"), Text = Need(args, "text") });
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "lead_funnel":
                    return BoardToolResult.Ok(FunnelText(await _reports.FunnelAsync(Query(args), u.UserId)));
                case "lead_channels":
                {
                    var q = Query(args);
                    q.GroupBy = Str(args, "group_by") == "campaign" ? "campaign" : "channel";
                    return BoardToolResult.Ok(ChannelsText(await _reports.ChannelsAsync(q, u.UserId)));
                }
                case "lead_asked":
                {
                    DateOnly? D(string n) => Str(args, n) is { } v ? (DateOnly.TryParse(v, CultureInfo.InvariantCulture, out var d) ? d : throw new InputException($"{n} is a date like 2027-01-05.")) : null;
                    var a = await _reports.AskedAsync(new LeadAskedQuery { From = D("from"), To = D("to"), Channel = Str(args, "channel"), Topic = Str(args, "topic") });
                    return BoardToolResult.Ok(AskedText(a));
                }
                case "lead_ads_results":
                {
                    if (_meta == null) return BoardToolResult.Fail("Results back to Meta are not set up on this server.");
                    var m = await _meta.StatusAsync();
                    var sb = new StringBuilder();
                    sb.AppendLine($"Meta, click-to-WhatsApp ads: {(m.WhatsAppOn ? "on" : "off")} (dataset {m.WaDatasetId ?? "not found yet"}; {m.WhatsAppLeads} leads with Meta's click id). " +
                                  "Enquiry is sent as LeadSubmitted, Demo booked as QualifiedLead, Paying as Purchase with the deal value.");
                    sb.AppendLine($"Meta, lead forms: {(m.FormsOn ? "on" : "off")} (CRM dataset {m.CrmDatasetId ?? "not entered"}; {m.FormLeads} form leads; accounts {string.Join(", ", m.FormAccounts)}). Every stage is sent under its own name.");
                    sb.AppendLine($"Meta, ads that open a Messenger or Instagram chat: {(m.ChatsOn ? "on" : "off")} ({m.ChatLeads} leads with such a chat; datasets: " +
                                  string.Join(", ", m.ChatDatasets.Select(d => $"{d.Account} {d.Channel} {d.DatasetId ?? "not found"}")) + "). Same three events as WhatsApp.");
                    if (m.LastSentAt != null) sb.AppendLine($"Last sent {Ist(m.LastSentAt.Value)}.");
                    if (m.LastError != null) sb.AppendLine($"Last error ({(m.LastErrorAt is { } e ? Ist(e) : "")}): {m.LastError}");
                    sb.AppendLine("Last 30 days (sent / failed / too old):");
                    foreach (var r in m.Rows) sb.AppendLine($"- {r.Path} · {r.Stage} as {r.EventName}: {r.Sent} / {r.Failed} / {r.Skipped}");
                    foreach (var r in m.Errors.Take(5)) sb.AppendLine($"  failed: {r.Lead} [{r.LeadId}] {r.Stage}: {r.Error}");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "leads_board":
                {
                    var b = await _reports.BoardAsync(new LeadBoardQuery
                    {
                        Search = Str(args, "search"), Owner = Str(args, "owner"), NeedsReply = Bool(args, "needs_reply"), Quiet = Bool(args, "gone_quiet"), ShowLost = Bool(args, "show_lost"), PerStage = 15,
                    }, u.UserId);
                    return BoardToolResult.Ok(BoardText(b));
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

    private static LeadQuery Query(JsonElement args)
    {
        DateOnly? D(string n) => Str(args, n) is { } s ? (DateOnly.TryParse(s, CultureInfo.InvariantCulture, out var d) ? d : throw new InputException($"{n} is a date like 2027-01-05.")) : null;
        return new LeadQuery { From = D("from"), To = D("to"), Credit = Str(args, "credit") == "last" ? "last" : "first", Channel = Str(args, "channel"), Kind = Str(args, "kind"), Product = Str(args, "product") };
    }

    private static string FunnelText(LeadFunnelDto f)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Leads that first came in {f.From:d MMM yyyy} to {f.To:d MMM yyyy} (credited to their {f.Credit} touch): {f.Enquiries} (the period before: {f.PreviousEnquiries}).");
        foreach (var s in f.Stages) sb.AppendLine($"- {s.Stage}: {s.Reached}{(s.MovedOnPct is { } p ? $" ({p}% of the stage before)" : "")}{(s.Stage == f.BiggestDrop ? " ← biggest drop" : "")}");
        if (f.PayingValue > 0) sb.AppendLine($"Paying leads' deal value: ₹{f.PayingValue:N0}.");
        if (f.MedianEnquiryToDemoDays is { } m) sb.AppendLine($"Median days from enquiry to demo booked: {m}.");
        if (f.Lost.Count > 0) sb.AppendLine("Lost: " + string.Join("; ", f.Lost.Select(l => $"{l.Lost} left at {l.StageLeft} (mostly {l.TopReason})")) + ".");
        sb.AppendLine("Median days: " + string.Join("; ", f.Durations.Select(x => $"{x.From} → {x.To}: {(x.MedianDays?.ToString(CultureInfo.InvariantCulture) ?? "-")} ({x.Leads} leads)")) + ".");
        sb.AppendLine($"Gone quiet now: {f.GoneQuiet}.");
        return sb.ToString();
    }

    private static string ChannelsText(LeadChannelsDto c)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Leads that first came in {c.From:d MMM yyyy} to {c.To:d MMM yyyy}, by {c.GroupBy} ({c.Credit} touch): enquiries / talking / demos / live / paying.");
        foreach (var r in c.Rows.Take(40)) sb.AppendLine($"- {r.Label}{(r.Detail != null ? $" · {r.Detail}" : "")}: {r.Enquiries} / {r.Talking} / {r.Demos} / {r.Live} / {r.Paying} ({r.ToDemoPct}% to demo)");
        sb.AppendLine($"All: {c.Total.Enquiries} / {c.Total.Talking} / {c.Total.Demos} / {c.Total.Live} / {c.Total.Paying}.");
        sb.AppendLine("Paid:");
        foreach (var p in c.Paid)
            sb.AppendLine($"- {p.Label}: spend {(p.Spend is { } s ? $"₹{s:N0}" : "not known")}, {p.Enquiries} enquiries, {p.Demos} demos, {p.Paying} paying" +
                          $"{(p.PerDemo is { } d ? $", ₹{d:N0} a demo" : "")}{(p.PerPaying is { } pp ? $", ₹{pp:N0} a paying customer" : "")}{(p.Note != null ? $" ({p.Note})" : "")}");
        return sb.ToString();
    }

    private static string AskedText(LeadAskedDto a)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"What hospital and doctor leads asked, {a.From:d MMM yyyy} to {a.To:d MMM yyyy}: {a.Messages} messages from {a.Leads} leads (names, phones and links taken out).");
        if (a.Topics.Count == 0) sb.AppendLine("No questions or objections in this period.");
        foreach (var t in a.Topics)
        {
            sb.AppendLine($"- {t.Label} [{t.Topic}]: {t.Count} messages from {t.Leads} leads (period before: {t.Previous}); {t.LostAfter} of those leads are now Lost; " +
                          string.Join(", ", t.ByArea.Select(x => $"{x.Key} {x.Value}")));
            foreach (var e in t.Examples) sb.AppendLine($"    \"{e.Question}\" ({e.ChannelLabel}, {e.Stage}, {Ist(e.At)})");
        }
        var text = sb.ToString();
        return text.Length > MaxAnswer ? text[..MaxAnswer] + "\n…(cut short: ask for one topic)" : text;
    }

    private static string BoardText(LeadBoardDto b)
    {
        var sb = new StringBuilder();
        var t = b.Today;
        sb.AppendLine($"Today: {t.Waiting.Count} waiting over 15 minutes for a reply, {t.DemosSoon.Count} demos today or tomorrow, {t.DemoCheck.Count} demos to confirm, {t.GoneQuiet} gone quiet, {t.PaymentsWaiting} payments to approve.");
        foreach (var w in t.Waiting.Take(10)) sb.AppendLine($"  waiting: {w.Name} [{w.LeadId}] since {Ist(w.WaitingSince!.Value)}");
        foreach (var w in t.DemosSoon.Take(10)) sb.AppendLine($"  demo: {w.Name} [{w.LeadId}] at {Ist(w.DemoAt!.Value)}");
        foreach (var w in t.DemoCheck.Take(10)) sb.AppendLine($"  was the demo done? {w.Name} [{w.LeadId}] (was {Ist(w.DemoAt!.Value)})");
        foreach (var col in b.Columns)
        {
            sb.AppendLine();
            sb.AppendLine($"{col.Stage} ({col.Count}):");
            foreach (var c in col.Cards)
                sb.AppendLine($"- {c.Name} [{c.LeadId}] · {c.Kind ?? "kind?"}{(c.Town != null ? $" · {c.Town}" : "")} · {c.ChannelLabel} · {c.DaysInStage} days" +
                              $"{(c.NextStep != null ? $" · next: {c.NextStep}" : "")} · owner {c.Owner ?? "nobody"}{(c.GoneQuiet ? " · GONE QUIET" : "")}{(c.WaitingSince != null ? " · WAITING FOR A REPLY" : "")}");
        }
        var text = sb.ToString();
        return text.Length > MaxAnswer ? text[..MaxAnswer] + "\n…(cut short: filter by owner or search)" : text;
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
