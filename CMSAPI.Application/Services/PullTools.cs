using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website → Changes for Claude (script 64). website.view: the open pull requests on nexeagle.com and Doctor
/// Dekho, one with its files and diff, and any file or folder of the repo. website.deploy: open a pull request from
/// whole files and a description (always into dev, after the CMS's checks), merge one whose build passed, or close one.
/// </summary>
public class PullTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "site_prs", "site_pr", "site_file", "site_pr_create", "site_pr_merge", "site_pr_close" };
    private readonly IPullService _pulls;

    public PullTools(IPullService pulls) => _pulls = pulls;

    public bool Handles(string name) => Names.Contains(name);

    private static (string, JsonObject, bool) SiteArg() => ("site", E("Which website.", "doctordekho", "nexeagle"), true);
    private static (string, JsonObject, bool) NumberArg() => ("number", N("The pull request's number, from site_prs."), true);

    private static JsonObject FilesSchema() => new()
    {
        ["type"] = "array",
        ["description"] = $"The files to change, at most {20}. Each is the WHOLE new file (read it first with site_file and change what you need), or delete: true. " +
                          "Not allowed: .github/, .env files, package.json and lock files, Dockerfile and docker-compose, keys.",
        ["items"] = new JsonObject
        {
            ["type"] = "object",
            ["properties"] = new JsonObject
            {
                ["path"] = S("Path inside the repo, e.g. app/about/page.tsx."),
                ["content"] = S("The whole new content of the file."),
                ["delete"] = B("True to delete the file instead."),
            },
            ["required"] = new JsonArray("path"),
            ["additionalProperties"] = false,
        },
    };

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("site_prs", "Website pull requests", "The open pull requests on a site's repo: their build in GitHub Actions, whether they can be merged (and why not), " +
                 "who opened them, and the ones the CMS merged or closed recently. Also how many the CMS opened today and the daily limit.", true, SiteArg()),
            Tool("site_pr", "One pull request", "A pull request's description, files and diff, its build and whether it can be merged.", true, SiteArg(), NumberArg()),
            Tool("site_file", "Read a website file", "A file's text, or a folder's list, in the site's repo. Use it before site_pr_create to change a file: " +
                 "the pull request takes whole files. Empty path lists the top folder.", true, SiteArg(),
                ("path", S("e.g. app/page.tsx, src/components, or empty for the top folder."), false),
                ("branch", S("Optional: the branch to read; dev when empty."), false)),
        };
        if (Has(u, "website.deploy"))
        {
            tools.Add(Tool("site_pr_create", "Open a website pull request",
                "Makes one commit with the given files on a new cms/ branch from dev and opens a pull request into dev. Checked first: no workflow, secret or package files, " +
                "at most 20 files, and the text it adds has no NMC promise or cure words (best, top, No. 1, guaranteed, cure), keeps the prices right " +
                "(Doctor Dekho free for life, 1HMS up to ₹12,000 a year, never free) and names no partner without consent. At most 10 a day per site. " +
                "GitHub then builds it; merge with site_pr_merge once the build passes. Medical text for the Health Wiki goes through the Wiki, not here.", false,
                SiteArg(),
                ("title", S("What the change does, in plain words (5 to 200 characters). Becomes the commit and pull request title."), true),
                ("description", S("Why, and what to look at. Shown on the pull request."), false),
                ("files", FilesSchema(), true),
                ("branch", S("Optional branch name; it starts with cms/. Made from the title when empty."), false)));
            tools.Add(Tool("site_pr_merge", "Merge a website pull request",
                "Squash-merges a pull request into dev, only when its build passed, it does not conflict and it is not a draft. Dev then deploys; Prod follows only through site_promote.",
                false, SiteArg(), NumberArg()));
            tools.Add(Tool("site_pr_close", "Close a website pull request", "Closes a pull request without merging (the CMS's own cms/ branch is deleted). Nothing changes on the site.",
                false, SiteArg(), NumberArg()));
        }
        return tools;
    }

    private static int Number(JsonElement args)
    {
        var n = Int(args, "number", 0, 0, int.MaxValue);
        return n > 0 ? n : throw new InputException("number is needed: the pull request's number from site_prs.");
    }

    private static List<PullFileInput> Files(JsonElement args)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty("files", out var f) || f.ValueKind != JsonValueKind.Array)
            throw new InputException("files is needed: a list of { path, content } or { path, delete: true }.");
        var list = new List<PullFileInput>();
        foreach (var x in f.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Object) throw new InputException("Each file is { path, content } or { path, delete: true }.");
            list.Add(new PullFileInput { Path = Str(x, "path") ?? "", Content = Str(x, "content"), Delete = Bool(x, "delete") });
        }
        return list;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "website.view")) return BoardToolResult.Fail("Your role does not include Manage Website.");
        var actor = new DeployActor { Name = u.FullName, CanDeploy = Has(u, "website.deploy"), ViaClaude = true };
        try
        {
            var site = Need(args, "site");
            if (site is not ("doctordekho" or "nexeagle")) throw new InputException("site is doctordekho or nexeagle.");
            switch (name)
            {
                case "site_prs":
                {
                    var r = await _pulls.ListAsync(site);
                    return r.Ok ? BoardToolResult.Ok(Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
                }
                case "site_pr":
                {
                    var r = await _pulls.GetAsync(site, Number(args));
                    return r.Ok ? BoardToolResult.Ok(Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
                }
                case "site_file":
                {
                    var r = await _pulls.FileAsync(site, Str(args, "path") ?? "", Str(args, "branch"));
                    if (!r.Ok) return BoardToolResult.Fail(r.Message!);
                    var f = r.Data!;
                    if (f.IsFolder) return BoardToolResult.Ok($"{(f.Path.Length == 0 ? "(top folder)" : f.Path + "/")} — {f.Entries.Count} entries:\n" + string.Join("\n", f.Entries));
                    if (f.Text == null) return BoardToolResult.Ok($"{f.Path} ({f.Size:N0} bytes) is not a text file, or too large to read here.");
                    var text = f.Text.Length > MaxAnswer ? f.Text[..MaxAnswer] + "\n…(cut short: the file is longer; do not rewrite it from this copy)" : f.Text;
                    return BoardToolResult.Ok($"{f.Path} ({f.Size:N0} bytes):\n{text}");
                }
                case "site_pr_create":
                {
                    if (!actor.CanDeploy) return BoardToolResult.Fail("Opening pull requests needs the website.deploy permission.");
                    var input = new PullCreateInput { Title = Need(args, "title"), Description = Str(args, "description"), Branch = Str(args, "branch"), Files = Files(args) };
                    var r = await _pulls.CreateAsync(actor, site, input);
                    return r.Ok ? BoardToolResult.Ok(r.Message + "\n" + r.Data!.HtmlUrl) : BoardToolResult.Fail(r.Message!);
                }
                case "site_pr_merge":
                {
                    var r = await _pulls.MergeAsync(actor, site, Number(args));
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "site_pr_close":
                {
                    var r = await _pulls.CloseAsync(actor, site, Number(args));
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                default: return BoardToolResult.Fail("There is no pull request tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string Ist(DateTime? utc) => utc == null ? "-" : utc.Value.AddHours(5.5).ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + " IST";

    private static string Line(PullRowDto p) =>
        $"#{p.Number} {p.Title} · {p.Branch} → {p.Base} · build {p.Checks} · {p.ChangedFiles} files +{p.Additions} −{p.Deletions} · " +
        $"{(p.OpenedBy != null ? "opened from the CMS by " + p.OpenedBy : "by " + (p.Author ?? "?"))} · updated {Ist(p.UpdatedAt)}" +
        (p.Blocker == null ? " · can be merged" : " · cannot merge: " + p.Blocker);

    private static string Text(PullsOverviewDto o)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{o.Site} · {o.Repo} · pull requests go into {o.DevBranch} (Dev: {o.DevUrl}) · opened from the CMS today: {o.OpenedToday} of {o.DailyLimit}");
        if (o.Problem != null) sb.AppendLine("Problem: " + o.Problem);
        sb.AppendLine(o.Open.Count == 0 ? "No open pull requests." : $"Open ({o.Open.Count}):");
        foreach (var p in o.Open) sb.AppendLine("- " + Line(p));
        if (o.Recent.Count > 0)
        {
            sb.AppendLine("Recently merged or closed:");
            foreach (var d in o.Recent.Take(10)) sb.AppendLine($"- #{d.Number} {d.Title} · {d.State} by {d.FinishedBy ?? "-"} · {Ist(d.FinishedAt)}");
        }
        return sb.ToString();
    }

    private static string Text(PullDetailDto p)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Line(p));
        sb.AppendLine(p.HtmlUrl);
        if (p.GuardNote != null) sb.AppendLine("Content check note: " + p.GuardNote);
        if (!string.IsNullOrWhiteSpace(p.Body)) sb.AppendLine().AppendLine(p.Body.Trim());
        sb.AppendLine().AppendLine($"Files ({p.Files.Count}):");
        foreach (var f in p.Files)
        {
            sb.AppendLine($"{f.Status} {f.Path} +{f.Additions} −{f.Deletions}");
            if (f.Patch != null && sb.Length < MaxAnswer - 2000) sb.AppendLine(f.Patch.Length > 6000 ? f.Patch[..6000] + "\n…" : f.Patch);
        }
        var text = sb.ToString();
        return text.Length > MaxAnswer ? text[..MaxAnswer] + "\n…(cut short)" : text;
    }
}
