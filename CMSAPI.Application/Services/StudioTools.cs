using System.Text;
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
        "studio_questions", "studio_brief", "studio_add_question", "studio_save_answer", "studio_save_piece",
    };

    private static readonly string[] Views = { "open", "New", "Writing", "Review", "Approved", "Done", "Skipped", "all" };

    private readonly IBrandStudioService _studio;

    public StudioTools(IBrandStudioService studio) => _studio = studio;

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
                ("search", S("Words the question contains."), false)),
            Tool("studio_brief", "Brand Studio brief", "One question's brief: demand, related searches, the page to link, the rules to keep to, the answer so far with its checks, " +
                 "and each channel's post with its limits and checks. Read it before writing.", true,
                ("id", S("The question's id from studio_questions."), true)),
        };
        if (Has(u, "brand.write"))
        {
            tools.Add(Tool("studio_add_question", "Add a question", "Adds a question people ask to the bank (or brings a skipped one back).", false,
                ("brand", E("doctordekho or nexeagle.", StudioRules.Brands), true), ("question", S("The question, as people ask it."), true)));
            tools.Add(Tool("studio_save_answer", "Write the answer", "Saves the one answer for a question, which every channel post is made from. Keep to the brief's rules: " +
                 "for health, general information only, no doses, no promises, say when to see a doctor, and name the sources. Facts only from the brief, the Health Wiki or " +
                 "the named sources; never invent. submit true sends it for review (a doctor or editor for health, a manager for the rest); ask the person before submitting.", false,
                ("id", S("The question's id."), true), ("body", S("The answer, up to 4,000 characters."), true),
                ("sources", S("Where the facts come from: Health Wiki article, WHO, ICMR, NHS, a medical body, or the NexEagle website."), false),
                ("submit", B("Send it for review after saving."), false)));
            tools.Add(Tool("studio_save_piece", "Write a channel post", "Saves the post for one channel from the answer, as a draft. It is not posted: a person sends Facebook and " +
                 "Instagram to Compose, posts to Google after approval, and posts the rest by hand.", false,
                ("id", S("The question's id."), true),
                ("channel", E("facebook, instagram, gbp, reddit, quora, linkedin, substack, youtube or googleads.", StudioRules.Channels.Select(c => c.Id).ToArray()), true),
                ("body", S("The post (not for googleads)."), false),
                ("title", S("The title, for reddit, substack and youtube."), false),
                ("headlines", S("For googleads: three headlines of up to 30 characters, one per line."), false),
                ("descriptions", S("For googleads: two descriptions of up to 90 characters, one per line."), false)));
        }
        return tools;
    }

    private static StudioActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = u.FullName, CanWrite = Has(u, "brand.write"), ViaClaude = true,
    };

    private static List<string> Lines(string? text) =>
        (text ?? string.Empty).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "brand.view")) return BoardToolResult.Fail("Your role does not include Brand Studio.");
        if (name is "studio_add_question" or "studio_save_answer" or "studio_save_piece" && !Has(u, "brand.write"))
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
                    var r = await _studio.QuestionsAsync(Actor(u), brand, status, Str(args, "search"));
                    return r.Ok ? Questions(r.Data!, brand, status) : BoardToolResult.Fail(r.Message ?? "The questions could not be read.");
                }
                case "studio_brief":
                {
                    var r = await _studio.QuestionAsync(Actor(u), NeedId(args, "id"));
                    return r.Ok ? Brief(r.Data!) : BoardToolResult.Fail(r.Message ?? "Not found.");
                }
                case "studio_add_question":
                {
                    var r = await _studio.AddAsync(Actor(u), new StudioAddRequest { Brand = Need(args, "brand").ToLowerInvariant(), Question = Need(args, "question") });
                    return r.Ok ? BoardToolResult.Ok($"{r.Message} \"{r.Data!.Question}\" (id {r.Data.QuestionId}).") : BoardToolResult.Fail(r.Message ?? "Not added.");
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
        sb.AppendLine("(id · question · searches a month · enquiries in 30 days · health · status · posts out)");
        foreach (var q in d.Items.Take(60))
            sb.AppendLine($"- {q.QuestionId} · {q.Question} · {(q.Searches?.ToString("N0") ?? "-")} · {q.Asked} · {(q.IsHealth ? "health" : "-")} · {q.Status} · {q.Posted}/{q.Pieces}");
        if (d.Items.Count > 60) sb.AppendLine($"…and {d.Items.Count - 60} more; narrow with search.");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Brief(StudioDetailDto d)
    {
        var q = d.Question;
        var sb = new StringBuilder();
        sb.AppendLine($"Question: {q.Question} ({(q.Brand == "nexeagle" ? "NexEagle" : "Doctor Dekho")}{(q.IsHealth ? ", health" : string.Empty)}; status {q.Status}).");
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
            var limit = p.Channel == "googleads" ? "3 headlines ≤30, 2 descriptions ≤90" : $"{p.Max:N0} chars" + (p.TitleMax > 0 ? $", title ≤{p.TitleMax}" : string.Empty);
            sb.AppendLine($"- {p.Channel} · {limit} · {p.Status} · {p.Hint}");
            if (p.Status != "None" && p.Body.Length > 0) sb.AppendLine("  Now: " + (p.Title != null ? p.Title + " — " : string.Empty) + p.Body.Replace("\n", " / "));
            if (p.Must.Count > 0) sb.AppendLine("  Must change: " + string.Join(" ", p.Must));
        }
        return BoardToolResult.Ok(sb.ToString());
    }
}
