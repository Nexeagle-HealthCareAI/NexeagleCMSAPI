using CMSAPI.Application.Models;

namespace CMSAPI.Application.Interfaces;

/// <summary>
/// Marketing → Business profile: the facts for each brand (NexEagle, Doctor Dekho), written once, and the channels
/// they go to: the WhatsApp business profile, Google Business Profile locations, Facebook pages (Instagram is shown,
/// with a bio to copy, since apps cannot change it). Reading needs profiles.view; editing profiles.edit; updating a
/// channel also needs that channel's setting permission.
/// </summary>
public interface IBrandProfileService
{
    Task<WorkResult<ProfilesOverviewDto>> OverviewAsync(ProfileActor actor);
    Task<WorkResult<BrandProfileDto>> SaveAsync(ProfileActor actor, string brand, BrandProfileSave request);
    Task<WorkResult<ProfileChannelDto>> LinkAsync(ProfileActor actor, string channel, string channelRef, string brand);
    /// <summary>What the channel shows now beside what the brand's facts would make it.</summary>
    Task<WorkResult<ProfilePreviewDto>> PreviewAsync(ProfileActor actor, string channel, string channelRef);
    /// <summary>Updates the channel from the brand's facts; returns the preview afterwards.</summary>
    Task<WorkResult<ProfilePreviewDto>> ApplyAsync(ProfileActor actor, string channel, string channelRef);
    Task<WorkResult<List<GbpLocationDto>>> GoogleLocationsAsync(ProfileActor actor, Guid accountId);
    Task<WorkResult<ProfileChannelDto>> ChooseGoogleLocationAsync(ProfileActor actor, Guid accountId, GbpChooseRequest request);
}
