using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using FrameFlow.App.ViewModels;
using MahApps.Metro.Controls;

namespace FrameFlow.App.Views;

public partial class MainWindow : MetroWindow
{
    private readonly Rectangle _selectionRect;
    private readonly Rectangle[] _handles = new Rectangle[8];
    private readonly Polyline _strokePreview = new()
    {
        Stroke = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
        StrokeThickness = 2,
        IsHitTestVisible = false,
    };

    private bool _dragging;
    private Point _dragStartDisplay;
    private Point _panStart;
    private double _scrollHStart;
    private double _scrollVStart;
    private readonly List<(int X, int Y)> _strokePoints = new();

    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;

        // Keep the selection overlay in sync when zoom/selection change from the toolbar.
        viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(MainViewModel.ZoomFactor)
                or nameof(MainViewModel.SelectionX) or nameof(MainViewModel.SelectionY)
                or nameof(MainViewModel.SelectionWidth) or nameof(MainViewModel.SelectionHeight)
                or nameof(MainViewModel.HasSelection) or nameof(MainViewModel.CurrentFrameImage))
                UpdateSelectionOverlay();
        };
        // Cyan dashed selection rectangle + 8 white handles, drawn over the frame.
        _selectionRect = new Rectangle
        {
            Stroke = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
            StrokeThickness = 1.5,
            StrokeDashArray = new DoubleCollection { 4, 2 },
            Fill = Brushes.Transparent,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
        };
        SelectionCanvas.Children.Add(_selectionRect);
        for (var i = 0; i < _handles.Length; i++)
        {
            _handles[i] = new Rectangle
            {
                Width = 10,
                Height = 10,
                Fill = Brushes.White,
                Stroke = new SolidColorBrush(Color.FromRgb(0x00, 0xE5, 0xFF)),
                StrokeThickness = 1.5,
                IsHitTestVisible = false,
                Visibility = Visibility.Collapsed,
            };
            SelectionCanvas.Children.Add(_handles[i]);
        }
        SelectionCanvas.Children.Add(_strokePreview);
    }

    private void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.Initialize();
    }

    // ---- Custom title bar (ShowTitleBar="False") ----

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        // Don't start a drag when the click landed on a menu, button or other control.
        DependencyObject? current = (DependencyObject)e.OriginalSource;
        while (current is not null)
        {
            if (current is System.Windows.Controls.Menu
                or System.Windows.Controls.MenuItem
                or System.Windows.Controls.Button
                or System.Windows.Controls.ComboBox)
                return;
            current = VisualTreeHelper.GetParent(current);
        }
        if (e.ClickCount == 2)
        {
            MaximizeButton_Click(sender, e);
            return;
        }
        try
        {
            DragMove();
        }
        catch
        {
            // DragMove throws if called while the window is maximised; ignore.
        }
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    // ---- Drag-drop open ----

    private void MainWindow_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop)
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        if (DataContext is not MainViewModel vm)
            return;
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
            return;
        var files = (string[])e.Data.GetData(DataFormats.FileDrop);
        var first = files.FirstOrDefault(f =>
            new[] { ".gif", ".apng", ".png", ".webp" }
                .Contains(System.IO.Path.GetExtension(f), StringComparer.OrdinalIgnoreCase));
        if (first is not null)
            await vm.OpenFileAsync(first);
    }

    // ---- Canvas interaction ----

    private MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Converts a point in overlay-canvas (display) pixels to image pixels.</summary>
    private (int X, int Y) ToImageCoords(Point display)
    {
        var vm = Vm;
        if (vm is null || vm.ZoomFactor <= 0)
            return (0, 0);
        var image = vm.CurrentFrameImage;
        if (image is null)
            return (0, 0);
        var x = (int)Math.Round(display.X / vm.ZoomFactor);
        var y = (int)Math.Round(display.Y / vm.ZoomFactor);
        return (Math.Clamp(x, 0, image.PixelWidth - 1), Math.Clamp(y, 0, image.PixelHeight - 1));
    }

    private void CanvasHost_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        var vm = Vm;
        if (vm is null || !vm.HasDocument || vm.CurrentFrameImage is null)
            return;
        var pos = e.GetPosition(SelectionCanvas);
        _dragging = true;
        _dragStartDisplay = pos;
        _strokePoints.Clear();
        _strokePreview.Points.Clear();
        CanvasHost.CaptureMouse();

        switch (vm.ActiveTool)
        {
            case ToolMode.Select:
                _panStart = pos;
                _scrollHStart = CanvasScroll.HorizontalOffset;
                _scrollVStart = CanvasScroll.VerticalOffset;
                break;
            case ToolMode.Crop:
                var (cx, cy) = ToImageCoords(pos);
                vm.SetSelectionRect(cx, cy, 1, 1);
                UpdateSelectionOverlay();
                break;
            case ToolMode.Draw:
            case ToolMode.Mask:
                _strokePoints.Add(ToImageCoords(pos));
                _strokePreview.Points.Add(pos);
                break;
            case ToolMode.Text:
                var (tx, ty) = ToImageCoords(pos);
                vm.PlaceTextAt(tx, ty);
                _dragging = false;
                CanvasHost.ReleaseMouseCapture();
                break;
        }
    }

    private void CanvasHost_MouseMove(object sender, MouseEventArgs e)
    {
        var vm = Vm;
        if (!_dragging || vm is null)
            return;
        var pos = e.GetPosition(SelectionCanvas);
        switch (vm.ActiveTool)
        {
            case ToolMode.Select:
                CanvasScroll.ScrollToHorizontalOffset(_scrollHStart - (pos.X - _panStart.X));
                CanvasScroll.ScrollToVerticalOffset(_scrollVStart - (pos.Y - _panStart.Y));
                break;
            case ToolMode.Crop:
            {
                var (sx, sy) = ToImageCoords(_dragStartDisplay);
                var (ex, ey) = ToImageCoords(pos);
                var x = Math.Min(sx, ex);
                var y = Math.Min(sy, ey);
                vm.SetSelectionRect(x, y, Math.Abs(ex - sx) + 1, Math.Abs(ey - sy) + 1);
                UpdateSelectionOverlay();
                break;
            }
            case ToolMode.Draw:
            case ToolMode.Mask:
                _strokePoints.Add(ToImageCoords(pos));
                _strokePreview.Points.Add(pos);
                break;
        }
    }

    private void CanvasHost_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var vm = Vm;
        if (!_dragging)
            return;
        _dragging = false;
        CanvasHost.ReleaseMouseCapture();
        if (vm is null)
            return;
        switch (vm.ActiveTool)
        {
            case ToolMode.Draw:
                if (_strokePoints.Count > 0)
                    vm.DrawStroke(_strokePoints.ToList());
                break;
            case ToolMode.Mask:
                if (_strokePoints.Count > 0)
                    vm.PaintMaskStroke(_strokePoints.ToList());
                break;
        }
        _strokePoints.Clear();
        _strokePreview.Points.Clear();
        UpdateSelectionOverlay();
    }

    private void CanvasHost_MouseWheel(object sender, MouseWheelEventArgs e)
    {
        var vm = Vm;
        if (vm is null || !vm.HasDocument)
            return;
        var factor = e.Delta > 0 ? 1.1 : 1.0 / 1.1;
        vm.ZoomFactor = Math.Clamp(vm.ZoomFactor * factor, 0.1, 8.0);
        vm.ZoomMode = "Custom";
        // NOTE: do not set SelectedZoomOption here — its change handler
        // would re-apply the Custom percent and undo this wheel zoom.
        UpdateSelectionOverlay();
        e.Handled = true;
    }

    /// <summary>Positions the dashed selection rectangle + handles over the frame (display pixels).</summary>
    public void UpdateSelectionOverlay()
    {
        var vm = Vm;
        if (vm is null || !vm.HasSelection || vm.CurrentFrameImage is null)
        {
            _selectionRect.Visibility = Visibility.Collapsed;
            foreach (var h in _handles)
                h.Visibility = Visibility.Collapsed;
            return;
        }
        var z = vm.ZoomFactor;
        var x = vm.SelectionX * z;
        var y = vm.SelectionY * z;
        var w = vm.SelectionWidth * z;
        var ht = vm.SelectionHeight * z;
        Canvas.SetLeft(_selectionRect, x);
        Canvas.SetTop(_selectionRect, y);
        _selectionRect.Width = Math.Max(0, w);
        _selectionRect.Height = Math.Max(0, ht);
        _selectionRect.Visibility = Visibility.Visible;

        // 8 handles: corners + edge midpoints.
        var xs = new[] { x, x + w / 2, x + w };
        var ys = new[] { y, y + ht / 2, y + ht };
        var positions = new (double X, double Y)[]
        {
            (xs[0], ys[0]), (xs[1], ys[0]), (xs[2], ys[0]),
            (xs[2], ys[1]),
            (xs[2], ys[2]), (xs[1], ys[2]), (xs[0], ys[2]),
            (xs[0], ys[1]),
        };
        for (var i = 0; i < _handles.Length; i++)
        {
            Canvas.SetLeft(_handles[i], positions[i].X - 5);
            Canvas.SetTop(_handles[i], positions[i].Y - 5);
            _handles[i].Visibility = Visibility.Visible;
        }
    }
}
