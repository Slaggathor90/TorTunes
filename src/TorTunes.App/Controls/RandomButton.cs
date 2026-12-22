using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace TorTunes.App.Controls;

/// <summary>
/// The Random button: a dice showing five, drawn as a vector (outlined rounded square, five dots), in the normal text
/// colour so light, dark and high contrast all work. Set <see cref="Kind"/> ("album", "artist", "genre") for the tooltip
/// and accessible name; <see cref="ShowText"/> adds the words "Random album" next to the dice.
/// </summary>
public sealed partial class RandomButton : Button
{
    private readonly TextBlock _text = new() { VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed };
    private readonly FrameworkElement _dice;
    private string _kind = "album";
    private bool _showText;

    public RandomButton()
    {
        // XAML text, so the colour is a ThemeResource and follows light / dark / high contrast by itself.
        _dice = (FrameworkElement)XamlReader.Load("""
            <Canvas xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" Width="16" Height="16" UseLayoutRounding="True">
              <Border Width="16" Height="16" CornerRadius="4" BorderThickness="1.5"
                      BorderBrush="{ThemeResource TextFillColorPrimaryBrush}" />
              <Ellipse Canvas.Left="3.5" Canvas.Top="3.5" Width="2.5" Height="2.5" Fill="{ThemeResource TextFillColorPrimaryBrush}" />
              <Ellipse Canvas.Left="10" Canvas.Top="3.5" Width="2.5" Height="2.5" Fill="{ThemeResource TextFillColorPrimaryBrush}" />
              <Ellipse Canvas.Left="6.75" Canvas.Top="6.75" Width="2.5" Height="2.5" Fill="{ThemeResource TextFillColorPrimaryBrush}" />
              <Ellipse Canvas.Left="3.5" Canvas.Top="10" Width="2.5" Height="2.5" Fill="{ThemeResource TextFillColorPrimaryBrush}" />
              <Ellipse Canvas.Left="10" Canvas.Top="10" Width="2.5" Height="2.5" Fill="{ThemeResource TextFillColorPrimaryBrush}" />
            </Canvas>
            """);
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(_dice);
        content.Children.Add(_text);
        Content = content;
        // A Button subclass doesn't pick up the app's rounded button style by itself.
        CornerRadius = (CornerRadius)Application.Current.Resources["ControlCornerRadius"];
        IsEnabledChanged += (_, _) => _dice.Opacity = IsEnabled ? 1 : 0.4;
        Update();
    }

    /// <summary>"album", "artist" or "genre".</summary>
    public string Kind
    {
        get => _kind;
        set { _kind = value; Update(); }
    }

    /// <summary>Show the words next to the dice (the Albums header); otherwise only the dice.</summary>
    public bool ShowText
    {
        get => _showText;
        set { _showText = value; Update(); }
    }

    private void Update()
    {
        var name = "Random " + _kind;
        _text.Text = name;
        _text.Visibility = _showText ? Visibility.Visible : Visibility.Collapsed;
        ToolTipService.SetToolTip(this, name);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(this, name);
    }
}
