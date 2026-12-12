using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using TorTunes.Sync.Models;

namespace TorTunes.App.Controls;

/// <summary>
/// The preset's conversion rules as a list: each rule reads "songs like this, up to/above this → copy, or convert to this".
/// Every part of a rule is a button that opens a small menu. Rules are read top to bottom; the first that fits a song is used.
/// </summary>
public sealed class RulesEditor : StackPanel
{
    private readonly List<ConversionRule> _rules;

    private static readonly RuleSource[] Sources =
        [RuleSource.FlacOrAlac, RuleSource.Flac, RuleSource.Alac, RuleSource.WavOrAiff, RuleSource.Wav, RuleSource.Aiff, RuleSource.AnyLossless, RuleSource.Lossy];

    public RulesEditor(IEnumerable<ConversionRule> rules)
    {
        _rules = rules.Select(r => r.Clone()).ToList();
        Spacing = 8;
        Rebuild();
    }

    /// <summary>The rules as edited. With none left, lossy songs are kept as they are and so is everything else.</summary>
    public List<ConversionRule> Rules => _rules.Count > 0
        ? _rules.Select(r => r.Clone()).ToList()
        : [new ConversionRule { Source = RuleSource.Lossy, When = RuleWhen.Any, Action = RuleAction.Copy }];

    private void Rebuild()
    {
        Children.Clear();
        for (int i = 0; i < _rules.Count; i++) Children.Add(RuleRow(i));

        var add = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new FontIcon { Glyph = "", FontSize = 12 }, new TextBlock { Text = "Add a rule" } } } };
        ToolTipService.SetToolTip(add, "Adds a rule at the top. The first rule that fits a song is the one used.");
        add.Click += (_, _) =>
        {
            _rules.Insert(0, new ConversionRule { Source = RuleSource.AnyLossless, When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Aac, OutBitrate = 256 });
            Rebuild();
        };
        Children.Add(add);
        Children.Add(new TextBlock
        {
            Text = "Read top to bottom: the first rule that fits a song is used. A song no rule fits is copied as it is. Nothing is ever upsampled.",
            FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
        });
    }

    private UIElement RuleRow(int index)
    {
        var r = _rules[index];

        var line1 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
        line1.Children.Add(Chip(ConversionRule.SourceText(r.Source), Sources.Select(s => (ConversionRule.SourceText(s), s == r.Source, (Action)(() => r.Source = s))).ToArray()));
        line1.Children.Add(Chip(ConversionRule.WhenText(r.When), new[] { RuleWhen.UpTo, RuleWhen.Above, RuleWhen.Any }
            .Select(w => (ConversionRule.WhenText(w), w == r.When, (Action)(() => r.When = w))).ToArray()));
        if (r.When != RuleWhen.Any)
        {
            line1.Children.Add(r.SourceIsLossy
                ? Chip(r.LimitText, ConversionRule.BitrateChoices.Select(k => (ConversionRule.BitrateText(k), k == r.MaxBitrate, (Action)(() => r.MaxBitrate = k))).ToArray())
                : Chip(r.LimitText, ConversionRule.QualityChoices.Select(q => (ConversionRule.QualityText(q.Bits, q.Rate), q == (r.MaxBitDepth, r.MaxSampleRate),
                    (Action)(() => (r.MaxBitDepth, r.MaxSampleRate) = q))).ToArray()));
        }
        line1.Children.Add(new TextBlock { Text = "→", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0), Opacity = 0.7 });
        line1.Children.Add(Chip(r.Action == RuleAction.Copy ? "Copy as it is" : "Convert to", new[]
        {
            ("Copy as it is", r.Action == RuleAction.Copy, (Action)(() => r.Action = RuleAction.Copy)),
            ("Convert to", r.Action == RuleAction.Convert, (Action)(() => r.Action = RuleAction.Convert)),
        }));
        if (r.Action == RuleAction.Convert)
        {
            line1.Children.Add(Chip(r.Format.Label(), new[] { OutputFormat.Flac, OutputFormat.Alac, OutputFormat.Mp3, OutputFormat.Aac }
                .Select(f => (f.IsLossy() ? $"{f.Label()} · lossy" : f.Label(), f == r.Format, (Action)(() => r.Format = f))).ToArray()));
            line1.Children.Add(r.Format.IsLossy()
                ? Chip(r.OutQualityText, ConversionRule.BitrateChoices.Select(k => (ConversionRule.BitrateText(k), k == r.OutBitrate, (Action)(() => r.OutBitrate = k))).ToArray())
                : Chip(r.OutQualityText, ConversionRule.QualityChoices.Select(q => (ConversionRule.QualityText(q.Bits, q.Rate), q == (r.OutBitDepth, r.OutSampleRate),
                    (Action)(() => (r.OutBitDepth, r.OutSampleRate) = q))).ToArray()));
        }

        var lines = new StackPanel { Spacing = 6 };
        lines.Children.Add(line1);
        if (r.Action == RuleAction.Convert && r.Format.IsLossy())
        {
            // Only MP3 and AAC copies get their own cover choice.
            var line2 = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            line2.Children.Add(new TextBlock { Text = $"Only for {r.Format.Label()}:", FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
            line2.Children.Add(Chip("Cover art: " + ConversionRule.CoverText(r.CoverMaxPx),
                ConversionRule.CoverChoices.Select(c => (ConversionRule.CoverText(c), c == r.CoverMaxPx, (Action)(() => r.CoverMaxPx = c))).ToArray()));
            lines.Children.Add(line2);
        }

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        tools.Children.Add(Tool("", "Move this rule up", index > 0, () => Move(index, -1)));
        tools.Children.Add(Tool("", "Move this rule down", index < _rules.Count - 1, () => Move(index, +1)));
        tools.Children.Add(Tool("", "Remove this rule", true, () => { _rules.RemoveAt(index); Rebuild(); }));

        var grid = new Grid { ColumnSpacing = 8 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.Children.Add(lines);
        Grid.SetColumn(tools, 1);
        grid.Children.Add(tools);

        return new Border
        {
            Child = grid, Padding = new Thickness(10, 8, 6, 8), CornerRadius = new CornerRadius(8),
            Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["CardBackgroundFillColorDefaultBrush"],
        };
    }

    private void Move(int index, int by)
    {
        int to = index + by;
        if (to < 0 || to >= _rules.Count) return;
        (_rules[index], _rules[to]) = (_rules[to], _rules[index]);
        Rebuild();
    }

    private static Button Tool(string glyph, string name, bool enabled, Action click)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6), IsEnabled = enabled, Background = null, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(b, name);
        ToolTipService.SetToolTip(b, name);
        b.Click += (_, _) => click();
        return b;
    }

    /// <summary>A part of a rule: shows its value, and opens a menu of the other choices.</summary>
    private Button Chip(string text, (string Label, bool On, Action Pick)[] choices)
    {
        var group = "rule-" + Guid.NewGuid().ToString("N");
        var flyout = new MenuFlyout();
        foreach (var c in choices)
        {
            var item = new RadioMenuFlyoutItem { Text = c.Label, GroupName = group, IsChecked = c.On };
            item.Click += (_, _) =>
            {
                c.Pick();
                // Rebuild after the menu has closed, so the control it came from isn't removed under it.
                DispatcherQueue.TryEnqueue(Rebuild);
            };
            flyout.Items.Add(item);
        }
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        content.Children.Add(new FontIcon { Glyph = "", FontSize = 9, VerticalAlignment = VerticalAlignment.Center, Opacity = 0.7 });
        return new Button { Content = content, Flyout = flyout, Padding = new Thickness(10, 5, 8, 5), MinHeight = 32 };
    }
}
