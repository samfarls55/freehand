using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;
using Freehand.App.Design;

namespace Freehand.App.Controls;

/// <summary>A formatted shortcut drawn as keycaps joined by plus signs, the way Windows writes Ctrl+Alt+Del.</summary>
internal sealed class KeyLegend : WrapPanel
{
    // Windows names its keys in text and joins them with a plus (Ctrl+Alt+Del); only the Windows logo
    // and the arrows are drawn. Arrows are bold Phosphor icons (MIT, Assets/Icons/Phosphor-LICENSE.txt)
    // on their 256-unit grid; the Windows key uses the four-pane logo.
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["Win"] = "M24,24H118V118H24Z M138,24H232V118H138Z M24,138H118V232H24Z M138,138H232V232H138Z",
        ["Up"] = "M208.49,120.49a12,12,0,0,1-17,0L140,69V216a12,12,0,0,1-24,0V69L64.49,120.49a12,12,0,0,1-17-17l72-72a12,12,0,0,1,17,0l72,72A12,12,0,0,1,208.49,120.49Z",
        ["Down"] = "M208.49,152.49l-72,72a12,12,0,0,1-17,0l-72-72a12,12,0,0,1,17-17L116,187V40a12,12,0,0,1,24,0V187l51.51-51.52a12,12,0,0,1,17,17Z",
        ["Left"] = "M228,128a12,12,0,0,1-12,12H69l51.52,51.51a12,12,0,0,1-17,17l-72-72a12,12,0,0,1,0-17l72-72a12,12,0,0,1,17,17L69,116H216A12,12,0,0,1,228,128Z",
        ["Right"] = "M224.49,136.49l-72,72a12,12,0,0,1-17-17L187,140H40a12,12,0,0,1,0-24H187L135.51,64.48a12,12,0,0,1,17-17l72,72A12,12,0,0,1,224.49,136.49Z",
    };

    internal KeyLegend(string shortcut, double size = Tokens.Fonts.Label)
    {
        Shortcut = shortcut;
        Orientation = Orientation.Horizontal; ItemSpacing = Tokens.Space.Tight + Tokens.Space.Hair; LineSpacing = Tokens.Space.Tight;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, shortcut);
        var keys = shortcut.Split(" + ");
        for (var i = 0; i < keys.Length; i++)
        {
            Control cap = Cap(keys[i], size);
            // The plus trails its key so a wrapped line ends on "+" and reads as continuing.
            if (i < keys.Length - 1)
                cap = new StackPanel { Orientation = Orientation.Horizontal, Spacing = ItemSpacing, Children = { cap, Label("+", size, Tokens.Brushes.Muted) } };
            Children.Add(cap);
        }
    }

    /// <summary>The shortcut as <see cref="HotkeyLabel.Format"/> wrote it.</summary>
    internal string Shortcut { get; }

    private static Border Cap(string key, double size)
    {
        var (side, name) = key.Split(' ', 2) is [("Left" or "Right") and var s, ("Ctrl" or "Shift" or "Alt" or "Win") and var n]
            ? (s, n) : ("", key);
        var face = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight + Tokens.Space.Hair,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
        };
        if (Icons.TryGetValue(name, out var data)) face.Children.Add(Icon(data, size));
        if (side.Length > 0) face.Children.Add(Label(side, size, Tokens.Brushes.Muted));
        // Arrow keys read as their arrow alone; every other key keeps its name.
        if (name is not ("Up" or "Down" or "Left" or "Right")) face.Children.Add(Label(name, size, Tokens.Brushes.Ink));
        return new Border
        {
            BorderBrush = Tokens.Brushes.Seam, Background = Tokens.Brushes.Panel,
            BorderThickness = new Thickness(Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline * 2),
            CornerRadius = new CornerRadius(Tokens.Radius.Field - Tokens.Space.Hair),
            Height = size * 2, MinWidth = size * 2, Padding = new Thickness(Tokens.Space.Snug, 0), Child = face,
        };
    }

    private static TextBlock Label(string text, double size, IBrush foreground) => new()
    {
        Text = text, FontFamily = Tokens.Fonts.Grotesque, FontSize = size, Foreground = foreground, VerticalAlignment = VerticalAlignment.Center,
    };

    /// <summary>The icon on one shared scale, so stroke weights match, centered on its own drawn bounds.</summary>
    private static Path Icon(string data, double size)
    {
        var geometry = StreamGeometry.Parse(data);
        var bounds = geometry.Bounds; var scale = size / 256 * 0.9;
        geometry.Transform = new MatrixTransform(Matrix.CreateTranslation(-bounds.X, -bounds.Y) * Matrix.CreateScale(scale, scale));
        return new Path { Data = geometry, Fill = Tokens.Brushes.Ink, Stretch = Stretch.None, VerticalAlignment = VerticalAlignment.Center };
    }
}
