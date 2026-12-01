using ImageMagick;

namespace FrameFlow.Core.Services;

/// <summary>
/// Local, offline image enhancement (no AWS): sharpening and gentle noise
/// cleanup. Every method returns a NEW image; the input is never modified.
/// The caller owns and disposes the returned image.
/// No interface: follows the <see cref="MaskService"/> precedent — concrete
/// services are registered directly (App registers MaskService by class).
/// </summary>
public sealed class EnhanceService
{
    /// <summary>
    /// Returns a sharpened copy of <paramref name="image"/> using an unsharp
    /// mask (radius auto from sigma, full amount, small threshold so flat
    /// areas are not sharpened into noise). The input is not modified.
    /// </summary>
    public MagickImage Sharpen(MagickImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var result = (MagickImage)image.Clone();
        result.UnsharpMask(0, 1.5, 1.0, 0.05);
        return result;
    }

    /// <summary>
    /// Returns a lightly cleaned copy of <paramref name="image"/>: speckle
    /// (salt-and-pepper) reduction plus a mild enhance filter. Deliberately
    /// conservative — no blur is applied, so detail survives. The input is
    /// not modified.
    /// </summary>
    public MagickImage Clean(MagickImage image)
    {
        ArgumentNullException.ThrowIfNull(image);
        var result = (MagickImage)image.Clone();
        result.Despeckle();
        result.Enhance();
        return result;
    }
}
