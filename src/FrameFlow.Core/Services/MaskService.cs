using System.Globalization;
using ImageMagick;

namespace FrameFlow.Core.Services;

/// <summary>
/// Mask operations (grayscale masks; white = selected/kept, black = masked
/// out), all implemented with Magick.NET. Used by the App for smart cutout
/// and manual masking; no AWS involved.
/// </summary>
public sealed class MaskService
{
    /// <summary>Softens mask edges by blurring with the given radius.</summary>
    public MagickImage Feather(MagickImage mask, double radius)
    {
        ArgumentNullException.ThrowIfNull(mask);
        var result = (MagickImage)mask.Clone();
        if (radius > 0)
            result.Blur(radius, radius);
        return result;
    }

    /// <summary>
    /// Grows the mask by <paramref name="pixels"/> (positive) or shrinks it
    /// (negative) using a disk-shaped morphological operation. Zero returns
    /// an unchanged copy.
    /// </summary>
    public MagickImage ExpandContract(MagickImage mask, int pixels)
    {
        ArgumentNullException.ThrowIfNull(mask);
        var result = (MagickImage)mask.Clone();
        if (pixels > 0)
            result.Morphology(MorphologyMethod.Dilate, "Disk:" + pixels.ToString(CultureInfo.InvariantCulture));
        else if (pixels < 0)
            result.Morphology(MorphologyMethod.Erode, "Disk:" + (-pixels).ToString(CultureInfo.InvariantCulture));
        return result;
    }

    /// <summary>Inverts the mask (white becomes black and vice versa).</summary>
    public MagickImage Invert(MagickImage mask)
    {
        ArgumentNullException.ThrowIfNull(mask);
        var result = (MagickImage)mask.Clone();
        result.Negate();
        return result;
    }

    /// <summary>
    /// Flood-fill selection: returns a grayscale mask where the contiguous
    /// region around (<paramref name="x"/>, <paramref name="y"/>) whose
    /// colors are within <paramref name="tolerance"/> (0-100, percent) of
    /// the seed pixel is white and everything else is black.
    /// </summary>
    public MagickImage MagicWand(MagickImage image, int x, int y, double tolerance)
    {
        ArgumentNullException.ThrowIfNull(image);
        if (x < 0 || x >= image.Width || y < 0 || y >= image.Height)
            throw new ArgumentOutOfRangeException(nameof(x), "Seed point is outside the image.");

        using var filled = (MagickImage)image.Clone();
        filled.ColorFuzz = new Percentage(Math.Clamp(tolerance, 0, 100));
        filled.FloodFill(MagickColors.White, x, y);
        filled.Alpha(AlphaOption.Deactivate);

        using var reference = (MagickImage)image.Clone();
        reference.Alpha(AlphaOption.Deactivate);

        // Pixels the flood fill changed are exactly the selected region.
        var diff = (MagickImage)filled.Clone();
        diff.Composite(reference, CompositeOperator.Difference);
        diff.Grayscale(PixelIntensityMethod.Average);
        // Any non-zero difference -> white; unchanged pixels stay black.
        diff.WhiteThreshold(new Percentage(0));
        diff.Alpha(AlphaOption.Deactivate);
        return diff;
    }

    /// <summary>
    /// Applies a grayscale mask as the image's alpha channel (white =
    /// opaque, black = transparent). The mask is resized to the image if
    /// needed. Returns a new image; inputs are not modified.
    /// </summary>
    public MagickImage ApplyMask(MagickImage image, MagickImage mask)
    {
        ArgumentNullException.ThrowIfNull(image);
        ArgumentNullException.ThrowIfNull(mask);

        var result = (MagickImage)image.Clone();
        using var maskCopy = (MagickImage)mask.Clone();
        if (maskCopy.Width != result.Width || maskCopy.Height != result.Height)
            maskCopy.Resize(new MagickGeometry(result.Width, result.Height) { IgnoreAspectRatio = true });
        maskCopy.Grayscale(PixelIntensityMethod.Average);
        maskCopy.Alpha(AlphaOption.Deactivate);

        // CopyAlpha would copy the mask's *alpha* channel (opaque for a plain
        // grayscale mask), not its gray value, so set the alpha channel
        // pixel-by-pixel from the mask's gray channel instead: white = opaque,
        // black = transparent.
        result.Alpha(AlphaOption.Set);
        using var resultPixels = result.GetPixels();
        using var maskPixels = maskCopy.GetPixels();
        for (var y = 0; y < result.Height; y++)
        {
            for (var x = 0; x < result.Width; x++)
            {
                var gray = maskPixels.GetPixel(x, y).GetChannel(0);
                resultPixels.GetPixel(x, y).SetChannel(3, gray);
            }
        }
        return result;
    }
}
