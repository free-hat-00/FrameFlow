using ImageMagick;
using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Writes GIF, APNG and WebP animations. GIF is quantized to the requested
/// palette with dithering and gets 1-bit transparency via the matte color;
/// APNG and WebP preserve full alpha. Per-frame delay and loop count
/// (0 = infinite) are written for every format.
/// </summary>
public sealed class AnimationExporter : IAnimationExporter
{
    public async Task SaveAsync(AnimatedDocument doc, string path, AnimationFormat format, ExportOptions options, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(doc);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(options);
        if (doc.Frames.Count == 0)
            throw new InvalidOperationException("Cannot export a document with no frames.");
        if (format == AnimationFormat.Unknown)
            throw new ArgumentException("An export format must be specified.", nameof(format));

        var magickFormat = format switch
        {
            AnimationFormat.Gif => MagickFormat.Gif,
            AnimationFormat.Apng => MagickFormat.APng,
            AnimationFormat.WebP => MagickFormat.WebP,
            _ => throw new ArgumentException($"Unsupported export format: {format}.", nameof(format)),
        };

        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);

        await Task.Run(() => SaveInternal(doc, path, format, magickFormat, options), ct).ConfigureAwait(false);
    }

    private static void SaveInternal(AnimatedDocument doc, string path, AnimationFormat format, MagickFormat magickFormat, ExportOptions options)
    {
        using var collection = new MagickImageCollection();
        // Animation settings live on the first frame, not the collection.
        // AnimationDelay is in hundredths of a second (ticks per second = 100).

        foreach (var frame in doc.Frames)
        {
            var image = (MagickImage)frame.Image.Clone();
            try
            {
                image.AnimationTicksPerSecond = 100;
                if (collection.Count == 0)
                    image.AnimationIterations = doc.LoopCount; // 0 = infinite
                if (options.TargetWidth.HasValue || options.TargetHeight.HasValue)
                {
                    int width = options.TargetWidth ?? image.Width;
                    int height = options.TargetHeight ?? image.Height;
                    if (width <= 0 || height <= 0)
                        throw new ArgumentOutOfRangeException(nameof(options), "TargetWidth and TargetHeight must be positive.");
                    image.Resize(new MagickGeometry(width, height) { IgnoreAspectRatio = true });
                }

                // AnimationDelay is in hundredths of a second (ticks per second = 100).
                image.AnimationDelay = Math.Max(0, frame.DelayMilliseconds / 10);

                if (format == AnimationFormat.Gif)
                {
                    image = PrepareGifFrame(image, options);
                }
                else
                {
                    if (format == AnimationFormat.WebP)
                        image.Quality = QualityToWebPQuality(options.Quality);
                    if (!options.PreserveAlpha)
                    {
                        image.BackgroundColor = MagickColors.White;
                        image.Alpha(AlphaOption.Remove);
                    }
                }

                collection.Add(image);
            }
            catch
            {
                image.Dispose();
                throw;
            }
        }

        collection.Write(path, magickFormat);
    }

    /// <summary>
    /// GIF only supports 1-bit transparency, so semi-transparent pixels are
    /// blended onto the matte color and the alpha channel is reduced to a
    /// 50% threshold mask, then the frame is quantized to the palette with
    /// the requested dithering. The mask is re-applied after quantization so
    /// the transparent index survives regardless of how Quantize treats alpha.
    /// Returns the frame to write (may be a new image; the source is disposed
    /// in that case).
    /// </summary>
    private static MagickImage PrepareGifFrame(MagickImage source, ExportOptions options)
    {
        var matte = new MagickColor(options.GifMatteColor);
        MagickImage? alphaMask = null;
        MagickImage image = source;

        if (source.HasAlpha)
        {
            alphaMask = (MagickImage)source.Clone();
            alphaMask.Alpha(AlphaOption.Extract);
            alphaMask.Threshold(new Percentage(50));

            var flat = new MagickImage(matte, source.Width, source.Height);
            flat.Composite(source, CompositeOperator.Over);
            source.Dispose();
            image = flat;
        }

        image.BackgroundColor = matte;
        image.Quantize(new QuantizeSettings
        {
            Colors = Math.Clamp(options.GifPaletteSize, 2, 256),
            DitherMethod = PaletteOptimizer.ParseDither(options.GifDither),
        });

        if (alphaMask != null)
        {
            using (alphaMask)
            {
                image.Composite(alphaMask, CompositeOperator.CopyAlpha);
            }
        }

        return image;
    }

    private static int QualityToWebPQuality(ExportQuality quality) => quality switch
    {
        ExportQuality.Low => 50,
        ExportQuality.High => 90,
        _ => 75,
    };
}
