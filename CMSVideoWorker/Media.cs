using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CMSVideoWorker;

public sealed class WorkerOptions
{
    public string WorkDir { get; set; } = Path.Combine(Path.GetTempPath(), "cms-video");
}

public sealed record Probe(double Seconds, int Width, int Height, int Rotation, bool HasAudio);

/// <summary>Running ffmpeg and ffprobe.</summary>
public static class Media
{
    public static async Task<(int Code, string Out, string Err)> RunAsync(string exe, IEnumerable<string> args, TimeSpan timeout, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var proc = new Process { StartInfo = psi };
        proc.Start();
        var errTask = proc.StandardError.ReadToEndAsync(ct);
        var outTask = proc.StandardOutput.ReadToEndAsync(ct);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(timeout);
        try { await proc.WaitForExitAsync(cts.Token); }
        catch (OperationCanceledException)
        {
            try { proc.Kill(entireProcessTree: true); } catch (InvalidOperationException) { /* already gone */ }
            if (ct.IsCancellationRequested) throw;
            return (-1, "", "It took too long and was stopped.");
        }
        return (proc.ExitCode, await outTask, await errTask);
    }

    /// <summary>Length, picture size the right way up, how the phone held it and whether there is sound.</summary>
    public static async Task<Probe?> ProbeAsync(string path, CancellationToken ct)
    {
        var (code, json, _) = await RunAsync("ffprobe", new[] { "-v", "error", "-print_format", "json", "-show_format", "-show_streams", path }, TimeSpan.FromMinutes(2), ct);
        if (code != 0) return null;
        JsonNode? root;
        try { root = JsonNode.Parse(json); } catch (JsonException) { return null; }
        var streams = root?["streams"] as JsonArray;
        var video = streams?.FirstOrDefault(s => s?["codec_type"]?.GetValue<string>() == "video");
        if (video == null) return null;
        var hasAudio = streams!.Any(s => s?["codec_type"]?.GetValue<string>() == "audio");
        var seconds = double.TryParse(root?["format"]?["duration"]?.GetValue<string>(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : 0;
        var w = video["width"]?.GetValue<int>() ?? 0;
        var h = video["height"]?.GetValue<int>() ?? 0;
        var rot = 0;
        if (video["tags"]?["rotate"]?.GetValue<string>() is { } r && int.TryParse(r, out var ri)) rot = ri;
        if (video["side_data_list"] is JsonArray sd)
            foreach (var x in sd)
                if (x?["rotation"] is JsonValue rv && rv.TryGetValue<double>(out var rd)) rot = (int)rd;
        rot = ((rot % 360) + 360) % 360;
        if (rot is 90 or 270) (w, h) = (h, w);
        return new Probe(seconds, w, h, rot, hasAudio);
    }

    /// <summary>"ffmpeg 6.1.1" or "ffmpeg missing", for the heartbeat.</summary>
    public static async Task<string> VersionAsync(CancellationToken ct)
    {
        try
        {
            var (code, o, _) = await RunAsync("ffmpeg", new[] { "-hide_banner", "-version" }, TimeSpan.FromSeconds(20), ct);
            if (code != 0) return "ffmpeg not working";
            var first = o.Split('\n').FirstOrDefault() ?? "";
            var parts = first.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return parts.Length >= 3 ? $"ffmpeg {parts[2].Split('-')[0]}" : "ffmpeg";
        }
        catch (System.ComponentModel.Win32Exception) { return "ffmpeg missing"; }
    }
}
