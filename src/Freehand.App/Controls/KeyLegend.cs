using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Freehand.App.Design;

namespace Freehand.App.Controls;

/// <summary>A formatted shortcut drawn as keycaps: a symbol, the key's name, and an L or R legend for sided keys.</summary>
internal sealed class KeyLegend : WrapPanel
{
    private static readonly FontFamily Symbols = new("Segoe UI Symbol, Segoe UI");

    internal KeyLegend(string shortcut, double size = Tokens.Fonts.Label)
    {
        Shortcut = shortcut;
        Orientation = Orientation.Horizontal; ItemSpacing = Tokens.Space.Tight; LineSpacing = Tokens.Space.Tight;
        VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(this, shortcut);
        foreach (var key in shortcut.Split(" + ")) Children.Add(Cap(key, size));
    }

    /// <summary>The shortcut as <see cref="HotkeyLabel.Format"/> wrote it.</summary>
    internal string Shortcut { get; }

    private static Border Cap(string key, double size)
    {
        var (side, name) = key.Split(' ', 2) is [("Left" or "Right") and var s, ("Ctrl" or "Shift" or "Alt" or "Win") and var n]
            ? (s[0].ToString(), n) : ("", key);
        var face = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight + Tokens.Space.Hair, VerticalAlignment = VerticalAlignment.Center };
        if (Glyph(name) is { } glyph)
            face.Children.Add(new TextBlock
            {
                Text = glyph, FontFamily = Symbols, FontSize = size + 4, Margin = new Thickness(0, -2, 0, 0), Foreground = Tokens.Brushes.Ink, VerticalAlignment = VerticalAlignment.Center,
            });
        // Arrow keys read as their symbol alone; every other key keeps its name.
        if (name is not ("Up" or "Down" or "Left" or "Right"))
            face.Children.Add(new TextBlock
            {
                Text = name, FontFamily = Tokens.Fonts.Grotesque, FontSize = size, VerticalAlignment = VerticalAlignment.Center,
                Foreground = name.Length == 1 ? Tokens.Brushes.Ink : Tokens.Brushes.Muted,
            });
        if (side.Length > 0)
            face.Children.Add(new TextBlock
            {
                Text = side, FontFamily = Tokens.Fonts.Grotesque, FontSize = size - 4, FontWeight = FontWeight.SemiBold,
                Foreground = Tokens.Brushes.Muted, Opacity = 0.8, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -1, 0, 0),
            });
        return new Border
        {
            BorderBrush = Tokens.Brushes.Seam, Background = Tokens.Brushes.Panel,
            BorderThickness = new Thickness(Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline, Tokens.Border.Hairline * 2),
            CornerRadius = new CornerRadius(Tokens.Radius.Field - Tokens.Space.Hair),
            Padding = new Thickness(Tokens.Space.Snug, Tokens.Space.Hair + 1), MinWidth = size * 2.2, Child = face,
        };
    }

    private static string? Glyph(string name) => name switch
    {
        "Ctrl" => "⌃", "Shift" => "⇧", "Alt" => "⌥", "Win" => "⊞", "Space" => "␣", "Enter" => "↵", "Tab" => "⇥",
        "Backspace" => "⌫", "Escape" => "⎋", "Caps Lock" => "⇪", "Delete" => "⌦", "Home" => "⇱", "End" => "⇲",
        "Page Up" => "⇞", "Page Down" => "⇟", "Up" => "↑", "Down" => "↓", "Left" => "←", "Right" => "→", "Menu" => "≣",
        _ => null,
    };
}
