using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Freehand.Abstractions;
using Freehand.App.Design;
using Freehand.App.Views;

namespace Freehand.App.Controls;

/// <summary>A native shortcut recorder with an explicit cancel action so every key is bindable.</summary>
internal sealed class HotkeyEditor : StackPanel
{
    private readonly IHotkeyRecorder? _recorder;
    private readonly Action<IReadOnlyList<int>> _save;
    private readonly Button _record = Panels.Button("");
    private readonly Button _cancel = Panels.Button("Cancel", quiet: true);
    private readonly TextBlock _label = Panels.Text("", Tokens.Fonts.Control);
    private const double LegendWidth = 250;
    private CancellationTokenSource? _capture;
    private IReadOnlyList<int> _keys = [0xA3];

    internal HotkeyEditor(IHotkeyRecorder? recorder, Action<IReadOnlyList<int>> save)
    {
        _recorder = recorder; _save = save;
        Orientation = Orientation.Vertical; Spacing = Tokens.Space.Snug;
        _label.TextWrapping = TextWrapping.Wrap; _label.MaxWidth = LegendWidth; _label.Foreground = Tokens.Brushes.Muted;
        _record.HorizontalAlignment = HorizontalAlignment.Right; _record.HorizontalContentAlignment = HorizontalAlignment.Right; _cancel.HorizontalAlignment = HorizontalAlignment.Right;
        _record.MinWidth = 152; _record.Padding = new Thickness(Tokens.Space.Snug, Tokens.Space.Tight); _cancel.IsVisible = false;
        ShowKeys(_keys);
        // The keycaps are the affordance; the button only warms on hover.
        CompactTheme.SetButtonResources(_record.Resources, Avalonia.Media.Brushes.Transparent, Tokens.Brushes.Ink);
        AutomationProperties.SetName(_record, "Change push-to-talk key");
        _record.IsEnabled = recorder is not null;
        _record.Click += async (_, _) => await RecordAsync();
        _cancel.Click += (_, _) => Cancel();
        Children.Add(_record); Children.Add(_cancel);
    }

    internal void Synchronize(IReadOnlyList<int> keys)
    {
        _keys = keys;
        if (_capture is null) ShowKeys(keys);
    }

    private void ShowKeys(IReadOnlyList<int> keys) =>
        _record.Content = new KeyLegend(HotkeyLabel.Format(keys)) { MaxWidth = LegendWidth, HorizontalAlignment = HorizontalAlignment.Right };

    private void ShowStatus(string text) { _label.Text = text; _record.Content = _label; }

    private void Listening(bool on)
    {
        _record.BorderThickness = new Thickness(on ? Tokens.Border.Hairline : 0);
        foreach (var state in new[] { "", "PointerOver", "Pressed" })
            _record.Resources["ButtonBorderBrush" + state] = on ? Tokens.Brushes.Accent : Avalonia.Media.Brushes.Transparent;
    }

    internal void Cancel() => _capture?.Cancel();

    private async Task RecordAsync()
    {
        if (_capture is not null || _recorder is null) return;
        using var capture = new CancellationTokenSource(); _capture = capture;
        var owner = TopLevel.GetTopLevel(this) as Window;
        if (owner is not null)
        {
            owner.PropertyChanged += OwnerPropertyChanged;
            owner.AddHandler(InputElement.KeyDownEvent, CaptureKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            owner.AddHandler(InputElement.KeyUpEvent, CaptureKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
        // Listening reads as focus: a cream outline. Clicks while listening are ignored above.
        ShowStatus("Press keys..."); Listening(true); _cancel.IsVisible = true;
        try
        {
            var progress = new Progress<IReadOnlyList<int>>(keys => Dispatcher.UIThread.Post(() =>
            {
                if (ReferenceEquals(_capture, capture) && !capture.IsCancellationRequested)
                    ShowKeys(keys);
            }));
            var keys = await _recorder.RecordAsync(progress, capture.Token);
            if (!capture.IsCancellationRequested && keys is { Count: > 0 }) _save(keys);
            else if (!capture.IsCancellationRequested) ShowStatus("Finish dictation first");
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (owner is not null)
            {
                owner.PropertyChanged -= OwnerPropertyChanged;
                owner.RemoveHandler(InputElement.KeyDownEvent, CaptureKey);
                owner.RemoveHandler(InputElement.KeyUpEvent, CaptureKey);
            }
            _capture = null; Listening(false); _cancel.IsVisible = false;
            if (_label.Text != "Finish dictation first" || capture.IsCancellationRequested)
                ShowKeys(_keys);
        }
    }

    private void OwnerPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == IsVisibleProperty && e.NewValue is false)
            || (e.Property == Window.WindowStateProperty && e.NewValue is WindowState.Minimized)) Cancel();
    }
    private static void CaptureKey(object? sender, KeyEventArgs e) => e.Handled = true;

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Cancel(); base.OnDetachedFromVisualTree(e);
    }
}
