using Avalonia;
using Avalonia.Animation;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Freehand.App.Design;

namespace Freehand.App.Views;

/// <summary>Shared layout and control factories.</summary>
internal static class Panels
{
    public static TextBlock Text(string text, double size = Tokens.Fonts.Body, bool muted = false) => new()
    {
        Text = text, FontFamily = Tokens.Fonts.Grotesque, FontSize = size,
        Foreground = muted ? Tokens.Brushes.Muted : Tokens.Brushes.Ink,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
    };

    /// <summary>Reading text in Spectral, for words the user said or wrote.</summary>
    public static TextBlock Serif(string text, double size = Tokens.Fonts.Transcript, bool muted = false, bool italic = false) => new()
    {
        Text = text, FontFamily = Tokens.Fonts.Serif, FontSize = size,
        FontStyle = italic ? FontStyle.Italic : FontStyle.Normal,
        Foreground = muted ? Tokens.Brushes.Muted : Tokens.Brushes.Ink,
        VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap,
    };

    public static TextBox SearchBox(string placeholder)
    {
        var search = new TextBox
        {
            Watermark = placeholder, HorizontalAlignment = HorizontalAlignment.Stretch,
            InnerLeftContent = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 15 15 L 21 21 M 17 10 A 7 7 0 1 1 3 10 A 7 7 0 1 1 17 10"),
                Stroke = Tokens.Brushes.Muted, StrokeThickness = 1.5, Width = 18, Height = 18,
                Stretch = Stretch.Uniform, Margin = new Thickness(Tokens.Space.Base, 0, Tokens.Space.Tight, 0),
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        AutomationProperties.SetName(search, placeholder);
        return search;
    }

    public static Button Button(string label, bool primary = false, bool quiet = false)
    {
        var button = new Button { Content = label, VerticalAlignment = VerticalAlignment.Center };
        if (primary) button.Classes.Add("accent");
        else if (quiet) CompactTheme.SetButtonResources(button.Resources, Brushes.Transparent, Tokens.Brushes.Muted);
        return button;
    }

    public static Button More(string name)
    {
        var button = Button("", quiet: true);
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3 };
        for (var i = 0; i < 3; i++) dots.Children.Add(new Avalonia.Controls.Shapes.Ellipse { Width = 3, Height = 3, Fill = Tokens.Brushes.Muted });
        button.Content = dots;
        AutomationProperties.SetName(button, name); ToolTip.SetTip(button, name);
        return button;
    }

    public static void Select(Button button, bool selected)
    {
        CompactTheme.SetButtonResources(button.Resources,
            selected ? Tokens.Brushes.Accent : Brushes.Transparent,
            selected ? Tokens.Brushes.AccentInk : Tokens.Brushes.Muted);
        if (selected) foreach (var state in new[] { "PointerOver", "Pressed" }) button.Resources["ButtonBackground" + state] = Tokens.Brushes.Accent;
        button.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
        AutomationProperties.SetName(button, button.Content + (selected ? ", selected" : ""));
    }

    /// <summary>The search field that opens a list tab, with the tab's actions docked right.</summary>
    public static Border SearchRow(Control search, params Control[] trailing)
    {
        var row = new DockPanel();
        foreach (var control in trailing.Reverse())
        {
            control.Margin = new Thickness(Tokens.Space.Snug, 0, 0, 0);
            row.Children.Add(Docked(control, Dock.Right));
        }
        row.Children.Add(search);
        return new Border { Padding = new Thickness(Tokens.Space.Gutter, Tokens.Space.Wide, Tokens.Space.Gutter, Tokens.Space.Base), Child = row };
    }

    /// <summary>A scrolling column that keeps content on the gutters and the scrollbar at the window edge.</summary>
    public static ScrollViewer Column(Control content)
    {
        content.Margin = new Thickness(Tokens.Space.Gutter - Tokens.Radius.Row, 0, Tokens.Space.Gutter - Tokens.Radius.Row, Tokens.Space.Wide);
        return new ScrollViewer { Content = content, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
    }

    /// <summary>A list row that warms under the pointer and reveals its quiet actions.</summary>
    public static Border Entry(Control content) => new()
    {
        Classes = { "entry" }, CornerRadius = new CornerRadius(Tokens.Radius.Row),
        Padding = new Thickness(Tokens.Radius.Row, Tokens.Space.Base + Tokens.Space.Hair), Child = content,
        Transitions = [new BrushTransition { Property = Border.BackgroundProperty, Duration = Tokens.Motion.Quick }],
    };

    /// <summary>Actions hidden until their row is hovered or focused.</summary>
    public static StackPanel Reveal(params Control[] actions)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight, VerticalAlignment = VerticalAlignment.Top,
            Classes = { "reveal" },
            Transitions = [new DoubleTransition { Property = Visual.OpacityProperty, Duration = Tokens.Motion.Quick }],
        };
        panel.Children.AddRange(actions);
        return panel;
    }

    /// <summary>An italic Spectral heading followed by a seam to the right edge.</summary>
    public static Grid Heading(string text)
    {
        var label = Serif(text, Tokens.Fonts.Day, muted: true, italic: true);
        var seam = new Border { Height = Tokens.Border.Hairline, Background = Tokens.Brushes.Seam, VerticalAlignment = VerticalAlignment.Center };
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = Tokens.Space.Base,
            Margin = new Thickness(Tokens.Radius.Row, Tokens.Space.Wide, Tokens.Radius.Row, Tokens.Space.Tight), Children = { label, seam },
        };
        Grid.SetColumn(seam, 1);
        return grid;
    }

    /// <summary>One bordered keycap per key in a formatted shortcut.</summary>
    public static StackPanel Keycaps(string shortcut, double size = Tokens.Fonts.Label)
    {
        var caps = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight, VerticalAlignment = VerticalAlignment.Center };
        foreach (var key in shortcut.Split(" + "))
            caps.Children.Add(new Border
            {
                BorderBrush = Tokens.Brushes.Seam, BorderThickness = new Thickness(Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline * 2),
                Background = Tokens.Brushes.Panel, CornerRadius = new CornerRadius(Tokens.Radius.Field - Tokens.Space.Hair),
                Padding = new Thickness(Tokens.Space.Snug, Tokens.Space.Hair), VerticalAlignment = VerticalAlignment.Center,
                Child = Text(key, size, muted: true),
            });
        return caps;
    }

    /// <summary>A quiet centered line in the reading face, with optional content beneath.</summary>
    public static Control EmptyState(string label, Control? below = null)
    {
        var line = Serif(label, Tokens.Fonts.Empty, muted: true, italic: true);
        line.HorizontalAlignment = HorizontalAlignment.Center; line.TextAlignment = TextAlignment.Center;
        var stack = new StackPanel { Spacing = Tokens.Space.Roomy, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, Tokens.Space.Gutter * 2, 0, 0), Children = { line } };
        if (below is not null) { below.HorizontalAlignment = HorizontalAlignment.Center; stack.Children.Add(below); }
        return stack;
    }

    public static Control Docked(Control control, Dock side) { DockPanel.SetDock(control, side); return control; }

    public static StackPanel Labelled(string label, Control content) => new()
    {
        Spacing = Tokens.Space.Snug, Children = { Text(label, Tokens.Fonts.Label, muted: true), content },
    };
}
