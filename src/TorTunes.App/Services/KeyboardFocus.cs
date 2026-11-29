using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace TorTunes.App.Services;

/// <summary>
/// Puts keyboard focus on a page's main list when the page opens, so the arrow keys work without clicking first.
/// Never takes focus away from a text field (e.g. the search box).
/// </summary>
public static class KeyboardFocus
{
    /// <summary>Focuses the list's selected item (scrolled into view), or the list itself if nothing is selected.</summary>
    public static void FocusList(ListViewBase list) =>
        list.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (list.XamlRoot == null || list.Visibility != Visibility.Visible || IsTyping(list.XamlRoot)) return;
            if (list.SelectedItem is { } item)
            {
                list.ScrollIntoView(item);
                list.UpdateLayout();
                if (list.ContainerFromItem(item) is Control c && c.Focus(FocusState.Programmatic)) return;
            }
            list.Focus(FocusState.Programmatic);
        });

    /// <summary>Focuses a control (e.g. a page that handles the arrow keys itself).</summary>
    public static void FocusControl(Control control) =>
        control.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            if (control.XamlRoot == null || IsTyping(control.XamlRoot)) return;
            control.Focus(FocusState.Programmatic);
        });

    /// <summary>A text field has focus: keys are for typing.</summary>
    public static bool IsTyping(XamlRoot root) =>
        FocusManager.GetFocusedElement(root) is TextBox or AutoSuggestBox or RichEditBox or PasswordBox;
}
