using Avalonia.Media;

namespace Freehand.App.Design;

/// <summary>Palette, typography, and control geometry drawn from the Freehand logo.</summary>
internal static class Tokens
{
    internal static class Colors
    {
        public static Color Chassis => Color.Parse("#12110F");
        public static Color Panel => Color.Parse("#1C1A17");
        public static Color Cap => Color.Parse("#27241F");
        public static Color Deck => Chassis;
        public static Color Seam => Color.Parse("#2F2B26");
        public static Color Ink => Color.Parse("#EEE8DC");
        public static Color InkSecondary => Color.Parse("#A39B8E");
        public static Color InkOnDeck => Ink;
        public static Color Record => Color.Parse("#F0645A");
        public static Color Accent => Color.Parse("#E3DCCB");
        public static Color AccentInk => Color.Parse("#12110F");
        public static Color MeterGreen => Accent;
        public static Color MeterAmber => Color.Parse("#E4B66C");
        public static Color Wash => Color.Parse("#191714");
    }

    internal static class Brushes
    {
        public static SolidColorBrush Chassis { get; } = new(Colors.Chassis);
        public static SolidColorBrush Panel { get; } = new(Colors.Panel);
        public static SolidColorBrush Cap { get; } = new(Colors.Cap);
        public static SolidColorBrush Deck => Chassis;
        public static SolidColorBrush Seam { get; } = new(Colors.Seam);
        public static SolidColorBrush Ink { get; } = new(Colors.Ink);
        public static SolidColorBrush Muted { get; } = new(Colors.InkSecondary);
        public static SolidColorBrush InkOnDeck => Ink;
        public static SolidColorBrush Accent { get; } = new(Colors.Accent);
        public static SolidColorBrush AccentInk { get; } = new(Colors.AccentInk);
        public static SolidColorBrush Record { get; } = new(Colors.Record);
        public static SolidColorBrush Attention { get; } = new(Colors.MeterAmber);
        public static SolidColorBrush Wash { get; } = new(Colors.Wash);
        /// <summary>The wash at zero alpha, so a row's hover transition only fades in and never passes through transparent white.</summary>
        public static SolidColorBrush WashClear { get; } = new(Color.FromArgb(0, Colors.Wash.R, Colors.Wash.G, Colors.Wash.B));
        public static SolidColorBrush RecordTint { get; } = new(Colors.Record, 0.12);
        public static SolidColorBrush AttentionTint { get; } = new(Colors.MeterAmber, 0.07);
    }

    internal static class Fonts
    {
        public static FontFamily Grotesque { get; } = new("Segoe UI Variable, Segoe UI, sans-serif");
        public static FontFamily Mono { get; } = new("Cascadia Mono, Consolas, monospace");
        /// <summary>Spectral, the reading face for everything the user said.</summary>
        public static FontFamily Serif { get; } = new("avares://Freehand.App/Assets/Fonts#Spectral");
        public const double Time = 12;
        public const double Label = 13;
        public const double Control = 14;
        public const double Body = 15;
        public const double Transcript = 18;
        public const double TranscriptLine = 30;
        public const double Day = 17;
        public const double Section = 17;
        public const double Empty = 26;
    }

    internal static class Space
    {
        public const double Hair = 2;
        public const double Tight = 4;
        public const double Snug = 8;
        public const double Base = 12;
        public const double Roomy = 16;
        public const double Wide = 24;
        public const double Panel = 32;
        public const double Gutter = 44;
    }

    internal static class Radius
    {
        public const double Chip = 2;
        public const double Field = 10;
        public const double Control = Size.InputHeight / 2;
        public const double Panel = 14;
        public const double Row = 12;
        public const double Status = Size.StatusHeight / 2;
    }

    internal static class Border { public const double Hairline = 1; }

    internal static class Material
    {
        public const double LampSize = 7;
        public const int StatusBarCount = 7;
        public const int DockBarCount = 16;
        public const double StatusBarWidth = 3;
        public const double StatusBarGap = 3;
        public const double StatusActivityHeight = 20;
        public const double StatusBarMinimum = 4;
        public const double StatusLevelGain = 3;
        public const int StatusDotCount = 3;
        public const double StatusDotSize = 4;
        public const double StatusDimOpacity = 0.35;
        public const double HaloOpacity = 0.2;
        public const double DisabledOpacity = 0.45;
        public const double IconStroke = 1.5;
        public const double SwashWidth = 46;
        public const double TimeColumn = 76;
        public const double EmptyMark = 64;
    }

    internal static class Size
    {
        public const double WindowWidth = 880;
        public const double WindowHeight = 700;
        public const double MinimumWidth = 720;
        public const double MinimumHeight = 520;
        public const double InputHeight = 38;
        public const double DockHeight = 48;
        public const double BrandMark = 30;
        public const double StatusWidth = 208;
        public const double StatusHeight = 44;
        public const double StatusAttentionWidth = 288;
        public const double TranscriptHeight = 100;
        public const double QuitDialogWidth = 440;
        public const double SwitchWidth = 44;
        public const double SwitchHeight = 24;
        public const double SwitchKnob = 18;
    }

    internal static class Motion
    {
        public static TimeSpan StatusActivity { get; } = TimeSpan.FromMilliseconds(180);
        public static TimeSpan StatusAttention { get; } = TimeSpan.FromSeconds(3);
        public static TimeSpan Quick { get; } = TimeSpan.FromMilliseconds(140);
        public static TimeSpan Settle { get; } = TimeSpan.FromMilliseconds(220);
        public static TimeSpan Stroke { get; } = TimeSpan.FromMilliseconds(320);
    }
}
