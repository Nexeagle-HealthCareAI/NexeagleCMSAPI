#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CMSAPI.Application.Interfaces;
using CMSAPI.Application.Models;
using CMSAPI.Application.Services;
using CMSAPI.Data;
using CMSAPI.Data.Marketing;
using CMSAPI.Domain.Entities;
using CMSVideoWorker;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

// Marketing → Videos (script 62): the upload in parts, the plan rules ported from NexMarket (cuts, captions from the
// spoken words, the subtitle file and the ffmpeg arguments), the checks before approval, a person approving, Send to
// Compose finding the approved video, Claude's tools, and a real render through the worker's job when ffmpeg is here.
public class VideoEngineTests
{
    private static readonly DateTime Now = new(2027, 1, 12, 9, 0, 0, DateTimeKind.Utc);

    private sealed class MemoryStore : IDocFileStore
    {
        public readonly Dictionary<string, byte[]> Saved = new();
        public bool IsConfigured => true;
        public async Task SaveAsync(string key, Stream content, string contentType)
        {
            using var copy = new MemoryStream();
            await content.CopyToAsync(copy);
            Saved[key] = copy.ToArray();
        }
        public Task<Stream> OpenAsync(string key) =>
            Saved.TryGetValue(key, out var b) ? Task.FromResult<Stream>(new MemoryStream(b)) : throw new FileNotFoundException(key);
    }

    private static readonly VideoActor Editor = new() { UserId = Guid.NewGuid(), Name = "Md Tasquil Noori", CanEdit = true };
    private static readonly VideoActor Approver = new() { UserId = Guid.NewGuid(), Name = "Approver", CanEdit = true, CanApprove = true };

    private static (CmsDbContext Db, MemoryStore Files, VideoService Videos) World()
    {
        var db = new CmsDbContext(new DbContextOptionsBuilder<CmsDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var files = new MemoryStore();
        return (db, files, new VideoService(db, files, () => Now));
    }

    private const string Transcript = """
        {"text":"Namaste. 1HMS ek hospital software hai. umm. 1HMS ek hospital software hai jo OPD chalata hai.",
         "segments":[{"start":0.0,"end":1.0,"text":" Namaste."},{"start":1.2,"end":3.4,"text":" 1HMS ek hospital software hai."},
                     {"start":3.6,"end":4.2,"text":" umm."},{"start":4.4,"end":7.6,"text":" 1HMS ek hospital software hai jo OPD chalata hai."}],
         "words":[{"word":"Namaste.","start":0.1,"end":0.8},
                  {"word":"1HMS","start":1.2,"end":1.6},{"word":"ek","start":1.6,"end":1.8},{"word":"hospital","start":1.8,"end":2.4},{"word":"software","start":2.4,"end":3.0},{"word":"hai.","start":3.0,"end":3.4},
                  {"word":"umm.","start":3.6,"end":4.2},
                  {"word":"1HMS","start":4.4,"end":4.8},{"word":"ek","start":4.8,"end":5.0},{"word":"hospital","start":5.0,"end":5.5},{"word":"software","start":5.5,"end":6.0},{"word":"hai","start":6.0,"end":6.2},{"word":"jo","start":6.2,"end":6.4},{"word":"OPD","start":6.4,"end":6.9},{"word":"chalata","start":6.9,"end":7.3},{"word":"hai.","start":7.3,"end":7.6}]}
        """;

    private static async Task<Video> Uploaded(CmsDbContext db, MemoryStore files, VideoService videos, string? people = null)
    {
        var bytes = VideoRules.PartBytes + 1000;
        var start = await videos.CreateAsync(Editor, new VideoCreate { Title = "What is 1HMS", Brand = "nexeagle", Lang = "hinglish", People = people, FileName = "clip.mp4", Bytes = bytes });
        Assert.True(start.Ok, start.Message);
        Assert.Equal(2, start.Data!.Parts);
        var id = start.Data.VideoId;
        Assert.Equal(1, (await videos.PartAsync(Editor, id, 0, new MemoryStream(new byte[VideoRules.PartBytes]), VideoRules.PartBytes)).Data);
        Assert.Equal(2, (await videos.PartAsync(Editor, id, 1, new MemoryStream(new byte[1000]), 1000)).Data);
        Assert.True((await videos.FinishUploadAsync(Editor, id)).Ok);
        var v = await db.Videos.SingleAsync(x => x.VideoId == id);
        // What the worker does next: reads the clip and writes out the sound.
        v.Status = "ready"; v.Seconds = 8; v.Width = 1080; v.Height = 1920; v.TranscriptJson = Transcript;
        await db.SaveChangesAsync();
        return v;
    }

    [Fact]
    public async Task Upload_goes_in_order_and_into_the_docs_store()
    {
        var (db, files, videos) = World();
        var start = await videos.CreateAsync(Editor, new VideoCreate { Title = "Clip", Brand = "nexeagle", Lang = "hi", FileName = "a.mov", Bytes = 10 });
        var id = start.Data!.VideoId;
        var skip = await videos.PartAsync(Editor, id, 1, new MemoryStream(new byte[10]), 10);
        Assert.False(skip.Ok);
        Assert.Equal(409, skip.Status);
        var wrong = await videos.PartAsync(Editor, id, 0, new MemoryStream(new byte[9]), 9);
        Assert.False(wrong.Ok);
        Assert.True((await videos.PartAsync(Editor, id, 0, new MemoryStream(new byte[10]), 10)).Ok);
        Assert.True(files.Saved.ContainsKey(VideoRules.PartKey(id, 0)));
        var done = await videos.FinishUploadAsync(Editor, id);
        Assert.Equal("uploaded", done.Data!.Status);

        Assert.False((await videos.CreateAsync(Editor, new VideoCreate { Title = "x", Brand = "nexeagle", Lang = "hi", FileName = "a.pdf", Bytes = 10 })).Ok);
        Assert.False((await videos.CreateAsync(new VideoActor { Name = "Viewer" }, new VideoCreate { Title = "x", Brand = "nexeagle", Lang = "hi", FileName = "a.mp4", Bytes = 10 })).Ok);
        Assert.False((await videos.CreateAsync(Editor with { }, new VideoCreate { Title = "x", Brand = "other", Lang = "hi", FileName = "a.mp4", Bytes = 10 })).Ok);
    }

    [Fact]
    public void Plan_cuts_captions_and_clock()
    {
        var p = new VideoPlan { Keep = { new VideoCut { From = 0, To = 1 }, new VideoCut { From = 4.3, To = 7.7 }, new VideoCut { From = 7.9, To = 7.95 } }, Shapes = { "9:16", "16x9", "4x3" } };
        var problems = VideoRules.Tidy(p, 8);
        Assert.Single(problems);   // the 0.05 s part
        Assert.Equal(2, p.Keep.Count);
        Assert.Equal(new[] { "9x16", "16x9" }, p.Shapes);
        Assert.Equal(4.4, VideoRules.Length(p), 3);
        Assert.Null(VideoRules.ToFinished(p, 2.0));            // the retake is cut
        Assert.Equal(1.1, VideoRules.ToFinished(p, 4.4)!.Value, 3);

        var captions = VideoRules.Captions(p, VideoRules.Words(Transcript));
        Assert.DoesNotContain(captions, c => c.Text.Contains("umm"));
        Assert.Equal("Namaste.", captions[0].Text);
        Assert.Equal("1HMS ek hospital software", captions[1].Text);   // four words at a time
        Assert.All(captions.Zip(captions.Skip(1)), pair => Assert.True(pair.First.To <= pair.Second.From));

        p.Captions.Fix["1HMS"] = "1HMS™";
        Assert.Contains(VideoRules.Captions(p, VideoRules.Words(Transcript)), c => c.Text.Contains("1HMS™"));
    }

    [Fact]
    public void Subtitles_and_ffmpeg_arguments()
    {
        var p = new VideoPlan
        {
            Keep = { new VideoCut { From = 0, To = 3 } },
            Hook = new VideoHook { Text = "1HMS kya hai?", Seconds = 2 },
            NameStrip = new VideoNameStrip { Name = "Md Tasquil Noori", Title = "Co-founder, NexEagle" },
            Ending = new VideoEnding { Lines = { "Doctor Dekho: free for life", "1HMS: up to ₹12,000 a year" }, Seconds = 2 },
        };
        VideoRules.Tidy(p, 3);
        var ass = VideoRules.Ass(p, new List<VideoLine> { new() { From = 0.2, To = 1, Text = "नमस्ते {doctor}" } }, "9x16", "hi", "nexeagle");
        Assert.Contains("PlayResX: 1080", ass);
        Assert.Contains("Noto Sans Devanagari", ass);
        Assert.Contains("नमस्ते (doctor)", ass);                     // braces would be read as ASS tags
        Assert.Contains("1HMS: up to ₹12,000 a year", ass);
        Assert.Contains(VideoRules.BrandColour("nexeagle"), ass);
        Assert.Contains("Noto Sans,", VideoRules.Ass(p, new List<VideoLine>(), "16x9", "en", "doctordekho"));

        var withSound = VideoRules.RenderArgs(p, "in.mp4", (1080, 1920), true, "16x9", "/tmp/a b.ass", "logo.png", null, "out.mp4");
        var graph = withSound[withSound.IndexOf("-filter_complex") + 1];
        Assert.Contains("loudnorm", graph);
        Assert.Contains("boxblur", graph);                            // upright clip into a wide frame: blurred sides
        Assert.Contains("overlay=W-w-", graph);                       // the logo
        var silent = VideoRules.RenderArgs(p, "in.mp4", (1080, 1920), false, "9x16", "a.ass", null, null, "out.mp4");
        var g2 = silent[silent.IndexOf("-filter_complex") + 1];
        Assert.Contains("anullsrc", g2);
        Assert.DoesNotContain("[0:a]", g2);
        Assert.Contains("crop=1080:1920", g2);
    }

    [Fact]
    public async Task Plan_render_feedback_texts_and_approval()
    {
        var (db, files, videos) = World();
        var v = await Uploaded(db, files, videos);
        Assert.Equal(4, (await videos.GetAsync(v.VideoId)).Data!.Sentences.Count);

        Assert.False((await videos.RenderAsync(Editor, v.VideoId)).Ok);   // no plan yet
        var bad = await videos.SavePlanAsync(Editor, v.VideoId, new VideoPlan { Keep = { new VideoCut { From = 9, To = 12 } } });
        Assert.False(bad.Ok);
        var saved = await videos.SavePlanAsync(Editor, v.VideoId, new VideoPlan { Keep = { new VideoCut { From = 0, To = 1 }, new VideoCut { From = 4.3, To = 7.7 } }, Shapes = { "9x16", "1x1" } });
        Assert.True(saved.Ok, saved.Message);
        Assert.Equal(1, saved.Data!.PlanVersion);
        Assert.Equal(4.4, saved.Data.PlanSeconds);
        Assert.Equal("rendering", (await videos.RenderAsync(Editor, v.VideoId)).Data!.Status);
        Assert.False((await videos.SavePlanAsync(Editor, v.VideoId, new VideoPlan())).Ok);   // not while rendering

        // The worker's result.
        v.VersionsJson = VideoRules.Write(new List<VideoVersion>
        {
            new() { N = 1, PlanVersion = 1, Shape = "9x16", Key = VideoRules.RenderKey(v.VideoId, 1, "9x16", ".mp4", Now), PosterKey = VideoRules.RenderKey(v.VideoId, 1, "9x16", ".jpg", Now), Bytes = 1234 },
            new() { N = 1, PlanVersion = 1, Shape = "1x1", Key = VideoRules.RenderKey(v.VideoId, 1, "1x1", ".mp4", Now), Bytes = 1000 },
        });
        v.Status = "review";
        await db.SaveChangesAsync();
        Assert.False((await videos.RenderAsync(Editor, v.VideoId)).Ok);   // the same plan again

        var fb = await videos.FeedbackAsync(Editor, v.VideoId, "Start on the second sentence.", 1);
        Assert.Single(fb.Data!.Feedback);
        Assert.True((await videos.RenderAsync(Editor, v.VideoId)).Ok);     // a change was asked for
        v.Status = "review"; await db.SaveChangesAsync();

        var texts = await videos.SaveTextsAsync(Editor, v.VideoId, new VideoTexts { YoutubeTitle = "What is 1HMS?", Caption = "Guaranteed results! #1HMS", Tags = { "#1HMS", "1hms", "hospital software" } });
        Assert.Equal(new[] { "1HMS", "hospital software" }, texts.Data!.Texts.Tags);
        Assert.Contains(texts.Data.Must, m => m.Contains("Guaranteed", StringComparison.OrdinalIgnoreCase));

        Assert.False((await videos.ApproveAsync(Editor, v.VideoId, 1)).Ok);                         // not an approver
        Assert.False((await videos.ApproveAsync(Approver with { ViaClaude = true }, v.VideoId, 1)).Ok); // never via Claude
        var blocked = await videos.ApproveAsync(Approver, v.VideoId, 1);
        Assert.False(blocked.Ok);
        Assert.Contains("Guaranteed", blocked.Message!, StringComparison.OrdinalIgnoreCase);
        await videos.SaveTextsAsync(Editor, v.VideoId, new VideoTexts { YoutubeTitle = "What is 1HMS?", Caption = "1HMS in one minute." });
        Assert.False((await videos.ApproveAsync(Approver, v.VideoId, 7)).Ok);
        var ok = await videos.ApproveAsync(Approver, v.VideoId, 1);
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal("approved", ok.Data!.Status);
        Assert.Equal("Approver", ok.Data.ApprovedByName);

        files.Saved[VideoRules.RenderKey(v.VideoId, 1, "9x16", ".mp4", Now)] = new byte[] { 1, 2, 3 };
        var file = await videos.OpenFileAsync(v.VideoId, VideoRules.RenderKey(v.VideoId, 1, "9x16", ".mp4", Now));
        Assert.Equal("video/mp4", file!.Value.Mime);
        Assert.Null(await videos.OpenFileAsync(v.VideoId, "social/media/someone-else.mp4"));
    }

    [Fact]
    public async Task People_in_the_video_need_consent_for_video()
    {
        var (db, files, videos) = World();
        db.ContentConsents.Add(new ContentConsent { ConsentId = Guid.NewGuid(), Name = "Example City Hospital", Kind = "hospital", Covers = "name,logo", Status = "agreed", CreatedAt = Now, UpdatedAt = Now });
        await db.SaveChangesAsync();
        var v = await Uploaded(db, files, videos, people: "Example City Hospital");
        var d = (await videos.GetAsync(v.VideoId)).Data!;
        Assert.Contains(d.Must, m => m.Contains("not to being in a video"));
    }

    [Fact]
    public async Task Compose_gets_the_approved_upright_version()
    {
        var (db, files, videos) = World();
        var piece = new KeywordContent { ContentId = Guid.NewGuid(), Site = "nexeagle", Kind = "social", Title = "1HMS in a minute", Stage = "writing", Languages = "en", CreatedAt = Now, UpdatedAt = Now };
        db.KeywordContent.Add(piece);
        await db.SaveChangesAsync();
        Assert.Null(await ContentOpsService.ApprovedVideoAsync(db, piece.ContentId, "instagram"));
        var v = await Uploaded(db, files, videos);
        Assert.True((await videos.SaveMetaAsync(Editor, v.VideoId, new VideoMetaSave { ContentId = piece.ContentId })).Ok);
        v.VersionsJson = VideoRules.Write(new List<VideoVersion>
        {
            new() { N = 1, Shape = "16x9", Key = VideoRules.RenderKey(v.VideoId, 1, "16x9", ".mp4", Now), Bytes = 9 },
            new() { N = 1, Shape = "9x16", Key = VideoRules.RenderKey(v.VideoId, 1, "9x16", ".mp4", Now), Bytes = 8 },
        });
        v.Status = "review";
        await db.SaveChangesAsync();
        Assert.Null(await ContentOpsService.ApprovedVideoAsync(db, piece.ContentId, "instagram"));   // not approved yet
        Assert.True((await videos.ApproveAsync(Approver, v.VideoId, 1)).Ok);
        var media = await ContentOpsService.ApprovedVideoAsync(db, piece.ContentId, "instagram");
        Assert.NotNull(media);
        Assert.EndsWith("-v1-9x16.mp4", media!.Key);
        Assert.StartsWith("social/media/videos/", media.Key);
        Assert.Equal("video/mp4", media.Mime);
        Assert.Equal("1HMS in a minute", (await videos.ListAsync()).Videos.Single().PieceTitle);
    }

    [Fact]
    public async Task Claude_reads_plans_and_renders_but_never_approves()
    {
        var (db, files, videos) = World();
        var v = await Uploaded(db, files, videos);
        var tools = new VideoTools(videos);
        var editor = new ConnectedUser { UserId = Guid.NewGuid(), FullName = "Md Tasquil Noori", Permissions = new HashSet<string> { "keywords.view", "keywords.edit" } };
        var names = tools.List(editor).Select(t => t.Name).ToList();
        Assert.Contains("video_plan_save", names);
        Assert.DoesNotContain(names, n => n.Contains("approve"));
        Assert.Equal(new[] { "video_list", "video_transcript" }, tools.List(new ConnectedUser { Permissions = new HashSet<string> { "keywords.view" } }).Select(t => t.Name));

        JsonElement A(object o) => JsonDocument.Parse(JsonSerializer.Serialize(o)).RootElement;
        var list = await tools.CallAsync(editor, "video_list", A(new { }));
        Assert.Contains("NOT running", list.Text);
        var read = await tools.CallAsync(editor, "video_transcript", A(new { video_id = v.VideoId.ToString() }));
        Assert.Contains("[1.2–3.4] 1HMS ek hospital software hai.", read.Text);
        var words = await tools.CallAsync(editor, "video_transcript", A(new { video_id = v.VideoId.ToString(), words = true, from = 3, to = 5 }));
        Assert.Contains("umm.@3.60-4.20", words.Text);
        var plan = await tools.CallAsync(editor, "video_plan_save", A(new { video_id = v.VideoId.ToString(), plan = new { keep = new[] { new { from = 0.0, to = 1.0 }, new { from = 4.3, to = 7.7 } }, hook = new { text = "1HMS kya hai?" }, shapes = new[] { "9x16" } } }));
        Assert.False(plan.IsError, plan.Text);
        Assert.Contains("via Claude", plan.Text);
        Assert.Equal("1HMS kya hai?", VideoRules.Plan((await db.Videos.SingleAsync()).PlanJson)!.Hook!.Text);
        var render = await tools.CallAsync(editor, "video_render", A(new { video_id = v.VideoId.ToString() }));
        Assert.False(render.IsError, render.Text);
        Assert.Equal("rendering", (await db.Videos.SingleAsync()).Status);
    }

    // ───────────────────────── A real render, when ffmpeg is installed ─────────────────────────

    private static bool HasFfmpeg()
    {
        try { return Media.RunAsync("ffmpeg", new[] { "-version" }, TimeSpan.FromSeconds(20), CancellationToken.None).Result.Code == 0; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    [Fact]
    public async Task Worker_reads_the_parts_and_renders_every_shape()
    {
        if (!HasFfmpeg()) return;
        var dir = Path.Combine(Path.GetTempPath(), "cms-video-test-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        try
        {
            // A 6-second upright test clip with a tone, made by ffmpeg.
            var clip = Path.Combine(dir, "clip.mp4");
            var made = await Media.RunAsync("ffmpeg", new[] { "-y", "-hide_banner", "-loglevel", "error", "-f", "lavfi", "-i", "testsrc2=size=720x1280:rate=30:duration=6",
                "-f", "lavfi", "-i", "sine=frequency=440:duration=6", "-c:v", "libx264", "-preset", "ultrafast", "-c:a", "aac", "-shortest", clip }, TimeSpan.FromMinutes(2), CancellationToken.None);
            Assert.Equal(0, made.Code);
            var bytes = await File.ReadAllBytesAsync(clip);

            var files = new MemoryStore();
            var v = new Video { VideoId = Guid.NewGuid(), Title = "Test", Brand = "nexeagle", Lang = "hi", SourceName = "clip.mp4", SourceBytes = bytes.Length, Status = "uploaded" };
            for (var i = 0; i < VideoRules.Parts(bytes.Length); i++)
                files.Saved[VideoRules.PartKey(v.VideoId, i)] = bytes.Skip(i * VideoRules.PartBytes).Take(VideoRules.PartBytes).ToArray();
            var jobs = new VideoJobs(files, null, Path.Combine(dir, "work"), NullLogger.Instance, () => Now);

            await jobs.TranscribeAsync(v, () => Task.CompletedTask, CancellationToken.None);
            Assert.Equal("ready", v.Status);
            Assert.Equal(720, v.Width);
            Assert.Equal(1280, v.Height);
            Assert.InRange(v.Seconds, 5.9, 6.1);
            Assert.Contains("Speech to text is off", v.Error);

            v.PlanJson = VideoRules.Write(new VideoPlan
            {
                Keep = { new VideoCut { From = 0, To = 2 }, new VideoCut { From = 3, To = 5 } },
                Captions = new VideoCaptions { Lines = { new VideoLine { From = 0.2, To = 1.8, Text = "नमस्ते डॉक्टर" } } },
                Hook = new VideoHook { Text = "1HMS kya hai?" },
                Ending = new VideoEnding { Lines = { "Doctor Dekho: free for life" }, Seconds = 2 },
                Shapes = { "9x16", "16x9", "1x1" },
            });
            v.PlanVersion = 1;
            v.Status = "rendering";
            await jobs.RenderAsync(v, new List<VideoAsset>(), () => Task.CompletedTask, CancellationToken.None);
            Assert.Equal("review", v.Status);
            var versions = VideoRules.Versions(v.VersionsJson);
            Assert.Equal(new[] { "9x16", "16x9", "1x1" }, versions.Select(x => x.Shape));
            foreach (var x in versions)
            {
                Assert.True(files.Saved.ContainsKey(x.Key));
                Assert.True(files.Saved.ContainsKey(x.PosterKey!));
                var outFile = Path.Combine(dir, $"check-{x.Shape}.mp4");
                await File.WriteAllBytesAsync(outFile, files.Saved[x.Key]);
                var probe = await Media.ProbeAsync(outFile, CancellationToken.None);
                Assert.Equal(VideoRules.Size(x.Shape), (probe!.Width, probe.Height));
                Assert.InRange(probe.Seconds, 3.8, 4.3);
                Assert.True(probe.HasAudio);
                if (Environment.GetEnvironmentVariable("CMS_VIDEO_KEEP") is { Length: > 0 } keep) File.Copy(outFile, Path.Combine(keep, Path.GetFileName(outFile)), true);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
    }
}
