using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TorTunes.Core;
using TorTunes.Sync;
using TorTunes.Sync.Import;

namespace TorTunes.App.Controls;

/// <summary>
/// The import running in the background, at the bottom of the sidebar: what it's doing, a progress bar and a Stop
/// button. When it's done it shows the result until dismissed (or for a few seconds, if nothing went wrong).
/// </summary>
public sealed partial class ImportProgressCard : UserControl, IImportProgress
{
    private readonly TextBlock _title = new() { Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"], TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _detail = new() { FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap, MaxLines = 3 };
    private readonly ProgressBar _bar = new() { Maximum = 1 };
    private readonly Button _close = new() { Padding = new Thickness(6), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), VerticalAlignment = VerticalAlignment.Top };
    private readonly HyperlinkButton _details = new() { Content = "Show failures", Padding = new Thickness(0), FontSize = 12, Visibility = Visibility.Collapsed };
    private readonly DispatcherTimer _autoHide = new() { Interval = TimeSpan.FromSeconds(8) };
    private Action? _stop;
    private int _queued;
    private IReadOnlyList<string> _failures = [];

    public ImportProgressCard()
    {
        Visibility = Visibility.Collapsed;
        _close.Content = new FontIcon { Glyph = "", FontSize = 10 };
        _close.Click += (_, _) =>
        {
            if (_stop is { } stop)
            {
                stop();
                _stop = null;
                _close.IsEnabled = false;
                _detail.Text = "Stopping after the current file…";
            }
            else Visibility = Visibility.Collapsed;
        };
        _details.Click += async (_, _) => await ShowFailuresAsync();
        _autoHide.Tick += (_, _) => { _autoHide.Stop(); Visibility = Visibility.Collapsed; };

        var head = new Grid { ColumnSpacing = 4 };
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        head.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        head.Children.Add(_title);
        Grid.SetColumn(_close, 1);
        head.Children.Add(_close);

        var body = new StackPanel { Spacing = 6 };
        body.Children.Add(head);
        body.Children.Add(_bar);
        body.Children.Add(_detail);
        body.Children.Add(_details);

        Content = new Border
        {
            Margin = new Thickness(8, 4, 8, 8),
            Padding = new Thickness(12, 6, 6, 10),
            CornerRadius = new CornerRadius(8),
            Background = Services.ThemeBrushes.CardBackground,
            BorderBrush = Services.ThemeBrushes.CardStroke,
            BorderThickness = new Thickness(1),
            Child = body,
        };
    }

    public void Start(int total, Action stop)
    {
        _autoHide.Stop();
        _stop = stop;
        _failures = [];
        _queued = 0;
        _title.Text = "Importing";
        _detail.Text = $"0 of {total}";
        _bar.Visibility = Visibility.Visible;
        _bar.IsIndeterminate = true;
        _bar.ShowError = false;
        _details.Visibility = Visibility.Collapsed;
        _close.IsEnabled = true;
        ToolTipService.SetToolTip(_close, "Stop import");
        ToolTipService.SetToolTip(this, null);
        Visibility = Visibility.Visible;
    }

    public void Report(ImportProgress p)
    {
        if (_stop == null) return; // stopping: keep saying so
        _bar.IsIndeterminate = false;
        _bar.Value = p.Total == 0 ? 0 : (double)p.Done / p.Total;
        var text = $"{p.Done} of {p.Total}";
        if (p.Remaining is { } left) text += $" · {SyncEta.Describe(left)}";
        _detail.Text = text;
        ToolTipService.SetToolTip(this, p.CurrentFile?.Replace('/', '\\'));
    }

    public void Queued(int count)
    {
        _queued = count;
        if (_stop != null) _title.Text = count > 0 ? $"Importing · {count} queued" : "Importing";
    }

    /// <summary>A step without a count (adding to the library, recycling originals).</summary>
    public void Status(string text)
    {
        _bar.IsIndeterminate = true;
        _detail.Text = text;
    }

    public void Finish(string title, string message, IReadOnlyList<string> failures)
    {
        _stop = null;
        _failures = failures;
        _title.Text = title;
        _detail.Text = message;
        _bar.Visibility = Visibility.Collapsed;
        _details.Visibility = failures.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _close.IsEnabled = true;
        ToolTipService.SetToolTip(_close, "Dismiss");
        ToolTipService.SetToolTip(this, null);
        Visibility = Visibility.Visible;
        if (failures.Count == 0) _autoHide.Start();
    }

    private async Task ShowFailuresAsync()
    {
        var dlg = new ContentDialog
        {
            Title = $"{_failures.Count} {(_failures.Count == 1 ? "song" : "songs")} failed",
            Content = new ScrollViewer
            {
                MaxHeight = 400,
                Content = new TextBlock { Text = string.Join("\n", _failures), TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true },
            },
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        try { await dlg.ShowAsync(); }
        catch (Exception) { /* another dialog is open */ }
    }
}
