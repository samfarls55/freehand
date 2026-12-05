using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.App.Controls;
using Freehand.App.Design;
using Freehand.App.Views;
using Freehand.Core;
using Freehand.Dictionary;
using Shouldly;
using Xunit;

[assembly: AvaloniaTestApplication(typeof(Freehand.AppTests.TestAppBuilder))]
namespace Freehand.AppTests;

public static class TestAppBuilder
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<TestApp>().UseSkia()
        .With(new FontManagerOptions
        {
            // Some Linux images resolve sans-serif to a WOFF2 font with zero-height
            // Skia line metrics. Use a TrueType fallback for headless layout checks.
            FontFamilyMappings = OperatingSystem.IsLinux()
                ? new Dictionary<string, FontFamily> { ["sans-serif"] = new("DejaVu Sans") }
                : null,
        })
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
public sealed class TestApp : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme()); Styles.Add(new CompactTheme());
    }
}

public sealed class MainWindowTests
{
    [AvaloniaFact]
    public async Task Background_transcript_save_reaches_text_delivery()
    {
        using var data = new UiData();
        var view = new TranscriptionsView(data.Store);
        var window = new Window { Content = view }; window.Show();
        try
        {
            var reachedDelivery = false;
            await Task.Run(() => { data.Store.Add(new TranscriptRecord { Text = "Speech reaches the cursor." }); reachedDelivery = true; });
            reachedDelivery.ShouldBeTrue(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            view.GetVisualDescendants().OfType<SelectableTextBlock>().Any(b => b.Text == "Speech reaches the cursor.").ShouldBeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Tabs_preserve_search_and_refresh_hidden_history()
    {
        using var data = new UiData();
        var window = data.Window(); window.Show();
        try
        {
            var search = window.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Watermark, "Search history"));
            search.Text = "cursor";
            window.ShowSection("Dictionary");
            data.Store.Add(new TranscriptRecord { Text = "Text at the cursor." });
            window.ShowSection("History"); window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBox>().Single(t => Equals(t.Watermark, "Search history")).ShouldBeSameAs(search);
            search.Text.ShouldBe("cursor");
            window.GetVisualDescendants().OfType<SelectableTextBlock>().Single().Text.ShouldBe("Text at the cursor.");
            search.Text = "nothing matches"; Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            window.GetVisualDescendants().OfType<SelectableTextBlock>().ShouldBeEmpty();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Settings_controls_persist_and_retain_the_existing_key_default()
    {
        using var data = new UiData();
        var window = data.Window(); window.Show(); window.ShowSection("Settings"); window.UpdateLayout();
        try
        {
            data.Settings.Data.PushToTalkKey.ShouldBe(0xA3);
            var view = window.GetVisualDescendants().OfType<SettingsView>().Single();
            var toggles = view.GetVisualDescendants().OfType<ToggleSwitch>().ToArray();
            toggles[0].IsChecked = false; toggles[1].IsChecked = false;
            data.Settings.Update(data.Settings.Data with { PushToTalkKey = 0xA1 });
            var persisted = new AppSettings(data.SettingsPath);
            persisted.Data.InjectText.ShouldBeFalse(); persisted.Data.KeepHistory.ShouldBeFalse();
            persisted.Data.PushToTalkKey.ShouldBe(0xA1);
            data.Settings.Update(data.Settings.Data with { PushToTalkKey = 0xA3, KeepHistory = true });
            view.GetVisualDescendants().OfType<KeyLegend>().Any(k => k.Shortcut == "Right Ctrl").ShouldBeTrue();
            toggles[1].IsChecked.ShouldBe(true);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(true, "Qwen3-ASR 1.7B")]
    [InlineData(false, "Parakeet TDT 110M")]
    public void Settings_name_the_served_model_and_offer_the_idle_timeout_only_for_the_CPU_model(bool gpu, string name)
    {
        using var data = new UiData();
        var view = new SettingsView(data.Settings, null, null, servesGpuModel: gpu);
        var window = new Window { Content = view }; window.Show();
        try
        {
            view.GetVisualDescendants().OfType<NumericUpDown>().Any(control => control.IsEffectivelyVisible).ShouldBe(!gpu);
            view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text is "Model residency" or "While Freehand is open").ShouldBeFalse();
            view.GetVisualDescendants().OfType<TextBlock>().Any(t => t.Text == name && t.IsEffectivelyVisible).ShouldBeTrue();
            data.Settings.Data.IdleModelMinutes.ShouldBe(5);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Settings_model_details_follow_the_bundled_resolver_and_custom_selection()
    {
        using var data = new UiData();
        using var resolver = new Freehand.Speech.ModelResolver(cacheDirectory: Path.Combine(Path.GetTempPath(), "freehand-model-ui-" + Guid.NewGuid().ToString("N")));
        var window = data.Window(); window.Show(); window.ShowSection("Settings"); window.UpdateLayout();
        try
        {
            var manage = window.GetVisualDescendants().OfType<Expander>().Single();
            manage.IsExpanded = true; window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBlock>()
                .Any(b => b.Text?.Contains(resolver.BundledDirectory, StringComparison.Ordinal) == true).ShouldBeFalse();
            Button Find(string text) => window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, text));
            Find("Open speech folder").ShouldNotBeNull();
            Find("Use bundled speech model").IsVisible.ShouldBeFalse();
            data.Settings.Update(data.Settings.Data with { ModelDirectory = Path.Combine(Path.GetTempPath(), "freehand-custom-model") });
            Find("Use bundled speech model").IsVisible.ShouldBeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Dictionary_editor_saves_a_literal_correction_and_preserves_disabled_state()
    {
        var original = new DictionaryEntry { Kind = EntryKind.Correction, Hear = "cloud code", Write = "Claude Code", IsEnabled = false };
        var editor = new DictionaryEditorWindow(original); DictionaryEntry? saved = null;
        editor.Saved += (_, value) => saved = value; editor.Show();
        try
        {
            var fields = editor.GetVisualDescendants().OfType<TextBox>().ToArray();
            fields[0].Text = "  a.b  "; fields[1].Text = "  $1  ";
            editor.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Save entry"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            saved.ShouldNotBeNull(); saved.Id.ShouldBe(original.Id); saved.IsEnabled.ShouldBeFalse();
            saved.Kind.ShouldBe(EntryKind.Correction); saved.Hear.ShouldBe("a.b"); saved.Write.ShouldBe("$1");
        }
        finally { editor.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(880, 700)]
    [InlineData(720, 520)]
    public void Compact_screens_render_at_normal_and_minimum_window_sizes(int width, int height)
    {
        using var data = new UiData(); data.Seed();
        var window = data.Window(); window.Width = width; window.Height = height; window.Show();
        try
        {
            foreach (var section in new[] { "History", "Dictionary", "Settings" })
            {
                window.ShowSection(section); window.UpdateLayout();
                window.Bounds.Width.ShouldBe(width); window.Bounds.Height.ShouldBe(height);
                var view = window.GetVisualDescendants().OfType<UserControl>().First();
                view.Bounds.Width.ShouldBeGreaterThan(0); view.Bounds.Height.ShouldBeGreaterThan(0);
                UiCapture.Save(window, $"compact-{section.ToLowerInvariant()}-{width}.png");
            }
            window.ToggleRecording(); window.IsRecording.ShouldBeTrue(); window.RecordLamp.IsLit.ShouldBeTrue();
            window.UpdateLayout(); UiCapture.Save(window, $"compact-recording-{width}.png");
            window.ToggleRecording(); window.IsRecording.ShouldBeFalse(); window.RecordLamp.IsLit.ShouldBeFalse();
            window.MinWidth.ShouldBe(720); window.MinHeight.ShouldBe(520);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void First_run_lists_teach_the_shortcut_and_rows_reveal_actions_on_hover()
    {
        using var data = new UiData();
        var window = data.Window(); window.Show();
        try
        {
            window.ShowSection("History"); window.UpdateLayout();
            window.GetVisualDescendants().OfType<KeyLegend>().Any(k => k.Shortcut == "Right Ctrl").ShouldBeTrue();
            UiCapture.Save(window, "compact-history-empty-880.png");
            window.ShowSection("Dictionary"); window.UpdateLayout();
            UiCapture.Save(window, "compact-dictionary-empty-880.png");
            data.Seed(); window.ShowSection("History"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var row = window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("entry"));
            var actions = row.GetVisualDescendants().OfType<StackPanel>().Single(p => p.Classes.Contains("reveal"));
            actions.Opacity.ShouldBe(0);
            var center = row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value;
            window.MouseMove(center); window.UpdateLayout();
            UiCapture.Save(window, "compact-history-hover-880.png");
            var tray = new SettingsWindow(data.Settings); tray.Show();
            try
            {
                var groups = tray.GetVisualDescendants().OfType<StackPanel>().First(p => p.Margin.Left > 0);
                groups.Margin.Left.ShouldBe(Tokens.Space.Gutter); tray.Content.ShouldBeOfType<SettingsView>().Margin.Left.ShouldBe(0);
                UiCapture.Save(tray, "tray-settings-640.png");
            }
            finally { tray.Close(); }
            row.IsPointerOver.ShouldBeTrue();
            // The reveal is a short opacity transition driven by the render clock.
            var deadline = DateTime.UtcNow.AddSeconds(2);
            while (actions.Opacity < 1 && DateTime.UtcNow < deadline) { Thread.Sleep(16); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            actions.Opacity.ShouldBe(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Shortcut_keycaps_are_joined_by_plus_signs()
    {
        using var data = new UiData(); data.Seed();
        data.Settings.Update(data.Settings.Data with { PushToTalkKeys = [0xA2, 0x5B, 0x20] });
        var window = data.Window(); window.Show();
        try
        {
            window.ShowSection("Settings"); window.UpdateLayout();
            var footer = window.GetVisualDescendants().OfType<KeyLegend>().First(k => k.Shortcut == "Left Ctrl + Left Win + Space");
            footer.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text).ShouldBe(["Left", "Ctrl", "+", "Left", "Win", "+", "Space"]);
            footer.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count().ShouldBe(1);
            var up = new KeyLegend("Up");
            up.GetLogicalDescendants().OfType<TextBlock>().ShouldBeEmpty();
            up.GetLogicalDescendants().OfType<Avalonia.Controls.Shapes.Path>().Count().ShouldBe(1);
            UiCapture.Save(window, "keycaps-settings-880.png");
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Switch_knob_travels_the_full_track_when_clicked()
    {
        using var data = new UiData(); data.Seed();
        var window = data.Window(); window.Show();
        try
        {
            window.ShowSection("Settings"); window.UpdateLayout();
            var toggle = window.GetVisualDescendants().OfType<ToggleSwitch>().First(t => t.IsChecked == false);
            var track = toggle.GetVisualDescendants().OfType<Border>().Single(b => b.Name == "OuterBorder");
            var knob = toggle.GetVisualDescendants().OfType<Avalonia.Controls.Shapes.Ellipse>().Single(e => e.Name == "SwitchKnobOn");
            track.Bounds.Size.ShouldBe(new Size(Tokens.Size.SwitchWidth, Tokens.Size.SwitchHeight));
            var center = track.TranslatePoint(new Point(track.Bounds.Width / 2, track.Bounds.Height / 2), window)!.Value;
            window.MouseDown(center, MouseButton.Left); window.MouseUp(center, MouseButton.Left);
            toggle.IsChecked.ShouldBe(true);
            var deadline = DateTime.UtcNow + TimeSpan.FromMilliseconds(500);
            while (DateTime.UtcNow < deadline) { Thread.Sleep(16); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
            window.UpdateLayout();
            var right = knob.TranslatePoint(new Point(knob.Bounds.Width, 0), track)!.Value.X;
            right.ShouldBe(Tokens.Size.SwitchWidth - (Tokens.Size.SwitchHeight - Tokens.Size.SwitchKnob) / 2, 0.5);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Row_hover_fades_in_the_wash_without_passing_through_a_lighter_color()
    {
        using var data = new UiData(); data.Seed();
        var window = data.Window(); window.Show();
        try
        {
            window.ShowSection("History"); window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            var row = window.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("entry"));
            window.MouseMove(row.TranslatePoint(new Point(row.Bounds.Width / 2, row.Bounds.Height / 2), window)!.Value);
            var wash = Tokens.Colors.Wash;
            var deadline = DateTime.UtcNow + Tokens.Motion.Quick * 2;
            while (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(8); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs();
                var color = row.Background.ShouldBeAssignableTo<ISolidColorBrush>()!.Color;
                (color.R, color.G, color.B).ShouldBe((wash.R, wash.G, wash.B));
            }
            ((ISolidColorBrush)row.Background!).Color.ShouldBe(wash);
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData(100, false)]
    [InlineData(101, true)]
    public void History_pager_appears_only_when_an_older_page_has_transcripts(int count, bool pager)
    {
        using var data = new UiData();
        for (var i = 0; i < count; i++) data.Store.Add(new TranscriptRecord { At = DateTimeOffset.Now, Text = "Transcript " + i });
        var window = data.Window(); window.Show(); window.ShowSection("History"); window.UpdateLayout();
        try
        {
            var older = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Older"));
            older.IsEnabled.ShouldBe(pager); older.IsEffectivelyVisible.ShouldBe(pager);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Dictionary_toggle_preserves_focus_when_two_entries_write_the_same_text()
    {
        using var data = new UiData();
        data.Dictionary.Add(DictionaryEntry.Correction("free hand", "Freehand"));
        data.Dictionary.Add(DictionaryEntry.Correction("free hands", "Freehand"));
        var window = data.Window(); window.Show(); window.ShowSection("Dictionary"); window.UpdateLayout();
        try
        {
            var switches = window.GetVisualDescendants().OfType<ToggleSwitch>().ToArray();
            switches[1].Focus();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            window.UpdateLayout(); Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            switches = window.GetVisualDescendants().OfType<ToggleSwitch>().ToArray();
            switches[1].IsFocused.ShouldBeTrue();
            window.KeyPressQwerty(PhysicalKey.Space, RawInputModifiers.None); window.KeyReleaseQwerty(PhysicalKey.Space, RawInputModifiers.None);
            Dispatcher.UIThread.RunJobs(); window.UpdateLayout();
            data.Dictionary.Entries[0].IsEnabled.ShouldBeTrue();
            data.Dictionary.Entries[1].IsEnabled.ShouldBeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaTheory]
    [InlineData("History")]
    [InlineData("Dictionary")]
    [InlineData("Settings")]
    public void Successful_copy_only_dictation_stays_available_on_every_tab(string section)
    {
        using var data = new UiData();
        data.Settings.Update(data.Settings.Data with { InjectText = false, KeepHistory = true });
        var window = data.Window(); window.Show(); window.ShowSection(section); window.UpdateLayout();
        try
        {
            var result = new DictationResult(DateTimeOffset.Now, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(0.4), "Ready to copy from this tab.", [])
            { Delivery = Freehand.Abstractions.DeliveryOutcome.Disabled };
            window.ApplyFeedback(DictationState.Idle, 0, result,
                new DictationFeedback(DictationOutcome.Success, "Transcript ready to copy.", Guid.NewGuid()));
            window.UpdateLayout();
            var transcript = window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsReadOnly);
            transcript.IsVisible.ShouldBeTrue(); transcript.Text.ShouldBe(result.Text);
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Copy")).IsVisible.ShouldBeTrue();
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Recovery_actions_and_unsaved_transcript_remain_available()
    {
        using var data = new UiData(); data.Seed();
        var window = data.Window(); window.Show();
        try
        {
            window.ApplyFeedback(DictationState.AwaitingRetry, 0, null,
                new DictationFeedback(DictationOutcome.ModelFailure, "Recording kept. Retry or discard it.", Guid.NewGuid()));
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Retry")).IsVisible.ShouldBeTrue();
            window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Discard")).IsVisible.ShouldBeTrue();
            UiCapture.Save(window, "compact-recovery-880.png");
            var result = new DictationResult(DateTimeOffset.Now, TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(0.4), "Keep this transcript available.", []);
            window.ApplyFeedback(DictationState.Idle, 0, result,
                new DictationFeedback(DictationOutcome.DeliveryFailure, "Text insertion failed. Copy your transcript.", Guid.NewGuid()));
            window.UpdateLayout();
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsReadOnly).IsVisible.ShouldBeTrue();
            UiCapture.Save(window, "compact-delivery-failure-880.png");
            data.Settings.Update(data.Settings.Data with { KeepHistory = false });
            window.ApplyFeedback(DictationState.Idle, 0, result, new DictationFeedback(DictationOutcome.Success, "Transcript ready.", Guid.NewGuid()));
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsReadOnly).Text.ShouldBe(result.Text);
            window.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsReadOnly).IsVisible.ShouldBeTrue();
            var editor = new DictionaryEditorWindow(null); editor.Show();
            try { UiCapture.Save(editor, "compact-dictionary-editor.png"); }
            finally { editor.Close(); }
        }
        finally { window.Close(); }
    }
}

internal static class UiCapture
{
    internal static void Save(Window window, string name)
    {
        var directory = Environment.GetEnvironmentVariable("FREEHAND_UI_CAPTURE_DIRECTORY");
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        if (!string.IsNullOrEmpty(directory))
        {
            // Headless animations run on wall-clock time; let tab and section motion settle before saving.
            var settled = DateTime.UtcNow + Tokens.Motion.Stroke * 1.5;
            while (DateTime.UtcNow < settled) { Thread.Sleep(16); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Dispatcher.UIThread.RunJobs(); }
        }
        using var frame = window.CaptureRenderedFrame(); frame.ShouldNotBeNull();
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory); frame.Save(Path.Combine(directory, name));
        }
    }
}

internal sealed class UiData : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "freehand-ui-" + Guid.NewGuid().ToString("N"));
    internal string SettingsPath => Path.Combine(_root, "settings.json");
    internal TranscriptStore Store { get; }
    internal DictionaryFile Dictionary { get; }
    internal AppSettings Settings { get; }
    internal UiData()
    {
        Directory.CreateDirectory(_root); Store = new TranscriptStore(Path.Combine(_root, "history.jsonl"));
        Dictionary = new DictionaryFile(Path.Combine(_root, "dictionary.txt")); Settings = new AppSettings(SettingsPath);
    }
    internal MainWindow Window() => new(null, Store, Dictionary, Settings);
    internal void Seed()
    {
        Store.Add(new TranscriptRecord { At = DateTimeOffset.Now.AddMinutes(-38), Text = "Let's keep the first version focused. History, dictionary, and settings are the only screens we need right now." });
        Store.Add(new TranscriptRecord { At = DateTimeOffset.Now.AddMinutes(-14), Text = "The keyboard shortcut should work wherever I'm writing, without bringing Freehand to the front." });
        Store.Add(new TranscriptRecord { At = DateTimeOffset.Now, Text = "Can you move our check-in to Thursday? I'd like a little more time to work through the prototype." });
        Dictionary.Add(new DictionaryEntry { Kind = EntryKind.Correction, Hear = "free hand", Write = "Freehand" });
        Dictionary.Add(new DictionaryEntry { Kind = EntryKind.Correction, Hear = "cloud code", Write = "Claude Code" });
        Dictionary.Add(new DictionaryEntry { Kind = EntryKind.Term, Write = "Parakeet" });
    }
    public void Dispose() => Directory.Delete(_root, true);
}
