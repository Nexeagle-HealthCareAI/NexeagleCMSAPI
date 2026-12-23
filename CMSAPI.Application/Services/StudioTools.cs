using System.Text;
using System.Text.Json.Nodes;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Brand Studio for Claude (brand.view): the question bank and each question's brief. With brand.write Claude adds
/// questions and writes the answer and the channel posts as drafts, and may send an answer for review. Claude never
/// approves and never posts: a doctor or editor approves health answers, a manager the rest, and a person posts.
/// </summary>
public class StudioTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "studio_questions", "studio_brief", "studio_add_question", "studio_save_answer", "studio_save_piece", "studio_plan", "studio_to_planner",
    };

    private static readonly string[] Writes = { "studio_add_question", "studio_save_answer", "studio_save_piece", "studio_plan", "studio_to_planner" };

    private static readonly string[] Views = { "open", "New", "Writing", "Review", "Approved", "Done", "Skipped", "all" };

    private readonly IBrandStudioService _studio;
    private readonly IContentPlannerService? _planner;

    public StudioTools(IBrandStudioService studio, IContentPlannerService? planner = null)
    {
        _studio = studio;
        _planner = planner;
    }

    private static (string Name, JsonObject Schema, bool Required)[] PlanArgs() => new[]
    {
        ("pillar", E("The playbook pillar: proof, vita, doctors, patients, founder or data.", StudioRules.Pillars), false),
        ("series_id", S("A series id from content_series, when it belongs to one."), false),
        ("voice", E("Who it is from: founder (Tasquil), nexeagle or doctordekho.", StudioRules.Voices), false),
        ("week", S("Any day of the week it is planned for, yyyy-MM-dd (kept as that Monday)."), false),
    };

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "brand.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("studio_questions", "Brand Studio questions", "The questions people search for and ask in enquiries, for Doctor Dekho or NexEagle, best first: " +
                 "monthly searches, how many enquiries asked it in 30 days, and where its answer stands.", true,
                ("brand", E("doctordekho (the default) or nexeagle.", StudioRules.Brands), false),
                ("view", E("open (the default: not done or skipped), a status, or all.", Views), false),
                ("kind", E("question or idea; both when left out.", StudioRules.Kinds), false),
                ("search", S("Words the question contains."), false)),
            Tool("studio_brief", "Brand Studio brief", "One question's brief: demand, related searches, the page to link, the rules to keep to, the answer so far with its checks, " +
                 "and each channel's post with its limits and checks. Read it before writing.", true,
                ("id", S("The question's id from studio_questions."), true)),
        };
        if (Has(u, "brand.write"))
        {
            tools.Add(Tool("studio_add_question", "Add a question or idea", "Adds a question people ask, or an idea for a post (kind idea), to the bank, or brings a " +
                 "skipped one back. An idea can carry the playbook's pillar, series, voice and week. Nothing is posted.", false,
                new[]
                {
                    ("brand", E("doctordekho or nexeagle.", StudioRules.Brands), true), ("question", S("The question as people ask it, or the idea in a line."), true),
                    ("kind", E("question (the default) or idea.", StudioRules.Kinds), false),
                }.Concat(PlanArgs()).ToArray()));
            tools.Add(Tool("studio_plan", "Set pillar, series, voice and week", "Sets where a question or idea sits in the Content Playbook; fields left out are cleared.", false,
                new[] { ("id", S("The question's or idea's id."), true) }.Concat(PlanArgs()).ToArray()));
            tools.Add(Tool("studio_save_answer", "Write the answer", "Saves the one answer for a question, which every channel post is made from. Keep to the brief's rules: " +
                 "for health, general information only, no doses, no promises, say when to see a doctor, and name the sources. Facts only from the brief, the Health Wiki or " +
                 "the named sources; never invent. submit true sends it for review (a doctor or editor for health, a manager for the rest); ask the person before submitting.", false,
                ("id", S("The question's id."), true), ("body", S("The answer, up to 4,000 characters."), true),
                ("sources", S("Where the facts come from: Health Wiki article, WHO, ICMR, NHS, a medical body, or the NexEagle website."), false),
                ("submit", B("Send it for review after saving."), false)));
            tools.Add(Tool("studio_save_piece", "Write a channel post", "Saves the post for one channel from the answer, as a draft. It is not posted: a person sends Facebook and " +
                 "Instagram to Compose, posts to Google after approval, and posts the rest by hand.", false,
                ("id", S("The question's id."), true),
                ("channel", E("facebook, instagram, gbp, reddit, quora, linkedin, substack, youtube (a Short) or googleads; for NexEagle also x, wachannel " +
                              "(WhatsApp Channel), ytvideo (a longer YouTube video) and reel (Instagram Reel script).", StudioRules.Channels.Select(c => c.Id).ToArray()), true),
                ("body", S("The post (not for googleads). x: a thread puts a line with --- between posts. ytvideo: the description. reel: the beats, one a line."), false),
                ("title", S("The title, for reddit, substack, youtube and ytvideo; for reel the hook said in the first 3 seconds."), false),
                ("tags", S("For ytvideo: up to 15 tags, one per line."), false),
                ("caption", S("For reel: the caption, up to 2,200 characters."), false),
                ("headlines", S("For googleads: three headlines of up to 30 characters, one per line."), false),
                ("descriptions", S("For googleads: two descriptions of up to 90 characters, one per line."), false)));
            if (Has(u, "keywords.edit"))
                tools.Add(Tool("studio_to_planner", "Send to Content Planner", "Makes or updates the Content Planner piece for a question or idea: its title, pillar, " +
                     "series, voice and week, the answer as main text, and a platform for each channel with a post written (times already set there are kept). " +
                     "Nothing is posted.", false, ("id", S("The question's or idea's id."), true)));
        }
        return tools;
    }

    private static StudioActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = u.FullName, CanWrite = Has(u, "brand.write"), CanPlan = Has(u, "keywords.edit"), ViaClaude = true,
    };

    private static List<string> Lines(string? text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "brand.view")) return BoardToolResult.Fail("Your role does not include Brand Studio.");
        if (Writes.Contains(name) && !Has(u, "brand.write"))
            return BoardToolResult.Fail("Your role can read Brand Studio but not write in it.");
        try
        {
            switch (name)
            {
                case "studio_questions":
                {
                    var brand = Str(args, "brand")?.Trim().ToLowerInvariant() ?? "doctordekho";
                    var view = Str(args, "view")?.Trim();
                    var status = view == null ? "open" : Views.FirstOrDefault(v => string.Equals(v, view, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InputException("view is open, New, Writing, Review, Approved, Done, Skipped or all.");
                    var kind = Str(args, "kind")?.Trim().ToLowerInvariant();
                    if (kind != null && !StudioRules.Kinds.Contains(kind)) throw new InputException("kind is question or idea.");
                    var r = await _studio.QuestionsAsync(Actor(u), brand, status, Str(args, "search"));
                    if (r.Ok && kind != null) r.Data!.Items = r.Data.Items.Where(q => q.Kind == kind).ToList();
                    return r.Ok ? Questions(r.Data!, brand, status) : BoardToolResult.Fail(r.Message ?? "The questions could not be read.");
                }
                case "studio_brief":
                {
                    var r = await _studio.QuestionAsync(Actor(u), NeedId(args, "id"));
                    return r.Ok ? Brief(r.Data!) : BoardToolResult.Fail(r.Message ?? "Not found.");
                }
                case "studio_add_question":
                {
                    var req = new StudioAddRequest { Brand = Need(args, "brand").ToLowerInvariant(), Question = Need(args, "question"), Kind = Str(args, "kind") };
                    Plan(args, req);
                    var r = await _studio.AddAsync(Actor(u), req);
                    return r.Ok ? BoardToolResult.Ok($"{r.Message} {(r.Data!.Kind == "idea" ? "Idea" : "Question")} \"{r.Data.Question}\" (id {r.Data.QuestionId}){PlanText(r.Data)}. Under {u.FullName}'s name, via Claude.")
                        : BoardToolResult.Fail(r.Message ?? "Not added.");
                }
                case "studio_plan":
                {
                    var f = new StudioPlanFields();
                    Plan(args, f);
                    var r = await _studio.SavePlanAsync(Actor(u), NeedId(args, "id"), f);
                    return r.Ok ? BoardToolResult.Ok($"Saved{PlanText(r.Data!.Question)}.") : BoardToolResult.Fail(r.Message ?? "Not saved.");
                }
                case "studio_to_planner":
                {
                    if (_planner == null || !Has(u, "keywords.edit")) return BoardToolResult.Fail("Adding to the Content Planner needs \"Edit keywords\" as well.");
                    var r = await _studio.ToPlannerAsync(Actor(u), NeedId(args, "id"), _planner);
                    return r.Ok ? BoardToolResult.Ok($"{r.Message} Planner piece {r.Data!.Question.ContentId}; times are set in the planner (content_piece_save). Nothing is posted.")
                        : BoardToolResult.Fail(r.Message ?? "Not added.");
                }
                case "studio_save_answer":
                {
                    var submit = Bool(args, "submit");
                    var r = await _studio.SaveAnswerAsync(Actor(u), NeedId(args, "id"),
                        new StudioAnswerSave { Body = Need(args, "body"), SourcesText = Str(args, "sources"), Submit = submit });
                    if (!r.Ok) return BoardToolResult.Fail(r.Message ?? "Not saved.");
                    var a = r.Data!.Answer!;
                    var sb = new StringBuilder(submit ? "Saved and sent for review" : "Saved as a draft");
                    sb.Append($" under {u.FullName}'s name, marked via Claude.");
                    if (a.Must.Count > 0) sb.Append(" Must change before review: " + string.Join(" ", a.Must));
                    if (a.Should.Count > 0) sb.Append(" Look at: " + string.Join(" ", a.Should));
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "studio_save_piece":
                {
                    var channel = Need(args, "channel").ToLowerInvariant();
                    var r = await _studio.SavePieceAsync(Actor(u), NeedId(args, "id"), channel, new StudioPieceSave
                    {
                        Body = Str(args, "body") ?? string.Empty, Title = Str(args, "title"),
                        Headlines = Lines(Str(args, "headlines")), Descriptions = Lines(Str(args, "descriptions")),
                        Tags = Lines(Str(args, "tags")), Caption = Str(args, "caption"),
                    });
                    if (!r.Ok) return BoardToolResult.Fail(r.Message ?? "Not saved.");
                    var p = r.Data!.Pieces.First(x => x.Channel == channel);
                    var sb = new StringBuilder($"Saved the {p.Label} draft. Nothing is posted.");
                    if (p.Must.Count > 0) sb.Append(" Must change: " + string.Join(" ", p.Must));
                    if (p.Should.Count > 0) sb.Append(" Look at: " + string.Join(" ", p.Should));
                    return BoardToolResult.Ok(sb.ToString());
                }
                default: return BoardToolResult.Fail("There is no Brand Studio tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static BoardToolResult Questions(StudioListDto d, string brand, string view)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{(brand == "nexeagle" ? "NexEagle" : "Doctor Dekho")} question bank: " +
                      string.Join(", ", d.Counts.Where(c => c.Value > 0).Select(c => $"{c.Value} {c.Key}")) + ".");
        if (d.Items.Count == 0) { sb.AppendLine($"Nothing in \"{view}\"."); return BoardToolResult.Ok(sb.ToString()); }
        sb.AppendLine("(id · kind · question or idea · searches a month · enquiries in 30 days · health · status · posts out · pillar, week)");
        foreach (var q in d.Items.Take(60))
            sb.AppendLine($"- {q.QuestionId} · {q.Kind} · {q.Question} · {(q.Searches?.ToString("N0") ?? "-")} · {q.Asked} · {(q.IsHealth ? "health" : "-")} · {q.Status} · {q.Posted}/{q.Pieces}" +
                          $" · {q.Pillar ?? "-"}, {(q.WeekStart?.ToString("d MMM") ?? "-")}");
        if (d.Items.Count > 60) sb.AppendLine($"…and {d.Items.Count - 60} more; narrow with search.");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Brief(StudioDetailDto d)
    {
        var q = d.Question;
        var sb = new StringBuilder();
        sb.AppendLine($"{(q.Kind == "idea" ? "Idea" : "Question")}: {q.Question} ({(q.Brand == "nexeagle" ? "NexEagle" : "Doctor Dekho")}{(q.IsHealth ? ", health" : string.Empty)}; status {q.Status}).");
        if (q.Pillar != null || q.SeriesId != null || q.Voice != null || q.WeekStart != null || q.ContentId != null)
            sb.AppendLine($"Playbook:{PlanText(q)}{(q.ContentId != null ? $"; Content Planner piece {q.ContentId}" : string.Empty)}.");
        sb.AppendLine($"Demand: {(q.Searches?.ToString("N0") ?? "unknown")} searches a month; asked in {q.Asked} enquiries in 30 days. Found from: {string.Join(", ", q.Sources)}.");
        sb.AppendLine("Link to: " + (d.Link ?? "no page chosen yet; ask the person which page to link."));
        if (d.Related.Count > 0) sb.AppendLine("Related searches: " + string.Join("; ", d.Related.Select(r => r.Searches == null ? r.Text : $"{r.Text} ({r.Searches:N0})")));
        sb.AppendLine("Rules:");
        foreach (var g in d.Guidance) sb.AppendLine("- " + g);
        if (d.Answer == null) sb.AppendLine("Answer: not written yet.");
        else
        {
            sb.AppendLine($"Answer ({d.Answer.Status}, by {d.Answer.WrittenBy}{(d.Answer.ApprovedBy != null ? ", approved by " + d.Answer.ApprovedBy : string.Empty)}):");
            sb.AppendLine(d.Answer.Body);
            if (!string.IsNullOrWhiteSpace(d.Answer.SourcesText)) sb.AppendLine("Sources: " + d.Answer.SourcesText);
            if (d.Answer.ReviewNote != null) sb.AppendLine("Reviewer asked: " + d.Answer.ReviewNote);
            if (d.Answer.Must.Count > 0) sb.AppendLine("Must change: " + string.Join(" ", d.Answer.Must));
            if (d.Answer.Should.Count > 0) sb.AppendLine("Look at: " + string.Join(" ", d.Answer.Should));
        }
        sb.AppendLine("Channels (channel · limit · status · how it goes out):");
        foreach (var p in d.Pieces)
        {
            var limit = p.Channel switch
            {
                "googleads" => "3 headlines ≤30, 2 descriptions ≤90",
                "x" => "posts ≤280, a thread up to 6 split by ---",
                "ytvideo" => "title ≤100, description ≤4,000, up to 15 tags",
                "reel" => "hook ≤100 as title, 3 to 5 beats, caption ≤2,200",
                _ => $"{p.Max:N0} chars" + (p.TitleMax > 0 ? $", title ≤{p.TitleMax}" : string.Empty),
            };
            sb.AppendLine($"- {p.Channel} · {limit} · {p.Status} · {p.Hint}");
            if (p.Status != "None" && p.Body.Length > 0) sb.AppendLine("  Now: " + (p.Title != null ? p.Title + " — " : string.Empty) + p.Body.Replace("\n", " / "));
            if (p.Tags.Count > 0) sb.AppendLine("  Tags: " + string.Join(", ", p.Tags));
            if (!string.IsNullOrEmpty(p.Caption)) sb.AppendLine("  Caption: " + p.Caption.Replace("\n", " / "));
            if (p.Must.Count > 0) sb.AppendLine("  Must change: " + string.Join(" ", p.Must));
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static void Plan(JsonElement args, StudioPlanFields f)
    {
        f.Pillar = Str(args, "pillar");
        f.Voice = Str(args, "voice");
        f.WeekStart = Day(args, "week");
        var sid = Str(args, "series_id");
        f.SeriesId = string.IsNullOrWhiteSpace(sid) ? null
            : Guid.TryParse(sid, out var g) ? g : throw new InputException($"series_id \"{sid}\" is not an id from content_series.");
    }

    private static string PlanText(StudioQuestionDto q)
    {
        var parts = new List<string>();
        if (q.Pillar != null) parts.Add("pillar " + q.Pillar);
        if (q.SeriesName != null) parts.Add("series " + q.SeriesName);
        if (q.Voice != null) parts.Add("voice " + q.Voice);
        if (q.WeekStart != null) parts.Add($"week of {q.WeekStart:d MMM}");
        return parts.Count == 0 ? string.Empty : " · " + string.Join(", ", parts);
    }
}
