using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Marketing → Content Planner for Claude (keywords.view, keywords.edit to write): the week by platform with its empty
/// slots, one piece, the pillar mix and the series. Claude plans and drafts pieces and fills slots; it never posts,
/// and it records a post's link only when the person says they posted it.
/// </summary>
public class ContentPlannerTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "content_week", "content_piece", "content_mix", "content_series", "content_piece_save", "content_week_save", "content_mark_posted",
    };

    private readonly IContentPlannerService _planner;

    public ContentPlannerTools(IContentPlannerService planner) => _planner = planner;

    public bool Handles(string name) => Names.Contains(name);

    private static ContentActor Actor(ConnectedUser u) => new() { UserId = u.UserId, CanEdit = Has(u, "keywords.edit"), ViaClaude = true };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "keywords.view")) return System.Array.Empty<BoardTool>();
        var pillars = ContentPlannerRules.Pillars.Select(p => p.Key).ToArray();
        var tools = new List<BoardTool>
        {
            Tool("content_week", "Content week", "One week of the Content Planner (Monday to Sunday, India time): for every platform and day the pieces with their time, pillar and status, " +
                 "and the empty slots of the weekly rhythm that nothing fills yet; the week's theme and recording session; pieces of the week with no time yet.", true,
                ("date", S("Any day of the week, yyyy-MM-dd. Default: this week."), false),
                ("voice", E("Only this voice.", ContentPlannerRules.Voices), false),
                ("pillar", E("Only this pillar.", pillars), false)),
            Tool("content_piece", "One piece", "Everything about one piece: pillar, series, voice, week, main text, recording, and each platform with its India time, how it goes out and its status.", true,
                ("id", S("The piece's contentId from content_week."), true)),
            Tool("content_mix", "Pillar mix", "One month: pieces per pillar against the playbook's share, series with planned and posted pieces, slots filled, pieces in the founder's voice, and posts waiting for a person.", true,
                ("month", S("yyyy-MM. Default: this month."), false)),
            Tool("content_series", "Series", "The series pieces can belong to (A day with Vita, The 1,000 counter…), with their pillar, platforms and rhythm.", true),
        };
        if (Has(u, "keywords.edit"))
        {
            var channel = new JsonObject
            {
                ["type"] = "object",
                ["properties"] = new JsonObject
                {
                    ["platform"] = E("The platform.", ContentPlannerRules.Platforms.Select(p => p.Key).ToArray()),
                    ["when"] = S("India date and time, yyyy-MM-ddTHH:mm, e.g. 2027-01-04T10:30. Leave out while not scheduled."),
                    ["mode"] = E("direct: the CMS posts it (Instagram, Facebook, Google Business); hand: a person posts it.", ContentPlannerRules.Modes),
                    ["status"] = E("The platform's status. Never posted here: use content_mark_posted.", "draft", "review", "approved", "scheduled", "skipped"),
                },
                ["required"] = new JsonArray("platform"),
                ["additionalProperties"] = false,
            };
            tools.Add(Tool("content_piece_save", "Plan or change a piece", "Adds a piece to the plan (no id) or changes one (with id). Give the whole list of platforms when you change them: a platform left out is taken off. " +
                 "To fill an empty slot, give that slot's platform and its day and time. Write only what the person asked for, in their tone; never invent facts, figures, names or results, " +
                 "never name a hospital or doctor unless the person says they agreed, and keep anything not measured as the person's opinion. Claude cannot approve, post or delete.", false,
                ("title", S("The piece's title."), true),
                ("id", S("The piece's contentId, to change it."), false),
                ("pillar", E("The playbook pillar.", pillars), false),
                ("voice", E("Whose voice: founder (Tasquil's own profile), nexeagle or doctordekho page.", ContentPlannerRules.Voices), false),
                ("series_id", S("The series' id from content_series."), false),
                ("week", S("Any day of the week it belongs to, yyyy-MM-dd. Left out: the week of its first platform time."), false),
                ("main_text", S("The main text, written once; each platform's own version is written in Brand Studio."), false),
                ("recording", S("The recording it is cut from, e.g. \"Sat 2 Jan session, clip 2\"."), false),
                ("stage", E("Stage. Leave out to keep it.", "idea", "brief", "writing", "review"), false),
                ("site", E("The site it is for; default nexeagle.", "nexeagle", "doctordekho"), false),
                ("channels", new JsonObject { ["type"] = "array", ["items"] = channel, ["description"] = "The platforms, each with its time." }, false)));
            tools.Add(Tool("content_week_save", "Set a week's theme", "Sets one week's theme and recording session.", false,
                ("date", S("Any day of the week, yyyy-MM-dd."), true),
                ("theme", S("The week's theme, e.g. \"Meet Vita\"."), false),
                ("recording_at", S("The recording session, India time yyyy-MM-ddTHH:mm."), false),
                ("recording_note", S("What is recorded, e.g. \"long video, 5 clips, 3 Vita screen recordings\"."), false)));
            tools.Add(Tool("content_mark_posted", "Record a post's link", "Records that a person posted one platform of a piece by hand, with the post's link. Use only when the person tells you they posted it and gives the link.", false,
                ("channel_id", S("The platform's channelId from content_piece."), true),
                ("url", S("The post's link."), true)));
        }
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "keywords.view")) return BoardToolResult.Fail("Your role does not open the content plan.");
        if (name is "content_piece_save" or "content_week_save" or "content_mark_posted" && !Has(u, "keywords.edit"))
            return BoardToolResult.Fail("Your role can look at the content plan but not change it.");
        try
        {
            var actor = Actor(u);
            switch (name)
            {
                case "content_week":
                {
                    var day = Day(args, "date") ?? TodayIndia();
                    var w = await _planner.WeekAsync(day, Str(args, "voice"), Str(args, "pillar"));
                    return Json($"Week of {w.WeekStart:d MMM yyyy}: {w.SlotsFilled} of {w.Slots} rhythm slots filled. Times are India time.", Compact(w));
                }
                case "content_piece":
                    return FromResult(await _planner.PieceAsync(NeedId(args, "id")), "The piece. Times are India time.");
                case "content_mix":
                {
                    var m = Str(args, "month");
                    var first = TodayIndia();
                    if (!string.IsNullOrWhiteSpace(m))
                    {
                        if (!DateOnly.TryParseExact(m.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out first))
                            throw new InputException("month is yyyy-MM, e.g. 2027-01.");
                    }
                    return Json("The month's pillar mix (shares of pieces with a pillar) against the playbook.", await _planner.MixAsync(first.Year, first.Month));
                }
                case "content_series":
                    return Json("Series in the planner.", await _planner.SeriesAsync());
                case "content_piece_save":
                {
                    var idText = Str(args, "id");
                    Guid? id = string.IsNullOrWhiteSpace(idText) ? null : NeedId(args, "id");
                    var save = new PlannerPieceSave
                    {
                        Title = Need(args, "title"),
                        Pillar = Str(args, "pillar"),
                        Voice = Str(args, "voice"),
                        SeriesId = string.IsNullOrWhiteSpace(Str(args, "series_id")) ? null : NeedId(args, "series_id"),
                        WeekStart = Day(args, "week"),
                        MainText = Str(args, "main_text"),
                        RecordingNote = Str(args, "recording"),
                        Stage = Str(args, "stage"),
                        Site = Str(args, "site"),
                        Channels = Channels(args),
                    };
                    if (save.Stage is "ready" or "published") throw new InputException("A person approves and publishes; Claude can move a piece up to review.");
                    if (id.HasValue && save.Channels == null)
                    {
                        // Keep the platforms as they are when none are given.
                        var current = await _planner.PieceAsync(id.Value);
                        if (current.Ok && current.Data != null)
                            save.Channels = current.Data.Channels.Where(c => c.Status != "posted")
                                .Select(c => new PlannerChannelSave { Platform = c.Platform, When = c.When, Mode = c.Mode, Status = c.Status }).ToList();
                    }
                    var r = await _planner.SavePieceAsync(actor, id, save);
                    return r.Ok ? Json((r.Message ?? "Saved.") + " Under your name, via Claude. Nothing is posted.", r.Data) : BoardToolResult.Fail(r.Message ?? "The piece could not be saved.");
                }
                case "content_week_save":
                {
                    var day = Day(args, "date") ?? throw new InputException("date is needed.");
                    var r = await _planner.SaveWeekAsync(actor, day, new PlannerWeekSave { Theme = Str(args, "theme"), RecordingAt = Str(args, "recording_at"), RecordingNote = Str(args, "recording_note") });
                    return r.Ok ? Json("Week saved.", new { r.Data!.WeekStart, r.Data.Theme, r.Data.RecordingAt, r.Data.RecordingNote }) : BoardToolResult.Fail(r.Message ?? "The week could not be saved.");
                }
                case "content_mark_posted":
                    return FromResult(await _planner.MarkPostedAsync(actor, NeedId(args, "channel_id"), Need(args, "url")), "Recorded as posted.");
                default:
                    return BoardToolResult.Fail("Unknown tool.");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static List<PlannerChannelSave>? Channels(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("channels", out var arr)) return null;
        if (arr.ValueKind != JsonValueKind.Array) throw new InputException("channels is a list of platforms.");
        var list = new List<PlannerChannelSave>();
        foreach (var c in arr.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) throw new InputException("Each entry of channels has a platform.");
            list.Add(new PlannerChannelSave { Platform = Need(c, "platform"), When = Str(c, "when"), Mode = Str(c, "mode"), Status = Str(c, "status") });
        }
        return list;
    }

    /// <summary>The week without empty rows and days, so the answer stays short.</summary>
    private static object Compact(PlannerWeekDto w) => new
    {
        weekStart = w.WeekStart,
        theme = w.Theme,
        recordingAt = w.RecordingAt,
        recordingNote = w.RecordingNote,
        slots = w.Slots,
        slotsFilled = w.SlotsFilled,
        review = w.Review,
        scheduled = w.Scheduled,
        byHandDue = w.ByHandDue,
        platforms = w.Rows.Select(r => new
        {
            platform = r.Platform,
            days = r.Cells.Where(c => c.Pieces.Count > 0 || c.EmptySlots.Count > 0).Select(c => new
            {
                day = c.Day.ToString("ddd d MMM", CultureInfo.InvariantCulture),
                date = c.Day,
                pieces = c.Pieces.Count == 0 ? null : c.Pieces,
                emptySlots = c.EmptySlots.Count == 0 ? null : c.EmptySlots,
            }).ToList(),
        }).Where(r => r.days.Count > 0).ToList(),
        unscheduled = w.Unscheduled.Count == 0 ? null : w.Unscheduled,
    };
}
