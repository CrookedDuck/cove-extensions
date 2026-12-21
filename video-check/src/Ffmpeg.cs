using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace VideoCheck;

public sealed record RunResult(int ExitCode, string Output, string Errors, bool TimedOut);

/// <summary>Runs ffmpeg and ffprobe.</summary>
public sealed class Ffmpeg(string ffmpeg, string ffprobe)
{
    public string FfmpegPath { get; } = ffmpeg;

    /// <summary>The configured paths, else ffprobe next to the configured ffmpeg, else whatever is on PATH.</summary>
    public static Ffmpeg Locate(string? ffmpegPath, string? ffprobePath)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var ffmpeg = File.Exists(ffmpegPath) ? ffmpegPath! : OnPath("ffmpeg" + exe) ?? "ffmpeg";
        var sibling = File.Exists(ffmpegPath) ? Path.Combine(Path.GetDirectoryName(ffmpegPath!) ?? "", "ffprobe" + exe) : null;
        var ffprobe = File.Exists(ffprobePath) ? ffprobePath! : File.Exists(sibling) ? sibling! : OnPath("ffprobe" + exe) ?? "ffprobe";
        return new Ffmpeg(ffmpeg, ffprobe);
    }

    private static string? OnPath(string name)
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try
            {
                var candidate = Path.Combine(directory, name);
                if (File.Exists(candidate))
                    return candidate;
            }
            catch (ArgumentException) { }
        }
        return null;
    }

    public async Task<Probe> ProbeAsync(string path, CancellationToken ct)
    {
        var result = await RunAsync(ffprobe, ["-v", "error", "-print_format", "json", "-show_format", "-show_streams", path], TimeSpan.FromMinutes(2), null, ct);
        if (result.ExitCode != 0 || string.IsNullOrWhiteSpace(result.Output))
            throw new InvalidDataException(FirstLine(result.Errors) ?? "ffprobe could not read the file.");
        return Probe.Parse(result.Output);
    }

    /// <summary>Decodes part of the file (or all of it) and reports what went wrong.</summary>
    public async Task<(int Frames, double Reached, int ErrorLines, string? FirstError, int ExitCode)> DecodeAsync(
        string path, double? start, double? length, bool audioToo, Action<double>? reached, CancellationToken ct)
    {
        var args = new List<string> { "-hide_banner", "-nostdin", "-v", "error", "-nostats", "-progress", "pipe:1" };
        if (start is > 0)
            args.AddRange(["-ss", start.Value.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-i", path]);
        if (length is > 0)
            args.AddRange(["-t", length.Value.ToString("0.###", CultureInfo.InvariantCulture)]);
        args.AddRange(["-map", "0:v:0"]);
        if (audioToo)
            args.AddRange(["-map", "0:a?"]);
        args.AddRange(["-f", "null", "-"]);

        var frames = 0;
        double seconds = 0;
        var result = await RunAsync(FfmpegPath, args, TimeSpan.FromHours(6), line =>
        {
            if (line.StartsWith("frame=", StringComparison.Ordinal) && int.TryParse(line[6..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var f))
                frames = f;
            else if (ProgressSeconds(line) is { } s)
            {
                seconds = s;
                reached?.Invoke(s);
            }
        }, ct);
        var lines = result.Errors.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return (frames, seconds, lines.Length, Clean(lines.FirstOrDefault()), result.TimedOut ? -1 : result.ExitCode);
    }

    /// <summary>The time a <c>-progress</c> line reports, in seconds.</summary>
    public static double? ProgressSeconds(string line)
    {
        if (line.StartsWith("out_time_us=", StringComparison.Ordinal) || line.StartsWith("out_time_ms=", StringComparison.Ordinal))
            return long.TryParse(line[12..], NumberStyles.Integer, CultureInfo.InvariantCulture, out var us) && us >= 0 ? us / 1_000_000d : null;
        return null;
    }

    public async Task<RunResult> RunAsync(string exe, IReadOnlyList<string> args, TimeSpan timeout, Action<string>? onLine, CancellationToken ct)
    {
        var info = new ProcessStartInfo(exe)
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };
        foreach (var arg in args)
            info.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = info };
        var output = new StringBuilder();
        var errors = new StringBuilder();
        process.OutputDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (output) output.AppendLine(e.Data);
            onLine?.Invoke(e.Data);
        };
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is null) return;
            lock (errors)
                if (errors.Length < 64_000) errors.AppendLine(e.Data);
        };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"Could not start {Path.GetFileName(exe)}: {ex.Message}. Set the FFmpeg path in Cove's settings.", ex);
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(timeout);
        var timedOut = false;
        try
        {
            await process.WaitForExitAsync(limit.Token);
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            await process.WaitForExitAsync(CancellationToken.None);
            if (ct.IsCancellationRequested)
                throw;
            timedOut = true;
        }
        // Let the last redirected lines arrive.
        process.WaitForExit();
        lock (output) lock (errors)
            return new RunResult(timedOut ? -1 : process.ExitCode, output.ToString(), errors.ToString(), timedOut);
    }

    public static string? FirstLine(string text)
        => Clean(text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault());

    /// <summary>Drops the "[matroska,webm @ 0x55d…]" prefix ffmpeg puts before its messages.</summary>
    public static string? Clean(string? line)
        => line is null ? null : System.Text.RegularExpressions.Regex.Replace(line, @"^(\[[^\]]*@ 0x[0-9a-f]+\]\s*)+", "").Trim();
}
