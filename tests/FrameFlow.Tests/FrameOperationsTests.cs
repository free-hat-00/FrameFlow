using FrameFlow.Core.Models;
using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="FrameOperations"/>: rotate, flip, resize, crop and
/// per-frame delay — applied to all frames vs. a single frame.
/// </summary>
public class FrameOperationsTests
{
    private readonly FrameOperations _ops = new();

    [Fact]
    public void Resize_AllFrames_ResizesEveryFrame_AndUpdatesDocumentSize()
    {
        var doc = TwoFrameDocument(32, 32);

        _ops.Resize(doc, 16, 16, allFrames: true, frameIndex: 0);

        Assert.Equal(16, doc.Frames[0].Image.Width);
        Assert.Equal(16, doc.Frames[0].Image.Height);
        Assert.Equal(16, doc.Frames[1].Image.Width);
        Assert.Equal(16, doc.Frames[1].Image.Height);
        Assert.Equal(16, doc.Width);
        Assert.Equal(16, doc.Height);
    }

    [Fact]
    public void Resize_SingleFrame_ResizesOnlyThatFrame()
    {
        var doc = TwoFrameDocument(32, 32);

        _ops.Resize(doc, 16, 16, allFrames: false, frameIndex: 1);

        Assert.Equal(32, doc.Frames[0].Image.Width);
        Assert.Equal(32, doc.Frames[0].Image.Height);
        Assert.Equal(16, doc.Frames[1].Image.Width);
        Assert.Equal(16, doc.Frames[1].Image.Height);
    }

    [Fact]
    public void Rotate_AllFrames_NinetyDegrees_SwapsDimensionsOnEveryFrame()
    {
        var doc = TwoFrameDocument(32, 16);

        _ops.Rotate(doc, 90, allFrames: true, frameIndex: 0);

        Assert.Equal(16, doc.Frames[0].Image.Width);
        Assert.Equal(32, doc.Frames[0].Image.Height);
        Assert.Equal(16, doc.Frames[1].Image.Width);
        Assert.Equal(32, doc.Frames[1].Image.Height);
    }

    [Fact]
    public void Rotate_SingleFrame_OneEightyDegrees_FlipsPixelsOnlyOnThatFrame()
    {
        var doc = TwoFrameDocument(16, 16, leftRightSplit: true);

        _ops.Rotate(doc, 180, allFrames: false, frameIndex: 1);

        // Frame 0 untouched: left red, right blue.
        Assert.True(Pixel(doc.Frames[0].Image, 0, 0).R > 200);
        Assert.True(Pixel(doc.Frames[0].Image, 15, 0).B > 200);
        // Frame 1 rotated 180: left is now blue, right is now red.
        Assert.True(Pixel(doc.Frames[1].Image, 0, 0).B > 200);
        Assert.True(Pixel(doc.Frames[1].Image, 15, 0).R > 200);
        // 180-degree rotation keeps dimensions.
        Assert.Equal(16, doc.Frames[1].Image.Width);
        Assert.Equal(16, doc.Frames[1].Image.Height);
    }

    [Fact]
    public void FlipHorizontal_AllFrames_MirrorsLeftRightOnEveryFrame()
    {
        var doc = TwoFrameDocument(16, 16, leftRightSplit: true);

        _ops.FlipHorizontal(doc, allFrames: true, frameIndex: 0);

        foreach (var frame in doc.Frames)
        {
            Assert.True(Pixel(frame.Image, 0, 0).B > 200, "Left pixel must be blue after horizontal flip.");
            Assert.True(Pixel(frame.Image, 15, 0).R > 200, "Right pixel must be red after horizontal flip.");
        }
    }

    [Fact]
    public void FlipHorizontal_SingleFrame_MirrorsOnlyThatFrame()
    {
        var doc = TwoFrameDocument(16, 16, leftRightSplit: true);

        _ops.FlipHorizontal(doc, allFrames: false, frameIndex: 0);

        Assert.True(Pixel(doc.Frames[0].Image, 0, 0).B > 200);
        Assert.True(Pixel(doc.Frames[1].Image, 0, 0).R > 200, "Untouched frame must keep red on the left.");
    }

    [Fact]
    public void FlipVertical_AllFrames_MirrorsTopBottomOnEveryFrame()
    {
        var doc = TwoFrameDocument(16, 16, topBottomSplit: true);

        _ops.FlipVertical(doc, allFrames: true, frameIndex: 0);

        foreach (var frame in doc.Frames)
        {
            Assert.True(Pixel(frame.Image, 0, 0).B > 200, "Top pixel must be blue after vertical flip.");
            Assert.True(Pixel(frame.Image, 0, 15).R > 200, "Bottom pixel must be red after vertical flip.");
        }
    }

    [Fact]
    public void Crop_AllFrames_CropsEveryFrameToGeometry()
    {
        var doc = TwoFrameDocument(32, 32);

        _ops.Crop(doc, new MagickGeometry(4, 4, 8, 8), allFrames: true, frameIndex: 0);

        Assert.Equal(8, doc.Frames[0].Image.Width);
        Assert.Equal(8, doc.Frames[0].Image.Height);
        Assert.Equal(8, doc.Frames[1].Image.Width);
        Assert.Equal(8, doc.Frames[1].Image.Height);
    }

    [Fact]
    public void Crop_SingleFrame_CropsOnlyThatFrame()
    {
        var doc = TwoFrameDocument(32, 32);

        _ops.Crop(doc, new MagickGeometry(4, 4, 8, 8), allFrames: false, frameIndex: 1);

        Assert.Equal(32, doc.Frames[0].Image.Width);
        Assert.Equal(8, doc.Frames[1].Image.Width);
        Assert.Equal(8, doc.Frames[1].Image.Height);
    }

    [Fact]
    public void SetDelay_ChangesOnlyTheTargetFrame()
    {
        var doc = TwoFrameDocument(16, 16);
        Assert.Equal(100, doc.Frames[0].DelayMilliseconds);
        Assert.Equal(100, doc.Frames[1].DelayMilliseconds);

        _ops.SetDelay(doc, 1, 250);

        Assert.Equal(100, doc.Frames[0].DelayMilliseconds);
        Assert.Equal(250, doc.Frames[1].DelayMilliseconds);
    }

    private static AnimatedDocument TwoFrameDocument(int width, int height, bool leftRightSplit = false, bool topBottomSplit = false)
    {
        var doc = new AnimatedDocument { Width = width, Height = height, Format = AnimationFormat.Gif, LoopCount = 0 };
        doc.AddFrame(new AnimatedFrame(SplitImage(width, height, leftRightSplit, topBottomSplit), 100));
        doc.AddFrame(new AnimatedFrame(SplitImage(width, height, leftRightSplit, topBottomSplit), 100));
        return doc;
    }

    /// <summary>
    /// Red image, optionally with the right half blue (left/right split) or
    /// the bottom half blue (top/bottom split), so flips and rotations are observable.
    /// </summary>
    private static MagickImage SplitImage(int width, int height, bool leftRightSplit, bool topBottomSplit)
    {
        var image = new MagickImage(MagickColors.Red, width, height);
        if (leftRightSplit)
        {
            new Drawables()
                .FillColor(MagickColors.Blue)
                .Rectangle(width / 2, 0, width - 1, height - 1)
                .Draw(image);
        }
        else if (topBottomSplit)
        {
            new Drawables()
                .FillColor(MagickColors.Blue)
                .Rectangle(0, height / 2, width - 1, height - 1)
                .Draw(image);
        }

        return image;
    }

    // Q16 Magick.NET stores channels as 0-65535; tests assert 0-255 byte values.
    private sealed record TestPixel(byte R, byte G, byte B, byte A);

    private static TestPixel Pixel(MagickImage image, int x, int y)
    {
        using var pixels = image.GetPixels();
        var c = (MagickColor)pixels.GetPixel(x, y).ToColor();
        return new TestPixel((byte)(c.R / 257), (byte)(c.G / 257), (byte)(c.B / 257), (byte)(c.A / 257));
    }
}
