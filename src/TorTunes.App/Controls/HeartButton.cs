using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using TorTunes.App.Services;
using TorTunes.Core.Data;

namespace TorTunes.App.Controls;

/// <summary>
/// A small heart that favorites a song, album or artist (<see cref="Kind"/> + <see cref="Uid"/>). Filled in the accent
/// colour when it's a favorite, a faint outline otherwise. Follows changes made anywhere (other views, a sync).
/// </summary>
public sealed partial class HeartButton : Button
{
    private const string Outline = "";
    private const string Filled = "";
    private readonly FontIcon _icon = new() { Glyph = Outline };
    private bool _listening;

    public static readonly DependencyProperty UidProperty = DependencyProperty.Register(
        nameof(Uid), typeof(string), typeof(HeartButton), new PropertyMetadata("", (d, _) => ((HeartButton)d).Update()));

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind), typeof(string), typeof(HeartButton), new PropertyMetadata(FavoriteType.Track, (d, _) => ((HeartButton)d).Update()));

    /// <summary>Stable id of the song ("t_…"), album ("al_…") or artist ("ar_…").</summary>
    public string Uid
    {
        get => (string)GetValue(UidProperty);
        set => SetValue(UidProperty, value);
    }

    /// <summary>"track", "album" or "artist".</summary>
    public string Kind
    {
        get => (string)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    /// <summary>Icon size; 12 in lists, larger next to Play/Shuffle.</summary>
    public double IconSize
    {
        get => _icon.FontSize;
        set => _icon.FontSize = value;
    }

    public HeartButton()
    {
        _icon.FontSize = 12;
        Content = _icon;
        Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        BorderThickness = new Thickness(0);
        Padding = new Thickness(6, 4, 6, 4);
        VerticalAlignment = VerticalAlignment.Center;
        Click += (_, _) => { if (Uid.Length > 0) App.Favorites.Toggle(Kind, Uid); };
        Loaded += (_, _) =>
        {
            if (!_listening) { App.Favorites.Changed += OnChanged; _listening = true; }
            Update();
        };
        Unloaded += (_, _) =>
        {
            App.Favorites.Changed -= OnChanged;
            _listening = false;
        };
    }

    private void OnChanged(object? sender, EventArgs e) => Update();

    private void Update()
    {
        var on = App.Favorites != null && App.Favorites.IsFavorite(Kind, Uid ?? "");
        _icon.Glyph = on ? Filled : Outline;
        _icon.Foreground = on ? ThemeBrushes.Accent : (Brush)Application.Current.Resources["TextFillColorTertiaryBrush"];
        var what = Kind switch { FavoriteType.Album => "album", FavoriteType.Artist => "artist", _ => "song" };
        var tip = on ? $"Remove {what} from Favorites" : $"Add {what} to Favorites";
        ToolTipService.SetToolTip(this, tip);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, tip);
        Visibility = string.IsNullOrEmpty(Uid) ? Visibility.Collapsed : Visibility.Visible;
    }
}
