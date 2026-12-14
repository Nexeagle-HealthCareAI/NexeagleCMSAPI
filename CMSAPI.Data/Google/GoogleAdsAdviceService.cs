using System.Text.Json;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CMSAPI.Data.Google;

/// <summary>
/// Google Ads suggestions, read only: search terms that cost money and brought nothing, searches with demand that no
/// ad covers (from Keywords), budget, rank and cost-per-lead hints, and approved Google Ads text from Brand Studio.
/// The rules are GoogleAdviceRules. Nothing here changes an ad or spends money; a person does that in Google Ads.
/// </summary>
public class GoogleAdsAdviceService : IGoogleAdsAdviceService
{
    private static readonly TimeSpan CacheFor = TimeSpan.FromHours(1);
    private const decimal MinWaste = 200m;

    private readonly CmsDbContext _db;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _keys;
    private readonly IMemoryCache _cache;
    private readonly Func<DateTime> _now;

    public GoogleAdsAdviceService(CmsDbContext db, IGoogleApi google, GoogleKeys keys, IMemoryCache cache)
        : this(db, google, keys, cache, () => DateTime.UtcNow) { }

    internal GoogleAdsAdviceService(CmsDbContext db, IGoogleApi google, GoogleKeys keys, IMemoryCache cache, Func<DateTime> now)
    {
        _db = db;
        _google = google;
        _keys = keys;
        _cache = cache;
        _now = now;
    }

    private static decimal Money(JsonElement m) => (decimal)(GoogleApi.Num(m, "costMicros") ?? 0) / 1_000_000m;
    private static double Conv(JsonElement m) => GoogleApi.Num(m, "conversions") ?? 0;

    public async Task<WorkResult<GoogleAdsAdviceDto>> AdviceAsync(Guid accountId, CancellationToken ct = default)
    {
        var a = await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == accountId && x.IsActive, ct);
        if (a == null) return WorkResult<GoogleAdsAdviceDto>.Fail(404, "This account does not exist.");
        var c = _keys.Client(a);
        if (c == null) return WorkResult<GoogleAdsAdviceDto>.Fail(400, "Sign in with Google in Setup first.");
        if (string.IsNullOrEmpty(a.AdsCustomerId)) return WorkResult<GoogleAdsAdviceDto>.Fail(400, "Choose the Google Ads account in Setup first.");
        var key = $"google:advice:{a.AccountId}:{a.AdsCustomerId}";
        if (_cache.TryGetValue(key, out GoogleAdsAdviceDto? hit) && hit != null) return WorkResult<GoogleAdsAdviceDto>.Success(hit);

        var cid = a.AdsCustomerId;
        var login = a.AdsLoginCustomerId;
        var today = DateOnly.FromDateTime(_now().AddHours(5.5));
        var prevFrom = today.AddDays(-14).ToString("yyyy-MM-dd");
        var prevTo = today.AddDays(-8).ToString("yyyy-MM-dd");
        const string campaignFields = "campaign.name, campaign_budget.amount_micros, metrics.cost_micros, metrics.conversions, metrics.search_budget_lost_impression_share, metrics.search_rank_lost_impression_share";
        try
        {
            var termsTask = _google.AdsSearchAsync(c, cid, login,
                "SELECT search_term_view.search_term, search_term_view.status, campaign.name, ad_group.name, metrics.cost_micros, metrics.clicks, metrics.conversions " +
                "FROM search_term_view WHERE segments.date DURING LAST_30_DAYS AND metrics.cost_micros > 0 ORDER BY metrics.cost_micros DESC LIMIT 400", ct);
            var keywordsTask = _google.AdsSearchAsync(c, cid, login,
                "SELECT ad_group_criterion.keyword.text FROM keyword_view WHERE ad_group_criterion.status != 'REMOVED' AND campaign.status != 'REMOVED' LIMIT 3000", ct);
            var weekTask = _google.AdsSearchAsync(c, cid, login, $"SELECT {campaignFields} FROM campaign WHERE campaign.status = 'ENABLED' AND segments.date DURING LAST_7_DAYS", ct);
            var prevTask = _google.AdsSearchAsync(c, cid, login, $"SELECT {campaignFields} FROM campaign WHERE campaign.status = 'ENABLED' AND segments.date BETWEEN '{prevFrom}' AND '{prevTo}'", ct);
            var twoTask = _google.AdsSearchAsync(c, cid, login, $"SELECT {campaignFields} FROM campaign WHERE campaign.status = 'ENABLED' AND segments.date DURING LAST_14_DAYS", ct);
            await Task.WhenAll(termsTask, keywordsTask, weekTask, prevTask, twoTask);

            var terms = termsTask.Result.Select(r => new GoogleAdviceRules.TermRow(
                GoogleApi.Str(GoogleApi.Obj(r, "searchTermView"), "searchTerm") ?? string.Empty,
                GoogleApi.Str(GoogleApi.Obj(r, "campaign"), "name"), GoogleApi.Str(GoogleApi.Obj(r, "adGroup"), "name"),
                Money(GoogleApi.Obj(r, "metrics")), (long)(GoogleApi.Num(GoogleApi.Obj(r, "metrics"), "clicks") ?? 0), Conv(GoogleApi.Obj(r, "metrics")),
                GoogleApi.Str(GoogleApi.Obj(r, "searchTermView"), "status"))).Where(t => t.Term.Length > 0).ToList();
            var wasted = GoogleAdviceRules.Wasted(terms, MinWaste);
            if (terms.Count > 0 && terms.All(t => t.Conversions == 0))
                foreach (var w in wasted.Where(w => w.Match == "exact"))
                    w.Why = $"{w.Clicks} clicks and no conversions recorded in Google Ads in 30 days (check that leads are sent to Google Ads in Setup).";

            var adKeywords = keywordsTask.Result.Select(r => GoogleApi.Str(GoogleApi.Obj(GoogleApi.Obj(r, "adGroupCriterion"), "keyword"), "text") ?? string.Empty)
                .Where(k => k.Length > 0).ToList();
            var site = a.Site ?? "doctordekho";
            var keywordRows = await _db.Keywords.AsNoTracking().Where(k => k.Site == site && k.Status == "active" && k.AvgMonthlySearches >= 30)
                .Select(k => new { k.Text, k.AvgMonthlySearches, k.City, k.Intent, k.HighBid }).ToListAsync(ct);
            var newKeywords = GoogleAdviceRules.NewKeywords(
                keywordRows.Select(k => new GoogleAdviceRules.KeywordRow(k.Text, k.AvgMonthlySearches, k.City, k.Intent, k.HighBid)), adKeywords);

            Dictionary<string, (decimal Cost, double Leads, decimal? Budget, double? LostBudget, double? LostRank)> ByCampaign(List<JsonElement> rows) =>
                rows.GroupBy(r => GoogleApi.Str(GoogleApi.Obj(r, "campaign"), "name") ?? "Campaign").ToDictionary(g => g.Key, g =>
                {
                    var m = g.Select(r => GoogleApi.Obj(r, "metrics")).ToList();
                    var b = g.Select(r => GoogleApi.Num(GoogleApi.Obj(r, "campaignBudget"), "amountMicros")).FirstOrDefault(x => x != null);
                    return (m.Sum(Money), m.Sum(Conv), b == null ? (decimal?)null : (decimal)b.Value / 1_000_000m,
                        m.Select(x => GoogleApi.Num(x, "searchBudgetLostImpressionShare")).FirstOrDefault(x => x != null),
                        m.Select(x => GoogleApi.Num(x, "searchRankLostImpressionShare")).FirstOrDefault(x => x != null));
                });
            var week = ByCampaign(weekTask.Result);
            var prev = ByCampaign(prevTask.Result);
            var two = ByCampaign(twoTask.Result);
            var campaigns = week.Keys.Union(two.Keys).ToList();
            var hints = GoogleAdviceRules.Hints(campaigns.Select(n =>
            {
                week.TryGetValue(n, out var w);
                prev.TryGetValue(n, out var p);
                two.TryGetValue(n, out var t);
                return new GoogleAdviceRules.CampaignRow(n, w.Budget ?? t.Budget, w.Cost, w.Leads, p.Cost, p.Leads, w.LostBudget, w.LostRank, t.Cost, t.Leads);
            }));

            var ideas = await (from piece in _db.BrandPieces.AsNoTracking()
                               join q in _db.BrandQuestions.AsNoTracking() on piece.QuestionId equals q.QuestionId
                               where piece.Channel == "googleads" && q.Brand == site && (q.Status == "Approved" || q.Status == "Done") && piece.Status != "Skipped"
                               orderby q.Score descending
                               select new { q.QuestionId, q.Question, piece.ExtraJson }).Take(20).ToListAsync(ct);
            var adText = ideas.Select(i =>
            {
                var (h, d) = StudioRules.ReadExtra(i.ExtraJson);
                return new AdsTextIdea { QuestionId = i.QuestionId, Question = i.Question, Headlines = h, Descriptions = d, FitsCampaign = GoogleAdviceRules.Fits(i.Question, campaigns) };
            }).Where(i => i.Headlines.Count > 0).ToList();

            var dto = new GoogleAdsAdviceDto
            {
                Currency = a.Currency ?? "INR", Wasted = wasted, WastedTotal = wasted.Sum(w => w.Cost), NewKeywords = newKeywords, Hints = hints, AdText = adText, ReadAt = _now(),
            };
            _cache.Set(key, dto, CacheFor);
            return WorkResult<GoogleAdsAdviceDto>.Success(dto);
        }
        catch (GoogleApiException ex)
        {
            return WorkResult<GoogleAdsAdviceDto>.Fail(ex.SignInGone ? 401 : 502, ex.Message);
        }
    }
}
