using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Google;

/// <summary>
/// Google Business Profile reviews for each brand. The rules are ReviewRules; this reads the reviews of each linked
/// location, keeps a reply ready for every one, posts the replies the rules allow when the switch is on, and posts a
/// person's reply when they tap Post. Every reply on Google is recorded with who (or "Auto-reply") and when.
/// </summary>
public class GoogleReviewsService : IGoogleReviewsService
{
    public const string AutoName = "Auto-reply";
    private const string CmsName = "CMS";

    private readonly CmsDbContext _db;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _keys;
    private readonly Func<DateTime> _now;

    public GoogleReviewsService(CmsDbContext db, IGoogleApi google, GoogleKeys keys) : this(db, google, keys, () => DateTime.UtcNow) { }

    internal GoogleReviewsService(CmsDbContext db, IGoogleApi google, GoogleKeys keys, Func<DateTime> now)
    {
        _db = db;
        _google = google;
        _keys = keys;
        _now = now;
    }

    private static readonly string[] BrandIds = { "doctordekho", "nexeagle" };

    private async Task<GoogleReviewSettings> SettingsRowAsync()
    {
        var s = await _db.GoogleReviewSettings.FirstOrDefaultAsync(x => x.SettingsId == 1);
        if (s != null) return s;
        s = new GoogleReviewSettings { SettingsId = 1, SignOffDoctorDekho = "Team Doctor Dekho", SignOffNexEagle = "Team NexEagle", UpdatedAt = _now() };
        _db.GoogleReviewSettings.Add(s);
        await _db.SaveChangesAsync();
        return s;
    }

    private static string SignOff(GoogleReviewSettings s, string brand) =>
        (brand == "nexeagle" ? s.SignOffNexEagle : s.SignOffDoctorDekho) ?? string.Empty;

    private static GoogleReviewSettingsDto Dto(GoogleReviewSettings s) => new()
    {
        AutoOn = s.AutoOn, OnSince = s.OnSince, MinStars = s.MinStars, MaxPerDay = s.MaxPerDay,
        SignOffDoctorDekho = s.SignOffDoctorDekho, SignOffNexEagle = s.SignOffNexEagle, UpdatedBy = s.UpdatedByName,
    };

    private static GoogleReviewDto Dto(GoogleReview r)
    {
        var (must, should) = r.DraftText == null ? (new List<string>(), new List<string>()) : ReviewRules.Check(r.DraftText);
        return new GoogleReviewDto
        {
            ReviewId = r.ReviewId, Brand = r.Brand, ReviewerName = r.ReviewerName, Stars = r.Stars, Comment = ReviewRules.Original(r.Comment),
            Language = r.Language, WrittenAt = r.WrittenAt, Reply = r.ReplyText, ReplyAt = r.ReplyAt, RepliedBy = r.RepliedBy, IsAutoReply = r.IsAutoReply,
            Status = r.Status, Reason = r.NeedsPersonReason, Urgent = r.Urgent, Draft = r.DraftText, DraftBy = r.DraftBy, Error = r.Error,
            Must = must, Should = should,
        };
    }

    /// <summary>Each brand's Google account with a Business Profile location: the brand's link in Business profile, else the account's website.</summary>
    private async Task<Dictionary<string, GoogleAccount>> LocationsAsync()
    {
        var accounts = await _db.GoogleAccounts.AsNoTracking().Where(a => a.IsActive && a.BusinessLocationName != null && a.BusinessAccountName != null).ToListAsync();
        var links = await _db.BrandChannels.AsNoTracking().Where(l => l.Channel == "google").ToListAsync();
        var map = new Dictionary<string, GoogleAccount>();
        foreach (var brand in BrandIds)
        {
            var linked = links.Where(l => l.Brand == brand).Select(l => Guid.TryParse(l.ChannelRef, out var g) ? g : Guid.Empty).ToList();
            var a = accounts.FirstOrDefault(x => linked.Contains(x.AccountId)) ?? accounts.FirstOrDefault(x => x.Site == brand && !links.Any(l => l.ChannelRef == x.AccountId.ToString()));
            if (a != null) map[brand] = a;
        }
        return map;
    }

    // ── Reading ──────────────────────────────────────────────────────────────

    private static readonly (string Name, int Stars, string Text)[] SampleReviews =
    {
        ("Ravi (example)", 5, "Booking was very easy and the staff were helpful."),
        ("Priya (example)", 5, "Doctor se milna bahut aasaan tha, staff ka vyavhar bhi accha tha."),
        ("अमित (example)", 5, "बहुत अच्छी सेवा, जल्दी काम हुआ।"),
        ("Sana (example)", 4, ""),
        ("Imran (example)", 2, "Had to wait two hours, nobody told us anything."),
        ("Neha (example)", 5, "My father's surgery went well, thank you."),
    };

    private List<GoogleReviewSample> Samples(GoogleReviewSettings s, string brand)
    {
        var list = new List<GoogleReviewSample>();
        foreach (var (name, stars, text) in SampleReviews)
        {
            var r = ReviewRules.Read(stars, text);
            var first = ReviewRules.FirstName(name.Replace(" (example)", string.Empty), false);
            var auto = r.Kind == ReviewRules.Kind.Praise && stars >= s.MinStars;
            list.Add(new GoogleReviewSample
            {
                Review = $"{name}: {(text.Length == 0 ? "(stars only)" : text)}", Stars = stars, Auto = auto,
                Reply = auto ? ReviewRules.Thanks(r, first, SignOff(s, brand), name) : ReviewRules.Draft(r, first, SignOff(s, brand), "98765 43210 (example)", null, name),
            });
        }
        return list;
    }

    public async Task<GoogleReviewCounts> CountsAsync()
    {
        var since = _now().AddDays(-30);
        var rows = await _db.GoogleReviews.AsNoTracking().Select(r => new { r.Status, r.Urgent, r.Stars, r.IsAutoReply, r.ReplyAt }).ToListAsync();
        var rated = rows.Where(r => r.Stars > 0).ToList();
        return new GoogleReviewCounts
        {
            Waiting = rows.Count(r => r.Status is "Draft" or "NeedsPerson"),
            Urgent = rows.Count(r => r.Urgent && r.Status is "Draft" or "NeedsPerson"),
            AutoReplied30 = rows.Count(r => r.IsAutoReply && r.ReplyAt >= since),
            Total = rows.Count,
            Average = rated.Count == 0 ? null : Math.Round(rated.Average(r => (double)r.Stars), 1),
        };
    }

    public async Task<WorkResult<GoogleReviewsDto>> ListAsync(GoogleActor actor, string? brand, string? view)
    {
        var s = await SettingsRowAsync();
        var locations = await LocationsAsync();
        var q = _db.GoogleReviews.AsNoTracking().AsQueryable();
        if (!string.IsNullOrEmpty(brand)) q = q.Where(r => r.Brand == brand);
        q = view switch
        {
            "replied" => q.Where(r => r.Status == "Replied"),
            "skipped" => q.Where(r => r.Status == "Skipped"),
            "all" => q,
            _ => q.Where(r => r.Status == "Draft" || r.Status == "NeedsPerson" || r.Status == "New"),
        };
        var rows = await q.ToListAsync();
        var items = rows.OrderByDescending(r => r.Urgent).ThenBy(r => r.Status == "Draft").ThenByDescending(r => r.WrittenAt).Take(200).Select(Dto).ToList();
        var problem = locations.Count == 0
            ? "Link a Google account to Doctor Dekho or NexEagle and choose its Business Profile location (Marketing → Business profile). Reading reviews needs Google's approval of the Business Profile APIs."
            : null;
        return WorkResult<GoogleReviewsDto>.Success(new GoogleReviewsDto
        {
            Items = items, Counts = await CountsAsync(), Settings = Dto(s), Linked = locations.Keys.ToList(), Problem = problem,
            ReadAt = rows.Count == 0 ? null : rows.Max(r => r.CheckedAt), Samples = Samples(s, brand ?? "doctordekho"),
        });
    }

    // ── Changing ─────────────────────────────────────────────────────────────

    public async Task<WorkResult<GoogleReviewSettingsDto>> SaveSettingsAsync(GoogleActor actor, GoogleReviewSettingsDto r)
    {
        if (!actor.CanReviews || actor.ViaClaude) return WorkResult<GoogleReviewSettingsDto>.Fail(403, "This needs \"Reply to Google reviews\".");
        if (r.MinStars is < 4 or > 5) return WorkResult<GoogleReviewSettingsDto>.Fail(400, "Replies go out on their own only for 4 or 5 stars.");
        if (r.MaxPerDay is < 1 or > 100) return WorkResult<GoogleReviewSettingsDto>.Fail(400, "Choose 1 to 100 replies a day.");
        string? Clean(string? v) => string.IsNullOrWhiteSpace(v) ? null : v.Trim()[..Math.Min(100, v.Trim().Length)];
        var s = await SettingsRowAsync();
        var now = _now();
        if (r.AutoOn && !s.AutoOn) s.OnSince = now;    // only reviews written from now on are answered on their own
        s.AutoOn = r.AutoOn;
        s.MinStars = (byte)r.MinStars;
        s.MaxPerDay = r.MaxPerDay;
        s.SignOffDoctorDekho = Clean(r.SignOffDoctorDekho);
        s.SignOffNexEagle = Clean(r.SignOffNexEagle);
        s.UpdatedByName = actor.Name;
        s.UpdatedAt = now;
        await _db.SaveChangesAsync();
        return WorkResult<GoogleReviewSettingsDto>.Success(Dto(s), r.AutoOn ? "Saved. Praise from now on is answered on its own." : "Saved.");
    }

    public async Task<WorkResult<GoogleReviewDto>> SaveDraftAsync(GoogleActor actor, Guid reviewId, string text)
    {
        if (!actor.CanReviews) return WorkResult<GoogleReviewDto>.Fail(403, "This needs \"Reply to Google reviews\".");
        var r = await _db.GoogleReviews.FirstOrDefaultAsync(x => x.ReviewId == reviewId);
        if (r == null) return WorkResult<GoogleReviewDto>.Fail(404, "This review does not exist.");
        var t = (text ?? string.Empty).Trim();
        if (t.Length == 0) return WorkResult<GoogleReviewDto>.Fail(400, "Write the reply.");
        if (t.Length > 4000) return WorkResult<GoogleReviewDto>.Fail(400, "A reply can be at most 4,000 characters.");
        r.DraftText = t;
        r.DraftBy = actor.ViaClaude ? actor.Name + " (via Claude)" : actor.Name;
        r.DraftAt = _now();
        if (r.Status is "New" or "Skipped") r.Status = "Draft";
        r.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<GoogleReviewDto>.Success(Dto(r), "Draft saved. A person posts it.");
    }

    public async Task<WorkResult<GoogleReviewDto>> PostAsync(GoogleActor actor, Guid reviewId, string text)
    {
        if (!actor.CanReviews || actor.ViaClaude) return WorkResult<GoogleReviewDto>.Fail(403, "Posting a reply needs \"Reply to Google reviews\".");
        var r = await _db.GoogleReviews.FirstOrDefaultAsync(x => x.ReviewId == reviewId);
        if (r == null) return WorkResult<GoogleReviewDto>.Fail(404, "This review does not exist.");
        var t = (text ?? string.Empty).Trim();
        var (must, _) = ReviewRules.Check(t);
        if (must.Count > 0) return WorkResult<GoogleReviewDto>.Fail(400, must[0]);
        var a = await _db.GoogleAccounts.AsNoTracking().FirstOrDefaultAsync(x => x.AccountId == r.AccountId);
        var c = a == null ? null : _keys.Client(a);
        if (c == null) return WorkResult<GoogleReviewDto>.Fail(409, "Sign in with Google again (Google → Setup).");
        try
        {
            await _google.ReplyToReviewAsync(c, r.ReviewName, t);
        }
        catch (GoogleApiException ex)
        {
            r.Error = GoogleShared.Trim("Google refused: " + ex.Message, 500);
            r.UpdatedAt = _now();
            await _db.SaveChangesAsync();
            return WorkResult<GoogleReviewDto>.Fail(502, r.Error);
        }
        Replied(r, t, actor.Name, false);
        await _db.SaveChangesAsync();
        return WorkResult<GoogleReviewDto>.Success(Dto(r), "Posted on Google.");
    }

    public async Task<WorkResult<GoogleReviewDto>> SkipAsync(GoogleActor actor, Guid reviewId)
    {
        if (!actor.CanReviews || actor.ViaClaude) return WorkResult<GoogleReviewDto>.Fail(403, "This needs \"Reply to Google reviews\".");
        var r = await _db.GoogleReviews.FirstOrDefaultAsync(x => x.ReviewId == reviewId);
        if (r == null) return WorkResult<GoogleReviewDto>.Fail(404, "This review does not exist.");
        if (r.Status == "Replied") return WorkResult<GoogleReviewDto>.Fail(409, "This review has a reply.");
        r.Status = "Skipped";
        r.Urgent = false;
        r.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<GoogleReviewDto>.Success(Dto(r), "No reply needed.");
    }

    private void Replied(GoogleReview r, string text, string by, bool auto)
    {
        var now = _now();
        r.ReplyText = text;
        r.ReplyAt = now;
        r.RepliedBy = by;
        r.IsAutoReply = auto;
        r.Status = "Replied";
        r.Urgent = false;
        r.NeedsPersonReason = null;
        r.DraftText = null;
        r.DraftBy = null;
        r.Error = null;
        r.UpdatedAt = now;
    }

    // ── The background run ───────────────────────────────────────────────────

    /// <summary>Once per brand: Google's "write a review" link for the brand's Business Profile, kept in Business profile for Doctor Dekho's
    /// after-visit ask. A link a person already set is left as it is.</summary>
    private async Task KeepReviewUrlAsync(string brand, GoogleAccount account, GoogleClient c, List<BrandProfile> profiles, CancellationToken ct)
    {
        if (profiles.FirstOrDefault(p => p.Brand == brand) is not { } seen || !string.IsNullOrWhiteSpace(seen.ReviewUrl)) return;
        string? url;
        try { url = BrandRules.CleanReviewUrl((await _google.BusinessLocationAsync(c, account.BusinessLocationName!, ct)).NewReviewUri); }
        catch (GoogleApiException) { return; }
        if (url == null) return;
        var row = await _db.BrandProfiles.FirstOrDefaultAsync(p => p.Brand == brand, ct);
        if (row == null || !string.IsNullOrWhiteSpace(row.ReviewUrl)) return;
        row.ReviewUrl = url;
        seen.ReviewUrl = url;
    }

    public async Task<int> SyncAsync(CancellationToken ct)
    {
        var s = await SettingsRowAsync();
        var now = _now();
        var dayStart = now.Date;
        var sentToday = await _db.GoogleReviews.CountAsync(r => r.IsAutoReply && r.ReplyAt >= dayStart, ct);
        var profiles = await _db.BrandProfiles.AsNoTracking().ToListAsync(ct);
        var done = 0;

        foreach (var (brand, account) in await LocationsAsync())
        {
            var c = _keys.Client(account);
            if (c == null) continue;
            List<GbpReview> reviews;
            try { reviews = await _google.ReviewsAsync(c, account.BusinessAccountName!, account.BusinessLocationName!, 100, ct); }
            catch (GoogleApiException) { continue; }   // shown on the Google setup checks; tried again next run

            await KeepReviewUrlAsync(brand, account, c, profiles, ct);

            var names = reviews.Select(x => x.Name).ToList();
            var known = await _db.GoogleReviews.Where(r => names.Contains(r.ReviewName)).ToDictionaryAsync(r => r.ReviewName, ct);
            var profile = profiles.FirstOrDefault(p => p.Brand == brand);

            foreach (var g in reviews.Where(x => x.Name.Length > 0))
            {
                if (!known.TryGetValue(g.Name, out var r))
                {
                    r = new GoogleReview { ReviewId = Guid.NewGuid(), AccountId = account.AccountId, Brand = brand, ReviewName = g.Name, FirstSeenAt = now };
                    _db.GoogleReviews.Add(r);
                    known[g.Name] = r;
                }
                else if (r.EditedAt == g.EditedAt && r.CheckedAt != null && (r.ReplyText ?? "") == (g.Reply ?? "")) continue;

                var edited = r.CheckedAt != null && g.EditedAt > r.EditedAt;
                r.ReviewerName = g.Anonymous ? null : g.ReviewerName;
                r.Stars = (byte)Math.Clamp(g.Stars, 0, 5);
                r.Comment = g.Comment;
                r.WrittenAt = g.WrittenAt;
                r.EditedAt = g.EditedAt;
                r.UpdatedAt = now;
                var reading = ReviewRules.Read(r.Stars, g.Comment);
                r.Language = reading.Language;
                var name = ReviewRules.FirstName(g.ReviewerName, g.Anonymous);
                var signOff = SignOff(s, brand);

                if (g.Reply != null)
                {
                    // Replied on Google (here, or in Google itself). A worse review after the reply needs a person.
                    if (r.ReplyText != g.Reply) { r.ReplyText = g.Reply; r.ReplyAt = g.ReplyAt; r.RepliedBy ??= "On Google"; }
                    if (edited && g.ReplyAt < g.EditedAt && reading.Kind != ReviewRules.Kind.Praise)
                    {
                        r.Status = "NeedsPerson";
                        r.NeedsPersonReason = "Changed after the reply. " + reading.Reason;
                        r.Urgent = reading.Urgent;
                        r.DraftText ??= ReviewRules.Draft(reading, name, signOff, profile?.Phone, profile?.Email, g.Name);
                        r.DraftBy ??= CmsName;
                    }
                    else if (r.Status is not "NeedsPerson") { r.Status = "Replied"; r.Urgent = false; r.NeedsPersonReason = null; }
                    r.CheckedAt = now;
                    done++;
                    continue;
                }

                var why = ReviewRules.WhyNotAuto(reading, r.Stars, s.AutoOn ? s.MinStars : 6, r.WrittenAt, s.AutoOn ? s.OnSince : null, now, sentToday, s.MaxPerDay, false);
                if (why == null)
                {
                    var text = ReviewRules.Thanks(reading, name, signOff, g.Name);
                    try
                    {
                        await _google.ReplyToReviewAsync(c, g.Name, text, ct);
                        Replied(r, text, AutoName, true);
                        sentToday++;
                    }
                    catch (GoogleApiException ex)
                    {
                        r.Status = "Draft";
                        r.DraftText = text;
                        r.DraftBy = CmsName;
                        r.Error = GoogleShared.Trim("The automatic reply failed: " + ex.Message, 500);
                    }
                }
                else if (r.DraftBy is null or CmsName)
                {
                    // A reply ready for one tap; a person's own draft is never replaced.
                    var praise = reading.Kind == ReviewRules.Kind.Praise;
                    r.Status = praise ? "Draft" : "NeedsPerson";
                    r.NeedsPersonReason = praise ? null : reading.Reason;
                    r.Urgent = reading.Urgent;
                    r.DraftText = praise ? ReviewRules.Thanks(reading, name, signOff, g.Name) : ReviewRules.Draft(reading, name, signOff, profile?.Phone, profile?.Email, g.Name);
                    r.DraftBy = CmsName;
                    r.DraftAt = now;
                }
                r.CheckedAt = now;
                done++;
            }
            await _db.SaveChangesAsync(ct);
        }
        return done;
    }
}
