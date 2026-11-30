using ImageMagick;

namespace FrameFlow.Core.Services;

/// <summary>Palette reduction (quantize + dither) and color counting.</summary>
public sealed class PaletteOptimizer : IPaletteOptimizer
{
    /// <summary>
    /// Returns a quantized copy of <paramref name="image"/> (the input is
    /// not modified). <paramref name="colors"/> must be 2-256.
    /// </summary>
    public MagickImage Quantize(MagickImage image, int colors, string dither)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (colors < 2 || colors > 256)
            throw new ArgumentOutOfRangeException(nameof(colors), "Palette size must be between 2 and 256.");

        var result = (MagickImage)image.Clone();
        result.Quantize(new QuantizeSettings
        {
            Colors = colors,
            DitherMethod = ParseDither(dither),
        });
        return result;
    }

    public int CountColors(MagickImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        return image.Histogram().Count;
    }

    /// <summary>
    /// Parses a dither name ("FloydSteinberg", "Riemersma", "None"/"No").
    /// Unknown or empty values fall back to Floyd-Steinberg.
    /// </summary>
    internal static DitherMethod ParseDither(string? dither)
    {
        if (string.IsNullOrWhiteSpace(dither))
            return DitherMethod.FloydSteinberg;

        var normalized = dither.Trim();
        if (normalized.Equals("None", StringComparison.OrdinalIgnoreCase)
            || normalized.Equals("No", StringComparison.OrdinalIgnoreCase))
            return DitherMethod.No;

        if (Enum.TryParse<DitherMethod>(normalized, ignoreCase: true, out var method)
            && method != DitherMethod.Undefined)
            return method;

        return DitherMethod.FloydSteinberg;
    }
}
