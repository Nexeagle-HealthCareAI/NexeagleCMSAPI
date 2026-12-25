using CMSAPI.Application.Interfaces;
using CMSAPI.Data;
using CMSAPI.Domain.Entities;
using Microsoft.EntityFrameworkCore;

namespace CMSVideoWorker;

/// <summary>
/// Takes one video at a time: new uploads are written out, plans marked rendering are rendered. Says it is alive
/// every round (VideoWorkerBeat), so Marketing → Videos can tell people when the container is not running. A video it
/// was working on when it stopped is picked up again after 45 minutes; after four failed tries it is marked failed.
/// </summary>
public class VideoWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<VideoWorker> _logger;
    private readonly Speech _speech;
    private readonly WorkerOptions _options;
    private string _ffmpeg = "ffmpeg";

    public VideoWorker(IServiceScopeFactory scopes, ILogger<VideoWorker> logger, Speech speech, WorkerOptions options)
    {
        _scopes = scopes;
        _logger = logger;
        _speech = speech;
        _options = options;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _ffmpeg = await Media.VersionAsync(stoppingToken);
        _logger.LogInformation("Video worker: {Ffmpeg}, work folder {Dir}", _ffmpeg, _options.WorkDir);
        var lastSweep = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            var worked = false;
            try
            {
                worked = await RunOnceAsync(stoppingToken);
                if (lastSweep < DateTime.UtcNow.AddHours(-6))
                {
                    using var scope = _scopes.CreateScope();
                    Jobs(scope.ServiceProvider).Sweep();
                    lastSweep = DateTime.UtcNow;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogWarning(ex, "Video worker round failed");
            }
            if (worked) continue;   // straight on to the next one
            try { await Task.Delay(TimeSpan.FromSeconds(15), stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }

    private VideoJobs Jobs(IServiceProvider sp) => new(sp.GetRequiredService<IDocFileStore>(), _speech, _options.WorkDir, _logger);

    private async Task BeatAsync(CmsDbContext db, string doing, CancellationToken ct)
    {
        var info = $"{_ffmpeg} · speech to text {(_speech.Configured ? "on" : "off")} · {doing}";
        if (info.Length > 400) info = info[..400];
        var beat = await db.VideoWorkerBeats.FirstOrDefaultAsync(ct);
        if (beat == null) db.VideoWorkerBeats.Add(new VideoWorkerBeat { BeatId = 1, SeenAt = DateTime.UtcNow, Info = info });
        else { beat.SeenAt = DateTime.UtcNow; beat.Info = info; }
        await db.SaveChangesAsync(ct);
    }

    /// <summary>One video, if there is one waiting. True when it worked on something.</summary>
    private async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        using var scope = _scopes.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CmsDbContext>();
        var files = sp.GetRequiredService<IDocFileStore>();
        if (!files.IsConfigured) { await BeatAsync(db, "file storage is off", ct); return false; }

        var stale = DateTime.UtcNow.AddMinutes(-45);
        var v = await db.Videos
            .Where(x => (x.Status == "uploaded" || x.Status == "transcribing" || x.Status == "rendering")
                        && (x.WorkStartedAt == null || x.WorkStartedAt < stale) && x.Attempts < 4)
            .OrderBy(x => x.UpdatedAt).FirstOrDefaultAsync(ct);
        if (v == null) { await BeatAsync(db, "waiting", ct); return false; }

        var rendering = v.Status == "rendering";
        v.WorkStartedAt = DateTime.UtcNow;
        v.Attempts++;
        await db.SaveChangesAsync(ct);
        await BeatAsync(db, (rendering ? "rendering " : "writing out ") + v.Title, ct);
        var jobs = Jobs(sp);
        try
        {
            if (rendering)
            {
                var assets = await db.VideoAssets.AsNoTracking().ToListAsync(ct);
                await jobs.RenderAsync(v, assets, () => db.SaveChangesAsync(ct), ct);
            }
            else await jobs.TranscribeAsync(v, () => db.SaveChangesAsync(ct), ct);
            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Video {Id} failed while {Doing}", v.VideoId, rendering ? "rendering" : "writing out");
            var message = ex is InvalidOperationException or DocStorageException ? ex.Message : "Something went wrong.";
            if (v.Attempts >= 4)
            {
                v.Status = "failed";
                v.WorkStartedAt = null;
                v.Error = Clip("It did not work after four tries: " + message);
            }
            else
            {
                v.WorkStartedAt = DateTime.UtcNow.AddMinutes(-40);   // try again in about five minutes
                v.Error = Clip(message + " It will try again in a few minutes.");
            }
            v.UpdatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync(CancellationToken.None);
        }
        return true;
    }

    private static string Clip(string s) => s.Length > 600 ? s[..600] : s;
}
