using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The 1,000-doctor drive for Claude (keywords.view): the counter by platform and state, the latest joins and the
/// links. With keywords.edit Claude makes a link for a platform and post. Claude never messages a doctor from here.
/// </summary>
public class DriveTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "drive_overview", "drive_links", "drive_link_create" };

    private readonly IDriveService _drive;

    public DriveTools(IDriveService drive) => _drive = drive;

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "keywords.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("drive_overview", "1,000-doctor drive", "The drive's counter: doctors joined, demo booked and live against the target, by platform (with the post " +
                 "that brought the most) and by state, and the latest joins with their stage. Use these numbers, dated, for the 1,000 counter post.", true),
            Tool("drive_links", "Drive links", "Every drive link: its code, platform, the planner post it is for, what it opens, the link to share, and joins and live from it.", true),
        };
        if (Has(u, "keywords.edit"))
            tools.Add(Tool("drive_link_create", "Make a drive link", "Makes a link for one platform and post: a WhatsApp chat with \"JOIN <code>\" typed (the default) " +
                 "or the drive page with utm tags. Put the link in that post only.", false,
                ("platform", E("The platform the link is posted on.", DriveRules.Platforms.Select(p => p.Key).ToArray()), true),
                ("content_id", S("The Content Planner piece it is for (contentId from content_week)."), false),
                ("label", S("Where it goes when it is not for one post, e.g. \"channel description\"."), false),
                ("opens", E("whatsapp (the default) or page.", DriveRules.Opens), false)));
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "keywords.view")) return BoardToolResult.Fail("Your role does not include Keywords and the drive.");
        try
        {
            switch (name)
            {
                case "drive_overview": return Overview(await _drive.OverviewAsync());
                case "drive_links":
                {
                    var links = await _drive.LinksAsync();
                    if (links.Count == 0) return BoardToolResult.Ok("No drive links yet.");
                    var sb = new StringBuilder("(code · platform · post · opens · joined · live · link)\n");
                    foreach (var l in links)
                        sb.AppendLine($"- {l.Code} · {l.PlatformLabel} · {l.PieceTitle ?? l.Label ?? "-"} · {l.Opens} · {l.Joined} · {l.Live} · {l.Url ?? "set the WhatsApp number or page in the drive settings"}");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "drive_link_create":
                {
                    if (!Has(u, "keywords.edit")) return BoardToolResult.Fail("Making drive links needs keywords.edit.");
                    Guid? cid = null;
                    if (Str(args, "content_id") is { } c && !string.IsNullOrWhiteSpace(c))
                        cid = Guid.TryParse(c, out var g) ? g : throw new InputException($"content_id \"{c}\" is not an id from content_week.");
                    var r = await _drive.CreateLinkAsync(new DriveActor { UserId = u.UserId, Name = u.FullName, CanEdit = true, ViaClaude = true },
                        new DriveLinkSave { Platform = Need(args, "platform").ToLowerInvariant(), ContentId = cid, Label = Str(args, "label"), Opens = Str(args, "opens") });
                    return r.Ok ? BoardToolResult.Ok($"{r.Message} {r.Data!.PlatformLabel} · {r.Data.PieceTitle ?? r.Data.Label}: {r.Data.Url}. Under {u.FullName}'s name, via Claude.")
                        : BoardToolResult.Fail(r.Message ?? "Not made.");
                }
                default: return BoardToolResult.Fail("There is no drive tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static BoardToolResult Overview(DriveOverviewDto d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"1,000-doctor drive{(d.StartsOn is { } s ? $" (since {s:d MMM yyyy})" : string.Empty)}, as of {TodayIndia():d MMM yyyy}: " +
                      $"{d.Live} live of {d.Target:N0}; {d.Joined} joined, {d.Demo} demo booked, {d.Waiting} waiting for a reply.");
        if (d.Platforms.Count > 0)
        {
            sb.AppendLine("By platform (joined · demo · live · best post):");
            foreach (var p in d.Platforms) sb.AppendLine($"- {p.Label} · {p.Joined} · {p.Demo} · {p.Live} · {p.Best ?? "-"}");
        }
        if (d.Products.Any(p => p.Joined > 0))
            sb.AppendLine("By product wanted (joined · demo · live): " + string.Join(", ", d.Products.Select(p => $"{p.Label} {p.Joined} · {p.Demo} · {p.Live}")) + ".");
        if (d.States.Count > 0) sb.AppendLine("By state: " + string.Join(", ", d.States.Select(x => $"{x.Label} {x.Joined}")) + (d.NoState > 0 ? $"; {d.NoState} with no state yet." : "."));
        if (d.Latest.Count > 0)
        {
            sb.AppendLine("Latest joins (stage · from · city · when):");
            foreach (var j in d.Latest.Take(10)) sb.AppendLine($"- {j.Stage} · {j.PlatformLabel}{(j.Code != null ? " " + j.Code : string.Empty)} · {j.City ?? "-"} · {j.JoinedAt.AddHours(5.5):d MMM HH:mm}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }
}
