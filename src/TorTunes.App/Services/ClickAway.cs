using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace TorTunes.App.Services;

/// <summary>
/// Empty parts of a window or dialog can't take focus, so a number box (with its up/down arrows) or a suggestion box
/// would stay "active" after a click elsewhere. This moves focus off the box when you click anything that isn't it.
/// One place for the whole app: the main window and every dialog attach it.
/// </summary>
public static class ClickAway
{
    private static bool IsTextInput(DependencyObject d) =>
        d is TextBox or NumberBox or AutoSuggestBox or PasswordBox or RichEditBox or ComboBox;

    /// <summary>
    /// Watch clicks anywhere under <paramref name="element"/>'s visual root (for a dialog: its popup layer).
    /// <paramref name="sink"/> is an invisible control to hand focus to; without one, an ancestor takes it.
    /// </summary>
    public static void Attach(FrameworkElement element, Control? sink = null)
    {
        PointerEventHandler handler = (_, e) => OnPressed(element, sink, e);
        UIElement? watched = null;

        void Hook()
        {
            DependencyObject top = element;
            while (VisualTreeHelper.GetParent(top) is { } parent) top = parent;
            if (top is not UIElement root || ReferenceEquals(root, watched)) return;
            watched?.RemoveHandler(UIElement.PointerPressedEvent, handler);
            watched = root;
            root.AddHandler(UIElement.PointerPressedEvent, handler, handledEventsToo: true);
        }

        if (element.IsLoaded) Hook();
        element.Loaded += (_, _) => Hook();
        element.Unloaded += (_, _) => { watched?.RemoveHandler(UIElement.PointerPressedEvent, handler); watched = null; };
    }

    private static void OnPressed(FrameworkElement element, Control? sink, PointerRoutedEventArgs e)
    {
        var xamlRoot = element.XamlRoot;
        if (xamlRoot == null || FocusManager.GetFocusedElement(xamlRoot) is not DependencyObject focused) return;

        // The outermost input control around the focused element (a NumberBox holds a TextBox).
        DependencyObject? owner = null;
        for (var d = focused; d != null; d = VisualTreeHelper.GetParent(d))
            if (IsTextInput(d)) owner = d;
        if (owner == null) return;

        // An open suggestion list or drop-down lives in its own popup, outside the box in the visual tree. Clicking an
        // entry must reach it, so leave everything alone while one is open; it closes itself when the choice is made.
        if (owner is AutoSuggestBox { IsSuggestionListOpen: true } or ComboBox { IsDropDownOpen: true }) return;

        // Clicks inside the box or its popups (arrows, suggestion list) are part of using it; another input takes focus itself.
        for (var d = e.OriginalSource as DependencyObject; d != null; d = VisualTreeHelper.GetParent(d))
            if (ReferenceEquals(d, owner) || IsTextInput(d)) return;

        // Let a clicked button or list take focus first; only step in if the box still has it.
        element.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
        {
            if (FocusManager.GetFocusedElement(xamlRoot) is not DependencyObject now) return;
            var stillThere = false;
            for (var d = now; d != null; d = VisualTreeHelper.GetParent(d))
                if (ReferenceEquals(d, owner)) { stillThere = true; break; }
            if (!stillThere) return;

            if (sink != null && TryFocus(sink)) return;
            for (var d = VisualTreeHelper.GetParent(owner); d != null; d = VisualTreeHelper.GetParent(d))
                if (d is Control c && !IsTextInput(c) && TryFocus(c)) return;
        });
    }

    /// <summary>Focus a control even if it isn't a tab stop, without leaving it as one.</summary>
    private static bool TryFocus(Control c)
    {
        var was = c.IsTabStop;
        c.IsTabStop = true;
        try { return c.Focus(FocusState.Programmatic); }
        finally { c.IsTabStop = was; }
    }
}
