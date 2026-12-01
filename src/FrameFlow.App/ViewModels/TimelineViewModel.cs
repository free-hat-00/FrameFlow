using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrameFlow.Core.Models;
using ImageMagick;

namespace FrameFlow.App.ViewModels;

/// <summary>One frame row in the timeline strip.</summary>
public sealed partial class FrameItem : ObservableObject
{
    public int Index { get; set; }

    /// <summary>1-based number shown in the timeline (Index is 0-based internally).</summary>
    public int DisplayIndex => Index + 1;

    [ObservableProperty]
    private int _delayMilliseconds;

    public BitmapSource? Thumbnail { get; set; }

    /// <summary>True while the delay is being edited inline in the timeline.</summary>
    [ObservableProperty]
    private bool _isEditingDelay;

    /// <summary>Editable text for the delay (ms) while editing.</summary>
    [ObservableProperty]
    private string _delayEditText = string.Empty;
}

/// <summary>
/// Timeline strip ViewModel: owns the frame thumbnail list and the selection.
/// Reorder/delete/duplicate/add/delay edits are delegated to MainViewModel via
/// callbacks so the AnimatedDocument stays the single source of truth.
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

    /// <summary>Raised when the user clicks "+ Frame" in the timeline header.</summary>
    public Action? AddRequested { get; set; }

    /// <summary>
    /// Raised when an inline delay edit is committed (frame index, new delay in ms,
    /// already clamped to 10..10000).
    /// </summary>
    public Action<int, int>? DelayChanged { get; set; }

    /// <summary>Number of frames in the strip.</summary>
    public int TotalFrames => Frames.Count;

    /// <summary>Sum of all frame delays, in milliseconds.</summary>
    public int TotalDurationMs
    {
        get
        {
            var total = 0;
            foreach (var frame in Frames)
                total += frame.DelayMilliseconds;
            return total;
        }
    }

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
            OnPropertyChanged(nameof(TotalFrames));
            OnPropertyChanged(nameof(TotalDurationMs));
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
        OnPropertyChanged(nameof(TotalFrames));
        OnPropertyChanged(nameof(TotalDurationMs));
    }

    /// <summary>Starts inline editing of a frame's delay (double-click in the strip).</summary>
    public void BeginEditDelay(FrameItem? item)
    {
        if (item is null || item.IsEditingDelay)
            return;
        item.DelayEditText = item.DelayMilliseconds.ToString(CultureInfo.InvariantCulture);
        item.IsEditingDelay = true;
    }

    /// <summary>
    /// Commits an inline delay edit. Invalid input is ignored (old delay kept);
    /// valid input is clamped to 10..10000 ms. No-op when not editing, so the
    /// TextBox LostFocus handler can safely call this after Enter/Escape.
    /// </summary>
    public void CommitDelayEdit(FrameItem? item)
    {
        if (item is null || !item.IsEditingDelay)
            return;
        item.IsEditingDelay = false;
        if (!int.TryParse(item.DelayEditText, NumberStyles.Integer, CultureInfo.InvariantCulture, out var ms))
            return;
        ms = Math.Clamp(ms, 10, 10000);
        if (ms == item.DelayMilliseconds)
            return;
        item.DelayMilliseconds = ms;
        OnPropertyChanged(nameof(TotalDurationMs));
        DelayChanged?.Invoke(item.Index, ms);
    }

    /// <summary>Cancels an inline delay edit, restoring the previous delay text.</summary>
    public void CancelDelayEdit(FrameItem? item)
    {
        if (item is null || !item.IsEditingDelay)
            return;
        item.DelayEditText = item.DelayMilliseconds.ToString(CultureInfo.InvariantCulture);
        item.IsEditingDelay = false;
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

    [RelayCommand]
    private void AddFrame() => AddRequested?.Invoke();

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
