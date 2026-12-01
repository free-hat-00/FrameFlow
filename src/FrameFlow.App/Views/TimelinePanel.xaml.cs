using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
        // Don't start a drag from the inline delay editor; let the TextBox keep the click.
        if (FindAncestor<TextBox>((DependencyObject)e.OriginalSource) is not null)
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

    private void Timeline_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (sender is not ListBox listBox)
            return;
        if (DataContext is not TimelineViewModel vm)
            return;
        var item = FindAncestor<ListBoxItem>((DependencyObject)e.OriginalSource);
        if (item?.DataContext is not FrameItem frame)
            return;
        vm.BeginEditDelay(frame);
        // Focus the editor once the template has swapped in the TextBox.
        listBox.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            var container = listBox.ItemContainerGenerator.ContainerFromItem(frame) as ListBoxItem;
            var editor = container is null ? null : FindVisualChild<TextBox>(container);
            editor?.Focus();
            editor?.SelectAll();
        }));
    }

    private void DelayTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.DataContext is not FrameItem frame)
            return;
        if (DataContext is not TimelineViewModel vm)
            return;
        if (e.Key == Key.Enter)
        {
            vm.CommitDelayEdit(frame);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            vm.CancelDelayEdit(frame);
            e.Handled = true;
        }
    }

    private void DelayTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is not TextBox textBox || textBox.DataContext is not FrameItem frame)
            return;
        if (DataContext is TimelineViewModel vm)
            vm.CommitDelayEdit(frame);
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

    private static T? FindVisualChild<T>(DependencyObject parent) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(parent);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
                return match;
            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
    }
}
