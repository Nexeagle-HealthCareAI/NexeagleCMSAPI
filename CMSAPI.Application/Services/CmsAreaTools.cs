using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Keywords and SEO for Claude (keywords.view; content plan changes need keywords.edit): search demand, topics
/// and the content plan for Doctor Dekho and the NexEagle website, from the same service as the Keywords screen.
/// </summary>
public class KeywordTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new HashSet<string>
    {
        "seo_overview", "keywords", "keyword", "keyword_topics", "content_plan", "add_to_content_plan", "update_content_plan",
    };

    private readonly IKeywordsService _keywords;

    public KeywordTools(IKeywordsService keywords)
    {
        _keywords = keywords;
    }

    public bool Handles(string name) => Names.Contains(name);

    private static readonly string SiteHelp = $"{KeywordSites.DoctorDekho} (Doctor Dekho) or {KeywordSites.NexEagle} (NexEagle website); both when left out.";

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "keywords.view")) return Array.Empty<BoardTool>();
        var tools = new List<BoardTool>
        {
            Tool("seo_overview", "SEO overview", "Search totals for the last weeks, the best opportunities (close to page one, gaps, rising searches, low click rate, languages) and what is rising.", true,
                ("site", E(SiteHelp, KeywordSites.All), false)),
            Tool("keywords", "Search keywords", "Phrases people search for, with monthly searches, Google impressions, clicks and position, most valuable first.", true,
                ("site", E(SiteHelp, KeywordSites.All), false),
                ("search", S("Only phrases containing this."), false),
                ("intent", E("What the searcher wants.", KeywordKinds.Intents), false),
                ("language", E("en English, hg Hindi in English letters, hi Hindi, bn Bengali.", KeywordKinds.Languages), false),
                ("city", S("Only phrases naming this city, e.g. Purnea."), false),
                ("sort", E("demand (default), shown (impressions), position, rising or newest.", "demand", "shown", "position", "rising", "newest"), false),
                ("limit", N("How many, up to 100 (default 30)."), false)),
            Tool("keyword", "One keyword", "One keyword in detail: monthly searches by month, competition and bids, the page that ranks, and similar phrases.", true,
                ("keyword_id", S("The id from a keywords answer."), true)),
            Tool("keyword_topics", "Topics", "Keywords grouped into topics, with demand, the page each should rank on, and how much content exists for it.", true,
                ("site", E(SiteHelp, KeywordSites.All), false)),
            Tool("content_plan", "Content plan", "Planned and published content (pages, articles, social, WhatsApp, ads) with stage, owner and due date.", true,
                ("site", E(SiteHelp, KeywordSites.All), false),
                ("kind", E("Only this kind.", KeywordKinds.ContentKinds), false)),
        };
        if (Has(u, "keywords.edit"))
        {
            tools.Add(Tool("add_to_content_plan", "Add to the content plan", "Adds a piece of content to the plan, at the idea stage unless given.", false,
                ("site", E("The site it is for.", KeywordSites.All), true),
                ("title", S("Working title."), true),
                ("kind", E("What it is.", KeywordKinds.ContentKinds), true),
                ("topic_id", S("The topic it serves, from keyword_topics."), false),
                ("main_keyword", S("The main phrase it should rank for."), false),
                ("language", E("Language of that phrase and the piece.", KeywordKinds.Languages), false),
                ("outline", S("A short outline or brief."), false),
                ("stage", E("Stage.", KeywordKinds.Stages), false),
                ("due_date", S("yyyy-MM-dd."), false)));
            tools.Add(Tool("update_content_plan", "Update the content plan", "Moves a planned piece along (stage), or sets its address, due date or title. Give only what changes.", false,
                ("content_id", S("The id from content_plan."), true),
                ("stage", E("New stage.", KeywordKinds.Stages), false),
                ("url", S("The address where it is published."), false),
                ("due_date", S("yyyy-MM-dd."), false),
                ("title", S("New title."), false)));
        }
        return tools;
    }

    private static KeywordActor Actor(ConnectedUser u) => new KeywordActor { UserId = u.UserId, CanEdit = Has(u, "keywords.edit") };

    private static string? Site(JsonElement args)
    {
        var s = Str(args, "site")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s)) return null;
        return KeywordSites.Valid(s) ? s : throw new InputException($"site is {KeywordSites.DoctorDekho} or {KeywordSites.NexEagle}.");
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "keywords.view")) return BoardToolResult.Fail("Your role does not include Keywords.");
        if ((name == "add_to_content_plan" || name == "update_content_plan") && !Has(u, "keywords.edit"))
            return BoardToolResult.Fail("Your role can look at Keywords but not change the content plan.");
        try
        {
            switch (name)
            {
                case "seo_overview":
                    return Json("SEO overview (impressions and clicks from Google Search Console; opportunities ranked by score):", await _keywords.OverviewAsync(Site(args)));
                case "keywords": return await KeywordsAsync(args);
                case "keyword": return FromResult(await _keywords.DetailAsync(NeedId(args, "keyword_id")), "Keyword:");
                case "keyword_topics": return await TopicsAsync(args);
                case "content_plan": return await PlanAsync(args);
                case "add_to_content_plan": return await AddAsync(u, args);
                case "update_content_plan": return await UpdateAsync(u, args);
                default: return BoardToolResult.Fail("There is no Keywords tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private async Task<BoardToolResult> KeywordsAsync(JsonElement args)
    {
        var page = await _keywords.ListAsync(new KeywordQuery
        {
            Site = Site(args),
            Q = Str(args, "search"),
            Intent = Str(args, "intent"),
            Language = Str(args, "language"),
            City = Str(args, "city"),
            Sort = Str(args, "sort"),
            PageSize = Int(args, "limit", 30, 1, 100),
        });
        if (page.Items.Count == 0) return BoardToolResult.Ok("No keywords match.");
        var sb = new StringBuilder($"{page.Items.Count} of {page.Total} keywords (phrase · site · intent · language · searches/month · impressions · clicks · position · topic · id):\n");
        foreach (var k in page.Items)
            sb.AppendLine($"- \"{k.Text}\" · {k.Site} · {k.Intent} · {k.Language} · {(k.AvgMonthlySearches?.ToString() ?? "–")} · {k.Impressions} · {k.Clicks} · {(k.Position.HasValue ? k.Position.Value.ToString("0.#") : "–")} · {k.TopicName ?? "no topic"} · {k.KeywordId}");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> TopicsAsync(JsonElement args)
    {
        var topics = await _keywords.TopicsAsync(Site(args), null);
        if (topics.Count == 0) return BoardToolResult.Ok("No topics yet.");
        var sb = new StringBuilder("Topics, best first (name · site · keywords · impressions · clicks · position · target page · content published/planned · why · id):\n");
        foreach (var t in topics.OrderByDescending(t => t.Score).Take(60))
            sb.AppendLine($"- {t.Name}{(t.IsSuggested ? " (suggested)" : "")} · {t.Site} · {t.KeywordCount} · {t.Impressions} · {t.Clicks} · {(t.Position.HasValue ? t.Position.Value.ToString("0.#") : "–")} · {t.TargetPage ?? "no page yet"} · {t.PublishedCount}/{t.ContentCount} · {t.Why ?? t.Reason ?? ""} · {t.TopicId}");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> PlanAsync(JsonElement args)
    {
        var items = await _keywords.ContentAsync(Site(args), Str(args, "kind"));
        if (items.Count == 0) return BoardToolResult.Ok("The content plan is empty.");
        var sb = new StringBuilder("Content plan (title · site · kind · stage · topic · main keyword · owner · due · address · id):\n");
        foreach (var c in items.Take(100))
            sb.AppendLine($"- {c.Title} · {c.Site} · {c.Kind} · {c.Stage} · {c.TopicName ?? "–"} · {string.Join(" / ", c.Brief.MainKeywords.Values)} · {c.OwnerName ?? "nobody"} · {(c.DueDate?.ToString("yyyy-MM-dd") ?? "–")} · {c.Url ?? "–"} · {c.ContentId}");
        return BoardToolResult.Ok(sb.ToString().TrimEnd());
    }

    private async Task<BoardToolResult> AddAsync(ConnectedUser u, JsonElement args)
    {
        var language = Str(args, "language") ?? "en";
        var brief = new KeywordBrief { Outline = Str(args, "outline") };
        if (!string.IsNullOrWhiteSpace(Str(args, "main_keyword"))) brief.MainKeywords[language] = Str(args, "main_keyword")!.Trim();
        var save = new KeywordContentSave
        {
            Site = Site(args) ?? throw new InputException("site is needed."),
            TopicId = string.IsNullOrWhiteSpace(Str(args, "topic_id")) ? null : NeedId(args, "topic_id"),
            Kind = Need(args, "kind"),
            Title = Need(args, "title"),
            Stage = Str(args, "stage") ?? "idea",
            Languages = new List<string> { language },
            Brief = brief,
            OwnerUserId = u.UserId,
            DueDate = Day(args, "due_date"),
        };
        return FromResult(await _keywords.CreateContentAsync(Actor(u), save), "Added to the content plan, with you as owner:");
    }

    private async Task<BoardToolResult> UpdateAsync(ConnectedUser u, JsonElement args)
    {
        var id = NeedId(args, "content_id");
        var c = (await _keywords.ContentAsync(null, null)).FirstOrDefault(x => x.ContentId == id);
        if (c == null) return BoardToolResult.Fail("That piece is not in the content plan.");
        var save = new KeywordContentSave
        {
            Site = c.Site,
            TopicId = c.TopicId,
            Kind = c.Kind,
            Title = Str(args, "title")?.Trim() ?? c.Title,
            Stage = Str(args, "stage") ?? c.Stage,
            Languages = c.Languages,
            Brief = c.Brief,
            OwnerUserId = c.OwnerUserId,
            DueDate = Day(args, "due_date") ?? c.DueDate,
            Url = Str(args, "url")?.Trim() ?? c.Url,
        };
        return FromResult(await _keywords.UpdateContentAsync(Actor(u), id, save), "Content plan updated:");
    }
}

/// <summary>Google Search Console, Analytics and leads for Claude (google.view), read only, as the Google screen shows them.</summary>
public class GoogleTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new HashSet<string> { "google_accounts", "google_overview", "google_pages", "google_page", "google_leads" };

    private readonly IGoogleSetupService _setup;
    private readonly IGoogleReportsService _reports;
    private readonly IGoogleLeadsService _leads;

    public GoogleTools(IGoogleSetupService setup, IGoogleReportsService reports, IGoogleLeadsService leads)
    {
        _setup = setup;
        _reports = reports;
        _leads = leads;
    }

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "google.view")) return Array.Empty<BoardTool>();
        var account = ("account", S("Which Google account: its name or site, from google_accounts. Left out when there is only one."), false);
        var from = ("from", S("First day, yyyy-MM-dd. Default: 28 days ago."), false);
        var to = ("to", S("Last day, yyyy-MM-dd. Default: yesterday."), false);
        return new[]
        {
            Tool("google_accounts", "Google accounts", "The Google accounts set up in the CMS (Analytics, Search Console, Ads) and which site each is for.", true),
            Tool("google_overview", "Google overview", "Visitors, sessions, search impressions, clicks and position for a period, with the previous period to compare.", true, account, from, to),
            Tool("google_pages", "Pages on Google", "Each page's search impressions, clicks, position and visitors for a period.", true, account, from, to),
            Tool("google_page", "One page on Google", "One page in detail: the searches that bring people to it, and its numbers by day.", true,
                ("path", S("The page's path, e.g. /doctors/purnea."), true), account, from, to),
            Tool("google_leads", "Google leads", "Enquiries from Google ads and the website forms, newest first.", true, account,
                ("source", E("web (website form) or form (Google lead form).", "web", "form"), false)),
        };
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "google.view")) return BoardToolResult.Fail("Your role does not include Google.");
        try
        {
            if (name == "google_accounts") return Json("Google accounts:", await _setup.AccountsAsync());
            var accountId = await AccountAsync(Str(args, "account"));
            var to = Day(args, "to") ?? TodayIndia().AddDays(-1);
            var from = Day(args, "from") ?? to.AddDays(-27);
            if (from > to) throw new InputException("from is after to.");
            var range = new GoogleRange { AccountId = accountId, From = from, To = to };
            switch (name)
            {
                case "google_overview": return FromResult(await _reports.OverviewAsync(range), $"Google, {from:yyyy-MM-dd} to {to:yyyy-MM-dd}:");
                case "google_pages": return FromResult(await _reports.PagesAsync(range), $"Pages, {from:yyyy-MM-dd} to {to:yyyy-MM-dd}:");
                case "google_page": return FromResult(await _reports.PageAsync(range, Need(args, "path")), $"Page, {from:yyyy-MM-dd} to {to:yyyy-MM-dd}:");
                case "google_leads": return FromResult(await _leads.ListAsync(new GoogleLeadQuery { AccountId = accountId, Source = Str(args, "source"), PageSize = 50 }), "Google leads, newest first:");
                default: return BoardToolResult.Fail("There is no Google tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private async Task<Guid> AccountAsync(string? wanted)
    {
        var accounts = await _setup.AccountsAsync();
        if (accounts.Count == 0) throw new InputException("No Google account is set up in the CMS yet (Google → Setup).");
        if (string.IsNullOrWhiteSpace(wanted))
        {
            var signedIn = accounts.Where(a => a.SignedIn).ToList();
            if (signedIn.Count == 1) return signedIn[0].AccountId;
            if (accounts.Count == 1) return accounts[0].AccountId;
            throw new InputException("Which account? " + string.Join(", ", accounts.Select(a => $"{a.Name}{(a.Site != null ? $" ({a.Site})" : "")}")));
        }
        var w = wanted.Trim().ToLowerInvariant();
        var match = accounts.Where(a => a.Name.ToLowerInvariant().Contains(w) || (a.Site ?? "").ToLowerInvariant().Contains(w)).ToList();
        return match.Count == 1 ? match[0].AccountId
            : throw new InputException(match.Count == 0 ? $"No Google account matches \"{wanted}\"." : $"More than one account matches \"{wanted}\".");
    }
}

/// <summary>Sales leads (marketing.view) and WhatsApp broadcasts (whatsapp.view) for Claude, read only. Nothing is ever sent from here.</summary>
public class MarketingTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new HashSet<string> { "sales_leads", "sales_lead", "whatsapp_broadcasts", "whatsapp_broadcast" };

    private readonly ISalesLeadService _leads;
    private readonly IWaBroadcastService _broadcasts;

    public MarketingTools(ISalesLeadService leads, IWaBroadcastService broadcasts)
    {
        _leads = leads;
        _broadcasts = broadcasts;
    }

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        var tools = new List<BoardTool>();
        if (Has(u, "marketing.view"))
        {
            tools.Add(Tool("sales_leads", "Sales leads", "Hospitals and clinics the sales team is talking to, with stage, priority and next follow-up.", true,
                ("stage", S("Only this stage."), false),
                ("priority", S("Only this priority."), false),
                ("search", S("Only leads whose name, contact or city contains this."), false),
                ("limit", N("How many, up to 50 (default 20)."), false)));
            tools.Add(Tool("sales_lead", "One sales lead", "One lead in full, with its follow-ups.", true,
                ("lead_id", S("The id from sales_leads."), true)));
        }
        if (Has(u, "whatsapp.view"))
        {
            tools.Add(Tool("whatsapp_broadcasts", "WhatsApp broadcasts", "WhatsApp marketing broadcasts with their template, audience and results (sent, delivered, read, replied).", true));
            tools.Add(Tool("whatsapp_broadcast", "One broadcast", "One WhatsApp broadcast in detail.", true,
                ("broadcast_id", S("The id from whatsapp_broadcasts."), true)));
        }
        return tools;
    }

    private static WaActor Actor(ConnectedUser u) => new WaActor { UserId = u.UserId, Name = u.FullName };

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        try
        {
            switch (name)
            {
                case "sales_leads":
                    if (!Has(u, "marketing.view")) return BoardToolResult.Fail("Your role does not include sales leads.");
                    return Json("Sales leads:", await _leads.GetLeadsAsync(new SalesLeadFilter
                    {
                        Stage = Str(args, "stage"), Priority = Str(args, "priority"), Search = Str(args, "search"), Limit = Int(args, "limit", 20, 1, 50),
                    }));
                case "sales_lead":
                    if (!Has(u, "marketing.view")) return BoardToolResult.Fail("Your role does not include sales leads.");
                    var lead = await _leads.GetLeadDetailAsync(NeedId(args, "lead_id"));
                    return lead == null ? BoardToolResult.Fail("No lead with that id.") : Json("Sales lead:", lead);
                case "whatsapp_broadcasts":
                    if (!Has(u, "whatsapp.view")) return BoardToolResult.Fail("Your role does not include WhatsApp.");
                    return FromResult(await _broadcasts.ListAsync(Actor(u)), "WhatsApp broadcasts:");
                case "whatsapp_broadcast":
                    if (!Has(u, "whatsapp.view")) return BoardToolResult.Fail("Your role does not include WhatsApp.");
                    return FromResult(await _broadcasts.GetAsync(Actor(u), NeedId(args, "broadcast_id")), "WhatsApp broadcast:");
                default: return BoardToolResult.Fail("There is no marketing tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }
}
