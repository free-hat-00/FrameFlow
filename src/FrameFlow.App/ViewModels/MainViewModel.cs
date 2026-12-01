using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FrameFlow.AWS;
using FrameFlow.Core.Models;
using FrameFlow.Core.Services;
using FrameFlow.App.Views;
using ImageMagick;

namespace FrameFlow.App.ViewModels;

/// <summary>
/// Main editor ViewModel. Playback lives here (per CONTRACTS.md either this or a
/// separate PlaybackViewModel is acceptable; keeping it here keeps the timer and
/// the current-frame image in one place).
/// No AWS calls in the constructor. All AWS work is async with progress and
/// AwsServiceException mapped to a user-friendly MessageBox.
/// </summary>
public partial class MainViewModel : ObservableObject
{
    private readonly IAnimationLoader _loader;
    private readonly IAnimationExporter _exporter;
    private readonly IFrameOperations _frameOps;
    private readonly IPaletteOptimizer _palette;
    private readonly IUndoRedoService _undoRedo;
    private readonly IImageSequenceImporter _sequenceImporter;
    private readonly IVideoImporter _videoImporter;
    private readonly MaskService _maskService;
    private readonly IBedrockService _bedrock;
    private readonly IRekognitionService _rekognition;
    private readonly AwsSettings _settings;

    private AnimatedDocument? _document;
    private readonly DispatcherTimer _playTimer = new();
    private int _loopsPlayed;
    private bool _syncingSelection;
    private bool _loadingDocument;
    private bool _syncingZoomOption;
    private MagickImage? _lastCutoutMask;

    public static string RecentPath => Path.Combine(App.AppDataFolder, "recent.json");

    public MainViewModel(
        IAnimationLoader loader,
        IAnimationExporter exporter,
        IFrameOperations frameOps,
        IPaletteOptimizer palette,
        IUndoRedoService undoRedo,
        IImageSequenceImporter sequenceImporter,
        IVideoImporter videoImporter,
        MaskService maskService,
        IBedrockService bedrock,
        IRekognitionService rekognition,
        AwsSettings settings,
        LibraryViewModel library,
        TimelineViewModel timeline)
    {
        _loader = loader;
        _exporter = exporter;
        _frameOps = frameOps;
        _palette = palette;
        _undoRedo = undoRedo;
        _sequenceImporter = sequenceImporter;
        _videoImporter = videoImporter;
        _maskService = maskService;
        _bedrock = bedrock;
        _rekognition = rekognition;
        _settings = settings;
        Library = library;
        Timeline = timeline;

        _playTimer.Tick += OnPlayTick;

        Library.OpenRequested += path => _ = OpenFileAsync(path);
        Library.ExportRequested += async path => { await OpenFileAsync(path); await Export(); };
        Library.CurrentFilePathProvider = () => _document?.FilePath;
        Timeline.SelectionChanged += index => SelectedFrameIndex = index;
        Timeline.ReorderRequested += (from, to) => MoveFrame(from, to);
        Timeline.DeleteRequested += index => DeleteFrame(index);
        Timeline.DuplicateRequested += index => DuplicateFrame(index);
        Timeline.AddRequested += () => AddFrame();
        Timeline.DelayChanged += (index, ms) => SetFrameDelay(index, ms);

        LoadRecent();
    }

    public LibraryViewModel Library { get; }
    public TimelineViewModel Timeline { get; }

    // ---- Document / display ----

    [ObservableProperty] private BitmapSource? _currentFrameImage;
    [ObservableProperty] private string _documentTitle = "FrameFlow — no file open";
    [ObservableProperty] private string _metadataText = "No animation loaded.";
    [ObservableProperty] private string _statusMessage = "Ready.";
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _progressVisible;

    [ObservableProperty] private int _selectedFrameIndex = -1;

    partial void OnCurrentFrameImageChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(ZoomedWidth));
        OnPropertyChanged(nameof(ZoomedHeight));
    }

    partial void OnSelectedFrameIndexChanged(int value)
    {
        if (_syncingSelection)
            return;
        _syncingSelection = true;
        try
        {
            if (_document is not null && value >= 0 && value < _document.Frames.Count)
            {
                Timeline.SelectedIndex = value;
                SelectedFrameDelay = _document.Frames[value].DelayMilliseconds;
                UpdateCurrentFrameImage();
                UpdateLoopDisplay();
                UpdateFrameCounter();
            }
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    // ---- Playback ----

    [ObservableProperty] private bool _isPlaying;
    [ObservableProperty] private double _playbackSpeed = 1.0;
    public List<double> SpeedOptions { get; } = new() { 0.25, 0.5, 1, 1.5, 2, 4 };
    [ObservableProperty] private int _loopsPlayedDisplay;
    [ObservableProperty] private string _loopCountText = "Loop: —";

    /// <summary>Loop behaviour: "Loop" (infinite), "Once", or "PingPong" (bounce back and forth).</summary>
    [ObservableProperty] private string _loopMode = "Loop";
    public List<string> LoopModes { get; } = new() { "Loop", "Once", "PingPong" };
    private bool _pingPong;
    private int _playDirection = 1;
    private bool _previewMode;

    /// <summary>Frame rate derived from the average frame delay, e.g. "24 fps".</summary>
    [ObservableProperty] private string _fpsText = "— fps";

    /// <summary>Frame rate to apply to all frames when the user picks one (12/24/30/60).</summary>
    [ObservableProperty] private int _selectedFps = 24;
    public List<int> FpsOptions { get; } = new() { 12, 24, 30, 60 };

    /// <summary>Transport readouts shown in the top bar: "12 / 12", file name, "(12 frames)".</summary>
    [ObservableProperty] private string _frameCounterText = "– / –";
    [ObservableProperty] private string _fileNameText = "No file open";
    [ObservableProperty] private string _frameCountText = "";

    // ---- Tools (left rail) ----

    [ObservableProperty] private ToolMode _activeTool = ToolMode.Select;
    public bool IsSelectTool => ActiveTool == ToolMode.Select;
    public bool IsCropTool => ActiveTool == ToolMode.Crop;
    public bool IsDrawTool => ActiveTool == ToolMode.Draw;
    public bool IsTextTool => ActiveTool == ToolMode.Text;
    public bool IsMaskTool => ActiveTool == ToolMode.Mask;

    partial void OnActiveToolChanged(ToolMode value)
    {
        OnPropertyChanged(nameof(IsSelectTool));
        OnPropertyChanged(nameof(IsCropTool));
        OnPropertyChanged(nameof(IsDrawTool));
        OnPropertyChanged(nameof(IsTextTool));
        OnPropertyChanged(nameof(IsMaskTool));
        if (value != ToolMode.Crop)
            HasSelection = false;
        StatusMessage = value switch
        {
            ToolMode.Select => "Select: drag to pan, click a frame to select it.",
            ToolMode.Crop => "Crop: drag a rectangle on the canvas, then Crop to Selection.",
            ToolMode.Draw => "Draw: drag on the canvas to paint with the brush.",
            ToolMode.Text => "Text: click on the canvas to place the text.",
            ToolMode.Mask => "Mask: paint the area to keep, then Apply Mask (or use it as the Inpaint mask).",
            _ => StatusMessage,
        };
    }

    /// <summary>Current selection rectangle, in image pixels (crop tool / Select).</summary>
    [ObservableProperty] private int _selectionX;
    [ObservableProperty] private int _selectionY;
    [ObservableProperty] private int _selectionWidth;
    [ObservableProperty] private int _selectionHeight;
    [ObservableProperty] private bool _hasSelection;

    /// <summary>Library panel visibility (toggled from the tool rail / View menu).</summary>
    [ObservableProperty] private bool _libraryVisible;

    // ---- Transform (right panel) ----

    [ObservableProperty] private bool _aspectLink = true;
    private bool _syncingResize;
    [ObservableProperty] private double _rotateAngle;

    // ---- AI Tools (right panel) ----

    [ObservableProperty] private string _enhanceMode = "Sharpen";
    public List<string> EnhanceModes { get; } = new() { "Sharpen", "Clean", "Upscale 2×", "Upscale 4×" };
    [ObservableProperty] private string _inpaintPrompt = "";

    /// <summary>Mask-painting brush state.</summary>
    [ObservableProperty] private double _maskBrushSize = 20;
    [ObservableProperty] private double _maskFeather = 2;
    [ObservableProperty] private bool _maskInvert;
    private MagickImage? _paintedMask;

    // ---- Zoom ----

    [ObservableProperty] private double _zoomFactor = 1.0;
    [ObservableProperty] private string _zoomMode = "100%";
    [ObservableProperty] private double _customZoomPercent = 100;
    [ObservableProperty] private string _selectedZoomOption = "100%";
    public List<string> ZoomOptions { get; } = new() { "Fit", "50%", "100%", "200%", "Custom" };

    partial void OnSelectedZoomOptionChanged(string value)
    {
        if (_syncingZoomOption)
            return;
        switch (value)
        {
            case "Fit": ZoomFit(); break;
            case "50%": ZoomFactor = 0.5; ZoomMode = "50%"; break;
            case "100%": Zoom100(); break;
            case "200%": Zoom200(); break;
            case "Custom": ZoomCustom(); break;
        }
    }

    partial void OnZoomFactorChanged(double value)
    {
        OnPropertyChanged(nameof(ZoomedWidth));
        OnPropertyChanged(nameof(ZoomedHeight));
        // Sync the dropdown for exact presets only; Fit and wheel-zoomed
        // values leave it alone (setting "Custom" here would re-apply the
        // custom percent and undo a Fit).
        var preset = value switch
        {
            0.5 => "50%",
            1.0 => "100%",
            2.0 => "200%",
            _ => null,
        };
        if (preset is not null)
        {
            _syncingZoomOption = true;
            try { SelectedZoomOption = preset; }
            finally { _syncingZoomOption = false; }
        }
    }

    /// <summary>Display size of the canvas image at the current zoom.</summary>
    public double ZoomedWidth => (CurrentFrameImage?.PixelWidth ?? 0) * ZoomFactor;
    public double ZoomedHeight => (CurrentFrameImage?.PixelHeight ?? 0) * ZoomFactor;


    // ---- Edit inputs (bound in the Properties panel) ----

    [ObservableProperty] private bool _applyToAllFrames;
    [ObservableProperty] private int _cropX; [ObservableProperty] private int _cropY;
    [ObservableProperty] private int _cropWidth = 100; [ObservableProperty] private int _cropHeight = 100;
    [ObservableProperty] private int _resizeWidth = 256; [ObservableProperty] private int _resizeHeight = 256;
    [ObservableProperty] private int _rotateDegrees = 90;
    [ObservableProperty] private int _selectedFrameDelay = 100;
    [ObservableProperty] private int _loopCountOverride = -1; // -1 = use document value
    [ObservableProperty] private string _overlayText = "";
    [ObservableProperty] private string _overlayFont = "Arial";
    [ObservableProperty] private double _overlayFontSize = 24;
    [ObservableProperty] private string _overlayColor = "#FFFFFF";
    [ObservableProperty] private int _overlayX = 10; [ObservableProperty] private int _overlayY = 10;
    [ObservableProperty] private string _brushColor = "#FF0000";
    [ObservableProperty] private double _brushSize = 4;
    [ObservableProperty] private string _brushShape = "Line"; // Line | Circle
    [ObservableProperty] private int _brushX = 10; [ObservableProperty] private int _brushY = 10;
    [ObservableProperty] private int _paletteSize = 256;
    [ObservableProperty] private string _ditherChoice = "FloydSteinberg";
    public List<string> DitherOptions { get; } = new() { "None", "FloydSteinberg", "Riemersma" };
    [ObservableProperty] private string _matteColor = "#FFFFFF";
    [ObservableProperty] private ExportQuality _exportQuality = ExportQuality.Medium;
    [ObservableProperty] private bool _upscaleAllFrames;
    [ObservableProperty] private int _colorCountText;

    public ObservableCollection<string> RecentFiles { get; } = new();

    public bool HasDocument => _document is not null;

    /// <summary>Called once from MainWindow.Loaded — scans the library, no AWS.</summary>
    public void Initialize()
    {
        Library.RefreshLibrary();
        Library.RefreshRecent();
    }

    // ---- File commands ----

    [RelayCommand]
    private async Task OpenFile()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Animated images|*.gif;*.apng;*.png;*.webp|GIF animation|*.gif|APNG|*.apng;*.png|WebP|*.webp|All files|*.*",
            Multiselect = false,
        };
        if (dialog.ShowDialog() == true)
            await OpenFileAsync(dialog.FileName);
    }

    public async Task OpenFileAsync(string path)
    {
        if (!File.Exists(path))
        {
            MessageBox.Show($"File not found: {path}", "Open failed", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        IsBusy = true;
        StatusMessage = $"Opening {Path.GetFileName(path)}…";
        try
        {
            StopPlayback();
            var doc = await _loader.LoadAsync(path);
            SetDocument(doc);
            AddRecent(path);
            Library.RefreshRecent();
            StatusMessage = $"Opened {Path.GetFileName(path)} — {doc.Frames.Count} frame(s), {doc.Width}×{doc.Height}.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not open file: {ex.Message}", "Open failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Open failed.";
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Save()
    {
        if (_document is null)
            return;
        if (string.IsNullOrWhiteSpace(_document.FilePath))
        {
            await SaveAs();
            return;
        }
        await SaveToAsync(_document.FilePath);
    }

    [RelayCommand]
    private async Task SaveAs()
    {
        if (_document is null)
            return;
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = Path.GetFileName(_document.FilePath ?? "animation.gif"),
            Filter = "GIF animation|*.gif|APNG|*.apng|WebP|*.webp",
        };
        if (dialog.ShowDialog() == true)
            await SaveToAsync(dialog.FileName);
    }

    private async Task SaveToAsync(string path)
    {
        if (_document is null)
            return;
        IsBusy = true;
        try
        {
            var format = FormatDetection.FromExtension(Path.GetExtension(path));
            await _exporter.SaveAsync(_document, path, format, BuildExportOptions());
            _document.FilePath = path;
            AddRecent(path);
            DocumentTitle = $"FrameFlow — {Path.GetFileName(path)}";
            StatusMessage = $"Saved to {path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not save file: {ex.Message}", "Save failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Export() => await ExportWithFormat(null);

    /// <summary>Export, defaulting to GIF (the mockup's Export GIF button).</summary>
    [RelayCommand]
    private async Task ExportGif() => await ExportWithFormat(AnimationFormat.Gif);

    private async Task ExportWithFormat(AnimationFormat? format)
    {
        if (_document is null)
        {
            MessageBox.Show("Open an animation first.", "Export", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var defaultName = Path.GetFileNameWithoutExtension(_document.FilePath ?? "animation") + ".gif";
        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            FileName = defaultName,
            Filter = format == AnimationFormat.Gif
                ? "GIF animation|*.gif"
                : "GIF animation|*.gif|APNG|*.apng|WebP|*.webp",
        };
        if (dialog.ShowDialog() != true)
            return;
        await SaveToAsync(dialog.FileName);
    }

    [RelayCommand]
    private async Task ImportImageSequence()
    {
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Images|*.png;*.jpg;*.jpeg;*.webp;*.gif;*.bmp",
            Multiselect = true,
            Title = "Select images in frame order",
        };
        if (dialog.ShowDialog() != true || dialog.FileNames.Length == 0)
            return;
        IsBusy = true;
        try
        {
            StopPlayback();
            var doc = await _sequenceImporter.ImportAsync(dialog.FileNames.OrderBy(f => f), 100);
            SetDocument(doc);
            StatusMessage = $"Imported {doc.Frames.Count} image(s) as frames.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Import failed: {ex.Message}", "Import failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task ImportVideo()
    {
        if (!_videoImporter.IsAvailable())
        {
            MessageBox.Show("Video import needs ffmpeg on PATH. Install ffmpeg and try again.",
                "ffmpeg not found", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dialog = new Microsoft.Win32.OpenFileDialog
        {
            Filter = "Video|*.mp4;*.mov;*.mkv;*.webm;*.avi|All files|*.*",
        };
        if (dialog.ShowDialog() != true)
            return;
        IsBusy = true;
        try
        {
            StopPlayback();
            var doc = await _videoImporter.ImportAsync(dialog.FileName, 60);
            SetDocument(doc);
            StatusMessage = $"Imported {doc.Frames.Count} frame(s) from video.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Video import failed: {ex.Message}", "Import failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void OpenRecent(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
            _ = OpenFileAsync(path);
    }

    [RelayCommand]
    private void Exit() => Application.Current.Shutdown();

    [RelayCommand]
    private void OpenAwsSettings()
    {
        var vm = new AwsSettingsViewModel(_settings);
        var window = new AwsSettingsWindow(vm) { Owner = Application.Current.MainWindow };
        window.ShowDialog();
        if (vm.Saved)
        {
            Library.RefreshLibrary();
            StatusMessage = "AWS settings saved.";
        }
    }

    [RelayCommand]
    private async Task UploadToS3() => await Library.UploadCurrentToS3Async();

    // ---- Playback ----

    [RelayCommand]
    private void PlayPauseToggle()
    {
        if (IsPlaying)
            Pause();
        else
            Play();
    }

    [RelayCommand]
    private void Play()
    {
        if (_document is null || _document.Frames.Count == 0)
            return;
        if (SelectedFrameIndex < 0)
            SelectedFrameIndex = 0;
        _loopsPlayed = 0;
        _playDirection = 1;
        _previewMode = false;
        IsPlaying = true;
        ArmTimerForCurrentFrame();
        StatusMessage = "Playing…";
    }

    /// <summary>Preview: plays once from the current frame to the end, then stops (no looping).</summary>
    [RelayCommand]
    private void Preview()
    {
        if (_document is null || _document.Frames.Count == 0)
            return;
        if (SelectedFrameIndex < 0)
            SelectedFrameIndex = 0;
        _loopsPlayed = 0;
        _playDirection = 1;
        _previewMode = true;
        IsPlaying = true;
        ArmTimerForCurrentFrame();
        StatusMessage = "Previewing…";
    }

    [RelayCommand]
    private void Pause()
    {
        IsPlaying = false;
        _playTimer.Stop();
        StatusMessage = "Paused.";
    }

    [RelayCommand]
    private void Stop()
    {
        StopPlayback();
        if (_document is not null && _document.Frames.Count > 0)
            SelectedFrameIndex = 0;
    }

    [RelayCommand]
    private void StepForward() => Step(1);

    [RelayCommand]
    private void StepBack() => Step(-1);

    private void Step(int delta)
    {
        if (_document is null || _document.Frames.Count == 0)
            return;
        Pause();
        var next = SelectedFrameIndex + delta;
        if (next < 0) next = _document.Frames.Count - 1;
        if (next >= _document.Frames.Count) next = 0;
        SelectedFrameIndex = next;
    }

    private void StopPlayback()
    {
        IsPlaying = false;
        _playTimer.Stop();
    }

    private void OnPlayTick(object? sender, EventArgs e)
    {
        if (_document is null || _document.Frames.Count == 0)
        {
            StopPlayback();
            return;
        }
        var next = SelectedFrameIndex + _playDirection;
        if (_pingPong)
        {
            if (next >= _document.Frames.Count)
            {
                _playDirection = -1;
                next = Math.Max(0, _document.Frames.Count - 2);
            }
            else if (next < 0)
            {
                _playDirection = 1;
                next = Math.Min(1, _document.Frames.Count - 1);
            }
            SelectedFrameIndex = next;
            ArmTimerForCurrentFrame();
            return;
        }
        if (next >= _document.Frames.Count)
        {
            if (_previewMode)
            {
                StopPlayback();
                SelectedFrameIndex = _document.Frames.Count - 1;
                StatusMessage = "Preview finished.";
                return;
            }
            next = 0;
            _loopsPlayed++;
            LoopsPlayedDisplay = _loopsPlayed;
            var limit = LoopCountOverride >= 0 ? LoopCountOverride : _document.LoopCount;
            if (limit > 0 && _loopsPlayed >= limit)
            {
                StopPlayback();
                SelectedFrameIndex = 0;
                StatusMessage = $"Finished {limit} loop(s).";
                return;
            }
        }
        SelectedFrameIndex = next;
        ArmTimerForCurrentFrame();
    }

    private void ArmTimerForCurrentFrame()
    {
        if (_document is null || SelectedFrameIndex < 0 || SelectedFrameIndex >= _document.Frames.Count)
            return;
        var delay = Math.Max(20, _document.Frames[SelectedFrameIndex].DelayMilliseconds);
        _playTimer.Interval = TimeSpan.FromMilliseconds(delay / Math.Max(0.25, PlaybackSpeed));
        _playTimer.Start();
    }

    partial void OnPlaybackSpeedChanged(double value)
    {
        if (IsPlaying)
            ArmTimerForCurrentFrame();
    }

    partial void OnLoopModeChanged(string value)
    {
        _pingPong = value == "PingPong";
        _playDirection = 1;
        LoopCountOverride = value switch
        {
            "Loop" => 0,       // 0 = infinite
            "Once" => 1,
            "PingPong" => 0,   // infinite, bouncing
            _ => LoopCountOverride,
        };
        UpdateLoopDisplay();
    }

    partial void OnSelectedFpsChanged(int value)
    {
        if (_document is null || value <= 0 || _loadingDocument)
            return;
        PushUndo();
        var delay = Math.Max(10, (int)Math.Round(1000.0 / value));
        foreach (var frame in _document.Frames)
            frame.DelayMilliseconds = delay;
        Timeline.Refresh(_document);
        UpdateFpsText();
        StatusMessage = $"Frame rate set to {value} fps ({delay} ms per frame).";
    }

    partial void OnResizeWidthChanged(int value)
    {
        if (_syncingResize || !AspectLink || _document is null || value <= 0 || _document.Width <= 0)
            return;
        _syncingResize = true;
        try
        {
            ResizeHeight = (int)Math.Round(value * (double)_document.Height / _document.Width);
        }
        finally
        {
            _syncingResize = false;
        }
    }

    partial void OnResizeHeightChanged(int value)
    {
        if (_syncingResize || !AspectLink || _document is null || value <= 0 || _document.Height <= 0)
            return;
        _syncingResize = true;
        try
        {
            ResizeWidth = (int)Math.Round(value * (double)_document.Width / _document.Height);
        }
        finally
        {
            _syncingResize = false;
        }
    }

    // ---- Zoom ----

    [RelayCommand]
    private void ZoomFit()
    {
        if (_document is null || _document.Width == 0 || _document.Height == 0)
            return;
        ZoomFactor = Math.Min(900.0 / _document.Width, 650.0 / _document.Height);
        ZoomMode = "Fit";
        _syncingZoomOption = true;
        try { SelectedZoomOption = "Fit"; }
        finally { _syncingZoomOption = false; }
    }

    [RelayCommand]
    private void Zoom100() { ZoomFactor = 1.0; ZoomMode = "100%"; }

    [RelayCommand]
    private void Zoom200() { ZoomFactor = 2.0; ZoomMode = "200%"; }

    [RelayCommand]
    private void ZoomCustom()
    {
        ZoomFactor = Math.Clamp(CustomZoomPercent / 100.0, 0.1, 8.0);
        ZoomMode = "Custom";
    }

    // ---- Undo / Redo ----

    [RelayCommand]
    private void Undo()
    {
        if (_document is null || !_undoRedo.CanUndo)
            return;
        var previous = _undoRedo.Undo(_document);
        if (previous is not null)
        {
            SetDocument(previous, keepUndoStack: true);
            StatusMessage = "Undid last change.";
        }
    }

    [RelayCommand]
    private void Redo()
    {
        if (_document is null || !_undoRedo.CanRedo)
            return;
        var next = _undoRedo.Redo(_document);
        if (next is not null)
        {
            SetDocument(next, keepUndoStack: true);
            StatusMessage = "Redid change.";
        }
    }

    private void PushUndo()
    {
        if (_document is not null)
            _undoRedo.Push(_document.Clone());
    }

    // ---- Frame editing ----

    private AnimatedFrame? CurrentFrame =>
        _document is not null && SelectedFrameIndex >= 0 && SelectedFrameIndex < _document.Frames.Count
            ? _document.Frames[SelectedFrameIndex]
            : null;

    private bool RequireDocument() => _document is not null;

    private void AfterEdit(string message)
    {
        Timeline.Refresh(_document);
        UpdateCurrentFrameImage();
        UpdateMetadataText();
        UpdateFpsText();
        UpdateFrameCounter();
        OnPropertyChanged(nameof(HasDocument));
        StatusMessage = message;
    }

    [RelayCommand]
    private void Crop()
    {
        if (!RequireDocument() || _document is null)
            return;
        if (CropWidth <= 0 || CropHeight <= 0)
        {
            MessageBox.Show("Crop width and height must be positive.", "Crop", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PushUndo();
        _frameOps.Crop(_document, new MagickGeometry(CropX, CropY, CropWidth, CropHeight), ApplyToAllFrames, SelectedFrameIndex);
        AfterEdit($"Cropped {(ApplyToAllFrames ? "all frames" : "current frame")}.");
    }

    [RelayCommand]
    private void Resize()
    {
        if (!RequireDocument() || _document is null)
            return;
        if (ResizeWidth <= 0 || ResizeHeight <= 0)
        {
            MessageBox.Show("Resize width and height must be positive.", "Resize", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PushUndo();
        _frameOps.Resize(_document, ResizeWidth, ResizeHeight, ApplyToAllFrames, SelectedFrameIndex);
        _document.Width = ResizeWidth;
        _document.Height = ResizeHeight;
        AfterEdit($"Resized to {ResizeWidth}×{ResizeHeight}.");
    }

    [RelayCommand]
    private void Rotate(string? degreesText)
    {
        if (!RequireDocument() || _document is null)
            return;
        var degrees = int.TryParse(degreesText, out var d) ? d : RotateDegrees;
        PushUndo();
        _frameOps.Rotate(_document, degrees, ApplyToAllFrames, SelectedFrameIndex);
        AfterEdit($"Rotated {degrees}°.");
    }

    [RelayCommand]
    private void FlipHorizontal()
    {
        if (!RequireDocument() || _document is null)
            return;
        PushUndo();
        _frameOps.FlipHorizontal(_document, ApplyToAllFrames, SelectedFrameIndex);
        AfterEdit("Flipped horizontally.");
    }

    [RelayCommand]
    private void FlipVertical()
    {
        if (!RequireDocument() || _document is null)
            return;
        PushUndo();
        _frameOps.FlipVertical(_document, ApplyToAllFrames, SelectedFrameIndex);
        AfterEdit("Flipped vertically.");
    }

    [RelayCommand]
    private void SetDelay()
    {
        if (!RequireDocument() || _document is null || SelectedFrameIndex < 0)
            return;
        PushUndo();
        _frameOps.SetDelay(_document, SelectedFrameIndex, Math.Max(10, SelectedFrameDelay));
        Timeline.Refresh(_document);
        StatusMessage = $"Frame {SelectedFrameIndex + 1} delay set to {SelectedFrameDelay} ms.";
    }

    [RelayCommand]
    private void ApplyLoopCount()
    {
        if (_document is null)
            return;
        PushUndo();
        _document.LoopCount = Math.Max(0, LoopCountOverride);
        UpdateLoopDisplay();
        StatusMessage = $"Loop count set to {_document.LoopCount} (0 = infinite).";
    }

    [RelayCommand]
    private void AddFrame()
    {
        if (!RequireDocument() || _document is null)
            return;
        PushUndo();
        var blank = new MagickImage(MagickColors.Transparent, _document.Width, _document.Height);
        var frame = new AnimatedFrame(blank, 100);
        var at = SelectedFrameIndex >= 0 ? SelectedFrameIndex + 1 : _document.Frames.Count;
        _document.Frames.Insert(at, frame);
        AfterEdit("Added blank frame.");
        SelectedFrameIndex = at;
    }

    [RelayCommand]
    private void DeleteFrame(int index)
    {
        if (!RequireDocument() || _document is null)
            return;
        if (index < 0 || index >= _document.Frames.Count)
            index = SelectedFrameIndex;
        if (index < 0 || index >= _document.Frames.Count)
            return;
        if (_document.Frames.Count <= 1)
        {
            MessageBox.Show("Cannot delete the last frame.", "Delete frame", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        PushUndo();
        _document.RemoveAt(index);
        AfterEdit($"Deleted frame {index + 1}.");
        SelectedFrameIndex = Math.Min(index, _document.Frames.Count - 1);
    }

    [RelayCommand]
    private void DuplicateFrame(int index)
    {
        if (!RequireDocument() || _document is null)
            return;
        if (index < 0 || index >= _document.Frames.Count)
            index = SelectedFrameIndex;
        if (index < 0 || index >= _document.Frames.Count)
            return;
        PushUndo();
        _document.DuplicateAt(index);
        AfterEdit($"Duplicated frame {index + 1}.");
        SelectedFrameIndex = index + 1;
    }

    private void MoveFrame(int from, int to)
    {
        if (_document is null || from < 0 || from >= _document.Frames.Count || to < 0 || to >= _document.Frames.Count)
            return;
        PushUndo();
        _document.Move(from, to);
        Timeline.Refresh(_document);
        SelectedFrameIndex = to;
        UpdateCurrentFrameImage();
        StatusMessage = $"Moved frame {from + 1} to position {to + 1}.";
    }

    // ---- Text overlay & brush ----

    [RelayCommand]
    private void AddTextOverlay()
    {
        if (CurrentFrame is null || string.IsNullOrWhiteSpace(OverlayText))
        {
            MessageBox.Show("Enter overlay text first.", "Text overlay", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        try
        {
            new Drawables()
                .Font(OverlayFont)
                .FontPointSize(OverlayFontSize)
                .FillColor(new MagickColor(OverlayColor))
                .Text(OverlayX, OverlayY, OverlayText)
                .Draw(CurrentFrame.Image);
            AfterEdit("Added text overlay.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not draw text (check font name/color): {ex.Message}", "Text overlay",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    [RelayCommand]
    private void DrawBrush()
    {
        if (CurrentFrame is null)
            return;
        PushUndo();
        try
        {
            var draw = new Drawables()
                .StrokeColor(new MagickColor(BrushColor))
                .FillColor(new MagickColor(BrushColor))
                .StrokeWidth(BrushSize);
            if (BrushShape.Equals("Circle", StringComparison.OrdinalIgnoreCase))
            {
                var r = Math.Max(1, (int)BrushSize * 4);
                draw.Circle(BrushX, BrushY, BrushX + r, BrushY);
            }
            else
            {
                draw.Line(BrushX, BrushY, BrushX + (int)BrushSize * 10, BrushY + (int)BrushSize * 10);
            }
            draw.Draw(CurrentFrame.Image);
            AfterEdit($"Drew {BrushShape} at ({BrushX}, {BrushY}).");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not draw: {ex.Message}", "Brush", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    // ---- Palette optimizer ----

    [RelayCommand]
    private void ApplyPalette()
    {
        if (!RequireDocument() || _document is null)
            return;
        PushUndo();
        var targets = ApplyToAllFrames ? _document.Frames : (CurrentFrame is null ? new List<AnimatedFrame>() : new List<AnimatedFrame> { CurrentFrame });
        var totalBefore = 0;
        foreach (var frame in targets)
        {
            totalBefore += _palette.CountColors(frame.Image);
            var quantized = _palette.Quantize(frame.Image, PaletteSize, DitherChoice);
            frame.Image.Dispose();
            frame.Image = quantized;
        }
        ColorCountText = targets.Count > 0 ? _palette.CountColors(targets[0].Image) : 0;
        AfterEdit($"Quantized {(ApplyToAllFrames ? "all frames" : "current frame")} to {PaletteSize} colors ({DitherChoice}).");
    }

    // ---- Smart cutout (Rekognition -> mask -> Bedrock remove-background) ----

    [RelayCommand]
    private async Task SmartCutout()
    {
        if (CurrentFrame is null || _document is null)
        {
            MessageBox.Show("Open an animation and select a frame first.", "Smart cutout",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsBusy = true;
        ProgressVisible = true;
        ProgressValue = 10;
        StatusMessage = "Detecting the main subject…";
        try
        {
            var png = CurrentFrame.Image.ToByteArray(MagickFormat.Png);
            var objects = await _rekognition.DetectObjectsAsync(png);
            var largest = objects.OrderByDescending(o => o.Width * o.Height).FirstOrDefault();
            if (largest is null)
            {
                MessageBox.Show("Rekognition found no objects in this frame.", "Smart cutout",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            var w = CurrentFrame.Image.Width;
            var h = CurrentFrame.Image.Height;
            var x = (int)(largest.Left * w);
            var y = (int)(largest.Top * h);
            var bw = Math.Max(1, (int)(largest.Width * w));
            var bh = Math.Max(1, (int)(largest.Height * h));

            StatusMessage = $"Subject: {largest.Name} ({largest.Confidence:P0}). Removing background…";
            ProgressValue = 40;

            // Core mask: white rectangle over the detected box, feathered edges.
            var mask = new MagickImage(MagickColors.Black, w, h);
            new Drawables().FillColor(MagickColors.White).Rectangle(x, y, x + bw, y + bh).Draw(mask);
            mask = _maskService.Feather(mask, 2.0);
            _lastCutoutMask?.Dispose();
            _lastCutoutMask = (MagickImage)mask.Clone();

            var resultBytes = await _bedrock.RemoveBackgroundAsync(png);
            ProgressValue = 80;
            using var resultImage = new MagickImage(resultBytes);
            var masked = _maskService.ApplyMask(resultImage, mask);
            mask.Dispose();

            PushUndo();
            CurrentFrame.Image.Dispose();
            CurrentFrame.Image = masked;
            AfterEdit($"Smart cutout applied ({largest.Name}). Use Propagate Mask to apply it to all frames.");
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Smart cutout failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Smart cutout failed.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Smart cutout failed: {ex.Message}", "Smart cutout failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ProgressVisible = false;
            ProgressValue = 0;
        }
    }

    [RelayCommand]
    private void PropagateMask()
    {
        if (_document is null || _lastCutoutMask is null)
        {
            MessageBox.Show("Run Smart Cutout on one frame first — that creates the mask to propagate.",
                "Propagate mask", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        foreach (var frame in _document.Frames)
        {
            using var mask = (MagickImage)_lastCutoutMask.Clone();
            if (mask.Width != frame.Image.Width || mask.Height != frame.Image.Height)
                mask.Resize(frame.Image.Width, frame.Image.Height);
            var masked = _maskService.ApplyMask(frame.Image, mask);
            frame.Image.Dispose();
            frame.Image = masked;
        }
        AfterEdit("Propagated cutout mask to all frames.");
    }

    // ---- Upscale (Bedrock) ----

    [RelayCommand]
    private async Task Upscale(string? scaleText)
    {
        if (!RequireDocument() || _document is null || CurrentFrame is null)
        {
            MessageBox.Show("Open an animation and select a frame first.", "Upscale",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var scale = int.TryParse(scaleText, out var s) && (s == 2 || s == 4) ? s : 2;
        IsBusy = true;
        ProgressVisible = true;
        ProgressValue = 0;
        StatusMessage = $"Upscaling {scale}× via Bedrock…";
        try
        {
            var targets = UpscaleAllFrames ? _document.Frames.ToList()
                : new List<AnimatedFrame> { CurrentFrame };
            BitmapSource? before = null;
            BitmapSource? after = null;
            for (var i = 0; i < targets.Count; i++)
            {
                var frame = targets[i];
                var isCurrent = ReferenceEquals(frame, CurrentFrame);
                if (isCurrent)
                    before = TimelineViewModel.ToBitmapSource(frame.Image);
                var png = frame.Image.ToByteArray(MagickFormat.Png);
                var upscaledBytes = await _bedrock.UpscaleAsync(png, scale);
                var upscaled = new MagickImage(upscaledBytes);
                if (isCurrent)
                    after = TimelineViewModel.ToBitmapSource(upscaled);
                PushUndoOncePerRun(i);
                frame.Image.Dispose();
                frame.Image = upscaled;
                ProgressValue = (i + 1) * 100.0 / targets.Count;
                StatusMessage = $"Upscaled {i + 1}/{targets.Count} frame(s) {scale}×.";
            }
            _document.Width = targets[0].Image.Width;
            _document.Height = targets[0].Image.Height;
            AfterEdit($"Upscaled {(UpscaleAllFrames ? "all frames" : "current frame")} {scale}×.");
            if (before is not null && after is not null)
            {
                var preview = new UpscalePreviewWindow(before, after, $"Upscale {scale}× — before / after")
                {
                    Owner = Application.Current.MainWindow,
                };
                preview.ShowDialog();
            }
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Upscale failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Upscale failed.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Upscale failed: {ex.Message}", "Upscale failed", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ProgressVisible = false;
            ProgressValue = 0;
        }
    }

    private void PushUndoOncePerRun(int index)
    {
        if (index == 0)
            PushUndo();
    }

    // ---- Tools: selection, crop, draw, text, mask (canvas-driven) ----

    [RelayCommand]
    private void SetTool(string? tool)
    {
        if (Enum.TryParse<ToolMode>(tool, out var mode))
            ActiveTool = mode;
    }

    [RelayCommand]
    private void SetLoopMode(string? mode)
    {
        if (mode is "Loop" or "Once" or "PingPong")
            LoopMode = mode;
    }

    [RelayCommand]
    private void ToggleLibrary() => LibraryVisible = !LibraryVisible;

    [RelayCommand]
    private void About()
    {
        MessageBox.Show(
            "FrameFlow — animated image editor for GIF, APNG and WebP.\n\n" +
            "Open an animation, edit frames on the timeline, and export it back out.\n" +
            "AI tools (background removal, upscale, inpaint, smart cutout) use AWS Bedrock and Rekognition in us-east-2.",
            "About FrameFlow", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>Sets the selection rectangle (image pixels) from a canvas drag.</summary>
    public void SetSelectionRect(int x, int y, int width, int height)
    {
        if (_document is null)
            return;
        SelectionX = Math.Clamp(x, 0, Math.Max(0, _document.Width - 1));
        SelectionY = Math.Clamp(y, 0, Math.Max(0, _document.Height - 1));
        SelectionWidth = Math.Clamp(width, 1, _document.Width - SelectionX);
        SelectionHeight = Math.Clamp(height, 1, _document.Height - SelectionY);
        HasSelection = true;
    }

    public void ClearSelection() => HasSelection = false;

    [RelayCommand]
    private void CropToSelection()
    {
        if (!HasSelection)
        {
            MessageBox.Show("Drag a rectangle on the canvas first (Crop tool).", "Crop to Selection",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        CropX = SelectionX;
        CropY = SelectionY;
        CropWidth = SelectionWidth;
        CropHeight = SelectionHeight;
        Crop();
        HasSelection = false;
    }

    [RelayCommand]
    private void ResetTransform()
    {
        if (_document is null)
            return;
        CropX = 0;
        CropY = 0;
        CropWidth = _document.Width;
        CropHeight = _document.Height;
        ResizeWidth = _document.Width;
        ResizeHeight = _document.Height;
        RotateAngle = 0;
        HasSelection = false;
        Zoom100();
        StatusMessage = "Transform reset.";
    }

    [RelayCommand]
    private void RotateStep(string? direction)
    {
        var delta = direction == "-90" ? -90 : 90;
        RotateAngle = (RotateAngle + delta + 360) % 360;
        Rotate(delta.ToString());
    }

    /// <summary>Freehand stroke on the current frame, from canvas points in image pixels.</summary>
    public void DrawStroke(IReadOnlyList<(int X, int Y)> points)
    {
        if (CurrentFrame is null || points.Count == 0)
            return;
        PushUndo();
        try
        {
            var draw = new Drawables()
                .StrokeColor(new MagickColor(BrushColor))
                .FillColor(new MagickColor(BrushColor))
                .StrokeWidth(BrushSize);
            for (var i = 1; i < points.Count; i++)
                draw.Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
            if (points.Count == 1)
                draw.Circle(points[0].X, points[0].Y, points[0].X + Math.Max(1, (int)BrushSize), points[0].Y);
            draw.Draw(CurrentFrame.Image);
            AfterEdit("Drew on frame.");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Could not draw: {ex.Message}", "Brush", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>Places the overlay text at a canvas click (image pixels).</summary>
    public void PlaceTextAt(int x, int y)
    {
        OverlayX = x;
        OverlayY = y;
        if (string.IsNullOrWhiteSpace(OverlayText))
        {
            StatusMessage = "Type the text in the Text tool settings, then click on the canvas to place it.";
            return;
        }
        AddTextOverlay();
    }

    // ---- Mask painting ----

    private void EnsurePaintedMask()
    {
        if (_document is null)
            return;
        if (_paintedMask is null || _paintedMask.Width != _document.Width || _paintedMask.Height != _document.Height)
        {
            _paintedMask?.Dispose();
            _paintedMask = new MagickImage(MagickColors.Black, _document.Width, _document.Height);
        }
    }

    /// <summary>Paints white strokes onto the mask from canvas points in image pixels.</summary>
    public void PaintMaskStroke(IReadOnlyList<(int X, int Y)> points)
    {
        if (_document is null || points.Count == 0)
            return;
        EnsurePaintedMask();
        if (_paintedMask is null)
            return;
        var r = Math.Max(1, (int)Math.Round(MaskBrushSize / 2));
        var draw = new Drawables()
            .StrokeColor(MagickColors.White)
            .FillColor(MagickColors.White)
            .StrokeWidth(MaskBrushSize);
        for (var i = 1; i < points.Count; i++)
            draw.Line(points[i - 1].X, points[i - 1].Y, points[i].X, points[i].Y);
        foreach (var (x, y) in points)
            draw.Circle(x, y, x + r, y);
        draw.Draw(_paintedMask);
    }

    [RelayCommand]
    private void ClearMask()
    {
        _paintedMask?.Dispose();
        _paintedMask = null;
        StatusMessage = "Mask cleared.";
    }

    [RelayCommand]
    private void InvertMask()
    {
        if (_paintedMask is null)
        {
            MessageBox.Show("Paint a mask first (Mask tool).", "Invert mask",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var inverted = _maskService.Invert(_paintedMask);
        _paintedMask.Dispose();
        _paintedMask = inverted;
        StatusMessage = "Mask inverted.";
    }

    [RelayCommand]
    private void ApplyMask()
    {
        if (CurrentFrame is null || _document is null)
            return;
        if (_paintedMask is null)
        {
            MessageBox.Show("Paint a mask first (Mask tool) — white keeps, black removes.",
                "Apply mask", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        PushUndo();
        using var mask = _maskService.Feather(_paintedMask, MaskFeather);
        var final = MaskInvert ? _maskService.Invert(mask) : mask;
        var masked = _maskService.ApplyMask(CurrentFrame.Image, final);
        if (!ReferenceEquals(final, mask))
            final.Dispose();
        CurrentFrame.Image.Dispose();
        CurrentFrame.Image = masked;
        AfterEdit("Applied mask to current frame.");
    }

    /// <summary>Sets one frame's delay (used by the timeline's inline delay editor).</summary>
    public void SetFrameDelay(int index, int delayMs)
    {
        if (_document is null || index < 0 || index >= _document.Frames.Count)
            return;
        PushUndo();
        _frameOps.SetDelay(_document, index, Math.Clamp(delayMs, 10, 10000));
        Timeline.Refresh(_document);
        UpdateFpsText();
        StatusMessage = $"Frame {index + 1} delay set to {delayMs} ms.";
    }

    // ---- AI Tools: Remove Background / Enhance / Inpaint ----

    [RelayCommand]
    private async Task RemoveBackground()
    {
        if (CurrentFrame is null || _document is null)
        {
            MessageBox.Show("Open an animation and select a frame first.", "Remove background",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsBusy = true;
        ProgressVisible = true;
        StatusMessage = "Removing background via Bedrock…";
        try
        {
            var png = CurrentFrame.Image.ToByteArray(MagickFormat.Png);
            var resultBytes = await _bedrock.RemoveBackgroundAsync(png);
            using var resultImage = new MagickImage(resultBytes);
            PushUndo();
            CurrentFrame.Image.Dispose();
            CurrentFrame.Image = (MagickImage)resultImage.Clone();
            AfterEdit("Background removed (current frame).");
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Remove background failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Remove background failed.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Remove background failed: {ex.Message}", "Remove background failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ProgressVisible = false;
        }
    }

    [RelayCommand]
    private async Task Enhance()
    {
        if (CurrentFrame is null || _document is null)
            return;
        switch (EnhanceMode)
        {
            case "Upscale 2×":
                await Upscale("2");
                return;
            case "Upscale 4×":
                await Upscale("4");
                return;
        }
        IsBusy = true;
        StatusMessage = $"Enhancing ({EnhanceMode})…";
        try
        {
            var enhancer = new EnhanceService();
            var enhanced = EnhanceMode == "Clean"
                ? enhancer.Clean(CurrentFrame.Image)
                : enhancer.Sharpen(CurrentFrame.Image);
            PushUndo();
            CurrentFrame.Image.Dispose();
            CurrentFrame.Image = enhanced;
            AfterEdit($"Enhanced current frame ({EnhanceMode}).");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Enhance failed: {ex.Message}", "Enhance failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private async Task Inpaint()
    {
        if (CurrentFrame is null || _document is null)
        {
            MessageBox.Show("Open an animation and select a frame first.", "Inpaint",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        var mask = _paintedMask ?? _lastCutoutMask;
        if (mask is null)
        {
            MessageBox.Show("Paint a mask first (Mask tool, white = repaint) or run Smart Cutout — Inpaint needs a mask.",
                "Inpaint", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        IsBusy = true;
        ProgressVisible = true;
        StatusMessage = "Inpainting via Bedrock…";
        try
        {
            var png = CurrentFrame.Image.ToByteArray(MagickFormat.Png);
            using var maskCopy = (MagickImage)mask.Clone();
            if (maskCopy.Width != CurrentFrame.Image.Width || maskCopy.Height != CurrentFrame.Image.Height)
                maskCopy.Resize(CurrentFrame.Image.Width, CurrentFrame.Image.Height);
            var maskPng = maskCopy.ToByteArray(MagickFormat.Png);
            var resultBytes = await _bedrock.InpaintAsync(png, maskPng, InpaintPrompt);
            using var resultImage = new MagickImage(resultBytes);
            PushUndo();
            CurrentFrame.Image.Dispose();
            CurrentFrame.Image = (MagickImage)resultImage.Clone();
            AfterEdit("Inpainted current frame.");
        }
        catch (AwsServiceException ex)
        {
            MessageBox.Show(ex.Message, "Inpaint failed", MessageBoxButton.OK, MessageBoxImage.Error);
            StatusMessage = "Inpaint failed.";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Inpaint failed: {ex.Message}", "Inpaint failed",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            IsBusy = false;
            ProgressVisible = false;
        }
    }

    // ---- Helpers ----

    private ExportOptions BuildExportOptions() => new()
    {
        Quality = ExportQuality,
        GifPaletteSize = PaletteSize,
        GifDither = DitherChoice,
        GifMatteColor = MatteColor,
        PreserveAlpha = true,
    };

    private void SetDocument(AnimatedDocument doc, bool keepUndoStack = false)
    {
        if (!keepUndoStack)
            _undoRedo.Clear();
        _document = doc;
        _loopsPlayed = 0;
        LoopsPlayedDisplay = 0;
        LoopCountOverride = doc.LoopCount;
        ResizeWidth = doc.Width;
        ResizeHeight = doc.Height;
        CropWidth = doc.Width;
        CropHeight = doc.Height;
        // Show the document's actual frame rate in the fps picker without
        // rewriting all delays (guarded: OnSelectedFpsChanged would do that).
        _loadingDocument = true;
        try
        {
            if (doc.Frames.Count > 0)
            {
                var avg = doc.Frames.Average(f => f.DelayMilliseconds);
                var fps = avg > 0 ? (int)Math.Round(1000.0 / avg) : 24;
                SelectedFps = FpsOptions.OrderBy(f => Math.Abs(f - fps)).First();
            }
        }
        finally
        {
            _loadingDocument = false;
        }
        DocumentTitle = $"FrameFlow — {Path.GetFileName(doc.FilePath ?? "untitled")} ({doc.Format})";
        FileNameText = Path.GetFileName(doc.FilePath ?? "untitled");
        FrameCountText = $"({doc.Frames.Count} frames)";
        Timeline.Refresh(doc);
        SelectedFrameIndex = doc.Frames.Count > 0 ? 0 : -1;
        UpdateCurrentFrameImage();
        UpdateMetadataText();
        UpdateLoopDisplay();
        UpdateFpsText();
        UpdateFrameCounter();
        OnPropertyChanged(nameof(HasDocument));
    }

    private void UpdateCurrentFrameImage()
    {
        if (CurrentFrame is null)
        {
            CurrentFrameImage = null;
            return;
        }
        try
        {
            CurrentFrameImage = TimelineViewModel.ToBitmapSource(CurrentFrame.Image);
        }
        catch
        {
            CurrentFrameImage = null;
        }
    }

    private void UpdateMetadataText()
    {
        if (_document is null)
        {
            MetadataText = "No animation loaded.";
            return;
        }
        var m = _document.Metadata;
        MetadataText = m is null
            ? $"Format: {_document.Format}\nSize: {_document.Width}×{_document.Height}\nFrames: {_document.Frames.Count}\nLoop count: {_document.LoopCount} (0 = infinite)\nPath: {_document.FilePath ?? "—"}"
            : $"Format: {m.FormatName}\nSize: {m.Width}×{m.Height}\nFrames: {m.FrameCount}\nFile size: {m.FileSizeBytes / 1024.0:F1} KB\nColor depth: {m.ColorDepth}\nLoop count: {m.LoopCount} (0 = infinite)\nPath: {_document.FilePath ?? "—"}";
    }

    private void UpdateLoopDisplay()
    {
        if (_document is null)
        {
            LoopCountText = "Loop: —";
            return;
        }
        var limit = LoopCountOverride >= 0 ? LoopCountOverride : _document.LoopCount;
        LoopCountText = limit == 0
            ? $"Loop: infinite (played {_loopsPlayed})"
            : $"Loop: {_loopsPlayed}/{limit}";
    }

    private void UpdateFpsText()
    {
        if (_document is null || _document.Frames.Count == 0)
        {
            FpsText = "— fps";
            return;
        }
        var avg = _document.Frames.Average(f => f.DelayMilliseconds);
        FpsText = avg > 0 ? $"{Math.Round(1000.0 / avg)} fps" : "— fps";
    }

    private void UpdateFrameCounter()
    {
        FrameCounterText = _document is null || _document.Frames.Count == 0
            ? "– / –"
            : $"{SelectedFrameIndex + 1} / {_document.Frames.Count}";
    }

    // ---- Recent files (%APPDATA%\FrameFlow\recent.json, max 10) ----

    public static List<string> LoadRecentPaths()
    {
        try
        {
            if (File.Exists(RecentPath))
            {
                var list = JsonSerializer.Deserialize<List<string>>(File.ReadAllText(RecentPath));
                return list?.Where(File.Exists).Take(10).ToList() ?? new List<string>();
            }
        }
        catch
        {
            // Corrupt recent file: start fresh.
        }
        return new List<string>();
    }

    private void LoadRecent()
    {
        RecentFiles.Clear();
        foreach (var path in LoadRecentPaths())
            RecentFiles.Add(path);
    }

    private void AddRecent(string path)
    {
        RecentFiles.Remove(path);
        RecentFiles.Insert(0, path);
        while (RecentFiles.Count > 10)
            RecentFiles.RemoveAt(RecentFiles.Count - 1);
        try
        {
            Directory.CreateDirectory(App.AppDataFolder);
            File.WriteAllText(RecentPath, JsonSerializer.Serialize(RecentFiles.ToList()));
        }
        catch
        {
            // Recent list is best-effort.
        }
    }
}
