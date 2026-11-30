using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using ImageMagick;
using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Imports video (MP4/WebM, anything ffmpeg can decode) by extracting frames
/// with an external ffmpeg on PATH. ffmpeg is NOT bundled: if it is missing,
/// <see cref="ImportAsync"/> throws <see cref="NotSupportedException"/> with
/// install instructions.
/// </summary>
public sealed class VideoImporter : IVideoImporter
{
    private static readonly Regex FpsRegex = new(
        @"(\d+(?:\.\d+)?)\s*fps",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>True when an ffmpeg executable answers on PATH.</summary>
    public bool IsAvailable()
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = "ffmpeg",
                    Arguments = "-version",
                    UseShellExecute = false,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    CreateNoWindow = true,
                },
            };
            process.Start();
            if (!process.WaitForExit(5000))
            {
                try { process.Kill(entireProcessTree: true); } catch { /* ignore */ }
                return false;
            }
            return process.ExitCode == 0;
        }
        catch
        {
            return false;
        }
    }

    public async Task<AnimatedDocument> ImportAsync(string videoPath, int maxFrames, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);
        if (!File.Exists(videoPath))
            throw new FileNotFoundException("Video file not found.", videoPath);
        if (maxFrames <= 0)
            throw new ArgumentOutOfRangeException(nameof(maxFrames), "maxFrames must be positive.");
        if (!IsAvailable())
            throw new NotSupportedException(
                "ffmpeg was not found on PATH. Install ffmpeg (https://ffmpeg.org/download.html) " +
                "and make sure it is on PATH to import video files. FrameFlow does not bundle ffmpeg.");

        return await Task.Run(() => ImportInternal(videoPath, maxFrames, ct), ct).ConfigureAwait(false);
    }

    private static AnimatedDocument ImportInternal(string videoPath, int maxFrames, CancellationToken ct)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "FrameFlow-Video-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var framePattern = Path.Combine(tempDir, "frame_%04d.png");
            var ffmpegOutput = RunFfmpeg(videoPath, maxFrames, framePattern, ct);

            // Per-frame delay from the video frame rate (fallback: 25 fps).
            double fps = ParseFps(ffmpegOutput) ?? 25.0;
            int delayMs = Math.Max(1, (int)Math.Round(1000.0 / fps));

            var frameFiles = Directory.GetFiles(tempDir, "frame_*.png")
                .OrderBy(f => f, StringComparer.Ordinal)
                .ToList();
            if (frameFiles.Count == 0)
                throw new InvalidDataException($"ffmpeg produced no frames from '{videoPath}'.");

            var doc = new AnimatedDocument
            {
                Format = AnimationFormat.Gif,
                LoopCount = 0, // infinite
            };

            foreach (var file in frameFiles)
            {
                ct.ThrowIfCancellationRequested();
                var image = new MagickImage(file);
                if (doc.Frames.Count == 0)
                {
                    doc.Width = image.Width;
                    doc.Height = image.Height;
                }
                doc.AddFrame(new AnimatedFrame(image, delayMs));
            }

            return doc;
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch { /* best-effort cleanup */ }
        }
    }

    private static string RunFfmpeg(string videoPath, int maxFrames, string framePattern, CancellationToken ct)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        startInfo.ArgumentList.Add("-i");
        startInfo.ArgumentList.Add(videoPath);
        startInfo.ArgumentList.Add("-frames:v");
        startInfo.ArgumentList.Add(maxFrames.ToString(CultureInfo.InvariantCulture));
        startInfo.ArgumentList.Add("-y");
        startInfo.ArgumentList.Add(framePattern);

        using var process = new Process { StartInfo = startInfo };
        process.Start();
        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var killRegistration = ct.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* ignore */ }
        });
        process.WaitForExit();
        var stderr = stderrTask.GetAwaiter().GetResult();
        _ = stdoutTask.GetAwaiter().GetResult();
        ct.ThrowIfCancellationRequested();

        if (process.ExitCode != 0)
            throw new InvalidOperationException(
                $"ffmpeg failed with exit code {process.ExitCode}: {Tail(stderr, 1000)}");

        return stderr;
    }

    private static double? ParseFps(string ffmpegOutput)
    {
        var match = FpsRegex.Match(ffmpegOutput);
        if (match.Success
            && double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps)
            && fps > 0)
            return fps;
        return null;
    }

    private static string Tail(string text, int maxLength)
    {
        if (text.Length <= maxLength)
            return text;
        return "..." + text[^maxLength..];
    }
}
