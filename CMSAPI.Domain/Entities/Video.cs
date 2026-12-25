namespace CMSAPI.Domain.Entities;

// Marketing → Videos (62_CMSDatabase_Video_Engine.sql). The video worker (its own container) writes out the sound and
// renders; the API takes uploads, keeps the plan and records who approved which version.

/// <summary>
/// One recording and everything made from it. Status: uploading | uploaded (waiting for the worker) | transcribing |
/// ready (written out, waiting for a plan or a render) | rendering | review (versions to look at) | approved | failed.
/// </summary>
public class Video
{
    public Guid VideoId { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>nexeagle | doctordekho: whose logo goes on, and which page Compose posts from.</summary>
    public string Brand { get; set; } = "nexeagle";
    public Guid? ContentId { get; set; }
    /// <summary>hi | hinglish | en: what is spoken, for writing it out and for the caption font.</summary>
    public string Lang { get; set; } = "hi";
    /// <summary>Who is on camera or named, comma separated, for the consent check.</summary>
    public string? People { get; set; }
    public string Status { get; set; } = "uploading";
    public string SourceName { get; set; } = string.Empty;
    public long SourceBytes { get; set; }
    public int PartsIn { get; set; }
    public double Seconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public string? TranscriptJson { get; set; }
    public string? PlanJson { get; set; }
    public int PlanVersion { get; set; }
    public string? VersionsJson { get; set; }
    public string? FeedbackJson { get; set; }
    public string? TextsJson { get; set; }
    public int? ApprovedVersion { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public string? Error { get; set; }
    public DateTime? WorkStartedAt { get; set; }
    public int Attempts { get; set; }
    public Guid? CreatedByUserId { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

/// <summary>A brand's corner logo (PNG) or a music track (MP3, M4A) to go under a video.</summary>
public class VideoAsset
{
    public Guid AssetId { get; set; }
    public string Kind { get; set; } = "logo";
    public string? Brand { get; set; }
    public string Name { get; set; } = string.Empty;
    public string FileKey { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
}

/// <summary>The video worker's last sign of life (one row, BeatId 1).</summary>
public class VideoWorkerBeat
{
    public int BeatId { get; set; } = 1;
    public DateTime SeenAt { get; set; }
    public string? Info { get; set; }
}
