using System.Globalization;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website → Facts for Claude (script 67): the facts each site wants given the same way everywhere, and which of
/// its pages and directory listings show them, miss them or contradict them. website.edit: change a fact, record a
/// listing (its address and state) and read everything again now. Nothing is posted to any directory from here.
/// </summary>
public class FactTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "site_facts", "site_fact_save", "site_listing_save", "site_facts_check" };
    private readonly IFactsService _facts;

    public FactTools(IFactsService facts) => _facts = facts;

    public bool Handles(string name) => Names.Contains(name);

    private static (string, System.Text.Json.Nodes.JsonObject, bool) SiteArg() => ("site", E("Which website.", "doctordekho", "nexeagle"), true);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("site_facts", "Site facts and listings", "The facts a site wants given the same way everywhere (name, phone, email, office, prices), and for each of its key pages, " +
                 "llms.txt, Markdown copy and directory listing: whether it shows each fact, misses it, or contradicts it, and each listing's state. " +
                 "AI assistants repeat what they read, so a contradiction anywhere is worth fixing.", true, SiteArg()),
        };
        if (Has(u, "website.edit"))
        {
            tools.Add(Tool("site_fact_save", "Save a site fact", "Adds or changes a fact by its key. Only facts the live site states or a person confirmed: never invent a phone, price or address.", false,
                SiteArg(), ("key", S("Short key, e.g. phone, email, price-1hms."), true), ("label", S("What it is, e.g. Phone."), false),
                ("kind", E("text: the words appear; phone: any other phone number is a clash; price: a different amount beside the product is a clash.", "text", "phone", "price"), false),
                ("value", S("As it should read; for a price, the rupees, e.g. 12000."), true), ("product", S("For a price: the product, e.g. 1HMS."), false),
                ("also_accept", S("Other right ways of writing it, one per line."), false), ("active", B("False to stop checking it."), false)));
            tools.Add(Tool("site_listing_save", "Record a directory listing", "Records a directory or profile the site is (or should be) listed on: its address and state " +
                "(not-listed, submitted, live, wrong) and a note. Listing on a directory is done by a person on that directory; this only keeps track.", false,
                SiteArg(), ("name", S("The directory, e.g. G2, Capterra, Google Business Profile."), true), ("url", S("The listing's address, once there is one."), false),
                ("status", E("Its state.", "not-listed", "submitted", "live", "wrong"), false), ("note", S("Anything worth knowing, e.g. waiting for their review."), false)));
            tools.Add(Tool("site_facts_check", "Read pages and listings again", "Reads every page and listing with an address now and records what each shows (it also runs by itself weekly).", false, SiteArg()));
        }
        return tools;
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "website.view")) return BoardToolResult.Fail("Your role does not include Manage Website.");
        if (name != "site_facts" && !Has(u, "website.edit")) return BoardToolResult.Fail("Your role can look at the website but not change it.");
        var actor = new WebsiteActor { UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanEdit = Has(u, "website.edit"), CanPublish = Has(u, "website.publish"), Automatic = true };
        try
        {
            var site = Need(args, "site");
            if (site is not ("doctordekho" or "nexeagle")) throw new InputException("site is doctordekho or nexeagle.");
            switch (name)
            {
                case "site_facts": return BoardToolResult.Ok(Text(await _facts.GetAsync(site)));
                case "site_fact_save":
                {
                    var also = Str(args, "also_accept");
                    var r = await _facts.SaveFactAsync(actor, new SiteFactSave
                    {
                        Site = site, Key = Need(args, "key"), Label = Str(args, "label"), Kind = Str(args, "kind"), Value = Need(args, "value"), Product = Str(args, "product"),
                        AlsoAccept = also?.Split('\n').ToList(), IsActive = args.TryGetProperty("active", out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False ? a.GetBoolean() : null,
                    });
                    return r.Ok ? BoardToolResult.Ok($"{r.Data!.Label} saved: {r.Data.Value}") : BoardToolResult.Fail(r.Message!);
                }
                case "site_listing_save":
                {
                    var r = await _facts.SaveSourceAsync(actor, new FactSourceSave { Site = site, Name = Need(args, "name"), Kind = "directory", Url = Str(args, "url"), Status = Str(args, "status"), Note = Str(args, "note") });
                    return r.Ok ? BoardToolResult.Ok($"{r.Data!.Name}: {r.Data.Status}{(r.Data.Url != null ? " · " + r.Data.Url : "")}") : BoardToolResult.Fail(r.Message!);
                }
                case "site_facts_check":
                {
                    var r = await _facts.CheckAsync(site, onlyDue: false);
                    return r.Ok ? BoardToolResult.Ok(r.Message + "\n" + Text(r.Data!)) : BoardToolResult.Fail(r.Message!);
                }
                default: return BoardToolResult.Fail("There is no facts tool called " + name + ".");
            }
        }
        catch (InputException e) { return BoardToolResult.Fail(e.Message); }
    }

    private static string Text(SiteFactsDto d)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{d.Site} · {d.Clashes} clash(es) · directories: {d.ListedLive} live, {d.NotListed} not listed · last read {(d.LastCheckedAt?.AddHours(5.5).ToString("d MMM HH:mm", CultureInfo.InvariantCulture) ?? "never")} IST");
        sb.AppendLine("Facts:");
        foreach (var f in d.Facts) sb.AppendLine($"- {f.Key}: {f.Label} = {(f.Kind == "price" ? $"{f.Product} ₹{f.Value}" : f.Value)}{(f.AlsoAccept.Count > 0 ? $" (also: {string.Join("; ", f.AlsoAccept)})" : "")}{(f.IsActive ? "" : " [not checked]")}");
        foreach (var (title, list) in new[] { ("Pages", d.Pages), ("Directories", d.Directories) })
        {
            sb.AppendLine(title + ":");
            foreach (var s in list)
            {
                var line = $"- {s.Name} [{s.Status}]{(s.Url != null ? " " + s.Url : "")}";
                if (s.ReadProblem != null) line += " · " + s.ReadProblem;
                else if (s.CheckedAt != null) line += " · " + string.Join(", ", s.Findings.Select(f => $"{f.Label} {f.State}{(f.Seen != null ? $" ({f.Seen})" : "")}"));
                if (s.Note != null) line += " · note: " + s.Note;
                sb.AppendLine(line);
            }
        }
        return sb.ToString();
    }
}
