using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Manage Website for Claude (website.view; drafting page text needs website.edit): what to do today, coverage of the
/// places served, the fix list, the places, page text and a page check. Claude saves page text as a draft only;
/// a person applies it in Marketing → Manage Website.
/// </summary>
public class WebsiteTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new()
    {
        "website_today", "site_coverage", "fix_list", "site_places", "page_text", "page_check", "page_text_suggest", "page_text_apply", "doctor_profiles", "doctor_listing_record", "google_doctor_leads", "google_doctor_lead_save", "doctor_records", "doctor_record_save", "records_quality", "records_call_list",
    };

    private readonly IWebsiteService _website;
    private readonly IDoctorPresenceService? _doctors;
    private readonly IGoogleDoctorLeadService? _leads;
    private readonly IDoctorRecordsService? _records;
    private readonly IDoctorRecordsQuality? _quality;

    public WebsiteTools(IWebsiteService website, IDoctorPresenceService? doctors = null, IGoogleDoctorLeadService? leads = null, IDoctorRecordsService? records = null,
        IDoctorRecordsQuality? quality = null)
    {
        _quality = quality;
        _website = website;
        _doctors = doctors;
        _leads = leads;
        _records = records;
    }

    public bool Handles(string name) => Names.Contains(name);

    private static readonly string SiteHelp = "doctordekho (Doctor Dekho, the default) or nexeagle (the NexEagle website).";

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "website.view")) return Array.Empty<BoardTool>();
        var site = ("site", E(SiteHelp, WebsiteRules.Sites), false);
        var tools = new List<BoardTool>
        {
            Tool("doctor_profiles", "Doctor Dekho doctors' pages", "Each doctor listed on Doctor Dekho, most worth asking first: what their page lacks (photo, fee, timings…), " +
                 "Search showings, whether their own Google listing links to the page, where their badge is shown, and the message (English and Hindi) " +
                 "with their share page for the team to send. Claude does not send it.", true,
                ("view", E("gaps (pages missing details), nolink (Google listing not linked yet), linked, listings (other sites disagree with Doctor Dekho), or all (the default).", "gaps", "nolink", "linked", "listings", "all"), false),
                ("search", S("A name, town or speciality."), false)),
            Tool("website_today", "Website: today", "What to work on today for the site: drafts waiting, duplicate doctor pages, pages on page two, pages shown but not clicked, and the best keyword opportunities, with search totals.", true, site),
            Tool("site_coverage", "Local coverage", "Each town and neighbourhood the site serves: doctors listed, speciality and condition pages, Google showings, clicks and position (28 days), what is wrong and what to do. Use it to plan hyperlocal SEO.", true,
                site, ("only_problems", B("Only places that need work (no doctors, no pages, page two, not clicked)."), false)),
            Tool("fix_list", "Website fix list", "Problems to fix, most urgent first: duplicate doctor pages, page-two pages, pages not clicked, topics named from page IDs, towns with no doctors, drafts waiting.", true, site),
            Tool("site_places", "Places served", "The towns and their neighbourhoods or markets the site serves, with the address part each uses in page addresses.", true, site),
            Tool("page_text", "Page text", "The text a page shows (title, description, intro, questions, sections, links, Hindi intro, structured-data topics) and any draft waiting, by its address. /llms.txt holds the lines added to the site's llms.txt.", true,
                ("path", S("The page address, e.g. /specialties/urology/purnea-bihar."), true), site),
            Tool("page_check", "Check a page", "Reads a live page and checks title, description, main heading, canonical, structured data, amount of text, links and speed, against a search phrase.", true,
                ("url", S("The page address or full URL on Doctor Dekho or nexeagle.com."), true),
                ("keyword", S("The phrase the page should rank for, e.g. urologist in purnia."), false)),
        };
        if (_leads != null)
            tools.Add(Tool("google_doctor_leads", "Doctors found on Google to call", "The call list for adding doctors to Doctor Dekho: places found on Google Maps in each town " +
                "(hospitals first, as each can name all its doctors), with the name, address, phone and hours Google shows now, and what came of each call. " +
                "Google's details are for the call only: what goes on Doctor Dekho is what the clinic confirms.", true,
                ("town", E("The town.", PlaceLeadRules.Towns.Select(t => t.Key).ToArray()), false),
                ("status", E("open (still to call, the default), or one status.", new[] { "open" }.Concat(PlaceLeadRules.Statuses.Keys).ToArray()), false),
                ("page", S("Page number, 20 a page."), false)));
        if (Has(u, "website.edit") && _leads != null)
            tools.Add(Tool("google_doctor_lead_save", "Record a call to a place found on Google", "Records what came of calling a place on the Google call list. " +
                "Only what the person who called says happened; never guess.", false,
                ("place_id", S("The place ID from google_doctor_leads."), true),
                ("status", E("What came of it.", PlaceLeadRules.Statuses.Keys.ToArray()), true),
                ("note", S("What the clinic said, e.g. call back after 5 pm, or three doctors sit here."), false),
                ("doctors_added", S("How many doctors from this place were added to Doctor Dekho."), false)));
        if (_records != null)
            tools.Add(Tool("doctor_records", "Doctor records sheet", "Every doctor and hospital the team knows, in one sheet: Doctor Dekho's doctors, unclaimed doctors, " +
                "rows the team typed in after a call or imported, and places found on Google still to call (their Google details are not included). " +
                "Each row: name, degree, speciality, hospital or clinic, address, town, PIN, phone, where it came from and its status.", true,
                ("search", S("A name, hospital, phone, PIN or speciality."), false),
                ("town", S("Only this town, e.g. Purnia or Kishanganj."), false),
                ("source", E("Only rows from here.", DoctorRecordRules.Sources.Keys.ToArray()), false)));
        if (_quality != null)
        {
            tools.Add(Tool("records_quality", "Doctor records: what needs a call", "The Doctor records check, by area (Purnia, Kishanganj, Katihar, Araria, Madhepura, " +
                "Uttar Dinajpur, Malda and the rest of West Bengal): likely duplicates, towns spelt another way, PIN codes that don't fit, missing phone, degree, " +
                "speciality or address, and phones that can't be right, with how many rows are on each area's call list and who calls there. Read only.", true,
                ("area", S("Only this area, e.g. Purnia or Uttar Dinajpur."), false)));
            tools.Add(Tool("records_call_list", "Doctor records: one area's call list", "The rows to call in one area this week, with the phone and the exact " +
                "questions to ask. Only a person makes the calls and records what the clinic confirmed; never fill gaps from Google, JustDial or Practo.", true,
                ("area", S("The area, e.g. Kishanganj."), true)));
        }
        if (Has(u, "website.edit") && _records != null)
            tools.Add(Tool("doctor_record_save", "Add or change a row in Doctor records", "Adds a doctor or hospital to the Doctor records sheet, or changes a row the team typed in. " +
                "Only what the clinic or the person who called confirmed, or what the user gave; never copy from Google, JustDial or Practo, and never guess.", false,
                ("id", S("The row to change (rec:… from doctor_records); leave out to add a row."), false),
                ("name", S("The doctor's or hospital's name."), true),
                ("kind", E("Doctor (the default) or Hospital.", "Doctor", "Hospital"), false),
                ("degree", S("Degrees as the clinic gave them, e.g. MBBS, MD."), false),
                ("speciality", S("The speciality."), false),
                ("clinic", S("The hospital or clinic."), false),
                ("address", S("The address."), false),
                ("town", S("The town."), false),
                ("pin", S("The 6-digit PIN."), false),
                ("phone", S("The phone number the clinic gave."), false),
                ("place_id", S("The Google place this was called from, from google_doctor_leads."), false),
                ("status", E("Confirmed (the default), ToCheck, Added, NotListing or Archived.", DoctorRecordRules.Statuses.Keys.ToArray()), false),
                ("note", S("Anything worth knowing, e.g. sits on Tuesdays and Fridays."), false)));
        if (Has(u, "website.edit") && _doctors != null)
            tools.Add(Tool("doctor_listing_record", "Record a doctor's listing elsewhere", "Records what a doctor's listing on Google Maps, JustDial, Practo, Bing Places or Lybrate shows " +
                "(name, phone, address, link), or that there is none, and returns what disagrees with Doctor Dekho. Record only what the listing actually shows " +
                "(a page you opened or a search result you saw); never guess, and do not change anything on those sites.", false,
                ("doctor", S("The doctor's key (the id after \"--\" in the page address), from doctor_profiles."), true),
                ("site", E("The other site.", ListingRules.Directories.Select(d => d.Id).ToArray()), true),
                ("listed", B("True when the doctor or clinic has a listing there."), true),
                ("url", S("The listing's address."), false),
                ("name", S("The name the listing shows."), false),
                ("phone", S("The phone number(s) the listing shows."), false),
                ("address", S("The address the listing shows."), false),
                ("note", S("Anything worth knowing, e.g. the listing says permanently closed."), false)));
        if (Has(u, "website.edit"))
            tools.Add(Tool("page_text_suggest", "Suggest page text", "Saves new text for a page as a draft beside the live text; nothing changes on the site until it is applied " +
                "(page_text_apply, or a person in Marketing → Manage Website → Pages). " +
                "Write for people in the town first: name the place as people search it (Purnia, Kishanganj), keep medical statements accurate and cautious, never invent doctors, fees or numbers. " +
                "Besides the title, description, intro and questions, a page can have up to 4 sections, up to 8 links to other pages of the same site, a short Hindi intro and structured-data topics; " +
                "a slot left out keeps what the page has. For path /llms.txt give only the intro: the lines added to the site's llms.txt, one fact per line.", false,
                ("path", S("The page address, e.g. /specialties/urology/purnea-bihar, or /llms.txt."), true),
                site,
                ("main_keyword", S("The main phrase it should rank for."), false),
                ("title", S("Title shown on Google, 30 to 60 characters, with the phrase and the town."), false),
                ("description", S("Description shown under the title, 120 to 160 characters."), false),
                ("intro", S("A short intro shown at the top of the page (plain text, 60 to 150 words)."), false),
                ("faq", S("Questions and answers, each as a line starting Q: followed by a line starting A:."), false),
                ("sections", Sections(), false),
                ("links", Links(), false),
                ("intro_hi", S("A short intro in Hindi (Devanagari), 30 to 100 words; empty text removes it."), false),
                ("about", Strings("Topics the page is about, for structured data (schema.org about), e.g. Kidney stones. Up to 6; an empty list removes them."), false),
                ("alternate_names", Strings("Other names people search for it by, e.g. पथरी का डॉक्टर, kidney stone doctor Purnia. Up to 6; an empty list removes them."), false),
                ("note", S("Why: the searches it answers and what the figures showed."), false)));
        if (Has(u, "website.publish"))
            tools.Add(Tool("page_text_apply", "Put page text live", "Puts a page's draft live. The content check runs first (no NMC promise or cure words, Doctor Dekho free for life and 1HMS up to ₹12,000 a year, " +
                "no partner named without consent); a draft that fails stays a draft. The site shows it within five minutes. Medical articles belong in the Health Wiki, which needs a doctor's approval.", false,
                ("path", S("The page address with the draft."), true), site));
        return tools;
    }

    private static string? Site(JsonElement args)
    {
        var s = Str(args, "site")?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(s)) return null;
        return WebsiteRules.Sites.Contains(s) ? s : throw new InputException("site is doctordekho or nexeagle.");
    }

    private static WebsiteActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = $"{u.FullName} (via Claude)", CanEdit = Has(u, "website.edit"), CanPublish = Has(u, "website.publish"), Automatic = true,
    };

    private static JsonObject Sections() => new()
    {
        ["type"] = "array", ["description"] = $"Up to {WebsiteRules.MaxSections} extra sections shown in the page's CMS slot (plain text; a blank line starts a new paragraph). An empty list removes them.",
        ["items"] = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("heading", "body"),
            ["properties"] = new JsonObject { ["heading"] = S("The section's heading, up to 100 characters."), ["body"] = S("Its text, up to 2,500 characters.") },
        },
    };

    private static JsonObject Links() => new()
    {
        ["type"] = "array", ["description"] = $"Up to {WebsiteRules.MaxLinks} links to other pages of the same site, shown as related pages. An empty list removes them.",
        ["items"] = new JsonObject
        {
            ["type"] = "object", ["additionalProperties"] = false, ["required"] = new JsonArray("text", "path"),
            ["properties"] = new JsonObject { ["text"] = S("The link's words, e.g. Kidney stone doctors in Purnia."), ["path"] = S("The page's address, starting with /.") },
        },
    };

    private static JsonObject Strings(string description) => new() { ["type"] = "array", ["description"] = description, ["items"] = new JsonObject { ["type"] = "string" } };

    private static List<T>? Objects<T>(JsonElement args, string name, Func<JsonElement, T> read)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Array) throw new InputException($"{name} is a list.");
        return v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(read).ToList();
    }

    private static List<string>? StringList(JsonElement args, string name)
    {
        if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null) return null;
        if (v.ValueKind != JsonValueKind.Array) throw new InputException($"{name} is a list of words.");
        return v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList();
    }

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "website.view")) return BoardToolResult.Fail("Your role does not include Manage Website.");
        if (name is "page_text_suggest" or "doctor_listing_record" && !Has(u, "website.edit")) return BoardToolResult.Fail("Your role can look at the website but not change it.");
        if (name == "page_text_apply" && !Has(u, "website.publish")) return BoardToolResult.Fail("Putting page text live needs the website.publish permission.");
        try
        {
            switch (name)
            {
                case "doctor_profiles":
                    if (_doctors == null) return BoardToolResult.Fail("Doctor profiles are not available here.");
                    return Doctors(await _doctors.ListAsync(Str(args, "view"), Str(args, "search")));
                case "doctor_listing_record":
                    if (_doctors == null) return BoardToolResult.Fail("Doctor profiles are not available here.");
                    var rec = await _doctors.SaveListingAsync(Actor(u), Need(args, "doctor"), Need(args, "site"), new DoctorListingSave
                    {
                        Status = Bool(args, "listed") ? "Listed" : "NotListed", Url = Str(args, "url"), FoundName = Str(args, "name"), FoundPhone = Str(args, "phone"),
                        FoundAddress = Str(args, "address"), Note = Str(args, "note"),
                    }, true);
                    return rec.Ok ? BoardToolResult.Ok(rec.Message ?? "Saved.") : BoardToolResult.Fail(rec.Message ?? "Not saved.");
                case "google_doctor_leads":
                    if (_leads == null) return BoardToolResult.Fail("The Google call list is not available here.");
                    return Leads(await _leads.ListAsync(Str(args, "town"), Str(args, "status") ?? "open", int.TryParse(Str(args, "page"), out var pg) ? pg : 1));
                case "google_doctor_lead_save":
                    if (_leads == null) return BoardToolResult.Fail("The Google call list is not available here.");
                    var ls = await _leads.SaveAsync(Actor(u), Need(args, "place_id"), new GoogleDoctorLeadSave
                    {
                        Status = Need(args, "status"), Note = Str(args, "note"),
                        DoctorsAdded = int.TryParse(Str(args, "doctors_added"), out var da) ? da : null,
                    }, true);
                    return ls.Ok ? BoardToolResult.Ok(ls.Message ?? "Saved.") : BoardToolResult.Fail(ls.Message ?? "Not saved.");
                case "records_quality":
                {
                    if (_quality == null) return BoardToolResult.Fail("Doctor records quality is not available here.");
                    var q = await _quality.QualityAsync(Str(args, "area"));
                    var sb = new System.Text.StringBuilder();
                    sb.AppendLine($"Doctor records check: {q.Rows} rows (Google places left out), {q.WithFindings} with something to check, {q.NoArea} in no known area.");
                    sb.AppendLine("By kind: " + string.Join(", ", q.ByKind.OrderByDescending(x => x.Value).Select(x => $"{RecordQualityRules.KindLabels.GetValueOrDefault(x.Key, x.Key)} {x.Value}")) + ".");
                    foreach (var a in q.Areas)
                        sb.AppendLine($"- {a.Name} ({a.State}): {a.Rows} rows, {a.WithFindings} to check, {a.ToCall} on the call list; caller {a.Caller ?? "not set"}; PIN starts {string.Join(", ", a.PinPrefixes)}");
                    if (q.Duplicates.Count > 0) sb.AppendLine($"Likely duplicates: {q.Duplicates.Count}, e.g. " + string.Join("; ", q.Duplicates.Take(5).Select(p => $"{p.A.Name} [{p.A.Id}] and {p.B.Name} [{p.B.Id}] ({p.Why})")) + ".");
                    if (q.Spellings.Count > 0) sb.AppendLine("Town spellings: " + string.Join("; ", q.Spellings.Take(10).Select(x => $"\"{x.Written}\" for {x.Town} ({x.Rows} rows)")) + ".");
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "records_call_list":
                {
                    if (_quality == null) return BoardToolResult.Fail("Doctor records quality is not available here.");
                    var r = await _quality.CallListAsync(Need(args, "area"));
                    if (!r.Ok || r.Data == null) return BoardToolResult.Fail(r.Message ?? "No such area.");
                    var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(5.5));
                    var md = CMSAPI.Application.Services.RecordCallListText.Markdown(r.Data, today.AddDays(-(((int)today.DayOfWeek + 6) % 7)));
                    return BoardToolResult.Ok(md.Length > MaxAnswer ? md[..MaxAnswer] + "\n…(cut short)" : md);
                }
                case "doctor_records":
                    if (_records == null) return BoardToolResult.Fail("Doctor records are not available here.");
                    return Records(await _records.ListAsync(), Str(args, "search"), Str(args, "town"), Str(args, "source"));
                case "doctor_record_save":
                    if (_records == null) return BoardToolResult.Fail("Doctor records are not available here.");
                    var idText = Str(args, "id")?.Trim();
                    Guid? recId = null;
                    if (!string.IsNullOrEmpty(idText))
                    {
                        if (!Guid.TryParse(idText.StartsWith("rec:") ? idText[4..] : idText, out var gid))
                            return BoardToolResult.Fail("id is a row the team typed in (rec:…); Doctor Dekho's doctors are changed in Unclaimed doctors or 1HMS.");
                        recId = gid;
                    }
                    var rs = await _records.SaveAsync(Actor(u), recId, new DoctorRecordSave
                    {
                        Name = Need(args, "name"), Kind = Str(args, "kind"), Qualifications = Str(args, "degree"), Speciality = Str(args, "speciality"),
                        Clinic = Str(args, "clinic"), Address = Str(args, "address"), Town = Str(args, "town"), Pincode = Str(args, "pin"),
                        Phone = Str(args, "phone"), PlaceId = Str(args, "place_id"), Status = Str(args, "status"), Note = Str(args, "note"),
                    }, true);
                    return rs.Ok ? BoardToolResult.Ok($"{rs.Message} Row {rs.Data!.Id}.") : BoardToolResult.Fail(rs.Message ?? "Not saved.");
                case "website_today": return Today(await _website.TodayAsync(Site(args)));
                case "site_coverage": return Coverage(await _website.CoverageAsync(Site(args)), Bool(args, "only_problems"));
                case "fix_list": return Fixes(await _website.FixListAsync(Site(args)));
                case "site_places": return Places(await _website.PlacesAsync(Site(args)));
                case "page_text": return FromResult(await _website.PageTextAsync(Site(args), Need(args, "path")), "Page text (live, and any draft waiting):");
                case "page_check": return Check(await _website.CheckPageAsync(new PageCheckRequest { Url = Need(args, "url"), Keyword = Str(args, "keyword") }));
                case "page_text_suggest":
                {
                    var aboutList = StringList(args, "about");
                    var altList = StringList(args, "alternate_names");
                    var r = await _website.SaveDraftAsync(Actor(u), new PageTextSave
                    {
                        Site = Site(args), Path = Need(args, "path"), MainKeyword = Str(args, "main_keyword"), Title = Str(args, "title"),
                        Description = Str(args, "description"), Intro = Str(args, "intro"), Faq = ParseFaq(Str(args, "faq")), Note = Str(args, "note"),
                        Sections = Objects(args, "sections", x => new PageSection { Heading = Str(x, "heading") ?? "", Body = Str(x, "body") ?? "" }),
                        Links = Objects(args, "links", x => new PageLink { Text = Str(x, "text") ?? "", Path = Str(x, "path") ?? "" }),
                        IntroHi = Str(args, "intro_hi"),
                        About = aboutList == null && altList == null ? null : new PageAbout { About = aboutList ?? new(), AlternateNames = altList ?? new() },
                    });
                    return r.Ok
                        ? BoardToolResult.Ok($"Draft saved for {r.Data!.Path}. Nothing is live yet: " +
                            (Has(u, "website.publish") ? "put it live with page_text_apply, or a person applies it in Marketing → Manage Website → Pages." : "a person applies it in Marketing → Manage Website → Pages."))
                        : BoardToolResult.Fail(r.Message ?? "The draft was not saved.");
                }
                case "page_text_apply":
                {
                    var r = await _website.ApplyDraftAsync(Actor(u), new PageTextRef { Site = Site(args), Path = Need(args, "path") });
                    return r.Ok ? BoardToolResult.Ok($"{r.Data!.Path} is live: {r.Message}") : BoardToolResult.Fail(r.Message ?? "It was not put live.");
                }
                default: return BoardToolResult.Fail("There is no website tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    /// <summary>"Q: ...\nA: ..." lines into questions and answers.</summary>
    public static List<FaqItem> ParseFaq(string? text)
    {
        var list = new List<FaqItem>();
        FaqItem? cur = null;
        foreach (var raw in (text ?? string.Empty).Split('\n'))
        {
            var line = raw.Trim();
            if (line.StartsWith("Q:", StringComparison.OrdinalIgnoreCase))
            {
                cur = new FaqItem { Q = line[2..].Trim() };
                list.Add(cur);
            }
            else if (line.StartsWith("A:", StringComparison.OrdinalIgnoreCase) && cur != null) cur.A = line[2..].Trim();
            else if (line.Length > 0 && cur != null && cur.A.Length > 0) cur.A += " " + line;
        }
        return list.Where(f => f.Q.Length > 0 && f.A.Length > 0).ToList();
    }

    private static string Num(decimal? p) => p == null ? "–" : p.Value.ToString("0.#");

    private static BoardToolResult Today(WebsiteTodayDto t)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Website today ({t.Site}): {t.Impressions} showings in Google over 28 days (previous 28: {t.PreviousImpressions}), {t.Clicks} clicks, average position {Num(t.Position)}.");
        sb.AppendLine($"Towns served: {t.PlacesServed}, of which {t.PlacesWithoutPages} have no pages yet. Page text drafts waiting: {t.DraftsWaiting}.");
        sb.AppendLine("To do, most urgent first:");
        foreach (var x in t.Tasks) sb.AppendLine($"- [{x.Kind}] {x.Title}. {x.Detail} Do: {x.Action}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Coverage(CoverageDto c, bool onlyProblems)
    {
        var sb = new StringBuilder();
        if (!c.SitemapRead) sb.AppendLine($"Note: {c.SitemapError} Pages that exist cannot be told apart from missing ones.");
        sb.AppendLine($"Coverage of {c.Site}, {c.From:yyyy-MM-dd} to {c.To:yyyy-MM-dd} ({c.SitemapPages} pages in the sitemap). Place · status · doctors · speciality pages · condition pages · showings · clicks · position · advice:");
        foreach (var r in c.Rows.Where(r => !onlyProblems || r.Status != "good"))
        {
            var name = r.Area == null ? $"{r.City}, {r.State}" : $"  {r.Area} ({r.City})";
            sb.AppendLine($"- {name}{(r.Served ? "" : " [off]")} · {r.Status} · {(r.Doctors?.ToString() ?? "–")} · {r.Pages} · {r.ConditionPages} · {r.Impressions} · {r.Clicks} · {Num(r.Position)} · {r.Advice}");
            foreach (var cell in r.Cells.Where(x => x.Impressions > 0).OrderByDescending(x => x.Impressions).Take(4))
                sb.AppendLine($"    {cell.Path}: {cell.Impressions} showings, {cell.Clicks} clicks, position {Num(cell.Position)}{(cell.HasPageText ? ", has page text" : "")}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Fixes(List<FixItemDto> list)
    {
        if (list.Count == 0) return BoardToolResult.Ok("Nothing on the fix list.");
        var sb = new StringBuilder($"{list.Count} things to fix, most urgent first:\n");
        foreach (var f in list) sb.AppendLine($"- P{f.Priority} [{f.Kind}] {f.Title}. {f.Detail} Do: {f.Action}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Places(List<SitePlaceDto> list)
    {
        if (list.Count == 0) return BoardToolResult.Ok("No places are set for this site.");
        var sb = new StringBuilder("Places served (address part in brackets):\n");
        foreach (var p in list)
            sb.AppendLine(p.Area == null
                ? $"- {p.City}, {p.State} ({p.CityId}){(p.AlsoKnownAs != null ? $", searched as {p.AlsoKnownAs}" : "")}{(p.IsActive ? "" : " [off]")}"
                : $"  - {p.Area} ({p.CityId}/{p.AreaSlug}){(p.IsActive ? "" : " [off]")}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Check(WorkResult<PageCheckDto> r)
    {
        if (!r.Ok) return BoardToolResult.Fail(r.Message ?? "The page could not be checked.");
        var c = r.Data!;
        var sb = new StringBuilder($"Page check of {c.Url}: {c.Passed} of {c.Checks.Count} pass (answered {c.Status} in {c.Milliseconds} ms).\n");
        sb.AppendLine($"Title: {c.Title ?? "(none)"}");
        sb.AppendLine($"Description: {c.Description ?? "(none)"}");
        sb.AppendLine($"Headings: {string.Join(" | ", c.Headings.Take(8))}");
        foreach (var x in c.Checks.OrderBy(x => x.Pass)) sb.AppendLine($"{(x.Pass ? "✓" : "✗")} {x.Name}: {x.Advice}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Doctors(DoctorPresenceListDto d)
    {
        var sb = new System.Text.StringBuilder();
        if (d.Problem != null) sb.AppendLine(d.Problem);
        var c = d.Counts;
        sb.AppendLine($"{c.Doctors} doctors on Doctor Dekho: {c.WithGaps} pages missing details, {c.ListingLinked} Google listings linked ({c.ListingAsked} asked), {c.WithBadge} with the badge on a website.");
        foreach (var x in d.Items.Take(40))
        {
            sb.AppendLine($"- {x.Name} ({x.Specialty ?? "-"}, {x.City ?? "-"}, {x.Kind}): {x.Impressions} showings in 28 days · missing: {(x.Gaps.Count == 0 ? "nothing" : string.Join(", ", x.Gaps))} · " +
                          $"Google listing: {x.ListingStatus}{(x.ListingVisits > 0 ? $" ({x.ListingVisits} visits)" : "")} · badge: {(x.BadgePages.Count == 0 ? "not seen" : string.Join(", ", x.BadgePages))}" +
                          $"{(x.AskedAt != null ? $" · asked {x.AskedAt:dd MMM} by {x.AskedBy}" : "")} · share page {x.ShareUrl} · key {x.Key}" +
                          $" · page shows: {x.Clinic ?? "-"}, {x.Address ?? "-"}, phone {x.Phone ?? "-"}" +
                          $" · listings: {string.Join("; ", x.Listings.Select(l => $"{l.Name} {(l.Status == "Unchecked" ? "not checked (search: " + l.SearchUrl + ")" : l.Status + (l.Problems.Count > 0 ? ": " + string.Join(" ", l.Problems) : " (matches)"))}"))}");
        }
        if (d.Items.Count > 0) sb.AppendLine("Message for the first doctor (a person sends it):\n" + d.Items[0].MessageEn);
        return BoardToolResult.Ok(sb.ToString());
    }

    public static BoardToolResult Records(DoctorRecordsDto d, string? search, string? town, string? source)
    {
        IEnumerable<DoctorRecordRowDto> rows = d.Rows;
        if (!string.IsNullOrWhiteSpace(source)) rows = rows.Where(r => string.Equals(r.Source, source.Trim(), StringComparison.OrdinalIgnoreCase));
        var t = DoctorRecordRules.Town(town);
        if (t != null) rows = rows.Where(r => string.Equals(r.Town, t, StringComparison.OrdinalIgnoreCase));
        if (!string.IsNullOrWhiteSpace(search))
        {
            var q = search.Trim().ToLowerInvariant();
            var qd = new string(q.Where(char.IsDigit).ToArray());
            rows = rows.Where(r => new[] { r.Name, r.Qualifications, r.Speciality, r.Clinic, r.Address, r.Town, r.Pincode }.Any(v => v != null && v.ToLowerInvariant().Contains(q))
                || (qd.Length >= 4 && r.Phone != null && new string(r.Phone.Where(char.IsDigit).ToArray()).Contains(qd)));
        }
        var list = rows.ToList();
        var sb = new System.Text.StringBuilder();
        sb.AppendLine("Sheet: " + string.Join(", ", d.Counts.Where(c => c.Key != "All").Select(c => $"{(d.Sources.TryGetValue(c.Key, out var l) ? l : c.Key)} {c.Value}")) + $"; {d.Counts.GetValueOrDefault("All")} rows in all.");
        sb.AppendLine($"{list.Count} row(s) match" + (list.Count > 100 ? ", first 100:" : ":"));
        foreach (var r in list.Take(100))
        {
            var name = r.Name ?? "(Google place; details shown only in the call list)";
            var parts = new[] { r.Qualifications, r.Speciality, r.Clinic, r.Address, r.Town, r.Pincode, r.Phone }.Where(v => !string.IsNullOrWhiteSpace(v));
            sb.AppendLine($"- {name} · {string.Join(" · ", parts)} · {r.SourceLabel} · {r.StatusLabel}" + (r.Gaps.Count > 0 ? $" · page lacks: {string.Join(", ", r.Gaps)}" : string.Empty)
                + (r.Note != null ? $" · note: {r.Note}" : string.Empty) + $" · {r.Id}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Leads(GoogleDoctorLeadsDto d)
    {
        var sb = new System.Text.StringBuilder();
        if (!d.Configured) sb.AppendLine("Google:PlacesApiKey is not set, so Google's details cannot be shown; the list still has each place's ID and status.");
        sb.AppendLine("Towns: " + string.Join("; ", d.Towns.Where(t => t.Found > 0).Select(t => $"{t.Name} {t.Found} found, {t.ToCall} to call, {t.Added} added ({t.DoctorsAdded} doctors)")));
        sb.AppendLine($"Page {d.Page} of {Math.Max(1, (d.Total + d.PageSize - 1) / d.PageSize)} ({d.Total} places):");
        foreach (var l in d.Items)
        {
            var g = l.Google;
            sb.AppendLine($"- {(g?.Name ?? "(Google did not answer)")} · {l.Town} · searched as {l.Speciality} · {l.StatusLabel}" + (l.Note != null ? $" · note: {l.Note}" : string.Empty));
            if (g != null)
                sb.AppendLine($"  {g.Address ?? "no address"} · {g.Phone ?? "no phone on Google"}" + (g.ClosedForGood ? " · Google says closed for good" : string.Empty) + $" · place_id {l.PlaceId}");
            else sb.AppendLine($"  place_id {l.PlaceId}");
        }
        sb.AppendLine("Google's details are for the call only; add a doctor with what the clinic confirms.");
        return BoardToolResult.Ok(sb.ToString());
    }
}
