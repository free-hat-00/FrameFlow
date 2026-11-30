using FrameFlow.Core.Models;
using ImageMagick;

namespace FrameFlow.Core.Services;

/// <summary>
/// All service interfaces from CONTRACTS.md.
/// </summary>
public interface IAnimationLoader
{
    Task<AnimatedDocument> LoadAsync(string path, CancellationToken ct = default);

    bool CanLoad(string path);
}

public interface IAnimationExporter
{
    Task SaveAsync(AnimatedDocument doc, string path, AnimationFormat format, ExportOptions options, CancellationToken ct = default);
}

public interface IFrameOperations
{
    void Crop(AnimatedDocument doc, MagickGeometry geo, bool allFrames, int frameIndex);

    void Resize(AnimatedDocument doc, int w, int h, bool allFrames, int frameIndex);

    void Rotate(AnimatedDocument doc, int degrees, bool allFrames, int frameIndex);

    void FlipHorizontal(AnimatedDocument doc, bool allFrames, int frameIndex);

    void FlipVertical(AnimatedDocument doc, bool allFrames, int frameIndex);

    void SetDelay(AnimatedDocument doc, int frameIndex, int delayMs);
}

public interface IPaletteOptimizer
{
    MagickImage Quantize(MagickImage image, int colors, string dither);

    int CountColors(MagickImage image);
}

public interface IUndoRedoService
{
    bool CanUndo { get; }

    bool CanRedo { get; }

    int Count { get; }

    void Push(AnimatedDocument snapshot);

    AnimatedDocument? Undo(AnimatedDocument current);

    AnimatedDocument? Redo(AnimatedDocument current);

    void Clear();
}

public interface IImageSequenceImporter
{
    Task<AnimatedDocument> ImportAsync(IEnumerable<string> files, int delayMs, CancellationToken ct = default);
}

public interface IVideoImporter
{
    bool IsAvailable();

    Task<AnimatedDocument> ImportAsync(string videoPath, int maxFrames, CancellationToken ct = default);
}
