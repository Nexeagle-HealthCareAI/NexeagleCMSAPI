using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using CMSAPI.Application.Models;

namespace CMSAPI.Application.Services;

/// <summary>
/// Marketing → Videos (script 62): the rules the API and the video worker share. Reading Whisper's answer, tidying a
/// cut plan, making captions from the spoken words, writing every word on screen as an ASS subtitle file, and the
/// ffmpeg arguments for one shape. Ported from NexMarket's Brand Studio videos, which was tested on real clips with
/// Hindi captions in Noto Sans Devanagari.
/// </summary>
public static class VideoRules
{
    public const int PartBytes = 4 * 1024 * 1024;
    public const long MaxBytes = 1_500L * 1024 * 1024;
    public const double MaxSeconds = 20 * 60;
    public static readonly string[] VideoExt = { ".mp4", ".mov", ".m4v", ".3gp", ".mkv", ".webm" };
    public static readonly string[] AllShapes = { "9x16", "16x9", "1x1" };
    public static readonly string[] Langs = { "hi", "hinglish", "en" };
    public static readonly string[] Brands = { "nexeagle", "doctordekho" };
    public static readonly string[] Statuses = { "uploading", "uploaded", "transcribing", "ready", "rendering", "review", "approved", "failed" };

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    // ───────────────────────────── Storage keys ─────────────────────────────

    /// <summary>One uploaded part of a recording (0-based), in the Docs store.</summary>
    public static string PartKey(Guid videoId, int index) => $"videos/source/{videoId:N}/part-{index:00000}";

    /// <summary>A finished version, where Social → Compose can post it from.</summary>
    public static string RenderKey(Guid videoId, int n, string shape, string ext, DateTime now) => $"social/media/videos/{now:yyyy/MM}/{videoId:N}-v{n}-{shape}{ext}";

    public static string AssetKey(string kind, Guid assetId, string ext) => $"videos/assets/{kind}/{assetId:N}{ext}";

    public static int Parts(long bytes) => (int)((bytes + PartBytes - 1) / PartBytes);

    // ───────────────────────────── Shapes ─────────────────────────────

    public static (int W, int H) Size(string shape) => shape switch
    {
        "16x9" => (1920, 1080),
        "1x1" => (1080, 1080),
        _ => (1080, 1920),
    };

    public static string ShapeLabel(string shape) => shape switch
    {
        "16x9" => "Wide (YouTube)",
        "1x1" => "Square (feed)",
        _ => "Upright (Reels, Shorts, Status)",
    };

    // ───────────────────────────── JSON fields ─────────────────────────────

    public static List<VideoVersion> Versions(string? json) => Read<List<VideoVersion>>(json) ?? new();
    public static List<VideoFeedback> Feedback(string? json) => Read<List<VideoFeedback>>(json) ?? new();
    public static VideoPlan? Plan(string? json) => Read<VideoPlan>(json);
    public static VideoTexts Texts(string? json) => Read<VideoTexts>(json) ?? new();
    public static string Write<T>(T value) => JsonSerializer.Serialize(value, Json);

    private static T? Read<T>(string? json) where T : class
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try { return JsonSerializer.Deserialize<T>(json, Json); } catch (JsonException) { return null; }
    }

    // ───────────────────────────── Whisper's answer ─────────────────────────────

    /// <summary>The spoken words with their times; the sentences split evenly when Whisper gave no words.</summary>
    public static List<SpokenWord> Words(string? transcriptJson)
    {
        var list = new List<SpokenWord>();
        if (string.IsNullOrWhiteSpace(transcriptJson)) return list;
        JsonNode? root;
        try { root = JsonNode.Parse(transcriptJson); } catch (JsonException) { return list; }
        if (root?["words"] is JsonArray words && words.Count > 0)
        {
            foreach (var w in words)
            {
                var t = Text(w?["word"]);
                if (t.Length == 0) continue;
                list.Add(new SpokenWord(t, D(w!["start"]), D(w!["end"])));
            }
            return list;
        }
        if (root?["segments"] is JsonArray segs)
            foreach (var s in segs)
            {
                var parts = Text(s?["text"]).Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                double a = D(s!["start"]), b = D(s!["end"]), step = (b - a) / parts.Length;
                for (var i = 0; i < parts.Length; i++) list.Add(new SpokenWord(parts[i], a + i * step, a + (i + 1) * step));
            }
        return list;
    }

    private static string Text(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s.Trim() : string.Empty;
    private static double D(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : 0;

    /// <summary>The sentences with their times, for reading the clip and choosing cuts.</summary>
    public static List<VideoLine> Sentences(string? transcriptJson)
    {
        var list = new List<VideoLine>();
        if (string.IsNullOrWhiteSpace(transcriptJson)) return list;
        try
        {
            if (JsonNode.Parse(transcriptJson)?["segments"] is JsonArray segs)
                foreach (var s in segs)
                {
                    var text = Text(s?["text"]);
                    if (text.Length > 0) list.Add(new VideoLine { From = Math.Round(D(s!["start"]), 2), To = Math.Round(D(s!["end"]), 2), Text = text });
                }
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>Everything that will be heard or read, for the content checks.</summary>
    public static string AllText(VideoPlan? p, string? transcriptJson, VideoTexts texts)
    {
        var sb = new StringBuilder();
        if (p != null)
        {
            foreach (var w in Words(transcriptJson).Where(w => p.Keep.Count == 0 || p.Keep.Any(k => w.From >= k.From - 0.05 && w.To <= k.To + 0.05))) sb.Append(w.Text).Append(' ');
            foreach (var l in p.Captions.Lines) sb.Append('\n').Append(l.Text);
            if (p.Hook != null) sb.Append('\n').Append(p.Hook.Text);
            if (p.NameStrip != null) sb.Append('\n').Append(p.NameStrip.Name).Append(' ').Append(p.NameStrip.Title);
            if (p.Ending != null) foreach (var l in p.Ending.Lines) sb.Append('\n').Append(l);
        }
        else foreach (var s in Sentences(transcriptJson)) sb.Append(s.Text).Append(' ');
        sb.Append('\n').Append(texts.YoutubeTitle).Append('\n').Append(texts.YoutubeDescription).Append('\n').Append(texts.Caption);
        return sb.ToString();
    }

    // ───────────────────────────── The plan ─────────────────────────────

    /// <summary>
    /// Checks and tidies a plan against the clip: parts inside the clip, at least 0.3 s each, in playing order; shapes
    /// known; numbers within sense. Returns what a person would need to fix, if anything.
    /// </summary>
    public static List<string> Tidy(VideoPlan p, double clipSeconds)
    {
        var problems = new List<string>();
        var keep = new List<VideoCut>();
        foreach (var c in p.Keep)
        {
            var a = Math.Max(0, Math.Round(c.From, 3));
            var b = Math.Min(clipSeconds > 0 ? clipSeconds : double.MaxValue, Math.Round(c.To, 3));
            if (b - a < 0.3) { problems.Add($"The part {c.From:0.0}–{c.To:0.0} s is too short or outside the clip."); continue; }
            keep.Add(new VideoCut { From = a, To = b });
        }
        if (p.Keep.Count == 0 && clipSeconds > 0) keep.Add(new VideoCut { From = 0, To = Math.Round(clipSeconds, 3) });
        p.Keep = keep;
        if (keep.Count == 0) problems.Add("Keep at least one part of the clip.");
        if (keep.Count > 60) problems.Add("Keep at most 60 parts.");
        if (keep.Sum(k => k.To - k.From) > 15 * 60) problems.Add("The finished video would be over 15 minutes.");

        p.Shapes = p.Shapes.Select(s => s.Trim().ToLowerInvariant().Replace(':', 'x')).Where(s => AllShapes.Contains(s)).Distinct().ToList();
        if (p.Shapes.Count == 0) p.Shapes = new() { "9x16" };
        p.Captions.MaxWords = Math.Clamp(p.Captions.MaxWords, 2, 7);
        if (p.Captions.Style is not ("bold" or "box" or "yellow")) p.Captions.Style = "bold";
        if (p.Captions.Position is not ("bottom" or "middle")) p.Captions.Position = "bottom";
        p.Captions.Lines = p.Captions.Lines.Where(l => l.To > l.From && !string.IsNullOrWhiteSpace(l.Text)).OrderBy(l => l.From).ToList();
        if (p.Hook != null)
        {
            p.Hook.Text = p.Hook.Text.Trim();
            p.Hook.Seconds = Math.Clamp(p.Hook.Seconds, 1, 8);
            if (p.Hook.Text.Length == 0) p.Hook = null;
            else if (p.Hook.Text.Length > 90) problems.Add("Keep the opening title under 90 letters.");
        }
        if (p.NameStrip != null)
        {
            p.NameStrip.Seconds = Math.Clamp(p.NameStrip.Seconds, 1, 10);
            p.NameStrip.At = Math.Max(0, p.NameStrip.At);
            if (p.NameStrip.Name.Trim().Length == 0) p.NameStrip = null;
        }
        if (p.Ending != null)
        {
            p.Ending.Lines = p.Ending.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).Take(4).ToList();
            p.Ending.Seconds = Math.Clamp(p.Ending.Seconds, 2, 8);
            if (p.Ending.Lines.Count == 0) p.Ending = null;
        }
        if (p.Music != null)
        {
            p.Music.Volume = Math.Clamp(p.Music.Volume, 0.02, 0.4);
            if (p.Music.AssetId == null) p.Music = null;
        }
        p.FocusX = Math.Clamp(p.FocusX, 0, 1);
        p.FocusY = Math.Clamp(p.FocusY, 0, 1);
        var fit = new Dictionary<string, string>();
        foreach (var (k, val) in p.Fit) if (AllShapes.Contains(k) && val is "fill" or "blur") fit[k] = val;
        p.Fit = fit;
        return problems;
    }

    /// <summary>Length of the finished video.</summary>
    public static double Length(VideoPlan p) => p.Keep.Sum(k => k.To - k.From);

    /// <summary>Moves a time on the raw clip to the finished video's clock; null when that moment is cut.</summary>
    public static double? ToFinished(VideoPlan p, double t)
    {
        double offset = 0;
        foreach (var k in p.Keep)
        {
            if (t >= k.From && t <= k.To) return offset + (t - k.From);
            offset += k.To - k.From;
        }
        return null;
    }

    /// <summary>
    /// The captions: those written by hand, or made from the kept spoken words a few at a time, breaking at pauses and
    /// at the end of a sentence.
    /// </summary>
    public static List<VideoLine> Captions(VideoPlan p, IReadOnlyList<SpokenWord> words)
    {
        if (!p.Captions.On) return new();
        if (p.Captions.Lines.Count > 0) return p.Captions.Lines;
        var placed = new List<(string Text, double From, double To)>();
        foreach (var w in words)
        {
            var mid = (w.From + w.To) / 2;
            var a = ToFinished(p, Math.Max(w.From, mid - 0.01));
            var b = ToFinished(p, Math.Min(w.To, mid + 0.01));
            if (a == null && b == null) continue;
            var from = ToFinished(p, w.From) ?? a ?? b!.Value;
            var to = ToFinished(p, w.To) ?? b ?? a!.Value;
            var text = w.Text;
            foreach (var (k, val) in p.Captions.Fix)
                if (string.Equals(text.Trim(',', '.', '?', '!', '।'), k, StringComparison.OrdinalIgnoreCase)) text = val;
            placed.Add((text, from, Math.Max(to, from + 0.08)));
        }
        var lines = new List<VideoLine>();
        var cur = new List<(string Text, double From, double To)>();
        void Flush()
        {
            if (cur.Count == 0) return;
            lines.Add(new VideoLine { From = cur[0].From, To = cur[^1].To + 0.12, Text = string.Join(' ', cur.Select(c => c.Text)) });
            cur.Clear();
        }
        foreach (var w in placed)
        {
            if (cur.Count > 0 && (w.From - cur[^1].To > 0.6 || cur.Count >= p.Captions.MaxWords)) Flush();
            cur.Add(w);
            if (w.Text.EndsWith('.') || w.Text.EndsWith('?') || w.Text.EndsWith('!') || w.Text.EndsWith('।')) Flush();
        }
        Flush();
        for (var i = 0; i + 1 < lines.Count; i++) if (lines[i].To > lines[i + 1].From) lines[i].To = lines[i + 1].From;
        return lines;
    }

    // ───────────────────────────── Subtitles (ASS) ─────────────────────────────

    private static string Ts(double s)
    {
        if (s < 0) s = 0;
        var cs = (long)Math.Round(s * 100);
        return $"{cs / 360000}:{cs / 6000 % 60:00}:{cs / 100 % 60:00}.{cs % 100:00}";
    }

    private static string Esc(string t) => t.Replace("\\", "/").Replace("{", "(").Replace("}", ")").Replace("\r", "").Replace("\n", "\\N");

    /// <summary>Noto Sans Devanagari has Latin letters too, so Hindi, Hinglish and English all read well in it.</summary>
    public static string Font(string lang) => lang == "en" ? "Noto Sans" : "Noto Sans Devanagari";

    /// <summary>The brand's colour for the title bands and the closing card, as ASS &amp;HAABBGGRR.</summary>
    public static string BrandColour(string brand) => brand == "doctordekho" ? "&H00766F0F" : "&H00E5464F";   // #0F6F76 teal, #4F46E5 indigo

    /// <summary>
    /// Every word on screen for one shape: captions, the opening title, the name strip, and the closing card (a band
    /// in the brand's colour with the lines on it).
    /// </summary>
    public static string Ass(VideoPlan p, IReadOnlyList<VideoLine> captions, string shape, string lang, string brand)
    {
        var (w, h) = Size(shape);
        var tall = h > w;
        var font = Font(lang);
        var colour = BrandColour(brand);
        var panel = "&H18" + colour[4..];
        var unit = Math.Min(w, h);
        int capSize = (int)(unit * (tall ? 0.088 : 0.062));
        int hookSize = (int)(unit * (tall ? 0.082 : 0.064));
        int nameSize = (int)(unit * (tall ? 0.058 : 0.05));
        int titleSize = (int)(unit * (tall ? 0.04 : 0.034));
        int endSize = (int)(unit * (tall ? 0.07 : 0.058));
        int side = (int)(w * 0.08);
        int capMargin = p.Captions.Position == "middle" ? (int)(h * 0.40) : (int)(h * (tall ? 0.20 : 0.09));
        var (capColour, capBorder, capOutline, capBack) = p.Captions.Style switch
        {
            "box" => ("&H00FFFFFF", 3, 14, "&H66000000"),
            "yellow" => ("&H0000E5FF", 1, (int)(unit * 0.006), "&H00000000"),
            _ => ("&H00FFFFFF", 1, (int)(unit * 0.006), "&H00000000"),
        };
        var sb = new StringBuilder();
        sb.AppendLine("[Script Info]");
        sb.AppendLine("ScriptType: v4.00+");
        sb.AppendLine($"PlayResX: {w}");
        sb.AppendLine($"PlayResY: {h}");
        sb.AppendLine("WrapStyle: 0");
        sb.AppendLine("ScaledBorderAndShadow: yes");
        sb.AppendLine();
        sb.AppendLine("[V4+ Styles]");
        sb.AppendLine("Format: Name, Fontname, Fontsize, PrimaryColour, SecondaryColour, OutlineColour, BackColour, Bold, Italic, Underline, StrikeOut, ScaleX, ScaleY, Spacing, Angle, BorderStyle, Outline, Shadow, Alignment, MarginL, MarginR, MarginV, Encoding");
        sb.AppendLine($"Style: Cap,{font},{capSize},{capColour},&H00FFFFFF,&H00000000,{capBack},-1,0,0,0,100,100,0,0,{capBorder},{capOutline},0,2,{side},{side},{capMargin},1");
        sb.AppendLine($"Style: Hook,{font},{hookSize},&H00FFFFFF,&H00FFFFFF,{colour},{colour},-1,0,0,0,100,100,0,0,3,{(int)(unit * 0.018)},0,8,{side},{side},{(int)(h * (tall ? 0.11 : 0.08))},1");
        sb.AppendLine($"Style: Name,{font},{nameSize},&H00FFFFFF,&H00FFFFFF,{colour},{colour},-1,0,0,0,100,100,0,0,3,{(int)(unit * 0.012)},0,1,{(int)(w * 0.06)},{side},{(int)(h * (tall ? 0.30 : 0.20))},1");
        sb.AppendLine($"Style: Title,{font},{titleSize},&H00222222,&H00FFFFFF,&H00FFFFFF,&H00FFFFFF,0,0,0,0,100,100,0,0,3,{(int)(unit * 0.010)},0,1,{(int)(w * 0.06)},{side},{(int)(h * (tall ? 0.30 : 0.20)) - (int)(nameSize * 1.25)},1");
        sb.AppendLine($"Style: Panel,{font},20,{panel},&H00FFFFFF,&H00000000,&H00000000,0,0,0,0,100,100,0,0,1,0,0,7,0,0,0,1");
        sb.AppendLine($"Style: End,{font},{endSize},&H00FFFFFF,&H00FFFFFF,&H00000000,&H00000000,-1,0,0,0,100,100,0,0,1,0,0,5,{side},{side},0,1");
        sb.AppendLine();
        sb.AppendLine("[Events]");
        sb.AppendLine("Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text");
        var len = Length(p);
        var endFrom = p.Ending != null ? Math.Max(0, len - p.Ending.Seconds) : len;
        foreach (var c in captions)
        {
            var to = Math.Min(c.To, endFrom);
            if (to <= c.From) continue;
            sb.AppendLine($"Dialogue: 1,{Ts(c.From)},{Ts(to)},Cap,,0,0,0,,{{\\fad(60,60)}}{Esc(c.Text)}");
        }
        if (p.Hook != null)
            sb.AppendLine($"Dialogue: 2,{Ts(0)},{Ts(Math.Min(p.Hook.Seconds, len))},Hook,,0,0,0,,{{\\fad(150,200)}}{Esc(p.Hook.Text)}");
        if (p.NameStrip != null && p.NameStrip.At < len)
        {
            var a = p.NameStrip.At;
            var b = Math.Min(len, a + p.NameStrip.Seconds);
            sb.AppendLine($"Dialogue: 2,{Ts(a)},{Ts(b)},Name,,0,0,0,,{{\\fad(200,250)}}{Esc(p.NameStrip.Name)}");
            if (p.NameStrip.Title.Trim().Length > 0)
                sb.AppendLine($"Dialogue: 2,{Ts(a)},{Ts(b)},Title,,0,0,0,,{{\\fad(200,250)}}{Esc(p.NameStrip.Title.Trim())}");
        }
        if (p.Ending != null)
        {
            sb.AppendLine($"Dialogue: 3,{Ts(endFrom)},{Ts(len + 0.1)},Panel,,0,0,0,,{{\\fad(300,0)\\p1}}m 0 0 l {w} 0 {w} {h} 0 {h}{{\\p0}}");
            sb.AppendLine($"Dialogue: 4,{Ts(endFrom)},{Ts(len + 0.1)},End,,0,0,0,,{{\\fad(400,0)}}{string.Join("\\N\\N", p.Ending.Lines.Select(Esc))}");
        }
        return sb.ToString();
    }

    // ───────────────────────────── ffmpeg ─────────────────────────────

    private static string F(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>The ffmpeg arguments that make one shape of the finished video.</summary>
    public static List<string> RenderArgs(VideoPlan p, string source, (int W, int H) srcSize, bool hasAudio, string shape, string assPath, string? logoPath, string? musicPath, string output)
    {
        var (w, h) = Size(shape);
        var args = new List<string> { "-y", "-hide_banner", "-loglevel", "error", "-i", source };
        var next = 1;
        int logoIn = -1, musicIn = -1;
        if (logoPath != null) { args.AddRange(new[] { "-i", logoPath }); logoIn = next++; }
        if (musicPath != null) { args.AddRange(new[] { "-stream_loop", "-1", "-i", musicPath }); musicIn = next++; }

        var f = new StringBuilder();
        var n = p.Keep.Count;
        for (var i = 0; i < n; i++)
        {
            var k = p.Keep[i];
            var dur = k.To - k.From;
            var fade = Math.Min(0.03, dur / 4);
            f.Append($"[0:v]trim=start={F(k.From)}:end={F(k.To)},setpts=PTS-STARTPTS,fps=30[v{i}];");
            // A clip with no sound gets silence, so every part has sound to join.
            if (hasAudio) f.Append($"[0:a]atrim=start={F(k.From)}:end={F(k.To)},asetpts=PTS-STARTPTS,afade=t=in:d={F(fade)},afade=t=out:st={F(dur - fade)}:d={F(fade)}[a{i}];");
            else f.Append($"anullsrc=r=48000:cl=mono,atrim=0:{F(dur)},asetpts=PTS-STARTPTS[a{i}];");
        }
        for (var i = 0; i < n; i++) f.Append($"[v{i}][a{i}]");
        f.Append($"concat=n={n}:v=1:a=1[vc][ac];");

        // Fit the picture into the shape: crop to fill, or the whole picture on a blurred copy of itself.
        var srcTall = srcSize.H > srcSize.W;
        var dstTall = h > w;
        var fit = p.Fit.TryGetValue(shape, out var chosen) ? chosen : srcTall == dstTall || (!srcTall && dstTall) ? "fill" : "blur";
        if (Math.Abs((double)srcSize.W / Math.Max(1, srcSize.H) - (double)w / h) < 0.03) fit = "fill";
        if (fit == "fill")
            f.Append($"[vc]scale={w}:{h}:force_original_aspect_ratio=increase,crop={w}:{h}:(iw-{w})*{F(p.FocusX)}:(ih-{h})*{F(p.FocusY)},setsar=1[vf];");
        else
        {
            f.Append("[vc]split=2[bg0][fg0];");
            f.Append($"[bg0]scale={w / 4}:{h / 4}:force_original_aspect_ratio=increase,crop={w / 4}:{h / 4},boxblur=12:2,scale={w}:{h},eq=brightness=-0.08[bg];");
            f.Append($"[fg0]scale={w}:{h}:force_original_aspect_ratio=decrease,setsar=1[fg];");
            f.Append("[bg][fg]overlay=(W-w)/2:(H-h)/2,setsar=1[vf];");
        }
        var assArg = assPath.Replace("\\", "/").Replace(":", "\\:").Replace("'", "\\'");
        f.Append($"[vf]ass='{assArg}'[vs];");
        if (logoIn >= 0)
        {
            var lw = (int)(Math.Min(w, h) * 0.16);
            f.Append($"[{logoIn}:v]scale={lw}:-1,format=rgba,colorchannelmixer=aa=0.9[lg];");
            f.Append($"[vs][lg]overlay=W-w-{(int)(w * 0.04)}:{(int)(h * 0.035)}:format=auto[vo];");
        }
        else f.Append("[vs]null[vo];");

        // Sound: clearer voice, steady loudness for phones, music low underneath and faded out at the end.
        var len = Length(p);
        var voice = p.CleanVoice && hasAudio ? "highpass=f=80,afftdn=nr=10:nf=-40," : "";
        f.Append(hasAudio ? $"[ac]{voice}loudnorm=I=-16:TP=-1.5:LRA=11,aresample=48000[vx];" : "[ac]aresample=48000[vx];");
        if (musicIn >= 0)
        {
            var vol = p.Music!.Volume;
            f.Append($"[{musicIn}:a]atrim=0:{F(len)},asetpts=PTS-STARTPTS,volume={F(vol)},afade=t=in:d=1,afade=t=out:st={F(Math.Max(0, len - 1.5))}:d=1.5,aresample=48000[mu];");
            f.Append("[vx][mu]amix=inputs=2:duration=first:dropout_transition=0:normalize=0[ao]");
        }
        else f.Append("[vx]anull[ao]");

        args.AddRange(new[] { "-filter_complex", f.ToString(), "-map", "[vo]", "-map", "[ao]",
            "-c:v", "libx264", "-preset", "veryfast", "-crf", "21", "-pix_fmt", "yuv420p", "-profile:v", "high",
            "-c:a", "aac", "-b:a", "160k", "-ar", "48000", "-movflags", "+faststart", "-t", F(len + 0.05), output });
        return args;
    }

    /// <summary>A file-safe short name from a title.</summary>
    public static string Slug(string? title)
    {
        var s = new string((title ?? "video").ToLowerInvariant().Select(c => char.IsAsciiLetterOrDigit(c) ? c : '-').ToArray());
        while (s.Contains("--")) s = s.Replace("--", "-");
        s = s.Trim('-');
        return s.Length == 0 ? "video" : s.Length > 40 ? s[..40].Trim('-') : s;
    }
}
