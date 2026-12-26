using System.Globalization;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website → Log for Claude (script 66). website.view: every change that went live on a site from the CMS, what
/// it changed, how many automatic changes are left today, and two weeks on whether the page did better. website.publish:
/// undo a page-text change. The daily run starts here: what worked, what did worse, and how much room is left.
/// </summary>
public class ChangeTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "site_changes", "site_change_undo" };
    private readonly IChangeLog _log;

    public ChangeTools(IChangeLog log) => _log = log;

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var site = ("site", E("Which website.", "doctordekho", "nexeagle"), true);
        var tools = new List<BoardTool>
        {
            Tool("site_changes", "Website change log", "Every change that went live on a site from the CMS (page text, code changes, undos): what changed, who and why, " +
                $"whether it was automatic, IndexNow, and about two weeks on the page's Search Console figures for the week before and after with a verdict. " +
                $"Also how many automatic changes went live today (at most {ChangeRules.DailyLimit} a day per site). Read it before making new changes.", true,
                site, ("days", N("How far back, in days (default 30)."), false)),
        };
        if (Has(u, "website.publish"))
            tools.Add(Tool("site_change_undo", "Undo a website change", "Puts a page's text back exactly as it was before a change (from site_changes). " +
                "Only the newest change on a page can be undone; code changes are undone with site_rollback.", false, ("change_id", S("The change's id from site_changes."), true)));
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "website.view")) return BoardToolResult.Fail("Your role does not include Manage Website.");
        try
        {
            if (name == "site_changes")
            {
                var site = Need(args, "site");
                if (site is not ("doctordekho" or "nexeagle")) throw new InputException("site is doctordekho or nexeagle.");
                var r = await _log.ListAsync(site, Int(args, "days", 30, 1, 365));
                return r.Ok ? BoardToolResult.Ok(Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
            }
            if (name == "site_change_undo")
            {
                if (!Has(u, "website.publish")) return BoardToolResult.Fail("Undoing a live change needs the website.publish permission.");
                var actor = new WebsiteActor { UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanEdit = Has(u, "website.edit"), CanPublish = true, Automatic = true };
                var r = await _log.UndoAsync(actor, NeedId(args, "change_id"));
                return r.Ok ? BoardToolResult.Ok(r.Message!) : BoardToolResult.Fail(r.Message!);
            }
            return BoardToolResult.Fail("There is no change-log tool called " + name + ".");
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string Ist(DateTime utc) => utc.AddHours(5.5).ToString("d MMM HH:mm", CultureInfo.InvariantCulture) + " IST";
    private static string Fig(PageStat? s) => s == null ? "-" : $"{s.Impressions} shown, {s.Clicks} clicks, position {s.Position?.ToString(CultureInfo.InvariantCulture) ?? "-"}";

    private static string Text(SiteChangesDto d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{d.Site} · automatic changes today: {d.AutomaticToday} of {d.DailyLimit} · measured: {d.Better} better, {d.Worse} worse, {d.Same} about the same · {d.Waiting} waiting to be measured");
        if (d.Items.Count == 0) sb.AppendLine("No changes in this period.");
        foreach (var c in d.Items)
        {
            sb.AppendLine();
            sb.AppendLine($"[{c.ChangeId}] {Ist(c.CreatedAt)} · {c.Title} · by {c.ByName}{(c.Automatic ? " (automatic)" : "")}{(c.UndoneAt != null ? $" · UNDONE by {c.UndoneBy}" : "")}");
            if (c.Why != null) sb.AppendLine("  Why: " + c.Why);
            foreach (var x in c.Changed.Take(8)) sb.AppendLine("  " + x);
            if (c.Verdict != null) sb.AppendLine($"  Result: {ChangeRules.VerdictWords(c.Verdict)} (week before: {Fig(c.Before)}; week after: {Fig(c.After)})");
            else if (c.MeasureOn != null) sb.AppendLine($"  Result: measured on {c.MeasureOn:d MMM}");
            if (c.IndexNowNote != null) sb.AppendLine("  IndexNow: " + c.IndexNowNote);
            if (!c.CanUndo && c.UndoNote != null && c.UndoneAt == null && c.Kind == "page-text") sb.AppendLine("  Undo: " + c.UndoNote);
        }
        var text = sb.ToString();
        return text.Length > MaxAnswer ? text[..MaxAnswer] + "\n…(cut short: ask for fewer days)" : text;
    }
}
