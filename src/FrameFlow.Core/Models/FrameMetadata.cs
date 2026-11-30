namespace FrameFlow.Core.Models;

/// <summary>Read-only facts about a loaded animation file.</summary>
public record FrameMetadata(
    int Width,
    int Height,
    int FrameCount,
    long FileSizeBytes,
    string FormatName,
    string ColorDepth,
    int LoopCount);
