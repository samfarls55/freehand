using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Path = Avalonia.Controls.Shapes.Path;
using Avalonia.Layout;
using Avalonia.Media;
using Freehand.App.Design;

namespace Freehand.App.Controls;

/// <summary>A formatted shortcut drawn as keycaps: a vector symbol, then the key's side and name.</summary>
internal sealed class KeyLegend : WrapPanel
{
    // Bold Phosphor icons (MIT, Assets/Icons/Phosphor-LICENSE.txt) on their 256-unit grid. The Windows
    // key uses the four-pane logo, which Phosphor draws in its older perspective form.
    private static readonly Dictionary<string, string> Icons = new()
    {
        ["Ctrl"] = "M208.49,128.49a12,12,0,0,1-17,0L128,65,64.49,128.49a12,12,0,0,1-17-17l72-72a12,12,0,0,1,17,0l72,72A12,12,0,0,1,208.49,128.49Z",
        ["Shift"] = "M232.48,111.51l-96-96a12,12,0,0,0-17,0l-96,96A12,12,0,0,0,32,132H68v76a20,20,0,0,0,20,20h80a20,20,0,0,0,20-20V132h36a12,12,0,0,0,8.48-20.49ZM176,108a12,12,0,0,0-12,12v84H92V120a12,12,0,0,0-12-12H61l67-67,67,67Z",
        ["Alt"] = "M236,192a12,12,0,0,1-12,12H160.94a19.89,19.89,0,0,1-17.88-11.06L92.58,92H32a12,12,0,0,1,0-24H95.06a19.89,19.89,0,0,1,17.88,11.06L163.42,180H224A12,12,0,0,1,236,192ZM152,92h72a12,12,0,0,0,0-24H152a12,12,0,0,0,0,24Z",
        ["Win"] = "M24,24H118V118H24Z M138,24H232V118H138Z M24,138H118V232H24Z M138,138H232V232H138Z",
        ["Enter"] = "M71.51,144.49a12,12,0,0,1,0-17l24-24a12,12,0,0,1,17,17L109,124h55V104a12,12,0,0,1,24,0v32a12,12,0,0,1-12,12H109l3.52,3.51a12,12,0,0,1-17,17ZM236,56V200a20,20,0,0,1-20,20H40a20,20,0,0,1-20-20V56A20,20,0,0,1,40,36H216A20,20,0,0,1,236,56Zm-24,4H44V196H212Z",
        ["Tab"] = "M184.49,119.51a12,12,0,0,1,0,17l-72,72a12,12,0,0,1-17-17L147,140H32a12,12,0,0,1,0-24H147L95.51,64.49a12,12,0,0,1,17-17ZM216,28a12,12,0,0,0-12,12V216a12,12,0,0,0,24,0V40A12,12,0,0,0,216,28Z",
        ["Backspace"] = "M216,36H68.53a20.09,20.09,0,0,0-17.15,9.71L5.71,121.83a12,12,0,0,0,0,12.34l45.67,76.12A20.09,20.09,0,0,0,68.53,220H216a20,20,0,0,0,20-20V56A20,20,0,0,0,216,36Zm-4,160H70.8L30,128,70.8,60H212ZM103.51,143.51,119,128l-15.52-15.51a12,12,0,0,1,17-17L136,111l15.51-15.52a12,12,0,0,1,17,17L153,128l15.52,15.51a12,12,0,0,1-17,17L136,145l-15.51,15.52a12,12,0,0,1-17-17Z",
        ["Caps Lock"] = "M232.48,111.51l-96-96a12,12,0,0,0-17,0l-96,96A12,12,0,0,0,32,132H68v44a12,12,0,0,0,12,12h96a12,12,0,0,0,12-12V132h36a12,12,0,0,0,8.48-20.49ZM176,108a12,12,0,0,0-12,12v44H92V120a12,12,0,0,0-12-12H61l67-67,67,67Zm12,108a12,12,0,0,1-12,12H80a12,12,0,0,1,0-24h96A12,12,0,0,1,188,216Z",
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
        foreach (var key in shortcut.Split(" + ")) Children.Add(Cap(key, size));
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
