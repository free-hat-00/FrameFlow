using System.Windows.Controls;
using System.Windows.Input;
using FrameFlow.App.ViewModels;

namespace FrameFlow.App.Views;

public partial class LibraryPanel : UserControl
{
    public LibraryPanel()
    {
        InitializeComponent();
    }

    private void LibraryList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is LibraryViewModel vm)
            vm.OpenSelectedCommand.Execute(null);
    }
}
