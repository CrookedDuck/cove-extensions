using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;

namespace MusicFinder;

/// <summary>Reads pieces of a video's sound with ffmpeg.</summary>
public static class Sound
{
    /// <summary>The configured path, else whatever is on PATH.</summary>
    public static string Locate(string? configured) => File.Exists(configured) ? configured! : "ffmpeg";

    /// <summary>16 kHz mono samples from <paramref name="start"/>. Empty when the file has no sound there.</summary>
    public static async Task<short[]> ReadAsync(string ffmpeg, string path, double start, double seconds, CancellationToken ct)
    {
        var info = new ProcessStartInfo(ffmpeg) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in (string[])["-hide_banner", "-nostdin", "-v", "error",
                     "-ss", start.ToString("0.###", CultureInfo.InvariantCulture), "-t", seconds.ToString("0.###", CultureInfo.InvariantCulture),
                     "-i", path, "-map", "0:a:0?", "-vn", "-ac", "1", "-ar", Signature.SampleRate.ToString(CultureInfo.InvariantCulture), "-f", "s16le", "pipe:1"])
            info.ArgumentList.Add(arg);

        using var process = new Process { StartInfo = info };
        try
        {
            process.Start();
        }
        catch (System.ComponentModel.Win32Exception ex)
        {
            throw new InvalidOperationException($"Could not start ffmpeg: {ex.Message}. Set the FFmpeg path in Cove's settings.", ex);
        }
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromMinutes(2));
        try
        {
            using var output = new MemoryStream();
            var errors = process.StandardError.ReadToEndAsync(limit.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(output, limit.Token);
            await process.WaitForExitAsync(limit.Token);
            var bytes = output.ToArray();
            // With no sound stream ffmpeg has nothing to write and stops with an error.
            if (bytes.Length == 0 && process.ExitCode != 0 && !(await errors).Contains("does not contain any stream", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("ffmpeg could not read the sound: " + ((await errors).Split('\n').FirstOrDefault()?.Trim() ?? "unknown error"));
            return MemoryMarshal.Cast<byte, short>(bytes.AsSpan(0, bytes.Length & ~1)).ToArray();
        }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested)
                throw;
            throw new InvalidDataException("ffmpeg took too long to read the sound.");
        }
    }
}
