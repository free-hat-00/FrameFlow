using FrameFlow.App.ViewModels;
using MahApps.Metro.Controls;

namespace FrameFlow.App.Views;

public partial class AwsSettingsWindow : MetroWindow
{
    public AwsSettingsWindow(AwsSettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.RequestClose = Close;
    }
}
