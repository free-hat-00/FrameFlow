using System;
using System.IO;
using FrameFlow.Core.Models;
using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="FormatDetection"/>: extension mapping and file-content detection.
/// </summary>
public class FormatDetectionTests
{
    // NOTE (assumption): FromExtension(".png") is expected to map to Apng, because
    // APNG is stored in a PNG container and FrameFlow treats .png as the APNG format.
    // If Core instead maps ".png" to Unknown, update that one assertion.

    [Theory]
    [InlineData(".gif", AnimationFormat.Gif)]
    [InlineData(".GIF", AnimationFormat.Gif)]
    [InlineData(".webp", AnimationFormat.WebP)]
    [InlineData(".WEBP", AnimationFormat.WebP)]
    [InlineData(".apng", AnimationFormat.Apng)]
    [InlineData(".png", AnimationFormat.Apng)]
    public void FromExtension_KnownExtensions_ReturnExpectedFormat(string extension, AnimationFormat expected)
    {
        Assert.Equal(expected, FormatDetection.FromExtension(extension));
    }

    [Theory]
    [InlineData(".jpg")]
    [InlineData(".jpeg")]
    [InlineData(".mp4")]
    [InlineData(".xyz")]
    [InlineData("")]
    public void FromExtension_UnknownExtensions_ReturnUnknown(string extension)
    {
        Assert.Equal(AnimationFormat.Unknown, FormatDetection.FromExtension(extension));
    }

    [Fact]
    public async Task Detect_GifFile_ReturnsGif()
    {
        var path = TempPath("gif");
        try
        {
            await WriteAnimatedFileAsync(path, AnimationFormat.Gif);
            Assert.Equal(AnimationFormat.Gif, FormatDetection.Detect(path));
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task Detect_ApngFile_ReturnsApng()
    {
        var path = TempPath("png");
        try
        {
            await WriteAnimatedFileAsync(path, AnimationFormat.Apng);
            Assert.Equal(AnimationFormat.Apng, FormatDetection.Detect(path));
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [Fact]
    public async Task Detect_WebPFile_ReturnsWebP()
    {
        var path = TempPath("webp");
        try
        {
            await WriteAnimatedFileAsync(path, AnimationFormat.WebP);
            Assert.Equal(AnimationFormat.WebP, FormatDetection.Detect(path));
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    [Fact]
    public void Detect_NonImageFile_ReturnsUnknown()
    {
        var path = TempPath("txt");
        try
        {
            File.WriteAllText(path, "this is not an animated image");
            Assert.Equal(AnimationFormat.Unknown, FormatDetection.Detect(path));
        }
        finally
        {
            DeleteQuietly(path);
        }
    }

    private static async Task WriteAnimatedFileAsync(string path, AnimationFormat format)
    {
        var doc = new AnimatedDocument { Width = 16, Height = 16, Format = format, LoopCount = 0 };
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Red, 16, 16), 100));
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Blue, 16, 16), 100));
        try
        {
            await new AnimationExporter().SaveAsync(doc, path, format, new ExportOptions());
        }
        finally
        {
            DisposeDocument(doc);
        }
    }

    private static string TempPath(string extension) =>
        Path.Combine(Path.GetTempPath(), $"frameflow-detect-{Guid.NewGuid():N}.{extension}");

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
            // Best effort cleanup only; a leftover temp file must not fail the test.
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
