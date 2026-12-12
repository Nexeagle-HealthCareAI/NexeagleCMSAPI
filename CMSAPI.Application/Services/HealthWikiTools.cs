using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// The Health Wiki for Claude (health-wiki.manage): read articles, topic requests from doctors and the list of
/// conditions; write and edit drafts; check a draft for SEO; and send it for review. Approving, publishing and
/// taking articles down stay with people: a verified doctor reviews a medical article, an editor a sector
/// update. Everything goes through the same 1HMSAPI rules as the CMS screens, under the person's name.
/// </summary>
public class HealthWikiTools : ICmsToolSet
{
    public const string Permission = "health-wiki.manage";

    private static readonly Regex SlugPattern = new Regex("^[a-z0-9]+(-[a-z0-9]+)*$", RegexOptions.Compiled);
    private static readonly string[] ReservedSlugs = { "new", "contributors", "topics" };
    private static readonly HashSet<string> Names = new HashSet<string>
    {
        "wiki_articles", "wiki_article", "wiki_topic_requests", "wiki_conditions", "wiki_reviewers",
        "wiki_save_draft", "wiki_seo_check", "wiki_send_for_review",
    };

    private readonly IHealthWikiService _wiki;
    private readonly IKeywordsService _keywords;

    public HealthWikiTools(IHealthWikiService wiki, IKeywordsService keywords)
    {
        _wiki = wiki;
        _keywords = keywords;
    }

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, Permission)) return Array.Empty<BoardTool>();
        return new[]
        {
            Tool("wiki_articles", "Health Wiki articles", "Articles on the Doctor Dekho Health Wiki, newest first, with their status (Draft, In review, Published).", true,
                ("status", E("Only this status.", "DRAFT", "IN_REVIEW", "PUBLISHED"), false),
                ("type", E("Only medical articles or sector updates.", "MEDICAL", "SECTOR_UPDATE"), false),
                ("search", S("Only articles whose title or address contains this."), false)),
            Tool("wiki_article", "Open an article", "One article in full: title, description, the text (markdown), sources, condition, author, reviewer and status.", true,
                ("slug", S("The article's address, e.g. kidney-stones-symptoms."), true)),
            Tool("wiki_topic_requests", "Topic requests", "Topics doctors asked the team to write about.", true,
                ("status", E("Only this status.", "SUBMITTED", "NEEDS_DETAIL", "ACCEPTED", "DECLINED", "ARTICLE_STARTED"), false)),
            Tool("wiki_conditions", "Conditions", "The conditions a medical article can be filed under (their addresses), for related_condition.", true),
            Tool("wiki_reviewers", "Doctor reviewers", "Verified doctors who can review a medical article, with their speciality.", true),
            Tool("wiki_save_draft", "Save a draft", "Writes a new draft, or changes a draft that is not yet in review. Give only what should change on an existing draft. " +
                "Medical text must be accurate, plain and cautious, with sources; never invent studies, numbers or doctors. Nothing is published.", false,
                ("slug", S("The address, lowercase words joined by hyphens, e.g. kidney-stones-symptoms. Chosen once, when the draft is first saved."), true),
                ("type", E("MEDICAL (reviewed by a verified doctor) or SECTOR_UPDATE (news about healthcare, approved by an editor, never medical advice). Needed for a new draft.", "MEDICAL", "SECTOR_UPDATE"), false),
                ("title", S("The title readers and Google see. Needed for a new draft."), false),
                ("description", S("One or two sentences shown under the title in search results (about 120 to 160 characters)."), false),
                ("content", S("The article in markdown, with ## subheadings. Needed for a new draft."), false),
                ("related_condition", S("For a medical article: the condition's address from wiki_conditions, or 'none'."), false),
                ("references", S("Sources, one per line."), false),
                ("disclosure", S("A payment, employer or product link relevant to the article, if any."), false)),
            Tool("wiki_seo_check", "SEO check", "Checks a draft or article against the phrase people search for: title, description, headings, depth, keyword use, questions, " +
                "links to Doctor Dekho pages, sources and readability. Adds search demand from Keywords when your role can see it.", true,
                ("slug", S("The article's address."), true),
                ("keyword", S("The main phrase people search for, e.g. kidney stone symptoms or pathri ke lakshan."), true)),
            Tool("wiki_send_for_review", "Send for review", "Sends a draft for review. A medical article goes to a verified doctor (give reviewer unless one is already set); " +
                "a sector update goes to an editor. Ask the person before sending. Claude cannot approve or publish.", false,
                ("slug", S("The draft's address."), true),
                ("reviewer", S("For a medical article: the reviewing doctor's name, from wiki_reviewers."), false)),
        };
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, Permission)) return BoardToolResult.Fail("Your role does not include the Health Wiki.");
        try
        {
            switch (name)
            {
                case "wiki_articles": return await ArticlesAsync(u, args);
                case "wiki_article": return await ArticleAsync(u, Need(args, "slug"));
                case "wiki_topic_requests": return await GetJsonAsync(u, "internal/health-wiki/topic-requests", Q("status", Str(args, "status")), "Topic requests from doctors:");
                case "wiki_conditions": return await ConditionsAsync(u);
                case "wiki_reviewers": return await ReviewersAsync(u);
                case "wiki_save_draft": return await SaveDraftAsync(u, args);
                case "wiki_seo_check": return await SeoAsync(u, Need(args, "slug"), Need(args, "keyword"));
                case "wiki_send_for_review": return await SendForReviewAsync(u, Need(args, "slug"), Str(args, "reviewer"));
                default: return BoardToolResult.Fail("There is no Health Wiki tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    // ── Reading ─────────────────────────────────────────────────────────────────────────────────

    private static string Actor(ConnectedUser u) => u.FullName + " (via Claude)";

    private static string? Q(string key, string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : $"{key}={Uri.EscapeDataString(value.Trim())}";

    /// <summary>1HMSAPI wraps lists ({ articles: [...] }); a bare list is taken as it is.</summary>
    public static JsonArray ListOf(JsonNode? data, string key)
    {
        if (data is JsonArray a) return a;
        if (data is JsonObject o && o[key] is JsonArray inner) return inner;
        return new JsonArray();
    }

    private static string Text(JsonNode? n, string key)
    {
        if (n is not JsonObject o || o[key] is not JsonValue v) return string.Empty;
        if (v.TryGetValue<string>(out var s)) return s;
        if (v.TryGetValue<JsonElement>(out var e)) return e.ValueKind == JsonValueKind.String ? e.GetString() ?? string.Empty : e.ToString();
        return v.ToJsonString();
    }

    private async Task<BoardToolResult> GetJsonAsync(ConnectedUser u, string path, string? query, string note)
    {
        var r = await _wiki.GetAsync(path, query, Actor(u));
        return r.Success ? Json(note, r.Data) : BoardToolResult.Fail(r.Message ?? "The Health Wiki did not answer.");
    }

    private async Task<BoardToolResult> ArticlesAsync(ConnectedUser u, JsonElement args)
    {
        var query = string.Join("&", new[] { Q("status", Str(args, "status")), Q("type", Str(args, "type")) }.Where(q => q != null));
        var r = await _wiki.GetAsync("internal/health-articles", query.Length == 0 ? null : query, Actor(u));
        if (!r.Success) return BoardToolResult.Fail(r.Message ?? "The Health Wiki did not answer.");
        var search = Str(args, "search")?.Trim().ToLowerInvariant();
        var rows = ListOf(r.Data, "articles")
            .Where(a => a != null && (search == null || Text(a, "title").ToLowerInvariant().Contains(search) || Text(a, "slug").Contains(search)))
            .ToList();
        if (rows.Count == 0) return BoardToolResult.Ok("No articles match.");
        var sb = new StringBuilder($"{rows.Count} article{(rows.Count == 1 ? "" : "s")}:\n");
        foreach (var a in rows.Take(100))
        {
            sb.Append("- ").Append(Text(a, "slug")).Append(" · ").Append(Text(a, "title")).Append(" · ").Append(Text(a, "type")).Append(" · ").Append(Text(a, "status"));
            if (Text(a, "holdForReview").Equals("true", StringComparison.OrdinalIgnoreCase)) sb.Append(" · pulled back for review");
            if (!string.IsNullOrEmpty(Text(a, "reviewerComment"))) sb.Append(" · sent back: ").Append(Text(a, "reviewerComment"));
            sb.AppendLine();
        }
        if (rows.Count > 100) sb.AppendLine($"…and {rows.Count - 100} more; narrow with status, type or search.");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<JsonObject?> FindAsync(ConnectedUser u, string slug)
    {
        var r = await _wiki.GetAsync($"internal/health-articles/{Uri.EscapeDataString(slug)}", null, Actor(u));
        if (!r.Success) return null;
        return r.Data is JsonObject o ? (o["article"] as JsonObject ?? o) : null;
    }

    private async Task<BoardToolResult> ArticleAsync(ConnectedUser u, string slug)
    {
        var a = await FindAsync(u, slug.Trim().ToLowerInvariant());
        if (a == null) return BoardToolResult.Fail($"No article at \"{slug}\". wiki_articles lists them.");
        return Json($"Article {Text(a, "slug")} ({Text(a, "status")}). Only a Draft can be changed from here.", a);
    }

    private async Task<BoardToolResult> ConditionsAsync(ConnectedUser u)
    {
        var r = await _wiki.GetAsync("internal/health-wiki/conditions", null, Actor(u));
        if (!r.Success) return BoardToolResult.Fail(r.Message ?? "The Health Wiki did not answer.");
        var rows = ListOf(r.Data, "conditions");
        if (rows.Count == 0) return Json("Conditions:", r.Data);
        // 1HMSAPI gives the addresses as plain strings; an object (slug, name) is read too.
        var lines = rows.Where(c => c != null).Select(c => c is JsonValue v && v.TryGetValue<string>(out var slug)
            ? $"- {slug}"
            : $"- {Text(c, "slug")}{(Text(c, "name") + Text(c, "title")) switch { "" => "", var n => " · " + n }}");
        return BoardToolResult.Ok($"{rows.Count} conditions (use the address as related_condition):\n" + string.Join("\n", lines));
    }

    /// <summary>Verified doctors only, and never their phone, email or registration details.</summary>
    private async Task<List<JsonNode>> VerifiedDoctorsAsync(ConnectedUser u)
    {
        var r = await _wiki.GetAsync("internal/health-wiki/contributors", "status=VERIFIED", Actor(u));
        if (!r.Success) return new List<JsonNode>();
        return ListOf(r.Data, "contributors")
            .Where(c => c != null && Text(c, "status") == "VERIFIED" && Text(c, "type").EndsWith("_DOCTOR", StringComparison.Ordinal))
            .Select(c => c!)
            .ToList();
    }

    private async Task<BoardToolResult> ReviewersAsync(ConnectedUser u)
    {
        var doctors = await VerifiedDoctorsAsync(u);
        if (doctors.Count == 0) return BoardToolResult.Ok("No verified doctors yet. A medical article needs one to review it; invite doctors in Health Wiki → Contributors.");
        return BoardToolResult.Ok("Verified doctors who can review (name · speciality):\n" +
            string.Join("\n", doctors.Select(d => $"- {Text(d, "fullName")} · {(string.IsNullOrEmpty(Text(d, "speciality")) ? "speciality not given" : Text(d, "speciality"))}")));
    }

    // ── Writing ─────────────────────────────────────────────────────────────────────────────────

    private async Task<BoardToolResult> SaveDraftAsync(ConnectedUser u, JsonElement args)
    {
        var slug = Need(args, "slug").ToLowerInvariant();
        if (!SlugPattern.IsMatch(slug)) throw new InputException("Use lowercase letters, numbers and single hyphens for slug, e.g. kidney-stones-symptoms.");
        if (ReservedSlugs.Contains(slug)) throw new InputException($"\"{slug}\" is used by the Health Wiki's own pages. Choose another slug.");

        var existing = await FindAsync(u, slug);
        var body = new JsonObject();
        void Put(string field, string arg, bool noneClears = false)
        {
            var v = Str(args, arg);
            if (v == null) return;
            body[field] = noneClears && v.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? null : JsonValue.Create(v.Trim());
        }

        if (existing != null)
        {
            var status = Text(existing, "status");
            if (status != "DRAFT")
                return BoardToolResult.Fail(status == "PUBLISHED"
                    ? $"\"{slug}\" is published. Changes to a live article are made in the CMS, where they go through review again."
                    : $"\"{slug}\" is in review, so it is locked until the reviewer decides.");
            if (Str(args, "type") != null && Str(args, "type") != Text(existing, "type"))
                throw new InputException("The type of an existing article cannot be changed from here.");
            Put("title", "title"); Put("description", "description"); Put("content", "content");
            Put("relatedConditionSlug", "related_condition", true); Put("references", "references", true); Put("disclosure", "disclosure", true);
            if (body.Count == 0) return BoardToolResult.Fail("Nothing to change: give the fields to update.");
            body["status"] = "DRAFT";
            var r = await _wiki.SendAsync(HttpMethod.Patch, $"internal/health-articles/{Uri.EscapeDataString(slug)}", ToElement(body), Actor(u), HealthWikiShape.Article);
            return r.Success ? BoardToolResult.Ok($"Draft \"{slug}\" updated. It is still a draft; nothing is published.")
                             : BoardToolResult.Fail(r.Message ?? "The draft could not be saved.");
        }

        var type = Str(args, "type") ?? throw new InputException("type is needed for a new draft: MEDICAL or SECTOR_UPDATE.");
        if (type != "MEDICAL" && type != "SECTOR_UPDATE") throw new InputException("type is MEDICAL or SECTOR_UPDATE.");
        body["slug"] = slug;
        body["type"] = type;
        body["title"] = Need(args, "title");
        body["description"] = Str(args, "description")?.Trim() ?? string.Empty;
        body["content"] = Need(args, "content");
        var condition = Str(args, "related_condition");
        body["relatedConditionSlug"] = type == "MEDICAL" && !string.IsNullOrWhiteSpace(condition) && !condition.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? condition.Trim() : null;
        body["coverImageUrl"] = null;
        body["coverImageAlt"] = null;
        body["references"] = string.IsNullOrWhiteSpace(Str(args, "references")) ? null : Str(args, "references")!.Trim();
        body["disclosure"] = string.IsNullOrWhiteSpace(Str(args, "disclosure")) ? null : Str(args, "disclosure")!.Trim();
        // Written by the NexEagle team; a doctor is chosen as reviewer when it is sent for review.
        body["authorContributorId"] = null;
        body["reviewerContributorId"] = null;
        body["status"] = "DRAFT";
        var created = await _wiki.SendAsync(HttpMethod.Post, "internal/health-articles", ToElement(body), Actor(u), HealthWikiShape.Article);
        return created.Success
            ? BoardToolResult.Ok($"Draft \"{slug}\" saved in the Health Wiki as a {(type == "MEDICAL" ? "medical article" : "sector update")}. Nothing is published. Run wiki_seo_check next, then send it for review when the person agrees.")
            : BoardToolResult.Fail(created.Message ?? "The draft could not be saved.");
    }

    private async Task<BoardToolResult> SendForReviewAsync(ConnectedUser u, string slug, string? reviewerName)
    {
        var a = await FindAsync(u, slug.Trim().ToLowerInvariant());
        if (a == null) return BoardToolResult.Fail($"No article at \"{slug}\".");
        if (Text(a, "status") != "DRAFT") return BoardToolResult.Fail($"\"{slug}\" is {Text(a, "status")}, not a draft, so it cannot be sent for review.");
        if (string.IsNullOrWhiteSpace(Text(a, "content"))) return BoardToolResult.Fail("The draft has no text yet.");

        var body = new JsonObject { ["status"] = "IN_REVIEW" };
        var medical = Text(a, "type") == "MEDICAL";
        string goesTo = "an editor, who approves it in the CMS";
        if (medical)
        {
            var doctors = await VerifiedDoctorsAsync(u);
            JsonNode? doctor = null;
            if (!string.IsNullOrWhiteSpace(reviewerName))
            {
                var wanted = reviewerName.Trim().ToLowerInvariant();
                var matches = doctors.Where(d => Text(d, "fullName").ToLowerInvariant().Contains(wanted)).ToList();
                if (matches.Count == 0) return BoardToolResult.Fail($"No verified doctor called \"{reviewerName}\". wiki_reviewers lists them.");
                if (matches.Count > 1) return BoardToolResult.Fail($"More than one doctor matches \"{reviewerName}\": {string.Join(", ", matches.Select(d => Text(d, "fullName")))}. Use the full name.");
                doctor = matches[0];
                body["reviewerContributorId"] = Text(doctor, "contributorId");
            }
            else if (string.IsNullOrEmpty(Text(a, "reviewerContributorId")))
                return BoardToolResult.Fail("A medical article needs a verified doctor to review it. Ask the person which one (wiki_reviewers lists them).");
            goesTo = doctor != null ? $"{Text(doctor, "fullName")}, who reviews it in EasyHMS" : "its doctor reviewer";
        }
        var r = await _wiki.SendAsync(HttpMethod.Patch, $"internal/health-articles/{Uri.EscapeDataString(Text(a, "slug"))}", ToElement(body), Actor(u), HealthWikiShape.Article);
        return r.Success
            ? BoardToolResult.Ok($"\"{Text(a, "slug")}\" sent for review to {goesTo}. It is locked until they decide; it goes live only when they approve it.")
            : BoardToolResult.Fail(r.Message ?? "It could not be sent for review.");
    }

    // ── SEO ─────────────────────────────────────────────────────────────────────────────────────

    private async Task<BoardToolResult> SeoAsync(ConnectedUser u, string slug, string keyword)
    {
        var a = await FindAsync(u, slug.Trim().ToLowerInvariant());
        if (a == null) return BoardToolResult.Fail($"No article at \"{slug}\".");
        var article = new HealthWikiSeo.Article
        {
            Slug = Text(a, "slug"),
            Type = Text(a, "type"),
            Title = Text(a, "title"),
            Description = Text(a, "description"),
            Content = Text(a, "content"),
            References = Text(a, "references"),
            CoverImageUrl = Text(a, "coverImageUrl"),
            CoverImageAlt = Text(a, "coverImageAlt"),
        };
        var checks = HealthWikiSeo.Run(article, keyword);
        string? demand = null;
        if (Has(u, "keywords.view"))
        {
            var page = await _keywords.ListAsync(new KeywordQuery { Site = KeywordSites.DoctorDekho, Q = keyword.Trim(), Sort = "demand", PageSize = 5 });
            demand = page.Items.Count == 0
                ? "Keywords has no search data for this phrase on Doctor Dekho yet."
                : "Search data (Doctor Dekho): " + string.Join("; ", page.Items.Select(k =>
                    $"\"{k.Text}\" {(k.AvgMonthlySearches.HasValue ? $"~{k.AvgMonthlySearches}/month" : "no volume yet")}, {k.Impressions} impressions, {k.Clicks} clicks{(k.Position.HasValue ? $", position {k.Position:0.#}" : "")}"));
        }
        return BoardToolResult.Ok(HealthWikiSeo.Report(article, keyword.Trim(), checks, demand));
    }

    private static JsonElement ToElement(JsonObject o) => JsonDocument.Parse(o.ToJsonString()).RootElement.Clone();
}
