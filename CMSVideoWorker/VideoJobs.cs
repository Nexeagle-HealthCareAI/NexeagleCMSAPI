using System.Text;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Domain.Entities;

namespace CMSVideoWorker;

/// <summary>
/// The two jobs on one video, without the database: writing out the sound, and rendering a plan into one file per
/// shape. The caller saves the video after each step (save), so the CMS shows progress.
/// </summary>
public class VideoJobs
{
    private readonly IDocFileStore _files;
    private readonly Speech? _speech;
    private readonly string _dir;
    private readonly ILogger _logger;
    private readonly Func<DateTime> _now;

    public VideoJobs(IDocFileStore files, Speech? speech, string workDir, ILogger logger, Func<DateTime>? now = null)
    {
        _files = files;
        _speech = speech;
        _dir = workDir;
        _logger = logger;
        _now = now ?? (() => DateTime.UtcNow);
        Directory.CreateDirectory(_dir);
    }

    /// <summary>A local copy of the recording, joined from its parts once and reused for a day.</summary>
    public async Task<string> SourceAsync(Video v, CancellationToken ct)
    {
        var ext = Path.GetExtension(v.SourceName).ToLowerInvariant();
        if (!VideoRules.VideoExt.Contains(ext)) ext = ".mp4";
        var path = Path.Combine(_dir, $"src-{v.VideoId:N}{ext}");
        if (File.Exists(path) && new FileInfo(path).Length == v.SourceBytes) { File.SetLastWriteTimeUtc(path, _now()); return path; }
        var tmp = path + ".part";
        await using (var o = File.Create(tmp))
            for (var i = 0; i < VideoRules.Parts(v.SourceBytes); i++)
            {
                await using var s = await _files.OpenAsync(VideoRules.PartKey(v.VideoId, i));
                await s.CopyToAsync(o, ct);
            }
        if (new FileInfo(tmp).Length != v.SourceBytes) { File.Delete(tmp); throw new InvalidOperationException("The uploaded parts do not add up to the recording. Upload it again."); }
        File.Move(tmp, path, true);
        return path;
    }

    /// <summary>Reads the recording and writes out what is said. Ends ready, or failed when the file cannot be used.</summary>
    public async Task TranscribeAsync(Video v, Func<Task> save, CancellationToken ct)
    {
        var src = await SourceAsync(v, ct);
        v.Status = "transcribing";
        var probe = await Media.ProbeAsync(src, ct);
        if (probe == null) { Finish(v, "failed", "This file is not a video the worker can read. Export it again as MP4 from the phone and upload that."); return; }
        v.Seconds = Math.Round(probe.Seconds, 3);
        v.Width = probe.Width;
        v.Height = probe.Height;
        if (v.Seconds > VideoRules.MaxSeconds) { Finish(v, "failed", "Recordings can be up to 20 minutes long. Trim it and upload again."); return; }
        await save();

        if (!probe.HasAudio) { Finish(v, "ready", "This recording has no sound, so nothing was written out. Captions need to be written by hand."); return; }
        if (_speech == null || !_speech.Configured) { Finish(v, "ready", "Speech to text is off on the server (Groq__ApiKey), so nothing was written out. Captions need to be written by hand."); return; }
        var mp3 = Path.Combine(_dir, $"aud-{v.VideoId:N}.mp3");
        var (code, _, err) = await Media.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-i", src, "-vn", "-ac", "1", "-ar", "16000", "-b:a", "32k", mp3 }, TimeSpan.FromMinutes(10), ct);
        if (code != 0) throw new InvalidOperationException("Could not take the sound out of the recording: " + Short(err));
        try { v.TranscriptJson = await _speech.TranscribeAsync(mp3, v.Lang, Speech.Hint(v.Brand, v.Lang), ct); }
        finally { TryDelete(mp3); }
        Finish(v, "ready", null);
        _logger.LogInformation("Video {Id}: written out ({Seconds:0}s)", v.VideoId, v.Seconds);
    }

    /// <summary>Renders the saved plan into one file per shape, as the next version, then puts it up for review.</summary>
    public async Task RenderAsync(Video v, IReadOnlyList<VideoAsset> assets, Func<Task> save, CancellationToken ct)
    {
        var plan = VideoRules.Plan(v.PlanJson) ?? throw new InvalidOperationException("There is no plan to render.");
        var problems = VideoRules.Tidy(plan, v.Seconds);
        if (problems.Count > 0) { Finish(v, "failed", string.Join(" ", problems)); return; }
        var src = await SourceAsync(v, ct);
        var probe = await Media.ProbeAsync(src, ct) ?? throw new InvalidOperationException("The recording could not be read.");
        var captions = VideoRules.Captions(plan, VideoRules.Words(v.TranscriptJson));

        string? logo = null;
        if (plan.Logo && assets.FirstOrDefault(a => a.Kind == "logo" && a.Brand == v.Brand) is { } la) logo = await AssetAsync(la, ct);
        string? music = null;
        if (plan.Music?.AssetId is { } mid && assets.FirstOrDefault(a => a.AssetId == mid && a.Kind == "music") is { } ma) music = await AssetAsync(ma, ct);

        var versions = VideoRules.Versions(v.VersionsJson);
        var n = versions.Count == 0 ? 1 : versions.Max(x => x.N) + 1;
        var length = Math.Round(VideoRules.Length(plan), 2);
        foreach (var shape in plan.Shapes)
        {
            var ass = Path.Combine(_dir, $"sub-{v.VideoId:N}-{shape}.ass");
            await File.WriteAllTextAsync(ass, VideoRules.Ass(plan, captions, shape, v.Lang, v.Brand), new UTF8Encoding(false), ct);
            var outPath = Path.Combine(_dir, $"out-{v.VideoId:N}-{n}-{shape}.mp4");
            var poster = Path.ChangeExtension(outPath, ".jpg");
            try
            {
                var args = VideoRules.RenderArgs(plan, src, (probe.Width, probe.Height), probe.HasAudio, shape, ass, logo, music, outPath);
                var (code, _, err) = await Media.RunAsync("ffmpeg", args, TimeSpan.FromMinutes(40), ct);
                if (code != 0 || !File.Exists(outPath)) throw new InvalidOperationException("The render did not finish: " + Short(err));
                await Media.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-ss", length > 4 ? "2" : "0", "-i", outPath, "-frames:v", "1", "-q:v", "4", poster }, TimeSpan.FromMinutes(2), ct);
                var now = _now();
                var key = VideoRules.RenderKey(v.VideoId, n, shape, ".mp4", now);
                await using (var o = File.OpenRead(outPath)) await _files.SaveAsync(key, o, "video/mp4");
                string? posterKey = null;
                if (File.Exists(poster))
                {
                    posterKey = VideoRules.RenderKey(v.VideoId, n, shape, ".jpg", now);
                    await using var pf = File.OpenRead(poster);
                    await _files.SaveAsync(posterKey, pf, "image/jpeg");
                }
                var (w, h) = VideoRules.Size(shape);
                versions.Add(new VideoVersion { N = n, PlanVersion = v.PlanVersion, Shape = shape, Key = key, PosterKey = posterKey, Seconds = length, Bytes = new FileInfo(outPath).Length, Width = w, Height = h, At = now });
                v.VersionsJson = VideoRules.Write(versions);
                await save();
            }
            finally { TryDelete(ass); TryDelete(outPath); TryDelete(poster); }
        }
        var fb = VideoRules.Feedback(v.FeedbackJson);
        if (fb.Any(f => !f.Done)) { foreach (var f in fb) f.Done = true; v.FeedbackJson = VideoRules.Write(fb); }
        Finish(v, "review", null);
        _logger.LogInformation("Video {Id}: version {N} rendered ({Shapes})", v.VideoId, n, string.Join(",", plan.Shapes));
    }

    private async Task<string?> AssetAsync(VideoAsset a, CancellationToken ct)
    {
        var path = Path.Combine(_dir, $"asset-{a.AssetId:N}{Path.GetExtension(a.FileKey)}");
        if (File.Exists(path) && new FileInfo(path).Length == a.Bytes) return path;
        try
        {
            await using var s = await _files.OpenAsync(a.FileKey);
            await using var o = File.Create(path);
            await s.CopyToAsync(o, ct);
            return path;
        }
        catch (DocStorageException ex)
        {
            _logger.LogWarning("Video asset {Name} could not be read: {Message}", a.Name, ex.Message);
            return null;
        }
    }

    private void Finish(Video v, string status, string? note)
    {
        v.Status = status;
        v.Error = note;
        v.WorkStartedAt = null;
        v.Attempts = 0;
        v.UpdatedAt = _now();
    }

    /// <summary>Clears working files older than a day.</summary>
    public void Sweep()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_dir))
                if (File.GetLastWriteTimeUtc(f) < _now().AddDays(-1)) TryDelete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string Short(string err) { var t = err.Trim(); return t.Length > 300 ? t[..300] : t; }

    private static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
