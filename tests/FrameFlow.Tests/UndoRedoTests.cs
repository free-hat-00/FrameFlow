using System;
using FrameFlow.Core.Models;
using FrameFlow.Core.Services;
using ImageMagick;
using Xunit;

namespace FrameFlow.Tests;

/// <summary>
/// Tests for <see cref="UndoRedoService"/>: the 50-snapshot cap (oldest dropped),
/// undo/redo behaviour and <see cref="IUndoRedoService.Clear"/>.
///
/// Assumed semantics (per the contracts: Push stores a restorable snapshot,
/// Undo(current) returns the most recent prior snapshot and makes a redo
/// possible, Redo returns the snapshot undone most recently):
/// after Push(A), Push(B), Push(C), Undo(C) returns B and Redo returns C.
/// </summary>
public class UndoRedoTests
{
    [Fact]
    public void FreshService_CannotUndoOrRedo_AndCountIsZero()
    {
        var service = new UndoRedoService();

        Assert.False(service.CanUndo);
        Assert.False(service.CanRedo);
        Assert.Equal(0, service.Count);
        Assert.Null(service.Undo(new AnimatedDocument()));
        Assert.Null(service.Redo(new AnimatedDocument()));
    }

    [Fact]
    public void Undo_AfterThreePushes_ReturnsPreviousSnapshot_AndRedoRestoresIt()
    {
        var service = new UndoRedoService();
        var a = MakeDocument(markerWidth: 101);
        var b = MakeDocument(markerWidth: 102);
        var c = MakeDocument(markerWidth: 103);
        service.Push(a);
        service.Push(b);
        service.Push(c);

        Assert.True(service.CanUndo);
        Assert.Equal(3, service.Count);

        var undone = service.Undo(c);
        Assert.NotNull(undone);
        Assert.Equal(102, undone.Width);

        Assert.True(service.CanRedo);

        var redone = service.Redo(undone);
        Assert.NotNull(redone);
        Assert.Equal(103, redone.Width);
    }

    [Fact]
    public void Push_AfterUndo_ClearsRedoStack()
    {
        var service = new UndoRedoService();
        service.Push(MakeDocument(101));
        service.Push(MakeDocument(102));
        var current = MakeDocument(103);
        service.Push(current);

        var undone = service.Undo(current);
        Assert.NotNull(undone);
        Assert.True(service.CanRedo);

        service.Push(MakeDocument(104));
        Assert.False(service.CanRedo);
        Assert.Null(service.Redo(MakeDocument(104)));
    }

    [Fact]
    public void Push_MoreThanFiftySnapshots_CapsAtFifty_OldestDropped()
    {
        var service = new UndoRedoService();

        // Push 55 distinct snapshots (markers 100..154).
        for (var i = 0; i < 55; i++)
        {
            service.Push(MakeDocument(markerWidth: 100 + i));
        }

        Assert.Equal(50, service.Count);
        Assert.True(service.CanUndo);
    }

    [Fact]
    public void Undo_AllTheWayAfterCap_ReachesFifthPushedSnapshot_NotTheFirst()
    {
        var service = new UndoRedoService();
        for (var i = 0; i < 55; i++)
        {
            service.Push(MakeDocument(markerWidth: 100 + i));
        }

        // Undo repeatedly until the stack is exhausted. The oldest surviving
        // snapshot is the 6th pushed (marker 105): markers 100-104 were dropped.
        AnimatedDocument? last = null;
        var current = MakeDocument(markerWidth: 154);
        var guard = 0;
        while (service.CanUndo && guard++ < 60)
        {
            last = service.Undo(current);
            Assert.NotNull(last);
            current = last;
        }

        Assert.NotNull(last);
        Assert.Equal(105, last.Width);
        Assert.False(service.CanUndo);
        Assert.Equal(0, service.Count);
    }

    [Fact]
    public void Clear_EmptiesStacks_AndDisablesUndoRedo()
    {
        var service = new UndoRedoService();
        service.Push(MakeDocument(101));
        service.Push(MakeDocument(102));
        Assert.Equal(2, service.Count);

        service.Clear();

        Assert.Equal(0, service.Count);
        Assert.False(service.CanUndo);
        Assert.False(service.CanRedo);
        Assert.Null(service.Undo(MakeDocument(102)));
    }

    /// <summary>
    /// Builds a tiny one-frame document whose Width acts as a distinct marker
    /// so tests can tell snapshots apart. Width is never rendered here.
    /// </summary>
    private static AnimatedDocument MakeDocument(int markerWidth)
    {
        var doc = new AnimatedDocument { Width = markerWidth, Height = 16, Format = AnimationFormat.Gif, LoopCount = 0 };
        doc.AddFrame(new AnimatedFrame(new MagickImage(MagickColors.Red, 16, 16), 100));
        return doc;
    }
}
