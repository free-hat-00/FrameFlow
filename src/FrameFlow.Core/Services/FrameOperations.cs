using ImageMagick;
using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Crop / resize / rotate / flip / delay edits, applied to a single frame
/// or to every frame of a document.
/// </summary>
public sealed class FrameOperations : IFrameOperations
{
    public void Crop(AnimatedDocument doc, MagickGeometry geo, bool allFrames, int frameIndex)
    {
        foreach (var frame in Targets(doc, allFrames, frameIndex))
        {
            frame.Image.Crop(ClampGeometry(geo, frame.Image.Width, frame.Image.Height));
            frame.Image.RePage();
        }
        SyncSize(doc);
    }

    public void Resize(AnimatedDocument doc, int w, int h, bool allFrames, int frameIndex)
    {
        if (w <= 0)
            throw new ArgumentOutOfRangeException(nameof(w), "Width must be positive.");
        if (h <= 0)
            throw new ArgumentOutOfRangeException(nameof(h), "Height must be positive.");

        foreach (var frame in Targets(doc, allFrames, frameIndex))
            frame.Image.Resize(new MagickGeometry(w, h) { IgnoreAspectRatio = true });
        SyncSize(doc);
    }

    public void Rotate(AnimatedDocument doc, int degrees, bool allFrames, int frameIndex)
    {
        int normalized = ((degrees % 360) + 360) % 360;
        if (normalized is not (90 or 180 or 270))
            throw new ArgumentException("Only 90, 180, and 270 degree rotations are supported.", nameof(degrees));

        foreach (var frame in Targets(doc, allFrames, frameIndex))
            frame.Image.Rotate(normalized);
        SyncSize(doc);
    }

    public void FlipHorizontal(AnimatedDocument doc, bool allFrames, int frameIndex)
    {
        foreach (var frame in Targets(doc, allFrames, frameIndex))
            frame.Image.Flop();
    }

    public void FlipVertical(AnimatedDocument doc, bool allFrames, int frameIndex)
    {
        foreach (var frame in Targets(doc, allFrames, frameIndex))
            frame.Image.Flip();
    }

    public void SetDelay(AnimatedDocument doc, int frameIndex, int delayMs)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (frameIndex < 0 || frameIndex >= doc.Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        doc.Frames[frameIndex].DelayMilliseconds = Math.Max(0, delayMs);
    }

    private static IEnumerable<AnimatedFrame> Targets(AnimatedDocument doc, bool allFrames, int frameIndex)
    {
        ArgumentNullException.ThrowIfNull(doc);
        if (doc.Frames.Count == 0)
            throw new InvalidOperationException("Document has no frames.");
        if (allFrames)
            return doc.Frames;
        if (frameIndex < 0 || frameIndex >= doc.Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(frameIndex));
        return new[] { doc.Frames[frameIndex] };
    }

    private static void SyncSize(AnimatedDocument doc)
    {
        if (doc.Frames.Count > 0)
        {
            doc.Width = doc.Frames[0].Image.Width;
            doc.Height = doc.Frames[0].Image.Height;
        }
    }

    private static MagickGeometry ClampGeometry(MagickGeometry geo, int width, int height)
    {
        int x = Math.Clamp(geo.X, 0, Math.Max(0, width - 1));
        int y = Math.Clamp(geo.Y, 0, Math.Max(0, height - 1));
        int w = Math.Clamp(geo.Width, 1, width - x);
        int h = Math.Clamp(geo.Height, 1, height - y);
        return new MagickGeometry(x, y, w, h);
    }
}
