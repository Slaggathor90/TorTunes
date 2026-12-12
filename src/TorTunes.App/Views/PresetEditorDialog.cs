using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using TorTunes.App.Services;
using TorTunes.Core.Models;
using TorTunes.Sync;
using TorTunes.Sync.Models;

namespace TorTunes.App.Views;

/// <summary>Create or edit a preset's settings (SPEC §7.1). The selection is edited in the device view.</summary>
public sealed partial class PresetEditorDialog : ContentDialog
{
    private readonly TextBox _name = new() { Header = "Name", PlaceholderText = "e.g. JM21 SD card" };
    private readonly TextBlock _destText = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _destHint = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
    private readonly TextBox _subfolder = new() { Header = "Folder on the device", PlaceholderText = "Music" };
    private readonly TorTunes.App.Controls.RulesEditor _rules;
    private readonly StackPanel _panel = new() { Spacing = 14 };
    private readonly ScrollViewer _scroll = new();
    private readonly ComboBox _cover = new() { Header = "Cover art in copies", MinWidth = 200 };
    private readonly NumberBox _coverPx = new() { Header = "Max size (px)", Minimum = 100, Maximum = 3000, SpinButtonPlacementMode = NumberBoxSpinButtonPlacementMode.Compact, MinWidth = 140 };
    private readonly TextBox _pattern = new() { Header = "File naming" };
    private readonly CheckBox _playlists = new() { Content = "Copy selected playlists to the device as .m3u8" };
    private readonly CheckBox _playerFiles = new() { Content = "Write TorTunes player files" };
    private Destination _destination;

    public bool Deleted { get; private set; }

    public PresetEditorDialog(Preset p, bool isNew = false)
    {
        Title = isNew ? "New sync preset" : "Preset settings";
        PrimaryButtonText = isNew ? "Create" : "Save";
        CloseButtonText = "Cancel";
        DefaultButton = ContentDialogButton.Primary;
        TorTunes.App.Services.ClickAway.Attach(this);
        // The dialog grows and shrinks with the window (see FitToWindow); these are only the ceilings.
        Resources["ContentDialogMaxWidth"] = 1200.0;
        Resources["ContentDialogMaxHeight"] = 1600.0;
        _destination = p.Destination;
        _rules = new TorTunes.App.Controls.RulesEditor(p.Profile.EffectiveRules());

        _name.Text = p.Name;
        _subfolder.Text = p.TargetSubfolder;
        _cover.Items.Add(new ComboBoxItem { Content = "Keep as-is" });
        _cover.Items.Add(new ComboBoxItem { Content = "Resize" });
        _cover.SelectedIndex = p.CoverMode == CoverMode.Resize ? 1 : 0;
        _coverPx.Value = p.CoverMaxPx;
        _coverPx.IsEnabled = p.CoverMode == CoverMode.Resize;
        _cover.SelectionChanged += (_, _) => _coverPx.IsEnabled = _cover.SelectedIndex == 1;
        _pattern.Text = p.NamingPattern;
        _playlists.IsChecked = p.ExportPlaylists;
        _playerFiles.IsChecked = p.WritePlayerFiles;

        var panel = _panel;
        panel.Children.Add(_name);

        // Destination
        var destRow = new Grid { ColumnSpacing = 12 };
        destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        destRow.Children.Add(_destText);
        var choose = new Button { Content = "Choose…" };
        choose.Click += async (_, _) => await ChooseDestinationAsync();
        Grid.SetColumn(choose, 1);
        destRow.Children.Add(choose);
        var destPanel = new StackPanel { Spacing = 4 };
        destPanel.Children.Add(new TextBlock { Text = "Destination", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        destPanel.Children.Add(destRow);
        destPanel.Children.Add(_destHint);
        panel.Children.Add(destPanel);
        panel.Children.Add(_subfolder);
        UpdateDestText();

        // What happens to each song: the preset's conversion rules.
        var rulesPanel = new StackPanel { Spacing = 6 };
        rulesPanel.Children.Add(new TextBlock { Text = "File settings", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        rulesPanel.Children.Add(new TextBlock { Text = "What happens to each song on its way to the player.", FontSize = 12, Opacity = 0.75 });
        rulesPanel.Children.Add(_rules);
        panel.Children.Add(rulesPanel);

        var coverRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        coverRow.Children.Add(_cover);
        coverRow.Children.Add(_coverPx);
        panel.Children.Add(coverRow);

        panel.Children.Add(_pattern);
        panel.Children.Add(new TextBlock
        {
            Text = "Tokens: {AlbumArtist} {Artist} {Album} {Year} {Title} {Genre} {Track:00} {Disc} {Disc-} {ext}. Characters memory cards don't allow are replaced.",
            FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(_playlists);
        ToolTipService.SetToolTip(_playerFiles, "Library, covers, waveforms and favorites for TorTunes on your device, in the hidden .tortunes folder");
        panel.Children.Add(_playerFiles);

        if (!isNew)
        {
            var delete = new HyperlinkButton { Content = "Delete this preset", Foreground = ThemeBrushes.Critical };
            delete.Click += async (_, _) =>
            {
                Hide();
                var confirm = new ContentDialog
                {
                    Title = $"Delete \"{p.Name}\"?", XamlRoot = XamlRoot,
                    Content = "The preset and its sync history are removed from TorTunes. Files already on the device stay where they are.",
                    PrimaryButtonText = "Delete", CloseButtonText = "Cancel",
                };
                Deleted = await confirm.ShowAsync() == ContentDialogResult.Primary;
            };
            panel.Children.Add(delete);
        }

        _scroll.Content = panel;
        Content = _scroll;
        FitToWindow();
        Opened += (_, _) => { if (XamlRoot != null) XamlRoot.Changed += XamlRoot_Changed; FitToWindow(); };
        Closed += (_, _) => { if (XamlRoot != null) XamlRoot.Changed -= XamlRoot_Changed; };
        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_name.Text)) { args.Cancel = true; _name.Focus(FocusState.Programmatic); return; }
            if (_destination.Kind == DestinationKind.Folder && string.IsNullOrWhiteSpace(_destination.FolderPath)) { args.Cancel = true; _destHint.Text = "Choose where to sync to."; }
        };
    }

    private void XamlRoot_Changed(XamlRoot sender, XamlRootChangedEventArgs args) => FitToWindow();

    /// <summary>The dialog follows the window: about 70% of its width and most of its height, so a big window gets a big dialog.</summary>
    private void FitToWindow()
    {
        var size = XamlRoot?.Size ?? new Windows.Foundation.Size(1200, 800);
        double width = Math.Min(Math.Clamp(size.Width * 0.7, 820, 1100), Math.Max(480, size.Width - 120));
        _panel.Width = width;
        _scroll.MaxHeight = Math.Max(280, size.Height - 230); // leaves room for the title and the buttons
    }

    private void UpdateDestText()
    {
        var d = _destination;
        if (d.Kind == DestinationKind.Folder && string.IsNullOrWhiteSpace(d.FolderPath))
        {
            _destText.Text = "Not chosen yet";
            _destHint.Text = "Pick the SD card (through a card reader) or any folder.";
            return;
        }
        var root = VolumeInfo.Resolve(d);
        _destText.Text = d.Kind == DestinationKind.Volume
            ? $"{d.DisplayName}{(root != null ? $"  ({root})" : "  (not connected)")}"
            : d.FolderPath;
        _destHint.Text = d.Kind == DestinationKind.Volume
            ? "This is a removable card. The preset recognises it by its serial number, so it keeps working if Windows gives it a different drive letter."
            : "A folder destination.";
    }

    private async Task ChooseDestinationAsync()
    {
        var path = await FolderActions.PickFolderAsync();
        if (path == null) return;
        _destination = VolumeInfo.ForFolder(path, preferVolume: true);
        UpdateDestText();
        if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == "New preset")
            _name.Text = _destination.Kind == DestinationKind.Volume && _destination.VolumeLabel.Length > 0 ? _destination.VolumeLabel : Path.GetFileName(path.TrimEnd('\\')) is { Length: > 0 } n ? n : "My device";
    }

    public void ApplyTo(Preset p)
    {
        p.Name = _name.Text.Trim();
        p.Destination = _destination;
        p.TargetSubfolder = _subfolder.Text.Trim().Trim('\\', '/');
        p.Profile.Rules = _rules.Rules; // from now on the rules decide (the old limits stay in the file, unused)
        p.CoverMode = _cover.SelectedIndex == 1 ? CoverMode.Resize : CoverMode.KeepAsIs;
        p.CoverMaxPx = double.IsNaN(_coverPx.Value) ? 500 : (int)_coverPx.Value;
        p.NamingPattern = string.IsNullOrWhiteSpace(_pattern.Text) ? PathNaming.DefaultPattern : _pattern.Text.Trim();
        p.ExportPlaylists = _playlists.IsChecked == true;
        p.WritePlayerFiles = _playerFiles.IsChecked == true;
    }
}
