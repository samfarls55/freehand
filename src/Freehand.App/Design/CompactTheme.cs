using Avalonia;
using Avalonia.Controls;
using Avalonia.Animation;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;

namespace Freehand.App.Design;

/// <summary>Logo-derived styling over the native Fluent control templates.</summary>
internal sealed class CompactTheme : Styles
{
    public CompactTheme()
    {
        Resources["SystemAccentColor"] = Tokens.Colors.Accent;
        Resources["SystemControlHighlightAccentBrush"] = Tokens.Brushes.Accent;
        Resources["SystemControlForegroundBaseHighBrush"] = Tokens.Brushes.Ink;
        Resources["SystemControlForegroundBaseMediumBrush"] = Tokens.Brushes.Muted;
        Resources["TextControlPlaceholderForeground"] = Tokens.Brushes.Muted;
        Resources["TextControlPlaceholderForegroundFocused"] = Tokens.Brushes.Muted;
        Resources["TextControlPlaceholderForegroundPointerOver"] = Tokens.Brushes.Muted;
        Resources["TextControlBackground"] = Tokens.Brushes.Panel;
        Resources["TextControlBackgroundPointerOver"] = Tokens.Brushes.Cap;
        Resources["TextControlBackgroundFocused"] = Tokens.Brushes.Panel;
        Resources["TextControlBorderBrush"] = Tokens.Brushes.Seam;
        Resources["TextControlBorderBrushPointerOver"] = Tokens.Brushes.Muted;
        Resources["TextControlBorderBrushFocused"] = Tokens.Brushes.Accent;
        Resources["TextControlForeground"] = Tokens.Brushes.Ink;
        Resources["TextControlForegroundFocused"] = Tokens.Brushes.Ink;
        Resources["TextControlForegroundPointerOver"] = Tokens.Brushes.Ink;
        foreach (var suffix in new[] { "", "PointerOver", "Pressed" })
        {
            Resources["ToggleSwitchFillOn" + suffix] = Tokens.Brushes.Accent;
            Resources["ToggleSwitchStrokeOn" + suffix] = Avalonia.Media.Brushes.Transparent;
            Resources["ToggleSwitchKnobFillOn" + suffix] = Tokens.Brushes.Chassis;
            Resources["ToggleSwitchFillOff" + suffix] = Tokens.Brushes.Seam;
            Resources["ToggleSwitchStrokeOff" + suffix] = Avalonia.Media.Brushes.Transparent;
            Resources["ToggleSwitchKnobFillOff" + suffix] = suffix == "" ? Tokens.Brushes.Muted : Tokens.Brushes.Ink;
        }
        foreach (var suffix in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            Resources["ExpanderHeaderBackground" + suffix] = Avalonia.Media.Brushes.Transparent;
            Resources["ExpanderHeaderBorderBrush" + suffix] = Avalonia.Media.Brushes.Transparent;
        }
        Resources["ExpanderContentBackground"] = Avalonia.Media.Brushes.Transparent;
        Resources["ExpanderContentBorderBrush"] = Avalonia.Media.Brushes.Transparent;
        Resources["ExpanderHeaderForeground"] = Tokens.Brushes.Muted;
        Resources["ExpanderHeaderForegroundPointerOver"] = Tokens.Brushes.Ink;
        Resources["ExpanderChevronForeground"] = Tokens.Brushes.Muted;
        SetButtonResources(Resources, Tokens.Brushes.Panel, Tokens.Brushes.Ink);
        foreach (var suffix in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            Resources["AccentButtonBackground" + suffix] = suffix == "Disabled" ? Tokens.Brushes.Cap : Tokens.Brushes.Accent;
            Resources["AccentButtonForeground" + suffix] = suffix == "Disabled" ? Tokens.Brushes.Muted : Tokens.Brushes.AccentInk;
            Resources["AccentButtonBorderBrush" + suffix] = Avalonia.Media.Brushes.Transparent;
        }
        Add(new Style(s => s.OfType<Window>()) { Setters =
        {
            new Setter(TemplatedControl.FontFamilyProperty, Tokens.Fonts.Grotesque),
            new Setter(TemplatedControl.FontSizeProperty, Tokens.Fonts.Body),
            new Setter(TemplatedControl.ForegroundProperty, Tokens.Brushes.Ink),
            new Setter(TemplatedControl.BackgroundProperty, Tokens.Brushes.Chassis),
        } });
        Add(new Style(s => s.OfType<Button>()) { Setters =
        {
            new Setter(TemplatedControl.FontSizeProperty, Tokens.Fonts.Control),
            new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(Tokens.Radius.Control)),
            new Setter(TemplatedControl.PaddingProperty, new Thickness(Tokens.Space.Base, Tokens.Space.Snug)),
            new Setter(TemplatedControl.MinHeightProperty, Tokens.Size.InputHeight),
        } });
        Add(new Style(s => s.OfType<TextBox>()) { Setters =
        {
            new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(Tokens.Radius.Field)),
            new Setter(TemplatedControl.FontSizeProperty, Tokens.Fonts.Body),
            new Setter(TemplatedControl.MinHeightProperty, Tokens.Size.InputHeight),
            new Setter(TextBox.SelectionBrushProperty, Tokens.Brushes.Accent),
            new Setter(TextBox.SelectionForegroundBrushProperty, Tokens.Brushes.AccentInk),
            new Setter(TextBox.CaretBrushProperty, Tokens.Brushes.Accent),
        } });
        Add(new Style(s => s.OfType<Expander>().Template().OfType<ToggleButton>()) { Setters =
        {
            new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
        } });
        AddSwitchGeometry();
        Add(new Style(s => s.OfType<Button>().Class(":disabled")) { Setters =
        {
            new Setter(Visual.OpacityProperty, Tokens.Material.DisabledOpacity),
        } });
        // List rows warm up under the pointer and reveal their actions; keyboard focus reveals them too.
        Add(new Style(s => s.OfType<Border>().Class("entry")) { Setters =
        {
            new Setter(Border.BackgroundProperty, Tokens.Brushes.WashClear),
        } });
        Add(new Style(s => s.Class("reveal")) { Setters =
        {
            new Setter(Visual.OpacityProperty, 0d),
        } });
        Add(new Style(s => s.OfType<Border>().Class("entry").Class(":pointerover")) { Setters =
        {
            new Setter(Border.BackgroundProperty, Tokens.Brushes.Wash),
        } });
        Add(new Style(s => s.OfType<Border>().Class("entry").Class(":pointerover").Descendant().Class("reveal")) { Setters =
        {
            new Setter(Visual.OpacityProperty, 1d),
        } });
        Add(new Style(s => s.OfType<Border>().Class("entry").Class(":focus-within").Descendant().Class("reveal")) { Setters =
        {
            new Setter(Visual.OpacityProperty, 1d),
        } });
    }

    /// <summary>
    /// A filled 44 by 24 track with an 18-DIP knob. The Fluent template's parts keep its drag and
    /// knob logic: the knob travels the width of PART_SwitchKnob, and the track colors crossfade
    /// while it slides. The template sets these sizes itself, so only a state selector outranks them.
    /// </summary>
    private void AddSwitchGeometry()
    {
        const double inset = (Tokens.Size.SwitchHeight - Tokens.Size.SwitchKnob) / 2;
        Transitions Fade() => [new DoubleTransition { Property = Visual.OpacityProperty, Duration = Tokens.Motion.Quick }];
        foreach (var state in new[] { ":checked", ":unchecked" })
        {
            Selector Part(Selector? s) => s.OfType<ToggleSwitch>().Class(state).Template();
            foreach (var name in new[] { "OuterBorder", "SwitchKnobBounds" })
                Add(new Style(s => Part(s).OfType<Border>().Name(name)) { Setters =
                {
                    new Setter(Layoutable.WidthProperty, Tokens.Size.SwitchWidth),
                    new Setter(Layoutable.HeightProperty, Tokens.Size.SwitchHeight),
                    new Setter(Border.CornerRadiusProperty, new CornerRadius(Tokens.Size.SwitchHeight / 2)),
                    new Setter(Border.BorderThicknessProperty, new Thickness(0)),
                    new Setter(Animatable.TransitionsProperty, Fade()),
                } });
            Add(new Style(s => Part(s).OfType<Canvas>().Name("PART_SwitchKnob")) { Setters =
            {
                new Setter(Layoutable.WidthProperty, Tokens.Size.SwitchWidth - Tokens.Size.SwitchHeight),
                new Setter(Layoutable.HeightProperty, Tokens.Size.SwitchHeight),
            } });
            Add(new Style(s => Part(s).OfType<Grid>().Name("PART_MovingKnobs")) { Setters =
            {
                new Setter(Layoutable.WidthProperty, Tokens.Size.SwitchHeight),
                new Setter(Layoutable.HeightProperty, Tokens.Size.SwitchHeight),
            } });
            foreach (var name in new[] { "SwitchKnobOn", "SwitchKnobOff" })
                Add(new Style(s => Part(s).OfType<Ellipse>().Name(name)) { Setters =
                {
                    new Setter(Layoutable.WidthProperty, Tokens.Size.SwitchKnob),
                    new Setter(Layoutable.HeightProperty, Tokens.Size.SwitchKnob),
                    new Setter(Layoutable.MarginProperty, new Thickness(inset)),
                    new Setter(Animatable.TransitionsProperty, Fade()),
                } });
        }
    }

    internal static void SetButtonResources(IResourceDictionary resources, IBrush background, IBrush foreground)
    {
        foreach (var suffix in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            resources["ButtonBackground" + suffix] = suffix is "PointerOver" or "Pressed" or "Disabled" ? Tokens.Brushes.Cap : background;
            resources["ButtonForeground" + suffix] = suffix == "Disabled" ? Tokens.Brushes.Muted : foreground;
            resources["ButtonBorderBrush" + suffix] = Avalonia.Media.Brushes.Transparent;
        }
    }

    /// <summary>Outlined capsule states for the Record dock; live recording tints it red.</summary>
    internal static void SetDockResources(IResourceDictionary resources, bool live)
    {
        foreach (var suffix in new[] { "", "PointerOver", "Pressed", "Disabled" })
        {
            resources["ButtonBackground" + suffix] = live ? Tokens.Brushes.RecordTint : suffix is "PointerOver" or "Pressed" ? Tokens.Brushes.Cap : Tokens.Brushes.Panel;
            resources["ButtonForeground" + suffix] = suffix == "Disabled" ? Tokens.Brushes.Muted : Tokens.Brushes.Ink;
            resources["ButtonBorderBrush" + suffix] = live ? Tokens.Brushes.Record : suffix is "PointerOver" or "Pressed" ? Tokens.Brushes.Muted : Tokens.Brushes.Seam;
        }
    }
}
