namespace FrameFlow.Core.Models;

/// <summary>
/// An in-memory animated image: an ordered list of frames plus document-level
/// metadata (size, format, loop count, source path).
/// The document owns its frames' images; dispose it when done.
/// </summary>
public sealed class AnimatedDocument : IDisposable
{
    private bool _disposed;

    public List<AnimatedFrame> Frames { get; } = new();

    public int Width { get; set; }

    public int Height { get; set; }

    public AnimationFormat Format { get; set; } = AnimationFormat.Unknown;

    /// <summary>Number of times the animation loops; 0 means infinite.</summary>
    public int LoopCount { get; set; }

    public string? FilePath { get; set; }

    public FrameMetadata? Metadata { get; set; }

    /// <summary>Deep-copies the document, including every frame image.</summary>
    public AnimatedDocument Clone()
    {
        var clone = new AnimatedDocument
        {
            Width = Width,
            Height = Height,
            Format = Format,
            LoopCount = LoopCount,
            FilePath = FilePath,
            Metadata = Metadata,
        };
        foreach (var frame in Frames)
            clone.AddFrame(frame.Clone());
        return clone;
    }

    public void AddFrame(AnimatedFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        Frames.Add(frame);
        if (Frames.Count == 1 && Width == 0 && Height == 0)
        {
            Width = frame.Image.Width;
            Height = frame.Image.Height;
        }
    }

    public void RemoveAt(int index)
    {
        var frame = Frames[index];
        Frames.RemoveAt(index);
        frame.Dispose();
    }

    public void DuplicateAt(int index)
    {
        Frames.Insert(index + 1, Frames[index].Clone());
    }

    public void Move(int from, int to)
    {
        if (from < 0 || from >= Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(from));
        if (to < 0 || to >= Frames.Count)
            throw new ArgumentOutOfRangeException(nameof(to));
        if (from == to)
            return;
        var frame = Frames[from];
        Frames.RemoveAt(from);
        Frames.Insert(to, frame);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        foreach (var frame in Frames)
            frame.Dispose();
    }
}
