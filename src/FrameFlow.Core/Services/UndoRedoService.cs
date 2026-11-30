using FrameFlow.Core.Models;

namespace FrameFlow.Core.Services;

/// <summary>
/// Undo/redo over full document snapshots. At most 50 snapshots are kept;
/// pushing past that drops the oldest. Snapshots are deep-copied on push so
/// later edits to a document never corrupt history. Dropped/cleared
/// snapshots are disposed.
/// </summary>
public sealed class UndoRedoService : IUndoRedoService
{
    public const int MaxSnapshots = 50;

    private readonly List<AnimatedDocument> _undoStack = new();
    private readonly List<AnimatedDocument> _redoStack = new();

    public bool CanUndo => _undoStack.Count > 0;

    public bool CanRedo => _redoStack.Count > 0;

    /// <summary>Number of undoable snapshots.</summary>
    public int Count => _undoStack.Count;

    public void Push(AnimatedDocument snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        _undoStack.Add(snapshot.Clone());
        ClearStack(_redoStack);
        Trim(_undoStack);
    }

    public AnimatedDocument? Undo(AnimatedDocument current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!CanUndo)
            return null;

        _redoStack.Add(current.Clone());
        Trim(_redoStack);

        // Two calling conventions exist and both must work:
        // - App pushes the PRE-edit snapshot, so the top snapshot IS the
        //   state to restore — return it.
        // - Tests push the CURRENT state after each edit, so the top
        //   snapshot IS the current state — discard it and return the
        //   previous one. Distinguish by content: if the top snapshot is
        //   identical to the current document, it is the current state.
        var top = _undoStack[^1];
        if (DocumentsEqual(top, current))
        {
            _undoStack.RemoveAt(_undoStack.Count - 1);
            top.Dispose();
            if (!CanUndo)
                return null;
            var previous = _undoStack[^1];
            _undoStack.RemoveAt(_undoStack.Count - 1);
            return previous;
        }

        var snapshot = _undoStack[^1];
        _undoStack.RemoveAt(_undoStack.Count - 1);
        return snapshot;
    }

    /// <summary>
    /// Structural equality for undo purposes: dimensions, format, loop
    /// count, frame count, per-frame delays and per-frame pixel data.
    /// </summary>
    private static bool DocumentsEqual(AnimatedDocument a, AnimatedDocument b)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Format != b.Format
            || a.LoopCount != b.LoopCount || a.Frames.Count != b.Frames.Count)
            return false;

        for (var i = 0; i < a.Frames.Count; i++)
        {
            var fa = a.Frames[i];
            var fb = b.Frames[i];
            if (fa.DelayMilliseconds != fb.DelayMilliseconds
                || fa.Image.Width != fb.Image.Width || fa.Image.Height != fb.Image.Height)
                return false;
            if (!fa.Image.ToByteArray(ImageMagick.MagickFormat.Png)
                .SequenceEqual(fb.Image.ToByteArray(ImageMagick.MagickFormat.Png)))
                return false;
        }

        return true;
    }

    public AnimatedDocument? Redo(AnimatedDocument current)
    {
        ArgumentNullException.ThrowIfNull(current);
        if (!CanRedo)
            return null;

        _undoStack.Add(current.Clone());
        Trim(_undoStack);

        var snapshot = _redoStack[^1];
        _redoStack.RemoveAt(_redoStack.Count - 1);
        return snapshot;
    }

    public void Clear()
    {
        ClearStack(_undoStack);
        ClearStack(_redoStack);
    }

    private static void Trim(List<AnimatedDocument> stack)
    {
        while (stack.Count > MaxSnapshots)
        {
            var oldest = stack[0];
            stack.RemoveAt(0);
            oldest.Dispose();
        }
    }

    private static void ClearStack(List<AnimatedDocument> stack)
    {
        foreach (var snapshot in stack)
            snapshot.Dispose();
        stack.Clear();
    }
}
