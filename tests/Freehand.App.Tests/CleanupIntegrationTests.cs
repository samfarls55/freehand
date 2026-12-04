using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Input.Platform;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.App.Views;
using Freehand.Core;
using Shouldly;
using Xunit;

namespace Freehand.AppTests;

public sealed class CleanupIntegrationTests
{
    [AvaloniaTheory]
    [InlineData(null, false)]
    [InlineData("", false)]
    [InlineData("   ", false)]
    [InlineData("Send it Friday.", false)]
    [InlineData("um send it Thursday sorry Friday", true)]
    public void History_offers_original_recovery_only_for_a_distinct_saved_original(string? original, bool expected)
    {
        using var data = new UiData();
        data.Store.Add(new TranscriptRecord { Text = "Send it Friday.", OriginalText = original });
        var view = new TranscriptionsView(data.Store);
        var window = new Window { Content = view }; window.Show(); window.UpdateLayout();
        try
        {
            view.GetVisualDescendants().OfType<Button>().Count(button => Equals(button.Content, "Copy original")).ShouldBe(expected ? 1 : 0);
            view.GetVisualDescendants().OfType<Button>().Count(button => Equals(button.Content, "Copy")).ShouldBe(1);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public async Task History_copy_actions_select_final_and_original_text_independently()
    {
        using var data = new UiData();
        const string original = "um send it Thursday sorry Friday";
        const string final = "Send it Friday.";
        data.Store.Add(new TranscriptRecord { Text = final, OriginalText = original });
        var view = new TranscriptionsView(data.Store);
        var window = new Window { Content = view }; window.Show(); window.UpdateLayout();
        try
        {
            var clipboard = window.Clipboard;
            clipboard.ShouldNotBeNull();
            view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Copy original"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            (await clipboard.TryGetTextAsync()).ShouldBe(original);
            view.GetVisualDescendants().OfType<Button>().Single(button => Equals(button.Content, "Copy"))
                .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await Task.Yield(); Dispatcher.UIThread.RunJobs();
            (await clipboard.TryGetTextAsync()).ShouldBe(final);
        }
        finally { window.Close(); }
    }

    [AvaloniaFact]
    public void Cleanup_toggle_persists()
    {
        using var data = new UiData();
        var view = new SettingsView(data.Settings);
        var window = new Window { Content = view }; window.Show(); window.UpdateLayout();
        try
        {
            var toggle = view.GetVisualDescendants().OfType<ToggleSwitch>()
                .Single(control => AutomationProperties.GetName(control) == "Clean up dictated text");
            toggle.IsChecked.ShouldBe(true);
            toggle.IsChecked = false;
            new AppSettings(data.SettingsPath).Data.CleanupEnabled.ShouldBeFalse();
            data.Settings.TryUpdate(data.Settings.Data with { CleanupEnabled = true }).ShouldBeTrue();
            toggle.IsChecked.ShouldBe(true);
        }
        finally { window.Close(); }
    }
}
