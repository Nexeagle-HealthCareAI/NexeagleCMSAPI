using System.Globalization;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website → Deploys for Claude (script 63). website.view: what is live on Dev and Prod for nexeagle.com and
/// Doctor Dekho and what Promote would take. website.deploy: Redeploy, Promote dev to main and Rollback. Promote only
/// goes ahead when Dev runs the newest commit and passed the CMS's check; Prod rolls back by itself if it then fails.
/// </summary>
public class DeployTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "site_deploys", "site_redeploy", "site_promote", "site_rollback" };
    private readonly IDeployService _deploys;

    public DeployTools(IDeployService deploys) => _deploys = deploys;

    public bool Handles(string name) => Names.Contains(name);

    private static (string, System.Text.Json.Nodes.JsonObject, bool) SiteArg() =>
        ("site", E("Which website.", "doctordekho", "nexeagle"), true);
    private static (string, System.Text.Json.Nodes.JsonObject, bool) EnvArg() =>
        ("env", E("dev (nexeagle-dev / doctordekho-dev) or prod (the live site).", "dev", "prod"), true);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("site_deploys", "Website deploys", "What is live on Dev and Prod for a site (commit, image tag, when, the CMS's check), what is deploying now, " +
                 "the commits on dev that Promote would take to Prod, and the recent deploys.", true, SiteArg()),
        };
        if (Has(u, "website.deploy"))
        {
            tools.Add(Tool("site_redeploy", "Redeploy a site", "Builds and deploys the branch again (dev → Dev, main → Prod). For a deploy that failed for no code reason, or to pick up new server settings.", false, SiteArg(), EnvArg()));
            tools.Add(Tool("site_promote", "Promote dev to Prod", "Merges dev into main, which deploys Prod. Goes ahead only when Dev runs the newest dev commit and passed the CMS's check. " +
                 "Prod is checked after and rolled back by itself if it fails.", false, SiteArg()));
            tools.Add(Tool("site_rollback", "Roll a site back", "Deploys an earlier image without building: the last good one, or image_tag. For a site that broke after a deploy.", false,
                SiteArg(), EnvArg(), ("image_tag", S("Optional: dev-abc1234 on Dev, abc1234 on Prod. Empty: the deploy before the live one."), false)));
        }
        return tools;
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
                case "site_deploys":
                {
                    var r = await _deploys.OverviewAsync(site);
                    return r.Ok ? BoardToolResult.Ok(Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
                }
                case "site_redeploy":
                {
                    var r = await _deploys.RedeployAsync(actor, site, Need(args, "env"));
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "site_promote":
                {
                    var r = await _deploys.PromoteAsync(actor, site);
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                case "site_rollback":
                {
                    var r = await _deploys.RollbackAsync(actor, site, Need(args, "env"), Str(args, "image_tag"));
                    return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
                }
                default: return BoardToolResult.Fail("There is no deploy tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string Ist(DateTime? utc) => utc == null ? "-" : utc.Value.AddHours(5.5).ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + " IST";

    private static string Line(DeployRowDto d) =>
        $"{d.ImageTag ?? "?"} · {d.Kind} · {d.Status}{(d.CheckStatus != null ? " · check " + d.CheckStatus : "")} · {Ist(d.StartedAt)} · {d.ByName ?? "-"} · {d.CommitTitle}" +
        (d.CheckNote != null && d.CheckStatus != "ok" ? $" ({d.CheckNote})" : "") + (d.Note != null ? $" — {d.Note}" : "");

    private static string Text(DeployOverviewDto o)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{o.Site} · {o.Repo} · automatic rollback on Prod: {(o.AutoRollback ? "on" : "off")}");
        if (o.Problem != null) sb.AppendLine("Problem: " + o.Problem);
        foreach (var e in new[] { o.Dev, o.Prod })
        {
            sb.AppendLine();
            sb.AppendLine($"{(e.Env == "dev" ? "Dev" : "Prod")} ({e.Url}, branch {e.Branch}):");
            sb.AppendLine("  Live: " + (e.Live == null ? "nothing recorded yet" : Line(e.Live)));
            if (e.Running != null) sb.AppendLine("  Going now: " + Line(e.Running));
            if (e.Head != null) sb.AppendLine($"  Branch head: {e.Head.Sha[..Math.Min(7, e.Head.Sha.Length)]} {e.Head.Title}");
            if (e.RollbackTo != null) sb.AppendLine("  Rollback would go to: " + e.RollbackTo.ImageTag);
        }
        sb.AppendLine();
        sb.AppendLine(o.ToPromote.Count == 0 ? "Promote: Prod already has everything on dev." : $"Promote would take {o.ToPromote.Count} commit(s) to Prod: " + string.Join("; ", o.ToPromote.Take(8).Select(c => c.Title)));
        if (o.Recent.Count > 0)
        {
            sb.AppendLine("Recent:");
            foreach (var d in o.Recent.Take(10)) sb.AppendLine($"- {d.Env}: {Line(d)}");
        }
        return sb.ToString();
    }
}
