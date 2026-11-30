using System.Windows;
using System.Windows.Media.Imaging;
using MahApps.Metro.Controls;

namespace FrameFlow.App.Views;

/// <summary>Before/after side-by-side preview for Bedrock upscaling.</summary>
public partial class UpscalePreviewWindow : MetroWindow
{
    public UpscalePreviewWindow(BitmapSource before, BitmapSource after, string title)
    {
        InitializeComponent();
        TitleText.Text = title;
        BeforeImage.Source = before;
        AfterImage.Source = after;
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
