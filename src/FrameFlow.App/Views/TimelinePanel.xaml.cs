using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FrameFlow.App.ViewModels;

namespace FrameFlow.App.Views;

public partial class TimelinePanel : UserControl
{
    private int _dragFromIndex = -1;

    public TimelinePanel()
    {
        InitializeComponent();
    }

    private void Timeline_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox listBox)
            return;
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item is null)
            return;
        _dragFromIndex = listBox.ItemContainerGenerator.IndexFromContainer(item);
        if (_dragFromIndex < 0)
            return;
        try
        {
            DragDrop.DoDragDrop(item, _dragFromIndex, DragDropEffects.Move);
        }
        catch
        {
            // Drag cancelled by the user; nothing to do.
        }
    }

    private void Timeline_Drop(object sender, DragEventArgs e)
    {
        if (sender is not ListBox listBox)
            return;
        if (!e.Data.GetDataPresent(typeof(int)))
            return;
        var from = (int)e.Data.GetData(typeof(int));
        var target = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        var to = target is null
            ? listBox.Items.Count - 1
            : listBox.ItemContainerGenerator.IndexFromContainer(target);
        if (from < 0 || to < 0 || from == to)
            return;
        if (DataContext is TimelineViewModel vm)
            vm.MoveFrameCommand.Execute((from, to));
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }
        return null;
    }
}
