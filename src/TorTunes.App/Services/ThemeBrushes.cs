using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;

namespace TorTunes.App.Services;

/// <summary>
/// Theme brushes for code. <c>Application.Current.Resources["Key"]</c> can throw for theme brushes ("Cannot find a
/// resource with the given key"), and a throw inside list rendering crashes the app, so code uses these instead:
/// they never throw and fall back to a fixed colour.
/// </summary>
public static class ThemeBrushes
{
    public static Brush Critical => Get("SystemFillColorCriticalBrush", Color.FromArgb(0xFF, 0xFF, 0x99, 0xA4));
    public static Brush Accent => Get("AccentTextFillColorPrimaryBrush", Color.FromArgb(0xFF, 0xF3, 0x6F, 0xE6));
    public static Brush SecondaryText => Get("TextFillColorSecondaryBrush", Color.FromArgb(0xC5, 0xFF, 0xFF, 0xFF));
    public static Brush CardBackground => Get("CardBackgroundFillColorDefaultBrush", Color.FromArgb(0x0D, 0xFF, 0xFF, 0xFF));
    public static Brush CardStroke => Get("CardStrokeColorDefaultBrush", Color.FromArgb(0x19, 0x00, 0x00, 0x00));

    public static Brush Get(string key, Color fallback) => Find(key) as Brush ?? new SolidColorBrush(fallback);

    private static object? Find(string key)
    {
        try
        {
            var root = Application.Current.Resources;
            if (root.TryGetValue(key, out var value)) return value;
            var theme = Application.Current.RequestedTheme == ApplicationTheme.Dark ? "Dark" : "Light";
            // App.xaml's own theme colours (the orange accent) win over the Windows defaults
            if (root.ThemeDictionaries.TryGetValue(theme, out var own) && own is ResourceDictionary ownDict && ownDict.TryGetValue(key, out value))
                return value;
            foreach (var dict in root.MergedDictionaries)
            {
                if (dict.TryGetValue(key, out value)) return value;
                foreach (var name in new[] { theme, "Default" })
                    if (dict.ThemeDictionaries.TryGetValue(name, out var t) && t is ResourceDictionary td && td.TryGetValue(key, out value))
                        return value;
            }
        }
        catch (Exception) { /* fall back */ }
        return null;
    }
}
