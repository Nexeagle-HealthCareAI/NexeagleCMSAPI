using System.Globalization;
using System.Text;
using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using static CMSAPI.Application.Services.CmsToolKit;

namespace CMSAPI.Application.Services;

/// <summary>
/// Google for Claude: Business Profile reviews (google.view to read; google.reviews to save a reply draft, which a
/// person posts), Search Console indexing (read, and checking one page), and Google Ads suggestions (google.ads; read
/// only). Claude never posts a review reply, never changes an ad, never spends money.
/// </summary>
public class GoogleMarketingTools : ICmsToolSet
{
    private static readonly HashSet<string> Names = new() { "google_reviews", "google_review_draft", "google_indexing", "google_check_page", "google_ads_suggestions" };
    private static readonly string[] Sites = { "doctordekho", "nexeagle" };

    private readonly IGoogleReviewsService _reviews;
    private readonly IGoogleIndexService _index;
    private readonly IGoogleAdsAdviceService _advice;
    private readonly IGoogleSetupService _setup;

    public GoogleMarketingTools(IGoogleReviewsService reviews, IGoogleIndexService index, IGoogleAdsAdviceService advice, IGoogleSetupService setup)
    {
        _reviews = reviews;
        _index = index;
        _advice = advice;
        _setup = setup;
    }

    public bool Handles(string name) => Names.Contains(name);

    public IEnumerable<BoardTool> List(ConnectedUser u)
    {
        if (!Has(u, "google.view")) return Array.Empty<BoardTool>();
        var site = ("site", E("doctordekho (the default) or nexeagle.", Sites), false);
        var tools = new List<BoardTool>
        {
            Tool("google_reviews", "Google reviews", "Business Profile reviews: those waiting for a reply (with why, and the reply the CMS has ready), or the replied ones, " +
                 "and whether praise is answered on its own.", true,
                ("brand", E("doctordekho or nexeagle; both when left out.", Sites), false),
                ("view", E("waiting (the default), replied or all.", "waiting", "replied", "all"), false)),
            Tool("google_indexing", "Google indexing", "Which important pages Google has not indexed and why, in plain words, with the sitemaps. A person asks Google to index a page in Search Console.", true, site),
            Tool("google_check_page", "Check a page in Google", "Asks Search Console now whether Google has one page in its index, and why not.", true,
                site, ("url", S("The full address of the page."), true)),
        };
        if (Has(u, "google.reviews"))
            tools.Add(Tool("google_review_draft", "Draft a review reply", "Saves a reply draft for one review; a person checks it and posts it. Write in the reviewer's language " +
                 "(Hindi for Hindi, Hinglish for Hinglish, else English), in their tone and length, simple words, their first name. Never mention their illness, treatment, " +
                 "bills or prices, never confirm they were a patient, never promise anything; for a complaint, say sorry and give the brand's WhatsApp number or email.", false,
                ("id", S("The review's id from google_reviews."), true), ("text", S("The reply."), true)));
        if (Has(u, "google.ads"))
            tools.Add(Tool("google_ads_suggestions", "Google Ads suggestions", "Search terms that cost money and brought no leads (to add as negative keywords), searches no ad covers, " +
                 "budget, rank and cost-per-lead hints, and approved ad text from Brand Studio. Suggestions only: a person makes changes in Google Ads.", true, site));
        return tools;
    }

    private static GoogleActor Actor(ConnectedUser u) => new()
    {
        UserId = u.UserId, Name = u.FullName, CanAds = Has(u, "google.ads"), CanReviews = Has(u, "google.reviews"), ViaClaude = true,
    };

    private async Task<Guid> AccountAsync(JsonElement args)
    {
        var site = (Str(args, "site") ?? "doctordekho").Trim().ToLowerInvariant();
        if (!Sites.Contains(site)) throw new InputException("site is doctordekho or nexeagle.");
        var a = (await _setup.AccountsAsync()).FirstOrDefault(x => x.Site == site);
        return a?.AccountId ?? throw new InputException($"No Google account is set up for {(site == "nexeagle" ? "nexeagle.com" : "Doctor Dekho")} yet (Google → Setup).");
    }

    private static string Rs(decimal v) => "₹" + Math.Round(v, 0).ToString("N0", CultureInfo.GetCultureInfo("en-IN"));

    public async Task<BoardToolResult> CallAsync(ConnectedUser u, string name, JsonElement args)
    {
        if (!Has(u, "google.view")) return BoardToolResult.Fail("Your role does not include Google.");
        try
        {
            switch (name)
            {
                case "google_reviews":
                {
                    var view = Str(args, "view")?.Trim().ToLowerInvariant();
                    var brand = Str(args, "brand")?.Trim().ToLowerInvariant();
                    var r = await _reviews.ListAsync(Actor(u), brand, view);
                    return r.Ok ? Reviews(r.Data!, view ?? "waiting") : BoardToolResult.Fail(r.Message ?? "Reviews could not be read.");
                }
                case "google_review_draft":
                {
                    if (!Has(u, "google.reviews")) return BoardToolResult.Fail("Your role can read reviews but not reply to them.");
                    var r = await _reviews.SaveDraftAsync(Actor(u), NeedId(args, "id"), Need(args, "text"));
                    if (!r.Ok) return BoardToolResult.Fail(r.Message ?? "Not saved.");
                    var sb = new StringBuilder($"Draft saved under {u.FullName}'s name, marked via Claude. Nothing is posted: a person checks it and taps Post.");
                    if (r.Data!.Must.Count > 0) sb.Append(" Must change: " + string.Join(" ", r.Data.Must));
                    if (r.Data.Should.Count > 0) sb.Append(" Look at: " + string.Join(" ", r.Data.Should));
                    return BoardToolResult.Ok(sb.ToString());
                }
                case "google_indexing":
                {
                    var r = await _index.OverviewAsync(await AccountAsync(args), null);
                    return r.Ok ? Index(r.Data!) : BoardToolResult.Fail(r.Message ?? "Not read.");
                }
                case "google_check_page":
                {
                    var r = await _index.InspectAsync(Actor(u), await AccountAsync(args), Need(args, "url"));
                    if (!r.Ok) return BoardToolResult.Fail(r.Message ?? "Not checked.");
                    var i = r.Data!;
                    return BoardToolResult.Ok($"{i.Url}: {i.Plain}{(i.LastCrawlAt != null ? $" Google last read it {i.LastCrawlAt.Value.AddHours(5.5):dd MMM yyyy}." : string.Empty)} " +
                                              $"To ask Google to index it, a person opens {i.InspectLink} and taps Request indexing.");
                }
                case "google_ads_suggestions":
                {
                    if (!Has(u, "google.ads")) return BoardToolResult.Fail("Your role does not include Google Ads.");
                    var r = await _advice.AdviceAsync(await AccountAsync(args));
                    return r.Ok ? Advice(r.Data!) : BoardToolResult.Fail(r.Message ?? "Not read.");
                }
                default: return BoardToolResult.Fail("There is no Google tool called " + name + ".");
            }
        }
        catch (InputException e)
        {
            return BoardToolResult.Fail(e.Message);
        }
    }

    private static BoardToolResult Reviews(GoogleReviewsDto d, string view)
    {
        var sb = new StringBuilder();
        if (d.Problem != null) sb.AppendLine(d.Problem);
        var c = d.Counts;
        sb.AppendLine($"Reviews: {c.Total} in all{(c.Average != null ? $", average {c.Average:0.0} stars" : "")}; {c.Waiting} waiting for a reply ({c.Urgent} urgent); " +
                      $"{c.AutoReplied30} answered on their own in 30 days. Praise auto-replies are {(d.Settings.AutoOn ? $"ON for {d.Settings.MinStars}+ stars" : "OFF")}.");
        if (d.Items.Count == 0) { sb.AppendLine($"Nothing in \"{view}\"."); return BoardToolResult.Ok(sb.ToString()); }
        sb.AppendLine("(id · brand · stars · who · language · status · why · what they wrote · reply or ready draft)");
        foreach (var r in d.Items.Take(40))
        {
            var reply = r.Reply != null ? $"replied by {r.RepliedBy}: \"{r.Reply}\"" : r.Draft != null ? $"draft by {r.DraftBy}: \"{r.Draft}\"" : "no draft";
            sb.AppendLine($"- {r.ReviewId} · {r.Brand} · {r.Stars}★ · {r.ReviewerName ?? "anonymous"} · {r.Language} · {(r.Urgent ? "URGENT " : "")}{r.Status} · {r.Reason ?? "-"} · " +
                          $"\"{r.Comment}\" · {reply.Replace("\n", " ")}");
        }
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Index(GoogleIndexDto d)
    {
        var sb = new StringBuilder();
        if (d.Problem != null) sb.AppendLine(d.Problem);
        sb.AppendLine($"{d.Site}: {d.Indexed} pages in Google, {d.NotIndexed} not indexed, {d.Problems} with a problem, {d.Unchecked} not checked yet.");
        foreach (var m in d.Sitemaps)
            sb.AppendLine($"Sitemap {m.Path}: {(m.Submitted?.ToString("N0") ?? "?")} addresses, {m.Errors} errors, {m.Warnings} warnings, last read {(m.LastRead?.AddHours(5.5).ToString("dd MMM") ?? "never")}.");
        if (d.Sitemaps.Count == 0) sb.AppendLine($"No sitemap is submitted. A person can submit {d.ExpectedSitemap} from Google → Indexing.");
        foreach (var i in d.Items.Take(40))
            sb.AppendLine($"- {i.Url} ({i.Impressions} impressions in 28 days): {i.Plain}");
        return BoardToolResult.Ok(sb.ToString());
    }

    private static BoardToolResult Advice(GoogleAdsAdviceDto d)
    {
        var sb = new StringBuilder("Google Ads suggestions (nothing is changed from here):\n");
        if (d.Wasted.Count > 0)
        {
            sb.AppendLine($"Search terms with no leads, {Rs(d.WastedTotal)} in 30 days; add as negative keywords:");
            foreach (var w in d.Wasted.Take(20)) sb.AppendLine($"- \"{w.Term}\" ({w.Match} match), {Rs(w.Cost)}, {w.Clicks} clicks, {w.Campaign}: {w.Why}");
        }
        if (d.NewKeywords.Count > 0)
        {
            sb.AppendLine("Searches with demand that no ad covers:");
            foreach (var k in d.NewKeywords) sb.AppendLine($"- {k.Text} ({k.Searches:N0} a month{(k.City != null ? ", " + k.City : "")}{(k.HighBid != null ? $", top of page up to {Rs(k.HighBid.Value)}" : "")})");
        }
        foreach (var h in d.Hints) sb.AppendLine($"- {h.Campaign}: {h.Text}");
        foreach (var t in d.AdText) sb.AppendLine($"- Ad text from Brand Studio for \"{t.Question}\"{(t.FitsCampaign != null ? $" (fits {t.FitsCampaign})" : "")}: {string.Join(" | ", t.Headlines)} — {string.Join(" | ", t.Descriptions)}");
        if (d.Wasted.Count == 0 && d.NewKeywords.Count == 0 && d.Hints.Count == 0 && d.AdText.Count == 0) sb.AppendLine("Nothing to suggest right now.");
        return BoardToolResult.Ok(sb.ToString());
    }
}
