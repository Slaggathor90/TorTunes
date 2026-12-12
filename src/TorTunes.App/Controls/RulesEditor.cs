using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using TorTunes.Core.Models;
using TorTunes.Sync.Models;

namespace TorTunes.App.Controls;

/// <summary>
/// The preset's conversion rules as a list. Each rule reads "songs in these formats, up to/above this → copy, or convert to this":
/// the input on the left, the output on the right, and the arrows line up in one column.
/// Every underlined part is a setting; clicking it opens a small panel of buttons you switch on and off.
/// Rules are read top to bottom; the first that fits a song is used.
/// </summary>
public sealed class RulesEditor : StackPanel
{
    private readonly List<ConversionRule> _rules;

    private static readonly AudioCodec[] Lossless = ConversionRule.LosslessFormats;
    private static readonly AudioCodec[] Lossy = ConversionRule.LossyFormats;

    public RulesEditor(IEnumerable<ConversionRule> rules)
    {
        _rules = rules.Select(r => r.Clone()).ToList();
        Spacing = 8;
        Rebuild();
    }

    /// <summary>The rules as edited. With none left, everything is copied as it is.</summary>
    public List<ConversionRule> Rules
    {
        get
        {
            if (_rules.Count > 0) return _rules.Select(r => r.Clone()).ToList();
            var keep = new ConversionRule { When = RuleWhen.Any, Action = RuleAction.Copy };
            keep.SetFormats(Lossy);
            return [keep];
        }
    }

    private void Rebuild()
    {
        Children.Clear();
        for (int i = 0; i < _rules.Count; i++) Children.Add(RuleRow(i));

        var add = new HyperlinkButton { Content = new TextBlock { Text = "+ Add a rule", TextDecorations = Windows.UI.Text.TextDecorations.Underline }, Padding = new Thickness(2, 4, 2, 4) };
        ToolTipService.SetToolTip(add, "Adds a rule at the top. The first rule that fits a song is the one used.");
        add.Click += (_, _) =>
        {
            var r = new ConversionRule { When = RuleWhen.Any, Action = RuleAction.Convert, Format = OutputFormat.Aac, OutBitrate = 256 };
            r.SetFormats(Lossless);
            _rules.Insert(0, r);
            Rebuild();
        };
        Children.Add(add);
        Children.Add(new TextBlock
        {
            Text = "Read top to bottom: the first rule that fits a song is used. A song no rule fits is copied as it is. Nothing is ever upsampled.",
            FontSize = 12, Opacity = 0.75, TextWrapping = TextWrapping.Wrap,
        });
    }

    // ---------------------------------------------------------------- one rule

    private UIElement RuleRow(int index)
    {
        var r = _rules[index];

        // Input (left): which songs.
        var input = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        input.Children.Add(Param(r.FormatsText(), FormatsFlyout(r)));
        input.Children.Add(Param(ConversionRule.WhenText(r.When), WhenFlyout(r)));
        // The limit stays visible with "any" (dimmed, since it isn't used); choosing a value there makes the rule "up to" it.
        void SetLimit(Action set) { set(); if (r.When == RuleWhen.Any) r.When = RuleWhen.UpTo; }
        var limit = Param(r.LimitText, r.SourceIsLossy ? BitrateFlyout("Up to / above this bit rate", r.MaxBitrate, k => SetLimit(() => r.MaxBitrate = k))
            : QualityFlyout(r.MaxBitDepth, r.MaxSampleRate, (b, s) => SetLimit(() => (r.MaxBitDepth, r.MaxSampleRate) = (b, s))));
        if (r.When == RuleWhen.Any) { limit.Opacity = 0.45; ToolTipService.SetToolTip(limit, "Not used while the rule says \"any\". Pick a value to make it \"up to\" that."); }
        input.Children.Add(limit);

        // Output (right): what happens to them.
        var output = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
        output.Children.Add(Param(r.Action == RuleAction.Copy ? "Copy as it is" : "Convert to", ActionFlyout(r)));
        if (r.Action == RuleAction.Convert)
        {
            output.Children.Add(Param(r.Format.Label(), OutputFlyout(r)));
            output.Children.Add(Param(r.OutQualityText, r.Format.IsLossy() ? BitrateFlyout("Bit rate", r.OutBitrate, k => r.OutBitrate = k)
                : QualityFlyout(r.OutBitDepth, r.OutSampleRate, (b, s) => (r.OutBitDepth, r.OutSampleRate) = (b, s))));
        }

        var outputColumn = new StackPanel { Spacing = 4 };
        outputColumn.Children.Add(output);
        if (r.Action == RuleAction.Convert && r.Format.IsLossy())
        {
            // Only MP3 and AAC copies get their own cover choice.
            var cover = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            cover.Children.Add(new TextBlock { Text = $"Only for {r.Format.Label()}:", FontSize = 12, Opacity = 0.75, VerticalAlignment = VerticalAlignment.Center });
            cover.Children.Add(Param("Cover art: " + ConversionRule.CoverText(r.CoverMaxPx), CoverFlyout(r)));
            outputColumn.Children.Add(cover);
        }

        var arrow = new TextBlock { Text = "→", FontSize = 16, Opacity = 0.6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };

        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Top };
        tools.Children.Add(Tool("", "Move this rule up", index > 0, () => Move(index, -1)));
        tools.Children.Add(Tool("", "Move this rule down", index < _rules.Count - 1, () => Move(index, +1)));
        tools.Children.Add(Tool("", "Remove this rule", true, () => { _rules.RemoveAt(index); Rebuild(); }));

        // Two equal columns around a fixed arrow column, so every rule's arrow sits in the same place and input and output have room.
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        input.VerticalAlignment = VerticalAlignment.Top;
        output.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(input);
        Grid.SetColumn(arrow, 1); grid.Children.Add(arrow);
        Grid.SetColumn(outputColumn, 2); grid.Children.Add(outputColumn);
        Grid.SetColumn(tools, 3); grid.Children.Add(tools);

        return new Border
        {
            Child = grid, Padding = new Thickness(14, 8, 6, 8), CornerRadius = new CornerRadius(8),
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

    // ---------------------------------------------------------------- the panels

    private Flyout FormatsFlyout(ConversionRule r)
    {
        var flyout = NewFlyout(out var panel);
        var on = r.FormatList().ToHashSet();
        var all = new Dictionary<AudioCodec, ToggleButton>();
        void Group(string header, AudioCodec[] codecs)
        {
            panel.Children.Add(Header(header));
            var row = ButtonRow();
            foreach (var c in codecs)
            {
                var b = Toggle(ConversionRule.FormatName(c), on.Contains(c));
                all[c] = b;
                b.Click += (_, _) =>
                {
                    if (b.IsChecked == true)
                    {
                        on.Add(c);
                        // A rule is about lossless songs or lossy songs, not both: switch the other group off.
                        foreach (var other in (Lossless.Contains(c) ? Lossy : Lossless)) { on.Remove(other); all[other].IsChecked = false; }
                    }
                    else on.Remove(c);
                    r.SetFormats(Lossless.Concat(Lossy).Where(on.Contains));
                };
                row.Children.Add(b);
            }
            panel.Children.Add(row);
        }
        Group("Lossless", Lossless);
        Group("Lossy", Lossy);
        panel.Children.Add(Note("Switch formats on and off. This rule applies to the ones that are on."));
        return flyout;
    }

    private Flyout WhenFlyout(ConversionRule r)
    {
        var flyout = NewFlyout(out var panel);
        panel.Children.Add(Header("Songs that are"));
        panel.Children.Add(Exclusive(flyout, [("up to", RuleWhen.UpTo == r.When), ("above", RuleWhen.Above == r.When), ("any", RuleWhen.Any == r.When)],
            i => r.When = new[] { RuleWhen.UpTo, RuleWhen.Above, RuleWhen.Any }[i], closeOnPick: true));
        panel.Children.Add(Note("\"Any\" ignores the limit."));
        return flyout;
    }

    private Flyout ActionFlyout(ConversionRule r)
    {
        var flyout = NewFlyout(out var panel);
        panel.Children.Add(Exclusive(flyout, [("Copy as it is", r.Action == RuleAction.Copy), ("Convert to", r.Action == RuleAction.Convert)],
            i => r.Action = i == 0 ? RuleAction.Copy : RuleAction.Convert, closeOnPick: true));
        return flyout;
    }

    private Flyout OutputFlyout(ConversionRule r)
    {
        var flyout = NewFlyout(out var panel);
        var formats = new[] { OutputFormat.Flac, OutputFormat.Alac, OutputFormat.Mp3, OutputFormat.Aac };
        panel.Children.Add(Header("Convert to"));
        panel.Children.Add(Exclusive(flyout, formats.Select(f => (f.Label(), f == r.Format)).ToArray(), i => r.Format = formats[i], closeOnPick: true));
        panel.Children.Add(Note("FLAC and ALAC are lossless. MP3 and AAC are smaller, but lossy."));
        return flyout;
    }

    private Flyout QualityFlyout(int bits, int rate, Action<int, int> set)
    {
        var flyout = NewFlyout(out var panel);
        panel.Children.Add(Header("Bit depth"));
        panel.Children.Add(Exclusive(flyout, ConversionRule.BitDepthChoices.Select(b => ($"{b}-bit", b == bits)).ToArray(),
            i => { bits = ConversionRule.BitDepthChoices[i]; set(bits, rate); }, closeOnPick: false));
        panel.Children.Add(Header("Sample rate"));
        panel.Children.Add(Exclusive(flyout, ConversionRule.SampleRateChoices.Select(s => (ConversionRule.RateText(s), s == rate)).ToArray(),
            i => { rate = ConversionRule.SampleRateChoices[i]; set(bits, rate); }, closeOnPick: false));
        return flyout;
    }

    private Flyout BitrateFlyout(string header, int current, Action<int> set)
    {
        var flyout = NewFlyout(out var panel);
        panel.Children.Add(Header(header));
        panel.Children.Add(Exclusive(flyout, ConversionRule.BitrateChoices.Select(k => (ConversionRule.BitrateText(k), k == current)).ToArray(),
            i => set(ConversionRule.BitrateChoices[i]), closeOnPick: true));
        return flyout;
    }

    private Flyout CoverFlyout(ConversionRule r)
    {
        var flyout = NewFlyout(out var panel);
        panel.Children.Add(Header("Cover art in these copies"));
        panel.Children.Add(Exclusive(flyout, ConversionRule.CoverChoices.Select(c => (ConversionRule.CoverText(c), c == r.CoverMaxPx)).ToArray(),
            i => r.CoverMaxPx = ConversionRule.CoverChoices[i], closeOnPick: true));
        return flyout;
    }

    // ---------------------------------------------------------------- small pieces

    /// <summary>A setting in a rule: plain underlined text that opens its panel.</summary>
    private static Button Param(string text, Flyout flyout) => new()
    {
        Content = new TextBlock { Text = text, TextDecorations = Windows.UI.Text.TextDecorations.Underline },
        Flyout = flyout, Padding = new Thickness(4, 3, 4, 3), MinHeight = 0, VerticalAlignment = VerticalAlignment.Top,
        Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
        Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextFillColorPrimaryBrush"],
    };

    /// <summary>A panel whose changes show up in the rule when it closes (the panel stays put while you click around in it).</summary>
    private Flyout NewFlyout(out StackPanel panel)
    {
        panel = new StackPanel { Spacing = 8 };
        var flyout = new Flyout { Content = panel, Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        flyout.Closed += (_, _) => DispatcherQueue.TryEnqueue(Rebuild);
        return flyout;
    }

    /// <summary>Buttons where picking one switches the others off. The one that is on stays on if you press it again.</summary>
    private static StackPanel Exclusive(Flyout flyout, (string Label, bool On)[] items, Action<int> pick, bool closeOnPick)
    {
        var row = ButtonRow();
        var buttons = items.Select(i => Toggle(i.Label, i.On)).ToList();
        for (int n = 0; n < buttons.Count; n++)
        {
            int index = n;
            buttons[n].Click += (_, _) =>
            {
                foreach (var b in buttons) b.IsChecked = b == buttons[index];
                pick(index);
                if (closeOnPick) flyout.Hide();
            };
            row.Children.Add(buttons[n]);
        }
        return row;
    }

    private static ToggleButton Toggle(string label, bool on) => new() { Content = label, IsChecked = on, MinWidth = 64, Padding = new Thickness(10, 5, 10, 5) };
    private static StackPanel ButtonRow() => new() { Orientation = Orientation.Horizontal, Spacing = 6 };
    private static TextBlock Header(string text) => new() { Text = text, FontSize = 12, Opacity = 0.75 };
    private static TextBlock Note(string text) => new() { Text = text, FontSize = 12, Opacity = 0.6, TextWrapping = TextWrapping.Wrap, MaxWidth = 380 };

    private static Button Tool(string glyph, string name, bool enabled, Action click)
    {
        var b = new Button { Content = new FontIcon { Glyph = glyph, FontSize = 12 }, Padding = new Thickness(8, 6, 8, 6), IsEnabled = enabled, Background = null, BorderThickness = new Thickness(0) };
        AutomationProperties.SetName(b, name);
        ToolTipService.SetToolTip(b, name);
        b.Click += (_, _) => click();
        return b;
    }
}
