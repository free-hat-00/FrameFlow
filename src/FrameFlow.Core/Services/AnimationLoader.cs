using ImageMagick;
using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Loads GIF, APNG and WebP animations via Magick.NET
/// <see cref="MagickImageCollection"/>, preserving per-frame delay, alpha
/// and loop count (0 = infinite).
/// </summary>
public sealed class AnimationLoader : IAnimationLoader
{
    /// <summary>By extension only: .gif, .png, .apng, .webp.</summary>
    public bool CanLoad(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return false;
        return FormatDetection.FromExtension(Path.GetExtension(path)) != AnimationFormat.Unknown;
    }

    public async Task<AnimatedDocument> LoadAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("Animation file not found.", path);

        var format = FormatDetection.Detect(path);
        if (format == AnimationFormat.Unknown)
            throw new NotSupportedException(
                $"Unsupported animation format: '{path}'. Supported formats are GIF, APNG and WebP.");

        return await Task.Run(() => LoadInternal(path, format), ct).ConfigureAwait(false);
    }

    private static AnimatedDocument LoadInternal(string path, AnimationFormat format)
    {
        using var collection = new MagickImageCollection();
        // APNG must be read with the explicit "apng:" prefix, otherwise
        // ImageMagick assumes a static PNG and only reads the first frame.
        if (format == AnimationFormat.Apng)
            collection.Read("apng:" + path);
        else
            collection.Read(path);

        if (collection.Count == 0)
            throw new InvalidDataException($"No frames found in '{path}'.");

        // AnimationDelay is in ticks; ticks-per-second is 100 for GIF/APNG
        // and 1000 for WebP — both live on the first frame, not the collection.
        int ticksPerSecond = collection[0].AnimationTicksPerSecond > 0
            ? collection[0].AnimationTicksPerSecond
            : 100;

        var doc = new AnimatedDocument
        {
            Format = format,
            LoopCount = collection[0].AnimationIterations, // 0 = infinite
            FilePath = path,
            Width = collection[0].Width,
            Height = collection[0].Height,
        };

        foreach (var image in collection)
        {
            int delayMs = (int)Math.Round(image.AnimationDelay * 1000.0 / ticksPerSecond);
            doc.AddFrame(new AnimatedFrame((MagickImage)image.Clone(), Math.Max(0, delayMs)));
        }

        var info = new FileInfo(path);
        doc.Metadata = new FrameMetadata(
            doc.Width,
            doc.Height,
            doc.Frames.Count,
            info.Length,
            FormatDisplayName(format),
            $"{collection[0].Depth}-bit",
            doc.LoopCount);

        return doc;
    }

    private static string FormatDisplayName(AnimationFormat format) => format switch
    {
        AnimationFormat.Gif => "GIF",
        AnimationFormat.Apng => "APNG",
        AnimationFormat.WebP => "WebP",
        _ => "Unknown",
    };
}
