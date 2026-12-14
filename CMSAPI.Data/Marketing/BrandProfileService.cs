using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data.Google;
using CMSAPI.Data.Social;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSAPI.Data.Marketing;

/// <summary>
/// Marketing → Business profile. The rules are BrandRules; this reads and writes the facts, lists the channels,
/// and reads or updates each platform. Every update is recorded on the channel (when, by whom, any error).
/// </summary>
public class BrandProfileService : IBrandProfileService
{
    private readonly CmsDbContext _db;
    private readonly IWaAccountService _wa;
    private readonly IWaMeta _waMeta;
    private readonly IGoogleApi _google;
    private readonly GoogleKeys _googleKeys;
    private readonly IMetaSocial _meta;
    private readonly SocialKeys _socialKeys;
    private readonly Func<DateTime> _now;

    public BrandProfileService(CmsDbContext db, IWaAccountService wa, IWaMeta waMeta, IGoogleApi google, GoogleKeys googleKeys, IMetaSocial meta, SocialKeys socialKeys)
        : this(db, wa, waMeta, google, googleKeys, meta, socialKeys, () => DateTime.UtcNow) { }

    internal BrandProfileService(CmsDbContext db, IWaAccountService wa, IWaMeta waMeta, IGoogleApi google, GoogleKeys googleKeys, IMetaSocial meta, SocialKeys socialKeys, Func<DateTime> now)
    {
        _db = db;
        _wa = wa;
        _waMeta = waMeta;
        _google = google;
        _googleKeys = googleKeys;
        _meta = meta;
        _socialKeys = socialKeys;
        _now = now;
    }

    // ── Facts ────────────────────────────────────────────────────────────────

    private static BrandProfileSave Facts(BrandProfile p) => new()
    {
        Name = p.Name, About = p.About, Description = p.Description, Category = p.Category, Phone = p.Phone, Email = p.Email, Website = p.Website,
        AddressLine = p.AddressLine, Area = p.Area, City = p.City, State = p.State, Pincode = p.Pincode, Landmark = p.Landmark, MapsUrl = p.MapsUrl,
        Hours = BrandRules.ReadHours(p.HoursJson), BookingUrl = p.BookingUrl, ReviewUrl = p.ReviewUrl,
    };

    private static BrandProfileDto Dto(BrandProfile p, IReadOnlyDictionary<Guid, string> names)
    {
        var f = Facts(p);
        return new BrandProfileDto
        {
            Brand = p.Brand, Name = f.Name, About = f.About, Description = f.Description, Category = f.Category, Phone = f.Phone, Email = f.Email,
            Website = f.Website, AddressLine = f.AddressLine, Area = f.Area, City = f.City, State = f.State, Pincode = f.Pincode, Landmark = f.Landmark,
            MapsUrl = f.MapsUrl, Hours = f.Hours, BookingUrl = f.BookingUrl, ReviewUrl = f.ReviewUrl,
            UpdatedBy = p.UpdatedByUserId is { } u && names.TryGetValue(u, out var n) ? n : null, UpdatedAt = p.UpdatedAt,
            Checks = BrandRules.Missing(f), Texts = BrandRules.Texts(f),
        };
    }

    private async Task<List<BrandProfile>> ProfilesAsync()
    {
        var rows = await _db.BrandProfiles.ToListAsync();
        var added = false;
        foreach (var (brand, name) in BrandRules.Brands)
        {
            if (rows.Any(r => r.Brand == brand)) continue;
            var row = new BrandProfile { Brand = brand, Name = name, Website = WebsiteRules.DefaultBase(brand), UpdatedAt = _now() };
            _db.BrandProfiles.Add(row);
            rows.Add(row);
            added = true;
        }
        if (added) await _db.SaveChangesAsync();
        return rows.OrderBy(r => r.Brand == "nexeagle" ? 0 : 1).ToList();
    }

    public async Task<WorkResult<ProfilesOverviewDto>> OverviewAsync(ProfileActor actor)
    {
        var rows = await ProfilesAsync();
        var names = await WhatsApp.WaShared.NamesAsync(_db, rows.Select(r => r.UpdatedByUserId));
        return WorkResult<ProfilesOverviewDto>.Success(new ProfilesOverviewDto
        {
            Profiles = rows.Select(r => Dto(r, names)).ToList(),
            Channels = await ChannelsAsync(actor),
            CanEdit = actor.CanEdit,
        });
    }

    public async Task<WorkResult<BrandProfileDto>> SaveAsync(ProfileActor actor, string brand, BrandProfileSave request)
    {
        if (!actor.CanEdit) return WorkResult<BrandProfileDto>.Fail(403, "Changing the business profile needs \"Edit the business profiles\".");
        if (!BrandRules.Brands.ContainsKey(brand)) return WorkResult<BrandProfileDto>.Fail(404, "There is no such brand.");
        request.Hours ??= new();
        var problem = BrandRules.Check(request);
        if (problem != null) return WorkResult<BrandProfileDto>.Fail(400, problem);
        await ProfilesAsync();
        var row = (await _db.BrandProfiles.FirstOrDefaultAsync(p => p.Brand == brand))!;
        static string? C(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
        row.Name = request.Name.Trim();
        row.About = C(request.About);
        row.Description = C(request.Description);
        row.Category = C(request.Category);
        row.Phone = C(request.Phone);
        row.Email = C(request.Email);
        row.Website = C(request.Website);
        row.AddressLine = C(request.AddressLine);
        row.Area = C(request.Area);
        row.City = C(request.City);
        row.State = C(request.State);
        row.Pincode = C(request.Pincode);
        row.Landmark = C(request.Landmark);
        row.MapsUrl = C(request.MapsUrl);
        row.HoursJson = BrandRules.WriteHours(request.Hours);
        row.BookingUrl = C(request.BookingUrl);
        row.ReviewUrl = C(request.ReviewUrl);
        row.UpdatedByUserId = actor.UserId;
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        var names = await WhatsApp.WaShared.NamesAsync(_db, new[] { row.UpdatedByUserId });
        return WorkResult<BrandProfileDto>.Success(Dto(row, names));
    }

    // ── Channels ─────────────────────────────────────────────────────────────

    private static string? Guess(string? text)
    {
        var t = (text ?? string.Empty).ToLowerInvariant();
        return t.Contains("doctor") ? "doctordekho" : t.Contains("nexeagle") || t.Contains("nex eagle") ? "nexeagle" : null;
    }

    private bool MayApply(ProfileActor a, string channel) => a.CanEdit && channel switch
    {
        "whatsapp" => a.CanWhatsApp,
        "google" => a.CanGoogle,
        "facebook" => a.CanSocial,
        _ => false,
    };

    private async Task<List<ProfileChannelDto>> ChannelsAsync(ProfileActor actor)
    {
        var links = await _db.BrandChannels.AsNoTracking().ToListAsync();
        BrandChannel? Link(string channel, string r) => links.FirstOrDefault(l => l.Channel == channel && l.ChannelRef == r);
        ProfileChannelDto Make(string channel, string r, string label, string? guess, string? problem, bool editable = true)
        {
            var link = Link(channel, r);
            return new ProfileChannelDto
            {
                Channel = channel, Ref = r, Label = label, Brand = link?.Brand ?? guess, Problem = problem, Editable = editable,
                CanApply = editable && MayApply(actor, channel), LastAppliedAt = link?.LastAppliedAt, LastAppliedBy = link?.LastAppliedBy, LastError = link?.LastError,
            };
        }

        var list = new List<ProfileChannelDto>
        {
            Make("whatsapp", "marketing", "WhatsApp marketing number", "nexeagle",
                _waMeta.IsConfigured ? null : "The WhatsApp number is not connected yet (WhatsApp → Setup)."),
        };
        foreach (var g in await _db.GoogleAccounts.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.SortOrder).ToListAsync())
        {
            var problem = _googleKeys.Client(g) == null ? "Sign in with Google first (Google → Setup)."
                : g.BusinessLocationName == null ? "Choose the Business Profile location." : null;
            var label = $"Google Business Profile · {g.BusinessLocationTitle ?? g.Name}";
            list.Add(Make("google", g.AccountId.ToString(), label, BrandRules.Brands.ContainsKey(g.Site ?? string.Empty) ? g.Site : Guess(g.Name), problem));
        }
        foreach (var s in await _db.SocialAccounts.AsNoTracking().Where(a => a.IsActive).OrderBy(a => a.SortOrder).ToListAsync())
        {
            var noKeys = string.IsNullOrEmpty(s.TokenEnc) ? "Connect Meta first (Facebook & Instagram → Setup)." : null;
            if (!string.IsNullOrEmpty(s.PageId))
                list.Add(Make("facebook", s.AccountId.ToString(), $"Facebook page · {s.PageName ?? s.Name}", Guess(s.PageName ?? s.Name), noKeys));
            if (!string.IsNullOrEmpty(s.IgUserId))
                list.Add(Make("instagram", s.AccountId.ToString(), $"Instagram · @{s.IgUsername ?? s.Name}", Guess(s.IgUsername ?? s.Name), noKeys, editable: false));
        }
        return list;
    }

    private async Task<ProfileChannelDto?> ChannelAsync(ProfileActor actor, string channel, string r) =>
        (await ChannelsAsync(actor)).FirstOrDefault(c => c.Channel == channel && c.Ref == r);

    public async Task<WorkResult<ProfileChannelDto>> LinkAsync(ProfileActor actor, string channel, string channelRef, string brand)
    {
        if (!actor.CanEdit) return WorkResult<ProfileChannelDto>.Fail(403, "Changing the business profile needs \"Edit the business profiles\".");
        if (!BrandRules.Brands.ContainsKey(brand)) return WorkResult<ProfileChannelDto>.Fail(400, "Choose NexEagle or Doctor Dekho.");
        if (await ChannelAsync(actor, channel, channelRef) == null) return WorkResult<ProfileChannelDto>.Fail(404, "This channel is not connected.");
        await ProfilesAsync();
        var row = await _db.BrandChannels.FirstOrDefaultAsync(l => l.Channel == channel && l.ChannelRef == channelRef);
        if (row == null)
        {
            row = new BrandChannel { Channel = channel, ChannelRef = channelRef };
            _db.BrandChannels.Add(row);
        }
        row.Brand = brand;
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync();
        return WorkResult<ProfileChannelDto>.Success((await ChannelAsync(actor, channel, channelRef))!);
    }

    // ── Preview and update ───────────────────────────────────────────────────

    private static string Friendly(Exception ex) => ex switch
    {
        GoogleApiException g when g.SignInGone => g.Message,
        GoogleApiException g when g.HttpStatus is 403 or 429 =>
            "Google refused: " + g.Message + " The Business Profile APIs need Google's approval for the CMS's Google project, the two Business Profile APIs switched on, and a new Google sign-in in Google → Setup.",
        GoogleApiException g => "Google refused: " + g.Message,
        MetaSocialException m when m.Code is 200 or 10 =>
            m.Message + " The Meta token needs pages_manage_metadata and full control of the Page (Facebook & Instagram → Setup).",
        MetaSocialException m => m.Message,
        WaMetaException w => w.Message,
        _ => "Something went wrong: " + ex.Message,
    };

    public Task<WorkResult<ProfilePreviewDto>> PreviewAsync(ProfileActor actor, string channel, string channelRef) => RunAsync(actor, channel, channelRef, apply: false);

    public Task<WorkResult<ProfilePreviewDto>> ApplyAsync(ProfileActor actor, string channel, string channelRef) => RunAsync(actor, channel, channelRef, apply: true);

    private async Task<WorkResult<ProfilePreviewDto>> RunAsync(ProfileActor actor, string channel, string channelRef, bool apply)
    {
        var ch = await ChannelAsync(actor, channel, channelRef);
        if (ch == null) return WorkResult<ProfilePreviewDto>.Fail(404, "This channel is not connected.");
        if (apply && !ch.Editable) return WorkResult<ProfilePreviewDto>.Fail(400, "Meta does not let apps change an Instagram profile: copy the bio into the Instagram app.");
        if (apply && !ch.CanApply)
            return WorkResult<ProfilePreviewDto>.Fail(403, "Updating this needs \"Edit the business profiles\" and the channel's own setting permission.");
        var preview = new ProfilePreviewDto { Channel = channel, Ref = channelRef, Brand = ch.Brand, Label = ch.Label, Problem = ch.Problem };
        if (ch.Brand == null) { preview.Problem = "Choose which brand this channel shows."; return WorkResult<ProfilePreviewDto>.Success(preview); }
        if (ch.Problem != null) return apply ? WorkResult<ProfilePreviewDto>.Fail(409, ch.Problem) : WorkResult<ProfilePreviewDto>.Success(preview);
        var facts = Facts((await ProfilesAsync()).First(p => p.Brand == ch.Brand));

        try
        {
            switch (channel)
            {
                case "whatsapp": await WhatsAppAsync(actor, facts, preview, apply); break;
                case "google": await GoogleAsync(Guid.Parse(channelRef), facts, preview, apply); break;
                case "facebook": await FacebookAsync(Guid.Parse(channelRef), facts, preview, apply); break;
                case "instagram": await InstagramAsync(Guid.Parse(channelRef), facts, preview); break;
            }
        }
        catch (Exception ex) when (ex is GoogleApiException or MetaSocialException or WaMetaException or InvalidOperationException)
        {
            var words = Friendly(ex);
            if (apply) await RecordAsync(channel, channelRef, ch.Brand, actor, words);
            return apply ? WorkResult<ProfilePreviewDto>.Fail(502, words) : WorkResult<ProfilePreviewDto>.Success(Problem(preview, words));
        }
        if (apply) await RecordAsync(channel, channelRef, ch.Brand, actor, null);
        return WorkResult<ProfilePreviewDto>.Success(preview);
    }

    private static ProfilePreviewDto Problem(ProfilePreviewDto p, string words)
    {
        p.Problem = words;
        return p;
    }

    private async Task RecordAsync(string channel, string r, string brand, ProfileActor actor, string? error)
    {
        var row = await _db.BrandChannels.FirstOrDefaultAsync(l => l.Channel == channel && l.ChannelRef == r);
        if (row == null)
        {
            row = new BrandChannel { Channel = channel, ChannelRef = r, Brand = brand };
            _db.BrandChannels.Add(row);
        }
        if (error == null)
        {
            row.LastAppliedAt = _now();
            row.LastAppliedBy = actor.Name;
        }
        row.LastError = error == null ? null : error.Length <= 500 ? error : error[..500];
        row.UpdatedAt = _now();
        await _db.SaveChangesAsync();
    }

    private async Task WhatsAppAsync(ProfileActor actor, BrandProfileSave facts, ProfilePreviewDto preview, bool apply)
    {
        var wa = new WaActor { UserId = actor.UserId, Name = actor.Name, CanSettings = actor.CanWhatsApp };
        var now = await _wa.ProfileAsync(wa);
        if (!now.Ok) throw new InvalidOperationException(now.Message ?? "The WhatsApp profile could not be read.");
        var then = BrandRules.ForWhatsApp(facts, now.Data!);
        preview.Changes = BrandRules.WhatsAppChanges(now.Data!, then);
        if (!apply || preview.Changes.All(c => !c.Changes)) return;
        var saved = await _wa.SaveProfileAsync(wa, then, null, null);
        if (!saved.Ok) throw new InvalidOperationException(saved.Message ?? "WhatsApp did not take the profile.");
        preview.Changes = BrandRules.WhatsAppChanges(saved.Data!, then);
    }

    private async Task<(GoogleAccount Account, GoogleClient Client)> GoogleAccountAsync(Guid id)
    {
        var a = await _db.GoogleAccounts.FirstOrDefaultAsync(x => x.AccountId == id) ?? throw new InvalidOperationException("This Google account does not exist.");
        var c = _googleKeys.Client(a) ?? throw new InvalidOperationException("Sign in with Google first (Google → Setup).");
        return (a, c);
    }

    private async Task GoogleAsync(Guid id, BrandProfileSave facts, ProfilePreviewDto preview, bool apply)
    {
        var (a, c) = await GoogleAccountAsync(id);
        if (a.BusinessLocationName == null) throw new InvalidOperationException("Choose the Business Profile location first.");
        var now = await _google.BusinessLocationAsync(c, a.BusinessLocationName);
        preview.OpenUrl = now.MapsUri;
        await KeepReviewUrlAsync(a, now);
        preview.Changes = BrandRules.GoogleChanges(facts, now);
        preview.ByHand = BrandRules.GoogleByHand(facts, now);
        preview.ByHandNote = preview.ByHand.Count == 0 ? null
            : "Change these in Google Business Profile yourself: Google may ask to verify the business again after a new name or address.";
        if (!apply) return;
        var patch = BrandRules.GooglePatch(facts, now);
        if (patch == null) return;
        var after = await _google.UpdateBusinessLocationAsync(c, a.BusinessLocationName, patch.Value.Patch, patch.Value.Mask);
        preview.Changes = BrandRules.GoogleChanges(facts, after);
    }

    /// <summary>Google's review link for the brand this account shows, kept when the profile has none yet.</summary>
    private async Task KeepReviewUrlAsync(GoogleAccount a, GbpLocation location)
    {
        var url = BrandRules.CleanReviewUrl(location.NewReviewUri);
        if (url == null) return;
        var link = await _db.BrandChannels.AsNoTracking().FirstOrDefaultAsync(l => l.Channel == "google" && l.ChannelRef == a.AccountId.ToString());
        var brand = link?.Brand ?? a.Site;
        var row = await _db.BrandProfiles.FirstOrDefaultAsync(p => p.Brand == brand);
        if (row == null || !string.IsNullOrWhiteSpace(row.ReviewUrl)) return;
        row.ReviewUrl = url;
        await _db.SaveChangesAsync();
    }

    private async Task<SocialCreds> SocialAsync(Guid id)
    {
        var a = await _db.SocialAccounts.FirstOrDefaultAsync(x => x.AccountId == id) ?? throw new InvalidOperationException("This Meta account does not exist.");
        return _socialKeys.Creds(a) ?? throw new InvalidOperationException("Connect Meta first (Facebook & Instagram → Setup).");
    }

    private async Task FacebookAsync(Guid id, BrandProfileSave facts, ProfilePreviewDto preview, bool apply)
    {
        var creds = await SocialAsync(id);
        var now = await _meta.PageProfileAsync(creds);
        preview.OpenUrl = now.Link;
        preview.Changes = BrandRules.FacebookChanges(facts, now);
        preview.ByHand = BrandRules.FacebookByHand(facts, now);
        preview.ByHandNote = preview.ByHand.Count == 0 ? null : "Change the Page's name and address on Facebook yourself (Page settings).";
        if (!apply) return;
        var fields = BrandRules.FacebookFields(facts, now);
        if (fields.Count == 0) return;
        await _meta.UpdatePageAsync(creds, fields);
        preview.Changes = BrandRules.FacebookChanges(facts, await _meta.PageProfileAsync(creds));
    }

    private async Task InstagramAsync(Guid id, BrandProfileSave facts, ProfilePreviewDto preview)
    {
        var creds = await SocialAsync(id);
        var now = await _meta.PageProfileAsync(creds);
        preview.ByHand = BrandRules.InstagramByHand(facts, now);
        preview.ByHandNote = "Meta does not let apps change an Instagram profile. Copy the bio, then in Instagram: Profile → Edit profile.";
        preview.OpenUrl = now.IgUsername == null ? null : $"https://www.instagram.com/{now.IgUsername}/";
    }

    // ── Google location ──────────────────────────────────────────────────────

    public async Task<WorkResult<List<GbpLocationDto>>> GoogleLocationsAsync(ProfileActor actor, Guid accountId)
    {
        if (!actor.CanGoogle) return WorkResult<List<GbpLocationDto>>.Fail(403, "Choosing the location needs \"Connect Google\".");
        try
        {
            var (_, c) = await GoogleAccountAsync(accountId);
            var list = await _google.BusinessLocationsAsync(c);
            return WorkResult<List<GbpLocationDto>>.Success(list.Select(l => new GbpLocationDto { Name = l.Name, AccountName = l.AccountName, Title = l.Title, Address = l.Address }).ToList());
        }
        catch (Exception ex) when (ex is GoogleApiException or InvalidOperationException)
        {
            return WorkResult<List<GbpLocationDto>>.Fail(502, Friendly(ex));
        }
    }

    public async Task<WorkResult<ProfileChannelDto>> ChooseGoogleLocationAsync(ProfileActor actor, Guid accountId, GbpChooseRequest request)
    {
        if (!actor.CanGoogle) return WorkResult<ProfileChannelDto>.Fail(403, "Choosing the location needs \"Connect Google\".");
        if (!System.Text.RegularExpressions.Regex.IsMatch(request.Name ?? string.Empty, "^locations/[0-9]+$"))
            return WorkResult<ProfileChannelDto>.Fail(400, "Choose a location from the list.");
        var a = await _db.GoogleAccounts.FirstOrDefaultAsync(x => x.AccountId == accountId);
        if (a == null) return WorkResult<ProfileChannelDto>.Fail(404, "This Google account does not exist.");
        a.BusinessLocationName = request.Name;
        a.BusinessAccountName = request.AccountName;
        a.BusinessLocationTitle = string.IsNullOrWhiteSpace(request.Title) ? null : request.Title.Trim()[..Math.Min(200, request.Title.Trim().Length)];
        a.UpdatedAt = _now();
        a.UpdatedByUserId = actor.UserId;
        await _db.SaveChangesAsync();
        return WorkResult<ProfileChannelDto>.Success((await ChannelAsync(actor, "google", accountId.ToString()))!);
    }
}
