namespace CMSAPI.Application.Models;

// Marketing → Videos (script 62). The plan is what Claude writes after reading the transcript; the worker renders it.

public sealed class VideoCut
{
    public double From { get; set; }
    public double To { get; set; }
}

public sealed class VideoLine
{
    public double From { get; set; }
    public double To { get; set; }
    public string Text { get; set; } = "";
}

public sealed class VideoCaptions
{
    public bool On { get; set; } = true;
    /// <summary>bold (white with an outline) | box (white on a dark band) | yellow</summary>
    public string Style { get; set; } = "bold";
    /// <summary>bottom | middle</summary>
    public string Position { get; set; } = "bottom";
    /// <summary>Words on screen at a time when captions are made from the spoken words (2–7).</summary>
    public int MaxWords { get; set; } = 4;
    /// <summary>Captions written by hand, on the finished video's clock; empty means made from the spoken words.</summary>
    public List<VideoLine> Lines { get; set; } = new();
    /// <summary>Spellings to correct in captions made from the spoken words: heard → written.</summary>
    public Dictionary<string, string> Fix { get; set; } = new();
}

public sealed class VideoHook
{
    public string Text { get; set; } = "";
    public double Seconds { get; set; } = 3;
}

public sealed class VideoNameStrip
{
    public string Name { get; set; } = "";
    public string Title { get; set; } = "";
    public double At { get; set; } = 1.5;
    public double Seconds { get; set; } = 4;
}

public sealed class VideoEnding
{
    public List<string> Lines { get; set; } = new();
    public double Seconds { get; set; } = 3.5;
}

public sealed class VideoMusic
{
    /// <summary>A music asset's id (VideoAssets).</summary>
    public Guid? AssetId { get; set; }
    public double Volume { get; set; } = 0.10;
}

/// <summary>How to cut and dress one recording. Times in Keep are on the raw clip; everything else on the finished video.</summary>
public sealed class VideoPlan
{
    public List<VideoCut> Keep { get; set; } = new();
    public VideoCaptions Captions { get; set; } = new();
    public VideoHook? Hook { get; set; }
    public VideoNameStrip? NameStrip { get; set; }
    public VideoEnding? Ending { get; set; }
    public bool Logo { get; set; } = true;
    public VideoMusic? Music { get; set; }
    /// <summary>9x16 (Reels, Shorts, Status) | 16x9 (YouTube) | 1x1 (feed)</summary>
    public List<string> Shapes { get; set; } = new() { "9x16" };
    /// <summary>Per shape: fill (crop to fill) or blur (the whole picture on a blurred copy).</summary>
    public Dictionary<string, string> Fit { get; set; } = new();
    /// <summary>Where to keep when cropping: 0 left/top … 1 right/bottom.</summary>
    public double FocusX { get; set; } = 0.5;
    public double FocusY { get; set; } = 0.4;
    /// <summary>Take out hum and hiss and lift the voice.</summary>
    public bool CleanVoice { get; set; } = true;
    public string? Notes { get; set; }
}

public sealed class VideoVersion
{
    public int N { get; set; }
    public int PlanVersion { get; set; }
    public string Shape { get; set; } = "";
    public string Key { get; set; } = "";
    public string? PosterKey { get; set; }
    public double Seconds { get; set; }
    public long Bytes { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

public sealed class VideoFeedback
{
    public string By { get; set; } = "";
    public DateTime At { get; set; } = DateTime.UtcNow;
    public string Text { get; set; } = "";
    public int? Version { get; set; }
    public bool Done { get; set; }
}

/// <summary>What goes with the video on each platform.</summary>
public sealed class VideoTexts
{
    public string? YoutubeTitle { get; set; }
    public string? YoutubeDescription { get; set; }
    /// <summary>Caption for Instagram, Facebook and Shorts.</summary>
    public string? Caption { get; set; }
    public List<string> Tags { get; set; } = new();
}

public sealed record SpokenWord(string Text, double From, double To);

public record VideoActor
{
    public Guid? UserId { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool CanEdit { get; set; }
    public bool CanApprove { get; set; }
    public bool ViaClaude { get; set; }
}

public class VideoListItem
{
    public Guid VideoId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Lang { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public double Seconds { get; set; }
    public Guid? ContentId { get; set; }
    public string? PieceTitle { get; set; }
    public int Versions { get; set; }
    public int? ApprovedVersion { get; set; }
    public string? PosterKey { get; set; }
    public string? Error { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class VideoListDto
{
    public List<VideoListItem> Videos { get; set; } = new();
    /// <summary>When the render container was last seen; null if never.</summary>
    public DateTime? WorkerSeenAt { get; set; }
    public string? WorkerInfo { get; set; }
    public bool StorageReady { get; set; }
    public int PartBytes { get; set; }
    public long MaxBytes { get; set; }
}

public class VideoDetailDto
{
    public Guid VideoId { get; set; }
    public string Title { get; set; } = string.Empty;
    public string Brand { get; set; } = string.Empty;
    public string Lang { get; set; } = string.Empty;
    public string? People { get; set; }
    public string Status { get; set; } = string.Empty;
    public string SourceName { get; set; } = string.Empty;
    public long SourceBytes { get; set; }
    public double Seconds { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public Guid? ContentId { get; set; }
    public string? PieceTitle { get; set; }
    public List<VideoLine> Sentences { get; set; } = new();
    public VideoPlan? Plan { get; set; }
    public int PlanVersion { get; set; }
    public double? PlanSeconds { get; set; }
    public List<VideoVersion> Versions { get; set; } = new();
    public List<VideoFeedback> Feedback { get; set; } = new();
    public VideoTexts Texts { get; set; } = new();
    public int? ApprovedVersion { get; set; }
    public string? ApprovedByName { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public List<string> Must { get; set; } = new();
    public List<string> Should { get; set; } = new();
    public string? Error { get; set; }
    public string? CreatedByName { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime UpdatedAt { get; set; }
}

public class VideoCreate
{
    public string Title { get; set; } = string.Empty;
    public string Brand { get; set; } = "nexeagle";
    public string Lang { get; set; } = "hi";
    public string? People { get; set; }
    public Guid? ContentId { get; set; }
    public string FileName { get; set; } = string.Empty;
    public long Bytes { get; set; }
}

public class VideoMetaSave
{
    public string? Title { get; set; }
    public string? Lang { get; set; }
    public string? People { get; set; }
    public Guid? ContentId { get; set; }
    public bool ClearContent { get; set; }
}

public class VideoUploadStart
{
    public Guid VideoId { get; set; }
    public int PartBytes { get; set; }
    public int Parts { get; set; }
}

public class VideoAssetDto
{
    public Guid AssetId { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string Name { get; set; } = string.Empty;
    public long Bytes { get; set; }
    public DateTime CreatedAt { get; set; }
}
