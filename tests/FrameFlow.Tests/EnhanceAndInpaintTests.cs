using System;
using System.Text.Json;
using FrameFlow.AWS;
using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="BedrockService.BuildInpaintRequestJson"/> /
/// <see cref="BedrockService.InpaintAsync"/> (request shape + argument
/// validation only — no network, no live AWS calls) and for
/// <see cref="EnhanceService"/> (local sharpen / clean). All images are
/// generated in memory; no files, no network, no GUI.
/// </summary>
public class EnhanceAndInpaintTests
{
    private readonly EnhanceService _enhance = new();
    private readonly BedrockService _bedrock = new(new AwsSettings());

    [Fact]
    public void InpaintModelId_Default_IsInferenceProfileId()
    {
        var settings = new AwsSettings();

        Assert.Equal("us.stability.stable-image-inpaint-v1:0", settings.InpaintModelId);
    }

    [Fact]
    public void BuildInpaintRequestJson_WithPrompt_IncludesImageMaskPromptAndPngFormat()
    {
        var image = new byte[] { 1, 2, 3, 4 };
        var mask = new byte[] { 5, 6, 7, 8 };

        var json = BedrockService.BuildInpaintRequestJson(image, mask, "a red balloon");

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(Convert.ToBase64String(image), root.GetProperty("image").GetString());
        Assert.Equal(Convert.ToBase64String(mask), root.GetProperty("mask_image").GetString());
        Assert.Equal("png", root.GetProperty("output_format").GetString());
        Assert.Equal("a red balloon", root.GetProperty("prompt").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BuildInpaintRequestJson_NullOrEmptyPrompt_OmitsPrompt(string? prompt)
    {
        var image = new byte[] { 1, 2, 3, 4 };
        var mask = new byte[] { 5, 6, 7, 8 };

        var json = BedrockService.BuildInpaintRequestJson(image, mask, prompt);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.False(root.TryGetProperty("prompt", out _),
            "An empty prompt must be omitted, not sent as an empty string.");
        Assert.Equal(Convert.ToBase64String(image), root.GetProperty("image").GetString());
        Assert.Equal(Convert.ToBase64String(mask), root.GetProperty("mask_image").GetString());
        Assert.Equal("png", root.GetProperty("output_format").GetString());
    }

    [Fact]
    public void BuildInpaintRequestJson_EmptyImage_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            BedrockService.BuildInpaintRequestJson(Array.Empty<byte>(), new byte[] { 1 }, "x"));
    }

    [Fact]
    public void BuildInpaintRequestJson_EmptyMask_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            BedrockService.BuildInpaintRequestJson(new byte[] { 1 }, Array.Empty<byte>(), "x"));
    }

    [Fact]
    public async Task InpaintAsync_EmptyImage_ThrowsArgumentException_BeforeAnyClientUse()
    {
        // The service is built with the settings-only constructor, so the
        // Bedrock client is lazy and never created; validation must throw
        // ArgumentException, not NullReferenceException or an AWS error.
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _bedrock.InpaintAsync(Array.Empty<byte>(), new byte[] { 1 }, "x"));
    }

    [Fact]
    public async Task InpaintAsync_EmptyMask_ThrowsArgumentException_BeforeAnyClientUse()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _bedrock.InpaintAsync(new byte[] { 1 }, Array.Empty<byte>(), "x"));
    }

    [Fact]
    public async Task InpaintAsync_NullImage_ThrowsArgumentException_BeforeAnyClientUse()
    {
        await Assert.ThrowsAsync<ArgumentException>(async () =>
            await _bedrock.InpaintAsync(null!, new byte[] { 1 }, "x"));
    }

    [Fact]
    public void Sharpen_ReturnsNewImage_SameDimensions_AndDoesNotMutateInput()
    {
        using var image = DetailedImage();
        var before = image.ToByteArray(MagickFormat.Png);

        using var sharpened = _enhance.Sharpen(image);

        Assert.NotSame(image, sharpened);
        Assert.Equal(image.Width, sharpened.Width);
        Assert.Equal(image.Height, sharpened.Height);
        Assert.Equal(before, image.ToByteArray(MagickFormat.Png));
    }

    [Fact]
    public void Clean_ReturnsNewImage_SameDimensions_AndDoesNotMutateInput()
    {
        using var image = DetailedImage();
        var before = image.ToByteArray(MagickFormat.Png);

        using var cleaned = _enhance.Clean(image);

        Assert.NotSame(image, cleaned);
        Assert.Equal(image.Width, cleaned.Width);
        Assert.Equal(image.Height, cleaned.Height);
        Assert.Equal(before, image.ToByteArray(MagickFormat.Png));
    }

    [Fact]
    public void Sharpen_NullInput_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _enhance.Sharpen(null!));
    }

    [Fact]
    public void Clean_NullInput_ThrowsArgumentNullException()
    {
        Assert.Throws<ArgumentNullException>(() => _enhance.Clean(null!));
    }

    /// <summary>
    /// 16x16 image with real detail (colour blocks + a white square + a
    /// single dark speck) so sharpen/clean have something to work on,
    /// unlike a solid-colour image.
    /// </summary>
    private static MagickImage DetailedImage()
    {
        var image = new MagickImage(MagickColors.Red, 16, 16);
        new Drawables()
            .FillColor(MagickColors.Blue)
            .Rectangle(8, 0, 15, 15)
            .FillColor(MagickColors.White)
            .Rectangle(4, 4, 7, 7)
            .FillColor(MagickColors.Black)
            .Rectangle(12, 12, 12, 12)
            .Draw(image);
        return image;
    }
}
