using FrameFlow.Core.Models;

// NOTE: per CONTRACTS.md this type lives in the FrameFlow.Core.Services
// namespace even though the file sits under Models/ (it is grouped here
// with the other option/model types the exporter consumes).

namespace FrameFlow.Core.Services;

/// <summary>Options controlling how an animation is exported.</summary>
public sealed class ExportOptions
{
    public ExportQuality Quality { get; set; } = ExportQuality.Medium;

    /// <summary>GIF palette size, 2-256.</summary>
    public int GifPaletteSize { get; set; } = 256;

    /// <summary>GIF dither method name: "FloydSteinberg", "Riemersma" or "None".</summary>
    public string GifDither { get; set; } = "FloydSteinberg";

    /// <summary>
    /// Matte color semi-transparent GIF pixels are blended onto, since GIF
    /// only supports 1-bit transparency (e.g. "#FFFFFF").
    /// </summary>
    public string GifMatteColor { get; set; } = "#FFFFFF";

    public bool PreserveAlpha { get; set; } = true;

    /// <summary>Optional exact export width; null keeps the document width.</summary>
    public int? TargetWidth { get; set; }

    /// <summary>Optional exact export height; null keeps the document height.</summary>
    public int? TargetHeight { get; set; }
}
