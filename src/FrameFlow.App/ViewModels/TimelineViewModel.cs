using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrameFlow.Core.Models;
using ImageMagick;

namespace FrameFlow.App.ViewModels;

/// <summary>One frame row in the timeline strip.</summary>
public sealed class FrameItem
{
    public int Index { get; set; }
    public int DelayMilliseconds { get; set; }
    public BitmapSource? Thumbnail { get; set; }
}

/// <summary>
/// Timeline strip ViewModel: owns the frame thumbnail list and the selection.
/// Reorder/delete/duplicate are delegated to MainViewModel via callbacks so the
/// AnimatedDocument stays the single source of truth.
/// </summary>
public partial class TimelineViewModel : ObservableObject
{
    public ObservableCollection<FrameItem> Frames { get; } = new();

    [ObservableProperty]
    private int _selectedIndex = -1;

    /// <summary>Raised when the user picks a different frame.</summary>
    public Action<int>? SelectionChanged { get; set; }

    /// <summary>Raised on drag-drop reorder (from index, to index).</summary>
    public Action<int, int>? ReorderRequested { get; set; }

    public Action<int>? DeleteRequested { get; set; }
    public Action<int>? DuplicateRequested { get; set; }

    partial void OnSelectedIndexChanged(int value)
    {
        if (value >= 0 && value < Frames.Count)
            SelectionChanged?.Invoke(value);
    }

    /// <summary>Rebuilds thumbnails from the document. Call after any edit.</summary>
    public void Refresh(AnimatedDocument? doc)
    {
        var keep = SelectedIndex;
        Frames.Clear();
        if (doc is null)
        {
            SelectedIndex = -1;
            return;
        }
        for (var i = 0; i < doc.Frames.Count; i++)
        {
            var frame = doc.Frames[i];
            BitmapSource? thumb = null;
            try
            {
                using var clone = (MagickImage)frame.Image.Clone();
                clone.Resize(new MagickGeometry(96, 96) { IgnoreAspectRatio = false });
                thumb = ToBitmapSource(clone);
            }
            catch
            {
                // A single bad thumbnail must not break the timeline.
            }
            Frames.Add(new FrameItem { Index = i, DelayMilliseconds = frame.DelayMilliseconds, Thumbnail = thumb });
        }
        SelectedIndex = Frames.Count == 0 ? -1 : Math.Clamp(keep, 0, Frames.Count - 1);
    }

    /// <summary>Moves a frame in the strip; the document move happens in MainViewModel.</summary>
    [RelayCommand]
    private void MoveFrame((int From, int To) args)
    {
        if (args.From < 0 || args.From >= Frames.Count || args.To < 0 || args.To >= Frames.Count)
            return;
        ReorderRequested?.Invoke(args.From, args.To);
    }

    [RelayCommand]
    private void DeleteFrame(int index) => DeleteRequested?.Invoke(index);

    [RelayCommand]
    private void DuplicateFrame(int index) => DuplicateRequested?.Invoke(index);

    internal static BitmapSource ToBitmapSource(MagickImage image)
    {
        using var ms = new MemoryStream();
        image.Write(ms, MagickFormat.Png);
        ms.Position = 0;
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.StreamSource = ms;
        bmp.EndInit();
        bmp.Freeze();
        return bmp;
    }
}
