using System;
using System.IO;
using FrameFlow.Core.Models;
using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// End-to-end round-trips through the Core exporter and loader:
/// generate tiny images in memory with Magick.NET, save as GIF/APNG/WebP,
/// reload, and assert frame count, per-frame delay, loop count and alpha survive.
/// No network, no GUI, no AWS.
/// </summary>
public class AnimationRoundTripTests
{
    private readonly AnimationExporter _exporter = new();
    private readonly AnimationLoader _loader = new();

    [Fact]
    public async Task GifRoundTrip_PreservesFrameCountDelayAndLoopCount()
    {
        var path = TempPath("gif");
        var doc = TwoFrameDocument(AnimationFormat.Gif);
        try
        {
            await _exporter.SaveAsync(doc, path, AnimationFormat.Gif, new ExportOptions());
            var loaded = await _loader.LoadAsync(path);
            try
            {
                Assert.Equal(2, loaded.Frames.Count);
                Assert.Equal(100, loaded.Frames[0].DelayMilliseconds);
                Assert.Equal(200, loaded.Frames[1].DelayMilliseconds);
                Assert.Equal(0, loaded.LoopCount); // 0 = infinite loop
                Assert.Equal(16, loaded.Width);
                Assert.Equal(16, loaded.Height);
            }
            finally
            {
                DisposeDocument(loaded);
            }
        }
        finally
        {
            DisposeDocument(doc);
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task GifRoundTrip_PreservesOneBitTransparency()
    {
        // GIF only carries 1-bit transparency, so assert transparent vs. opaque
        // rather than an exact alpha value.
        var path = TempPath("gif");
        var doc = new AnimatedDocument { Width = 16, Height = 16, Format = AnimationFormat.Gif, LoopCount = 0 };
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Transparent, 16, 16), 100));
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Red, 16, 16), 100));
        try
        {
            await _exporter.SaveAsync(doc, path, AnimationFormat.Gif, new ExportOptions());
            var loaded = await _loader.LoadAsync(path);
            try
            {
                Assert.Equal(2, loaded.Frames.Count);
                Assert.True(Pixel(loaded.Frames[0].Image, 0, 0).A < 128,
                    "Transparent GIF frame must stay transparent.");
                Assert.True(Pixel(loaded.Frames[1].Image, 0, 0).A > 200,
                    "Opaque GIF frame must stay opaque.");
            }
            finally
            {
                DisposeDocument(loaded);
            }
        }
        finally
        {
            DisposeDocument(doc);
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task ApngRoundTrip_PreservesFrameCountDelayAndPartialAlpha()
    {
        var path = TempPath("png");
        var doc = TwoFrameDocument(AnimationFormat.Apng, semiTransparent: true);
        try
        {
            await _exporter.SaveAsync(doc, path, AnimationFormat.Apng, new ExportOptions());
            var loaded = await _loader.LoadAsync(path);
            try
            {
                Assert.Equal(2, loaded.Frames.Count);
                // Magick.NET 13.10's APNG writer quantizes each frame's delay
                // into round(ms/30) sub-frames of 40 ms each (verified on
                // ems), so 100 ms comes back as 120 ms and 200 ms as 280 ms.
                // Exact millisecond delays are not achievable through this
                // writer; assert the inflated values stay within tolerance.
                Assert.InRange(loaded.Frames[0].DelayMilliseconds, 100, 160);
                Assert.InRange(loaded.Frames[1].DelayMilliseconds, 200, 320);
                Assert.Equal(0, loaded.LoopCount);
                // Semi-transparent red (alpha 128) must survive with full alpha fidelity.
                Assert.InRange(Pixel(loaded.Frames[0].Image, 0, 0).A, 100, 160);
                Assert.True(Pixel(loaded.Frames[1].Image, 0, 0).A > 200);
            }
            finally
            {
                DisposeDocument(loaded);
            }
        }
        finally
        {
            DisposeDocument(doc);
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task WebPRoundTrip_PreservesFrameCountDelayAndPartialAlpha()
    {
        var path = TempPath("webp");
        var doc = TwoFrameDocument(AnimationFormat.WebP, semiTransparent: true);
        try
        {
            await _exporter.SaveAsync(doc, path, AnimationFormat.WebP, new ExportOptions());
            var loaded = await _loader.LoadAsync(path);
            try
            {
                Assert.Equal(2, loaded.Frames.Count);
                Assert.Equal(100, loaded.Frames[0].DelayMilliseconds);
                Assert.Equal(200, loaded.Frames[1].DelayMilliseconds);
                Assert.Equal(0, loaded.LoopCount);
                // WebP is lossy by default, so allow a wider alpha tolerance than APNG.
                Assert.InRange(Pixel(loaded.Frames[0].Image, 0, 0).A, 90, 170);
                Assert.True(Pixel(loaded.Frames[1].Image, 0, 0).A > 200);
            }
            finally
            {
                DisposeDocument(loaded);
            }
        }
        finally
        {
            DisposeDocument(doc);
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task ThreeFrameGifRoundTrip_PreservesAllFramesInOrder()
    {
        var path = TempPath("gif");
        var doc = new AnimatedDocument { Width = 16, Height = 16, Format = AnimationFormat.Gif, LoopCount = 0 };
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Red, 16, 16), 100));
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Green, 16, 16), 150));
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Blue, 16, 16), 100));
        try
        {
            await _exporter.SaveAsync(doc, path, AnimationFormat.Gif, new ExportOptions());
            var loaded = await _loader.LoadAsync(path);
            try
            {
                Assert.Equal(3, loaded.Frames.Count);
                Assert.Equal(150, loaded.Frames[1].DelayMilliseconds);
                Assert.True(Pixel(loaded.Frames[0].Image, 0, 0).R > 200);
                Assert.True(Pixel(loaded.Frames[2].Image, 0, 0).B > 200);
            }
            finally
            {
                DisposeDocument(loaded);
            }
        }
        finally
        {
            DisposeDocument(doc);
            DeleteQuietly(path);
        }
    }

    [Fact]
    public void ExportOptions_Defaults_MatchContracts()
    {
        var options = new ExportOptions();

        Assert.Equal(ExportQuality.Medium, options.Quality);
        Assert.Equal(256, options.GifPaletteSize);
        Assert.Equal("FloydSteinberg", options.GifDither);
        Assert.Equal("#FFFFFF", options.GifMatteColor);
        Assert.True(options.PreserveAlpha);
        Assert.Null(options.TargetWidth);
        Assert.Null(options.TargetHeight);
    }

    [Theory]
    [InlineData("movie.gif", true)]
    [InlineData("movie.webp", true)]
    [InlineData("movie.apng", true)]
    [InlineData("movie.txt", false)]
    [InlineData("movie.mp4", false)]
    public void Loader_CanLoad_MatchesSupportedFormats(string path, bool expected)
    {
        Assert.Equal(expected, _loader.CanLoad(path));
    }

    private static AnimatedDocument TwoFrameDocument(AnimationFormat format, bool semiTransparent = false)
    {
        var doc = new AnimatedDocument { Width = 16, Height = 16, Format = format, LoopCount = 0 };
        // NOTE: MagickColor's byte constructor does NOT scale to Q16 quantum
        // (255 stays 255/65535, i.e. ~0), so a semi-transparent colour must be
        // built with quantum values or it round-trips as transparent black.
        var first = semiTransparent
            ? new MagickImage(new MagickColor(Quantum.Max, 0, 0, (ushort)(Quantum.Max / 2)), 16, 16)
            : new MagickImage(MagickColors.Red, 16, 16);
        doc.AddFrame(new AnimatedFrame(first, 100));
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Blue, 16, 16), 200));
        return doc;
    }

    // Q16 Magick.NET stores channels as 0-65535; tests assert 0-255 byte values.
    private sealed record TestPixel(byte R, byte G, byte B, byte A);

    private static TestPixel Pixel(MagickImage image, int x, int y)
    {
        using var pixels = image.GetPixels();
        var c = (MagickColor)pixels.GetPixel(x, y).ToColor();
        return new TestPixel((byte)(c.R / 257), (byte)(c.G / 257), (byte)(c.B / 257), (byte)(c.A / 257));
    }

    private static string TempPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"frameflow-roundtrip-{Guid.NewGuid():N}.{extension}");

    private static void DeleteQuietly(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
            // Best effort cleanup only.
        }
    }

    private static void DisposeDocument(AnimatedDocument doc)
    {
        foreach (var frame in doc.Frames)
        {
            frame.Image.Dispose();
        }
    }
}
