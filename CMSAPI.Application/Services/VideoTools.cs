using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Marketing → Videos for Claude (keywords.view): the recordings, what was said with its timings, the plan, versions
/// and changes asked for. With keywords.edit Claude writes the cut plan, asks for a render and writes each platform's
/// texts. Uploading and approving stay with people in the CMS; nothing is posted from here.
/// </summary>
public class VideoTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "video_list", "video_transcript", "video_plan_save", "video_render", "video_texts_save", "video_link_piece" };

    private readonly IVideoService _videos;

    public VideoTools(IVideoService videos) => _videos = videos;

    public bool Handles(string name) => Names.Contains(name);

    private static readonly JsonObject Id = S("The video's id (videoId from video_list).");

    private static JsonObject PlanSchema() => new()
    {
        ["type"] = "object",
        ["description"] =
            "The cut plan. keep: the parts of the raw clip to keep, in playing order, [{from, to}] in seconds on the raw clip (cut " +
            "retakes, long pauses, 'umm', false starts; leave about 0.1 s before and after words). captions: {on, style: bold|box|yellow, " +
            "position: bottom|middle, maxWords 2-7, lines: [] to make them from the spoken words or [{from,to,text}] on the finished " +
            "video's clock, fix: {heard: written} spellings}. hook: {text, seconds} opening title (under 90 letters). nameStrip: " +
            "{name, title, at, seconds}. ending: {lines: up to 4, seconds} closing card. logo: true puts the brand's logo in the corner. " +
            "music: {assetId, volume 0.02-0.4} or null. shapes: any of 9x16 (Reels, Shorts, Status), 16x9 (YouTube), 1x1 (feed). " +
            "fit: {shape: fill|blur}. focusX, focusY 0-1: where to keep when cropping. cleanVoice: true. notes: why these cuts.",
        ["additionalProperties"] = true,
    };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "keywords.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("video_list", "Videos", "The recordings in Marketing → Videos: id, title, brand, status (uploading, uploaded, transcribing, ready, " +
                 "rendering, review, approved, failed), length, versions, approved version and the planner piece. And whether the video worker is running.", true),
            Tool("video_transcript", "Video transcript and plan", "One recording: what was said, sentence by sentence with start and end seconds " +
                 "(or every word with its times between from and to), the current plan, versions, changes asked for that are not done yet, the " +
                 "platform texts and the content checks. Read this before writing a plan.", true,
                ("video_id", Id, true),
                ("words", B("true for every word with its times, to place cuts exactly. Use with from and to."), false),
                ("from", N("With words: start second on the raw clip."), false),
                ("to", N("With words: end second on the raw clip."), false)),
        };
        if (Has(u, "keywords.edit"))
        {
            tools.Add(Tool("video_plan_save", "Save a video's cut plan", "Saves the cut plan for a recording that is written out (status ready, review, " +
                 "approved or failed). Each save is a new plan version; the person then renders it or asks you to. Show the person the hook, " +
                 "name strip and closing lines before saving if they are new.", false,
                ("video_id", Id, true), ("plan", PlanSchema(), true)));
            tools.Add(Tool("video_render", "Render a video", "Sends the saved plan to the video worker, which makes one file per shape as a new version " +
                 "for people to look at in the CMS. It takes about a minute per minute of video per shape.", false, ("video_id", Id, true)));
            tools.Add(Tool("video_texts_save", "Save a video's texts", "The texts that go with the video: the YouTube title (up to 100) and description " +
                 "(up to 5,000), the caption for Instagram, Facebook and Shorts (up to 2,200) and tags. Same voice and guardrails as the Content Playbook.", false,
                ("video_id", Id, true),
                ("youtube_title", S("YouTube title."), false),
                ("youtube_description", S("YouTube description."), false),
                ("caption", S("Caption for Instagram, Facebook and Shorts."), false),
                ("tags", S("Tags, comma separated."), false)));
            tools.Add(Tool("video_link_piece", "Link a video to a planner piece", "Links a recording to the Content Planner piece it is for (contentId " +
                 "from content_week), so Send to Compose puts the approved video on that piece's Facebook or Instagram post.", false,
                ("video_id", Id, true), ("content_id", S("The piece's contentId."), true)));
        }
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "keywords.view")) return BoardToolResult.Fail("Your role does not include Keywords and content.");
        var actor = new VideoActor { UserId = u.UserId, Name = u.FullName, CanEdit = Has(u, "keywords.edit"), ViaClaude = true };
        try
        {
            switch (name)
            {
                case "video_list": return List(await _videos.ListAsync());
                case "video_transcript":
                {
                    var r = await _videos.GetAsync(NeedId(args, "video_id"));
                    if (!r.Ok) return BoardToolResult.Fail(r.Message!);
                    var words = Bool(args, "words");
                    int from = Int(args, "from", 0, 0, 24 * 3600), to = Int(args, "to", 0, 0, 24 * 3600);
                    if (to <= from) to = from + 60;
                    var list = words ? await _videos.WordsAsync(r.Data!.VideoId, from, to) : new List<SpokenWord>();
                    return Transcript(r.Data!, words, list, from, to);
                }
                case "video_plan_save":
                {
                    if (!actor.CanEdit) return BoardToolResult.Fail("Writing plans needs keywords.edit.");
                    if (!args.TryGetProperty("plan", out var p) || p.ValueKind != JsonValueKind.Object) throw new InputException("Send the plan as an object.");
                    VideoPlan? plan;
                    try { plan = JsonSerializer.Deserialize<VideoPlan>(p.GetRawText(), VideoRules.Json); }
                    catch (JsonException e) { throw new InputException("The plan could not be read: " + e.Message); }
                    var r = await _videos.SavePlanAsync(actor, NeedId(args, "video_id"), plan!);
                    return r.Ok ? BoardToolResult.Ok($"{r.Message} Under {u.FullName}'s name, via Claude. Render it with video_render when the person agrees.") : BoardToolResult.Fail(r.Message!);
                }
                case "video_render":
                {
                    if (!actor.CanEdit) return BoardToolResult.Fail("Rendering needs keywords.edit.");
                    var r = await _videos.RenderAsync(actor, NeedId(args, "video_id"));
                    return r.Ok ? BoardToolResult.Ok(r.Message ?? "Rendering.") : BoardToolResult.Fail(r.Message!);
                }
                case "video_texts_save":
                {
                    if (!actor.CanEdit) return BoardToolResult.Fail("Writing texts needs keywords.edit.");
                    var id = NeedId(args, "video_id");
                    var current = await _videos.GetAsync(id);
                    if (!current.Ok) return BoardToolResult.Fail(current.Message!);
                    var t = current.Data!.Texts;
                    if (Str(args, "youtube_title") is { } yt) t.YoutubeTitle = yt;
                    if (Str(args, "youtube_description") is { } yd) t.YoutubeDescription = yd;
                    if (Str(args, "caption") is { } cap) t.Caption = cap;
                    if (Str(args, "tags") is { } tags) t.Tags = tags.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
                    var r = await _videos.SaveTextsAsync(actor, id, t);
                    if (!r.Ok) return BoardToolResult.Fail(r.Message!);
                    var checks = r.Data!.Must.Count + r.Data.Should.Count == 0 ? "Checks: nothing to fix." : "Checks: " + string.Join(" ", r.Data.Must.Concat(r.Data.Should));
                    return BoardToolResult.Ok($"Texts saved under {u.FullName}'s name, via Claude. {checks}");
                }
                case "video_link_piece":
                {
                    if (!actor.CanEdit) return BoardToolResult.Fail("Linking needs keywords.edit.");
                    var cid = NeedId(args, "content_id");
                    var r = await _videos.SaveMetaAsync(actor, NeedId(args, "video_id"), new VideoMetaSave { ContentId = cid });
                    return r.Ok ? BoardToolResult.Ok($"Linked to \"{r.Data!.PieceTitle}\".") : BoardToolResult.Fail(r.Message!);
                }
                default: return BoardToolResult.Fail("There is no video tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string S1(double d) => d.ToString("0.0", CultureInfo.InvariantCulture);

    private static BoardToolResult List(VideoListDto d)
    {
        var sb = new StringBuilder();
        sb.AppendLine(d.WorkerSeenAt is { } seen && seen > DateTime.UtcNow.AddMinutes(-3)
            ? $"Video worker: running ({d.WorkerInfo})."
            : "Video worker: NOT running" + (d.WorkerSeenAt is { } s2 ? $" (last seen {s2.AddHours(5.5):d MMM HH:mm} IST)" : " (never seen)") + ": uploads wait until it is started on the server.");
        if (d.Videos.Count == 0) { sb.Append("No videos yet. People upload recordings in Marketing → Videos."); return BoardToolResult.Ok(sb.ToString()); }
        sb.AppendLine("(id · title · brand · status · length · versions · approved · planner piece)");
        foreach (var v in d.Videos)
            sb.AppendLine($"- {v.VideoId} · {v.Title} · {v.Brand} · {v.Status}{(v.Error != null ? $" ({v.Error})" : "")} · {S1(v.Seconds)} s · {v.Versions} · {(v.ApprovedVersion is { } a ? "v" + a : "-")} · {v.PieceTitle ?? "-"}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Transcript(VideoDetailDto v, bool words, List<SpokenWord> list, int from, int to)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{v.Title} · {v.Brand} · spoken in {v.Lang} · {v.Status} · {S1(v.Seconds)} s · {v.Width}x{v.Height}{(v.People != null ? " · on camera or named: " + v.People : "")}{(v.PieceTitle != null ? " · for: " + v.PieceTitle : "")}");
        if (v.Error != null) sb.AppendLine("Note: " + v.Error);
        if (v.Sentences.Count == 0) sb.AppendLine(v.Status is "uploading" or "uploaded" or "transcribing" ? "Not written out yet." : "Nothing was written out (no sound, or speech to text is off). Captions would need to be written by hand.");
        else if (!words)
        {
            sb.AppendLine("What was said (raw clip seconds):");
            foreach (var s in v.Sentences) sb.AppendLine($"[{S1(s.From)}–{S1(s.To)}] {s.Text}");
        }
        sb.AppendLine();
        if (v.Plan != null) sb.AppendLine($"Plan {v.PlanVersion} ({S1(v.PlanSeconds ?? 0)} s): " + VideoRules.Write(v.Plan));
        else sb.AppendLine("No plan yet.");
        if (v.Versions.Count > 0) sb.AppendLine("Versions: " + string.Join(", ", v.Versions.Select(x => $"v{x.N} {x.Shape} (plan {x.PlanVersion}, {S1(x.Seconds)} s)")) + (v.ApprovedVersion is { } a ? $"; approved: v{a} by {v.ApprovedByName}" : "; none approved"));
        var open = v.Feedback.Where(f => !f.Done).ToList();
        if (open.Count > 0) { sb.AppendLine("Changes asked for (not done yet):"); foreach (var f in open) sb.AppendLine($"- {f.By}{(f.Version is { } n ? $" on v{n}" : "")}: {f.Text}"); }
        if (v.Texts.YoutubeTitle != null || v.Texts.Caption != null) sb.AppendLine("Texts: " + VideoRules.Write(v.Texts));
        if (v.Must.Count > 0) sb.AppendLine("Must fix before approval: " + string.Join(" ", v.Must));
        if (v.Should.Count > 0) sb.AppendLine("Worth a look: " + string.Join(" ", v.Should));
        var text = sb.ToString();
        if (words)
        {
            var w = new StringBuilder($"Words from {from} s to {to} s (word@start-end):\n");
            foreach (var x in list) w.Append($"{x.Text}@{x.From.ToString("0.00", CultureInfo.InvariantCulture)}-{x.To.ToString("0.00", CultureInfo.InvariantCulture)} ");
            if (list.Count == 0) w.Append("No words in that range.");
            var all = text + "\n" + w;
            return BoardToolResult.Ok(all.Length > MaxAnswer ? all[..MaxAnswer] + " …(cut short: ask for a shorter range)" : all);
        }
        return BoardToolResult.Ok(text.Length > MaxAnswer ? text[..MaxAnswer] + " …(cut short: ask for words with from and to)" : text);
    }
}
