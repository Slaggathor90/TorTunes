using System.Runtime.InteropServices;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;

namespace TorTunes.App;

/// <summary>
/// The big cover view in a maximized window: the title bar (TorTunes, search, the window buttons) slides away so the
/// cover gets the whole screen. Moving the mouse to the top edge brings it back down; moving away hides it again.
/// </summary>
public sealed partial class MainWindow
{
    private const double TitleBarHeight = 48;
    private bool _immersive;          // big cover view open in a maximized window
    private bool _titleBarShown = true;
    private readonly TranslateTransform _titleBarSlide = new();
    private readonly DispatcherTimer _edgeTimer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private Storyboard? _titleBarBoard;

    private void InitImmersive()
    {
        AppTitleBar.RenderTransform = _titleBarSlide;
        BigCover.Opened += UpdateImmersive;
        BigCover.Closed += UpdateImmersive;
        // The view stays over the title bar's row while it shrinks away; it goes back under it once hidden.
        BigCover.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) =>
        {
            if (BigCover.Visibility == Visibility.Collapsed && !_immersive) PlaceBigCover(overTitleBar: false);
        });
        AppWindow.Changed += (_, e) => { if (e.DidPresenterChange || e.DidSizeChange) UpdateImmersive(); };
        _edgeTimer.Tick += (_, _) => CheckTopEdge();
    }

    private bool IsMaximized => AppWindow.Presenter is OverlappedPresenter { State: OverlappedPresenterState.Maximized };

    private void UpdateImmersive()
    {
        var immersive = BigCover.IsOpen && IsMaximized;
        if (immersive == _immersive) return;
        _immersive = immersive;
        if (immersive)
        {
            PlaceBigCover(overTitleBar: true);
            ShowTitleBar(false, animate: false);
            _edgeTimer.Start();
        }
        else
        {
            _edgeTimer.Stop();
            ShowTitleBar(true, animate: false);
            AppTitleBar.Background = null;
            Canvas.SetZIndex(AppTitleBar, 0);
            // Still open (the window was restored from maximized): back under the title bar now.
            // Closing: it keeps the row until it has shrunk away (see InitImmersive).
            if (BigCover.IsOpen) PlaceBigCover(overTitleBar: false);
        }
    }

    private void PlaceBigCover(bool overTitleBar)
    {
        Grid.SetRow(BigCover, overTitleBar ? 0 : 1);
        Grid.SetRowSpan(BigCover, overTitleBar ? 3 : 2);
    }

    /// <summary>
    /// Shows or hides the title bar over the big cover view. Hidden, it's collapsed (so the top of the view can be
    /// clicked, not dragged) and the window's own buttons are hidden too.
    /// </summary>
    private void ShowTitleBar(bool show, bool animate)
    {
        if (show == _titleBarShown && _titleBarBoard == null) return;
        _titleBarShown = show;
        _titleBarBoard?.Stop();
        _titleBarBoard = null;

        if (show)
        {
            if (_immersive)
            {
                // Over the cover view, with a solid background so the search box is readable.
                Canvas.SetZIndex(AppTitleBar, 10);
                AppTitleBar.Background = (Brush)Application.Current.Resources["SolidBackgroundFillColorBaseBrush"];
            }
            AppTitleBar.Visibility = Visibility.Visible;
            AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Standard;
        }
        else if (!animate)
        {
            HideTitleBarNow();
            return;
        }

        if (!animate)
        {
            _titleBarSlide.Y = 0;
            return;
        }

        var a = new DoubleAnimation
        {
            From = show ? -TitleBarHeight : _titleBarSlide.Y,
            To = show ? 0 : -TitleBarHeight,
            Duration = TimeSpan.FromSeconds(0.2),
            EasingFunction = new CubicEase { EasingMode = show ? EasingMode.EaseOut : EasingMode.EaseIn },
        };
        Storyboard.SetTarget(a, _titleBarSlide);
        Storyboard.SetTargetProperty(a, nameof(TranslateTransform.Y));
        var board = new Storyboard();
        board.Children.Add(a);
        board.Completed += (_, _) =>
        {
            if (!ReferenceEquals(board, _titleBarBoard)) return;
            _titleBarBoard = null;
            if (!show) HideTitleBarNow();
        };
        _titleBarBoard = board;
        board.Begin();
    }

    private void HideTitleBarNow()
    {
        _titleBarSlide.Y = -TitleBarHeight;
        AppTitleBar.Visibility = Visibility.Collapsed;
        AppWindow.TitleBar.PreferredHeightOption = TitleBarHeightOption.Collapsed;
    }

    /// <summary>
    /// Watches the mouse while the title bar is hidden away: at the very top edge it slides down; once the mouse
    /// moves well below it (or out of the window) it slides back up. It stays while you type in the search box.
    /// </summary>
    private void CheckTopEdge()
    {
        if (!_immersive || !GetCursorPos(out var p)) return;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        if (!ScreenToClient(hwnd, ref p)) return;
        var scale = Content.XamlRoot?.RasterizationScale ?? 1;
        var width = AppWindow.ClientSize.Width;
        var inside = p.X >= 0 && p.X < width && p.Y >= 0;

        if (!_titleBarShown)
        {
            if (inside && p.Y <= 1) ShowTitleBar(true, animate: true);
        }
        else
        {
            var typing = SearchBox.FocusState != FocusState.Unfocused;
            var away = !inside || p.Y > (TitleBarHeight + 32) * scale;
            if (away && !typing) ShowTitleBar(false, animate: true);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X; public int Y; }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCursorPos(out POINT p);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ScreenToClient(IntPtr hwnd, ref POINT p);
}
