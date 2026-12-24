using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Content Planner publishing, results and consent for Claude (keywords.view): what is due, a piece's checks, the
/// month's results and the consent register. With keywords.edit Claude records results the person gives and consent
/// entries (an agreement only with its signed letter in Docs). Claude never posts, approves or sends to Compose.
/// </summary>
public class ContentOpsTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "content_due", "content_checks", "content_results", "content_results_save", "content_consents", "content_consent_save" };

    private readonly IContentOpsService _ops;

    public ContentOpsTools(IContentOpsService ops) => _ops = ops;

    public bool Handles(string name) => Names.Contains(name);

    private static int? Num(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;
    private static JsonObject I(string d) => new() { ["type"] = "integer", ["description"] = d };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "keywords.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("content_due", "Posts due", "Posts due by the end of a day (India time) and overdue ones: by hand (copy, post, paste the link) or Facebook and Instagram still to send to Compose.", true,
                ("date", S("yyyy-MM-dd; default today."), false)),
            Tool("content_checks", "Checks on a piece", "The playbook's checks on one Content Planner piece: partners named without consent, patient details, promises, unmeasured claims, unlabelled demos.", true,
                ("id", S("The piece's contentId."), true)),
            Tool("content_results", "Content results", "One month's posted pieces with views, engagement, doctor comments and clicks, totals by platform (with doctors who joined the drive), pillar and series. For the Monday report.", true,
                ("month", S("yyyy-MM; default this month."), false)),
            Tool("content_consents", "Consent register", "Who agreed to be named or shown, to what and until when.", true),
        };
        if (Has(u, "keywords.edit"))
        {
            tools.Add(Tool("content_results_save", "Record results", "Records the numbers the person gives for a post they posted by hand. Only numbers the person gave; never estimate.", false,
                ("channel_id", S("The platform's channelId from content_piece or content_results."), true), ("views", I("Views or impressions."), false),
                ("likes", I("Likes or reactions."), false), ("comments", I("Comments."), false), ("shares", I("Shares or reposts."), false),
                ("clicks", I("Link clicks."), false), ("doctor_comments", I("Comments from doctors or hospital owners."), false)));
            tools.Add(Tool("content_consent_save", "Consent register entry", "Adds or updates an entry as the person says. Status agreed needs the signed letter's Docs id.", false,
                ("id", S("The entry's id, to change it."), false), ("name", S("The name as it would appear in a post."), true),
                ("kind", E("hospital, centre, doctor or person.", ContentGuardrails.Kinds), true), ("status", E("asked, agreed, refused or withdrawn.", ContentGuardrails.Statuses), true),
                ("covers", S("Comma list of name, logo, photos, video, quote, numbers."), false), ("other_names", S("Other spellings, comma separated."), false),
                ("until", S("yyyy-MM-dd the consent runs to."), false), ("letter_doc_id", S("The signed letter's id in Docs."), false), ("notes", S("Notes."), false)));
        }
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "keywords.view")) return BoardToolResult.Fail("Your role does not include Keywords and the Content Planner.");
        if (name is "content_results_save" or "content_consent_save" && !Has(u, "keywords.edit")) return BoardToolResult.Fail("This needs keywords.edit.");
        var actor = new ContentOpsActor { UserId = u.UserId, Name = u.FullName, CanEdit = Has(u, "keywords.edit"), ViaClaude = true };
        try
        {
            switch (name)
            {
                case "content_due":
                {
                    var day = Day(args, "date") ?? TodayIndia();
                    var list = await _ops.DueAsync(day);
                    if (list.Count == 0) return BoardToolResult.Ok($"Nothing due by the end of {day:d MMM}.");
                    var sb = new StringBuilder($"Due by the end of {day:d MMM} (channelId · when · platform · what to do · piece):\n");
                    foreach (var d in list) sb.AppendLine($"- {d.ChannelId} · {d.When.Replace('T', ' ')}{(d.Overdue ? " (overdue)" : "")} · {d.Label} · {(d.Action == "compose" ? "send to Compose" : "post by hand, paste the link")} · {d.Title}");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "content_checks":
                {
                    var c = await _ops.ChecksAsync(NeedId(args, "id"));
                    if (c.Must.Count == 0 && c.Should.Count == 0) return BoardToolResult.Ok("All checks pass.");
                    return BoardToolResult.Ok((c.Must.Count > 0 ? "Must change before approval: " + string.Join(" ", c.Must) + "\n" : "") + (c.Should.Count > 0 ? "Look at: " + string.Join(" ", c.Should) : ""));
                }
                case "content_results":
                {
                    var m = Str(args, "month");
                    var today = TodayIndia();
                    var (y, mo) = m != null && DateOnly.TryParse(m + "-01", out var d) ? (d.Year, d.Month) : (today.Year, today.Month);
                    var r = await _ops.ResultsAsync(y, mo);
                    var sb = new StringBuilder($"Results for {r.Month} as of {today:d MMM yyyy}: {r.Posts.Count} posts, {r.Missing} posted by hand with no numbers yet.\n");
                    sb.AppendLine("By platform (posts · views · engagement · doctor comments · clicks · doctors joined):");
                    foreach (var t in r.ByPlatform) sb.AppendLine($"- {t.Label} · {t.Posts} · {t.Views:N0} · {t.Engagement:N0} · {t.DoctorComments} · {t.Clicks} · {t.Joined}");
                    if (r.ByPillar.Count > 0) sb.AppendLine("By pillar: " + string.Join("; ", r.ByPillar.Select(t => $"{t.Label} {t.Posts} posts, {t.Views:N0} views")));
                    if (r.BySeries.Count > 0) sb.AppendLine("By series: " + string.Join("; ", r.BySeries.Select(t => $"{t.Label} {t.Posts} posts, {t.Views:N0} views")));
                    sb.AppendLine("Posts (channelId · posted · platform · views · likes · comments · doctor comments · source · title):");
                    foreach (var p in r.Posts.Take(60))
                        sb.AppendLine($"- {p.ChannelId} · {p.PostedAt?.AddHours(5.5):d MMM} · {p.Label} · {p.Views?.ToString() ?? "-"} · {p.Likes?.ToString() ?? "-"} · {p.Comments?.ToString() ?? "-"} · {p.DoctorComments?.ToString() ?? "-"} · {p.Source} · {p.Title}");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "content_results_save":
                {
                    var r = await _ops.SaveResultsAsync(actor, NeedId(args, "channel_id"), new ContentResultSave
                    {
                        Views = Num(args, "views"), Likes = Num(args, "likes"), Comments = Num(args, "comments"), Shares = Num(args, "shares"),
                        Clicks = Num(args, "clicks"), DoctorComments = Num(args, "doctor_comments"),
                    });
                    return r.Ok ? BoardToolResult.Ok($"Saved the numbers for {r.Data!.Label} · {r.Data.Title}, under {u.FullName}'s name, via Claude.") : BoardToolResult.Fail(r.Message ?? "Not saved.");
                }
                case "content_consents":
                {
                    var list = await _ops.ConsentsAsync();
                    if (list.Count == 0) return BoardToolResult.Ok("The consent register is empty: no partner may be named yet.");
                    var sb = new StringBuilder("(name · kind · status · covers · until · may be named)\n");
                    foreach (var c in list) sb.AppendLine($"- {c.Name} · {c.Kind} · {c.Status} · {string.Join(", ", c.Covers)} · {c.Until?.ToString("d MMM yyyy") ?? "-"} · {(c.MayName ? "yes" : "no")}");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "content_consent_save":
                {
                    Guid? id = Str(args, "id") is { } s && !string.IsNullOrWhiteSpace(s) ? (Guid.TryParse(s, out var g) ? g : throw new InputException("id is not an id from content_consents.")) : null;
                    Guid? letter = Str(args, "letter_doc_id") is { } l && !string.IsNullOrWhiteSpace(l) ? (Guid.TryParse(l, out var lg) ? lg : throw new InputException("letter_doc_id is not a Docs id.")) : null;
                    List<string>? L(string n) => Str(args, n) is { } v ? v.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList() : null;
                    var r = await _ops.SaveConsentAsync(actor, id, new ContentConsentSave
                    {
                        Name = Need(args, "name"), Kind = Need(args, "kind"), Status = Need(args, "status"), Covers = L("covers"), OtherNames = L("other_names"),
                        Until = Day(args, "until"), LetterDocId = letter, Notes = Str(args, "notes"),
                    });
                    return r.Ok ? BoardToolResult.Ok($"Saved: {r.Data!.Name} · {r.Data.Status}{(r.Data.MayName ? " (may be named)" : "")}. Under {u.FullName}'s name, via Claude.") : BoardToolResult.Fail(r.Message ?? "Not saved.");
                }
                default: return BoardToolResult.Fail("There is no Content Planner tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }
}
