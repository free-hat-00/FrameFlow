using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="PaletteOptimizer"/> (colour quantisation / counting)
/// and <see cref="MaskService"/> (feather, expand/contract, invert, magic wand,
/// apply mask). All images are generated in memory; no files, no network.
/// </summary>
public class PaletteAndMaskTests
{
    private readonly PaletteOptimizer _palette = new();
    private readonly MaskService _masks = new();

    [Fact]
    public void CountColors_SolidImage_ReturnsOne()
    {
        using var image = new MagickImage(MagickColors.Red, 16, 16);

        Assert.Equal(1, _palette.CountColors(image));
    }

    [Fact]
    public void CountColors_MultiColourImage_ReturnsMoreThanSixteen()
    {
        using var image = ManyColourImage();

        Assert.True(_palette.CountColors(image) > 16);
    }

    [Fact]
    public void Quantize_ToSixteenColours_ReducesColourCountToSixteenOrFewer()
    {
        using var image = ManyColourImage();

        using var quantized = _palette.Quantize(image, 16, "FloydSteinberg");

        var count = _palette.CountColors(quantized);
        Assert.True(count <= 16, $"Expected at most 16 colours after quantize, got {count}.");
        Assert.True(count > 1, "Quantized image must still contain more than one colour.");
    }

    [Fact]
    public void Quantize_To256Colours_KeepsImageDimensions()
    {
        using var image = ManyColourImage();

        using var quantized = _palette.Quantize(image, 256, "FloydSteinberg");

        Assert.Equal(32, quantized.Width);
        Assert.Equal(32, quantized.Height);
        Assert.True(_palette.CountColors(quantized) <= 256);
    }

    [Fact]
    public void Mask_Invert_TurnsWhiteToBlack_AndBlackToWhite()
    {
        using var white = new MagickImage(MagickColors.White, 16, 16);
        using var black = new MagickImage(MagickColors.Black, 16, 16);

        using var invertedWhite = _masks.Invert(white);
        using var invertedBlack = _masks.Invert(black);

        Assert.Equal(0, Pixel(invertedWhite, 0, 0).R);
        Assert.Equal(255, Pixel(invertedBlack, 0, 0).R);
    }

    [Fact]
    public void Mask_Feather_SoftensHardEdge_ButKeepsCentreAndOutside()
    {
        using var mask = BlackWithWhiteRectangle(4, 4, 11, 11);

        using var feathered = _masks.Feather(mask, radius: 2.0);

        // Centre of the white area stays white, far outside stays black.
        Assert.Equal(255, Pixel(feathered, 7, 7).R);
        Assert.Equal(0, Pixel(feathered, 0, 0).R);
        // The hard corner is blurred into an intermediate grey.
        var edge = Pixel(feathered, 4, 4).R;
        Assert.True(edge > 0 && edge < 255,
            $"Feathered edge pixel should be grey, got {edge}.");
    }

    [Fact]
    public void Mask_ExpandContract_ExpandGrowsWhiteRegion()
    {
        using var mask = BlackWithWhiteRectangle(6, 6, 9, 9);

        using var expanded = _masks.ExpandContract(mask, pixels: 2);

        // White rect was x 6..9; expanded by 2 it must reach x = 4.
        Assert.Equal(255, Pixel(expanded, 4, 7).R);
        Assert.Equal(255, Pixel(expanded, 7, 7).R);
        Assert.Equal(0, Pixel(expanded, 0, 0).R);
    }

    [Fact]
    public void Mask_ExpandContract_ContractShrinksWhiteRegion()
    {
        using var mask = BlackWithWhiteRectangle(4, 4, 11, 11);

        using var contracted = _masks.ExpandContract(mask, pixels: -2);

        // White rect was x 4..11; contracted by 2 it starts at x = 6.
        Assert.Equal(0, Pixel(contracted, 4, 7).R);
        Assert.Equal(255, Pixel(contracted, 7, 7).R);
    }

    [Fact]
    public void Mask_MagicWand_SelectsContiguousSameColourRegionOnly()
    {
        // Left half red, right half blue. A wand click in the red half must
        // select red only, not the blue half.
        // Tolerance 0.1 is deliberately tiny so the assertion holds whether
        // Core interprets tolerance as a 0-1 fraction, a 0-100 percent, or a
        // quantum value: the clicked pixels are exactly identical.
        using var image = new MagickImage(MagickColors.Red, 16, 16);
        new Drawables()
            .FillColor(MagickColors.Blue)
            .Rectangle(8, 0, 15, 15)
            .Draw(image);

        using var mask = _masks.MagicWand(image, x: 0, y: 0, tolerance: 0.1);

        Assert.True(Pixel(mask, 0, 0).R > 200, "Clicked region must be selected (white).");
        Assert.True(Pixel(mask, 15, 0).R < 55, "Different-colour region must stay unselected (black).");
    }

    [Fact]
    public void Mask_ApplyMask_BlackMaskMakesImageTransparent_WhiteMaskKeepsItOpaque()
    {
        using var image = new MagickImage(MagickColors.Red, 16, 16);
        using var blackMask = new MagickImage(MagickColors.Black, 16, 16);
        using var whiteMask = new MagickImage(MagickColors.White, 16, 16);

        using var maskedOut = _masks.ApplyMask(image, blackMask);
        using var maskedIn = _masks.ApplyMask(image, whiteMask);

        Assert.Equal(0, Pixel(maskedOut, 0, 0).A);
        Assert.Equal(255, Pixel(maskedIn, 0, 0).A);
        Assert.True(Pixel(maskedIn, 0, 0).R > 200, "White-masked image must keep its red colour.");
    }

    /// <summary>
    /// 32x32 image made of 64 distinct 4x4 colour blocks, so it starts with
    /// far more than 16 unique colours.
    /// </summary>
    private static MagickImage ManyColourImage()
    {
        var image = new MagickImage(MagickColors.Black, 32, 32);
        var drawables = new Drawables();
        var i = 0;
        for (var blockY = 0; blockY < 8; blockY++)
        {
            for (var blockX = 0; blockX < 8; blockX++)
            {
                var color = new MagickColor(
                    (byte)((i * 37) % 256),
                    (byte)((i * 91) % 256),
                    (byte)((i * 53) % 256));
                drawables
                    .FillColor(color)
                    .Rectangle(blockX * 4, blockY * 4, blockX * 4 + 3, blockY * 4 + 3);
                i++;
            }
        }

        drawables.Draw(image);
        return image;
    }

    private static MagickImage BlackWithWhiteRectangle(int x1, int y1, int x2, int y2)
    {
        var mask = new MagickImage(MagickColors.Black, 16, 16);
        new Drawables()
            .FillColor(MagickColors.White)
            .Rectangle(x1, y1, x2, y2)
            .Draw(mask);
        return mask;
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
