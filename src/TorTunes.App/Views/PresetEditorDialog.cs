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
    private readonly ComboBox _bits = new() { Header = "Max bit depth", MinWidth = 140 };
    private readonly ComboBox _rate = new() { Header = "Max sample rate", MinWidth = 160 };
    private readonly Dictionary<AudioCodec, CheckBox> _pass = [];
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
        Resources["ContentDialogMaxWidth"] = 760.0;
        _destination = p.Destination;

        _name.Text = p.Name;
        _subfolder.Text = p.TargetSubfolder;
        foreach (var b in ConversionProfile.AllowedBitDepths) _bits.Items.Add(new ComboBoxItem { Content = $"{b}-bit", Tag = b });
        foreach (var r in ConversionProfile.AllowedSampleRates) _rate.Items.Add(new ComboBoxItem { Content = $"{r / 1000.0:0.#} kHz", Tag = r });
        _bits.SelectedIndex = Array.IndexOf(ConversionProfile.AllowedBitDepths, p.Profile.MaxBitDepth) is var bi and >= 0 ? bi : 1;
        _rate.SelectedIndex = Array.IndexOf(ConversionProfile.AllowedSampleRates, p.Profile.MaxSampleRate) is var ri and >= 0 ? ri : 3;
        _cover.Items.Add(new ComboBoxItem { Content = "Keep as-is" });
        _cover.Items.Add(new ComboBoxItem { Content = "Resize" });
        _cover.SelectedIndex = p.CoverMode == CoverMode.Resize ? 1 : 0;
        _coverPx.Value = p.CoverMaxPx;
        _coverPx.IsEnabled = p.CoverMode == CoverMode.Resize;
        _cover.SelectionChanged += (_, _) => _coverPx.IsEnabled = _cover.SelectedIndex == 1;
        _pattern.Text = p.NamingPattern;
        _playlists.IsChecked = p.ExportPlaylists;
        _playerFiles.IsChecked = p.WritePlayerFiles;

        var panel = new StackPanel { Spacing = 14, Width = 640 };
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

        // Conversion
        panel.Children.Add(new TextBlock { Text = "Conversion (to FLAC, only when the source is higher quality)", Style = (Style)Application.Current.Resources["BodyStrongTextBlockStyle"] });
        var limits = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        limits.Children.Add(_bits);
        limits.Children.Add(_rate);
        panel.Children.Add(limits);
        var passRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        foreach (var c in new[] { AudioCodec.Flac, AudioCodec.Alac, AudioCodec.Wav, AudioCodec.Aiff })
        {
            var cb = new CheckBox { Content = c.ToString().ToUpperInvariant(), IsChecked = p.Profile.PassThrough.Contains(c), MinWidth = 90 };
            _pass[c] = cb;
            passRow.Children.Add(cb);
        }
        var passPanel = new StackPanel { Spacing = 2 };
        passPanel.Children.Add(new TextBlock { Text = "Copy these lossless formats untouched when within the limits:", FontSize = 13 });
        passPanel.Children.Add(passRow);
        passPanel.Children.Add(new TextBlock
        {
            Text = "MP3, AAC, Ogg and Opus are always copied as they are, never re-encoded. Nothing is ever upsampled.",
            FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
        });
        panel.Children.Add(passPanel);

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

        Content = new ScrollViewer { Content = panel, MaxHeight = 620 };
        PrimaryButtonClick += (_, args) =>
        {
            if (string.IsNullOrWhiteSpace(_name.Text)) { args.Cancel = true; _name.Focus(FocusState.Programmatic); return; }
            if (_destination.Kind == DestinationKind.Folder && string.IsNullOrWhiteSpace(_destination.FolderPath)) { args.Cancel = true; _destHint.Text = "Choose where to sync to."; }
        };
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
        p.Profile.MaxBitDepth = (int)((ComboBoxItem)_bits.SelectedItem).Tag;
        p.Profile.MaxSampleRate = (int)((ComboBoxItem)_rate.SelectedItem).Tag;
        var pass = _pass.Where(kv => kv.Value.IsChecked == true).Select(kv => kv.Key).ToList();
        // Lossy pass-through entries don't matter (lossy is always copied) but keep them for clarity.
        pass.AddRange(new[] { AudioCodec.Mp3, AudioCodec.Aac });
        p.Profile.PassThrough = pass.Distinct().ToList();
        p.CoverMode = _cover.SelectedIndex == 1 ? CoverMode.Resize : CoverMode.KeepAsIs;
        p.CoverMaxPx = double.IsNaN(_coverPx.Value) ? 500 : (int)_coverPx.Value;
        p.NamingPattern = string.IsNullOrWhiteSpace(_pattern.Text) ? PathNaming.DefaultPattern : _pattern.Text.Trim();
        p.ExportPlaylists = _playlists.IsChecked == true;
        p.WritePlayerFiles = _playerFiles.IsChecked == true;
    }
}
