namespace FrameFlow.Core.Models;

/// <summary>Animation container formats supported by FrameFlow Core.</summary>
public enum AnimationFormat
{
    Gif,
    Apng,
    WebP,
    Unknown,
}

/// <summary>Export quality preset (drives lossy encoder quality, e.g. WebP).</summary>
public enum ExportQuality
{
    Low,
    Medium,
    High,
}
