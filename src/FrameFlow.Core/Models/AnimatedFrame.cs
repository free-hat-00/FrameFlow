using ImageMagick;

namespace FrameFlow.Core.Models;

/// <summary>
/// A single frame of an animation. The frame owns its <see cref="MagickImage"/>.
/// </summary>
public sealed class AnimatedFrame : IDisposable
{
    public MagickImage Image { get; set; }

    public int DelayMilliseconds { get; set; }

    public AnimatedFrame(MagickImage image, int delayMs)
    {
        Image = image ?? throw new ArgumentNullException(nameof(image));
        DelayMilliseconds = delayMs;
    }

    /// <summary>Deep-copies the frame, including its image.</summary>
    public AnimatedFrame Clone() => new((MagickImage)Image.Clone(), DelayMilliseconds);

    public void Dispose() => Image.Dispose();
}
