using System.Globalization;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Transformation;
using Avalonia.Styling;
using Avalonia.Threading;
using Freehand.App.Controls;
using Freehand.App.Design;
using Freehand.Core;
using Freehand.Core.Updates;

namespace Freehand.App.Views;

/// <summary>The history, dictionary, and settings window.</summary>
public sealed class MainWindow : Window
{
    private readonly Composition? _composition;
    private readonly TranscriptStore? _transcripts;
    private readonly DictionaryFile? _dictionary;
    private readonly AppSettings? _settings;
    private readonly ContentControl _sectionHost = new();
    private readonly Dictionary<string, Button> _tabs = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Control> _tabLines = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Control> _views = new(StringComparer.Ordinal);
    private readonly Button _record = Panels.Button("Record");
    private readonly Lamp _recordLamp = new();
    private readonly DictationActivity _activity = new(Tokens.Material.DockBarCount) { IsVisible = false };
    private readonly TextBlock _recordLabel = Panels.Text("Record", Tokens.Fonts.Control);
    private readonly TextBlock _counter = Panels.Text("00:00", Tokens.Fonts.Label, muted: true);
    // Long combinations clip at the column edge; the tooltip carries the full shortcut.
    private readonly ContentControl _shortcut = new() { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, ClipToBounds = true };
    private readonly Lamp _statusLamp = new() { IsLit = true, LampColor = Tokens.Colors.MeterAmber, VerticalAlignment = VerticalAlignment.Top };
    private readonly TextBlock _status = Panels.Text("", Tokens.Fonts.Control);
    private readonly TextBox _latest = new() { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, MaxHeight = Tokens.Size.TranscriptHeight, AcceptsReturn = true };
    private readonly Button _retry = Panels.Button("Retry", primary: true);
    private readonly Button _discard = Panels.Button("Discard", quiet: true);
    private readonly Button _copy = Panels.Button("Copy", primary: true);
    private readonly Button _copyOriginal = Panels.Button("Copy original", quiet: true);
    private readonly Border _feedback;
    private readonly UpdateService? _updates;
    private readonly Border _updateBanner;
    private Version? _deferredUpdate;
    private readonly DispatcherTimer _timer;
    private DateTimeOffset? _startedAt;
    private string? _shortcutText;
    private DictationResult? _lastResult;

    /// <summary>Only explicit application shutdown destroys this window.</summary>
    public bool AllowClose { get; set; }
    /// <summary>Builds an empty window for layout tests.</summary>
    public MainWindow() : this(null) { }
    /// <summary>Builds the window over the existing application services.</summary>
    public MainWindow(Composition? composition) : this(composition, composition?.Transcripts, composition?.Dictionary, composition?.Settings, composition?.Updates) { }

    internal MainWindow(Composition? composition, TranscriptStore? transcripts, DictionaryFile? dictionary, AppSettings? settings, UpdateService? updates = null)
    {
        _composition = composition; _transcripts = transcripts; _dictionary = dictionary; _settings = settings; _updates = updates;
        Title = "Freehand";
        Width = Tokens.Size.WindowWidth; Height = Tokens.Size.WindowHeight;
        MinWidth = Tokens.Size.MinimumWidth; MinHeight = Tokens.Size.MinimumHeight;
        Background = Tokens.Brushes.Chassis;
        _counter.FontFamily = Tokens.Fonts.Mono;
        _record.Content = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Base,
            Children = { _recordLamp, _recordLabel, _activity, _counter },
        };
        _record.CornerRadius = new CornerRadius(Tokens.Size.DockHeight / 2);
        _record.MinHeight = Tokens.Size.DockHeight; _record.MinWidth = 148;
        _record.HorizontalContentAlignment = HorizontalAlignment.Center;
        _record.Padding = new Thickness(Tokens.Space.Wide - Tokens.Space.Tight, 0, Tokens.Space.Wide, 0);
        _record.BorderThickness = new Thickness(Tokens.Border.Hairline);
        CompactTheme.SetDockResources(_record.Resources, live: false);
        _record.Click += (_, _) => ToggleRecording();
        _retry.Click += async (_, _) =>
        {
            if (_composition?.Engine?.State == DictationState.AwaitingRetry) _composition.Engine.Retry();
            else if (_composition is not null) await _composition.RefreshReadinessAsync().ConfigureAwait(true);
        };
        _discard.Click += (_, _) => _composition?.Engine?.Discard();
        _copy.Click += async (_, _) =>
        {
            if (Clipboard is not null && _lastResult is { } result)
                await Clipboard.SetTextAsync(result.Text).ConfigureAwait(true);
        };
        _copyOriginal.Click += async (_, _) =>
        {
            if (Clipboard is not null && _lastResult?.OriginalText is { } original)
                await Clipboard.SetTextAsync(original).ConfigureAwait(true);
        };
        _latest.FontFamily = Tokens.Fonts.Serif; _latest.FontSize = Tokens.Fonts.Transcript;
        _latest.BorderThickness = default; _latest.Padding = new Thickness(0, Tokens.Space.Tight);
        foreach (var state in new[] { "", "PointerOver", "Focused" })
            _latest.Resources["TextControlBackground" + state] = Brushes.Transparent;
        var feedbackBody = new StackPanel { Spacing = Tokens.Space.Snug, Children =
        {
            _status, _latest, new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Snug, Margin = new Thickness(0, Tokens.Space.Tight, 0, 0), Children = { _retry, _discard, _copy, _copyOriginal } },
        } };
        _statusLamp.Margin = new Thickness(0, (Tokens.Fonts.Control * 1.33 - Tokens.Material.LampSize * 2) / 2, 0, 0);
        var feedbackRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = Tokens.Space.Base, Children = { _statusLamp, feedbackBody } };
        Grid.SetColumn(feedbackBody, 1);
        _feedback = new Border
        {
            IsVisible = false, Background = Tokens.Brushes.Panel,
            CornerRadius = new CornerRadius(Tokens.Radius.Panel), Padding = new Thickness(Tokens.Space.Roomy, Tokens.Space.Roomy, Tokens.Space.Wide, Tokens.Space.Base),
            Margin = new Thickness(Tokens.Space.Gutter, Tokens.Space.Snug, Tokens.Space.Gutter, 0),
            Child = feedbackRow,
        };
        // An available update waits here instead of opening its own window over the user's work.
        _updateBanner = new Border
        {
            IsVisible = false, Background = Tokens.Brushes.Panel,
            CornerRadius = new CornerRadius(Tokens.Radius.Panel), Padding = new Thickness(Tokens.Space.Wide, Tokens.Space.Base, Tokens.Space.Base, Tokens.Space.Base),
            Margin = new Thickness(Tokens.Space.Gutter, Tokens.Space.Roomy, Tokens.Space.Gutter, 0),
            Child = updates is null ? null : new UpdateView(updates, () => { _deferredUpdate = updates.Snapshot.Package?.Version; SyncUpdate(); }),
        };
        if (updates is not null) updates.Changed += OnUpdatesChanged;
        Content = BuildLayout();
        ShowSection("History");
        _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(100) };
        _timer.Tick += (_, _) => SyncFromEngine();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) { if (IsVisible) _timer.Start(); else _timer.Stop(); }
        };
        Closing += (_, e) => { if (_composition is not null && !AllowClose) { e.Cancel = true; Hide(); } };
        SyncRecording(DictationState.Idle, 0);
        SyncStatus();
        SyncUpdate();
    }

    private void OnUpdatesChanged(object? sender, EventArgs e) => Dispatcher.UIThread.Post(SyncUpdate);
    private void SyncUpdate() => _updateBanner.IsVisible = _updates?.Snapshot.Package is { } package && package.Version != _deferredUpdate;

    private DockPanel BuildLayout()
    {
        var nav = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight, HorizontalAlignment = HorizontalAlignment.Center };
        foreach (var section in new[] { "History", "Dictionary", "Settings" })
        {
            var tab = Panels.Button(section, quiet: true);
            tab.Click += (_, _) => ShowSection(section);
            _tabs.Add(section, tab);
            // The selected tab is marked with the logo's crossbar stroke.
            var swash = new Avalonia.Controls.Shapes.Path
            {
                Data = Geometry.Parse("M 0 6.5 C 8 1.5 15 1.5 22 4 C 30 6.5 37 6 42.5 2 A 3.4 3.4 0 0 1 46.5 7.2 C 39 10.6 30 10 22 7.2 C 15 4.6 8 4.4 0 6.5 Z"),
                Fill = Tokens.Brushes.Accent, Stretch = Stretch.Uniform,
                Width = Tokens.Material.SwashWidth, HorizontalAlignment = HorizontalAlignment.Center,
                // Selecting a tab draws the crossbar left to right, like the pen stroke it came from.
                RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative),
                RenderTransform = TransformOperations.Parse("scaleX(0)"), Opacity = 0,
                Transitions =
                [
                    new TransformOperationsTransition { Property = RenderTransformProperty, Duration = Tokens.Motion.Stroke, Easing = new CubicEaseOut() },
                    new DoubleTransition { Property = OpacityProperty, Duration = Tokens.Motion.Quick },
                ],
            };
            _tabLines.Add(section, swash);
            nav.Children.Add(new StackPanel { Margin = new Thickness(0, Tokens.Space.Base, 0, Tokens.Space.Snug), Children = { tab, swash } });
        }
        var brand = new Image
        {
            Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Freehand.App/Assets/brand-mark.png"))),
            Width = Tokens.Size.BrandMark, Height = Tokens.Size.BrandMark,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center,
        };
        RenderOptions.SetBitmapInterpolationMode(brand, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        Avalonia.Automation.AutomationProperties.SetName(brand, "Freehand");
        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"),
            Margin = new Thickness(Tokens.Space.Gutter - Tokens.Space.Tight, 0), Children = { brand, nav },
        };
        Grid.SetColumn(nav, 1);
        var footer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto,*"), ColumnSpacing = Tokens.Space.Roomy,
            Margin = new Thickness(Tokens.Space.Gutter, Tokens.Space.Roomy, Tokens.Space.Gutter, Tokens.Space.Wide - Tokens.Space.Tight), Children = { _record, _shortcut },
        };
        Grid.SetColumn(_record, 1); Grid.SetColumn(_shortcut, 2);
        var root = new DockPanel();
        root.Children.Add(Panels.Docked(new Border
        {
            BorderBrush = Tokens.Brushes.Seam, BorderThickness = new Thickness(0, 0, 0, Tokens.Border.Hairline), Child = header,
        }, Dock.Top));
        root.Children.Add(Panels.Docked(_updateBanner, Dock.Top));
        root.Children.Add(Panels.Docked(footer, Dock.Bottom));
        root.Children.Add(Panels.Docked(_feedback, Dock.Bottom));
        _sectionHost.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _sectionHost.VerticalContentAlignment = VerticalAlignment.Stretch;
        root.Children.Add(_sectionHost);
        return root;
    }

    internal void ShowSection(string section)
    {
        foreach (var (name, tab) in _tabs)
        {
            var selected = string.Equals(name, section, StringComparison.Ordinal);
            CompactTheme.SetButtonResources(tab.Resources, Brushes.Transparent, selected ? Tokens.Brushes.Ink : Tokens.Brushes.Muted);
            tab.FontWeight = selected ? FontWeight.SemiBold : FontWeight.Normal;
            _tabLines[name].Opacity = selected ? 1 : 0;
            _tabLines[name].RenderTransform = TransformOperations.Parse(selected ? "scaleX(1)" : "scaleX(0)");
            Avalonia.Automation.AutomationProperties.SetName(tab, name + (selected ? ", selected" : ""));
        }
        if (!_views.TryGetValue(section, out var view))
        {
            view = section switch
            {
                "History" when _transcripts is not null => new TranscriptionsView(_transcripts, () => HotkeyLabel.Format(_settings?.Data.DictationKeys ?? [0xA3])),
                "Dictionary" when _dictionary is not null => new DictionaryView(_dictionary),
                "Settings" when _settings is not null => new SettingsView(_settings, _composition),
                _ => Panels.EmptyState(section == "History" ? "No transcripts yet" : "No entries yet"),
            };
            _views.Add(section, view);
        }
        if (ReferenceEquals(_sectionHost.Content, view)) return;
        _sectionHost.Content = view;
        Reveal(view);
    }

    private static void Reveal(Control view)
    {
        var settle = new Animation
        {
            Duration = Tokens.Motion.Settle, Easing = new CubicEaseOut(), FillMode = FillMode.None,
            Children =
            {
                new KeyFrame { Cue = new Cue(0), Setters = { new Setter(OpacityProperty, 0d), new Setter(TranslateTransform.YProperty, 6d) } },
                new KeyFrame { Cue = new Cue(1), Setters = { new Setter(OpacityProperty, 1d), new Setter(TranslateTransform.YProperty, 0d) } },
            },
        };
        view.RenderTransform ??= new TranslateTransform();
        _ = settle.RunAsync(view);
    }

    /// <summary>Updates feedback using the existing dictation state machine.</summary>
    public void SyncStatus()
    {
        var engine = _composition?.Engine;
        if (engine is null) return;
        ApplyFeedback(engine.State, engine.Level, engine.LastResult, engine.Feedback);
        if (engine.State == DictationState.Idle && _composition?.IsDictationReady == false)
        {
            _record.IsEnabled = false;
            _recordLabel.Text = _composition.IsPreparingSpeech ? "Preparing" : "Unavailable";
            _feedback.IsVisible = true;
            _status.Text = _composition.PreparationError ?? (_composition.IsPreparingSpeech ? "Preparing speech model" : "Speech is unavailable. Choose Retry.");
            _status.Foreground = _composition.PreparationError is null ? Tokens.Brushes.Muted : Tokens.Brushes.Attention;
            _statusLamp.IsVisible = _composition.PreparationError is not null;
            _discard.IsVisible = false;
            _retry.IsVisible = !_composition.IsPreparingSpeech;
        }
    }

    internal void ApplyFeedback(DictationState state, float level, DictationResult? lastResult, DictationFeedback? feedback)
    {
        _lastResult = lastResult;
        var attention = state == DictationState.AwaitingRetry || feedback?.Outcome is
            DictationOutcome.CaptureFailure or DictationOutcome.DeliveryFailure or DictationOutcome.EmptySpeech;
        var showTranscript = lastResult is not null && (feedback?.Outcome == DictationOutcome.DeliveryFailure
            || lastResult.Delivery == Freehand.Abstractions.DeliveryOutcome.Disabled || _settings?.Data.KeepHistory == false);
        _feedback.IsVisible = attention || showTranscript;
        _feedback.BorderBrush = Tokens.Brushes.Attention;
        _feedback.BorderThickness = new Thickness(attention ? Tokens.Border.Hairline : 0);
        _status.Foreground = attention ? Tokens.Brushes.Attention : Tokens.Brushes.Ink;
        _statusLamp.IsVisible = attention;
        _status.Text = feedback?.Message ?? state.ToString();
        _latest.Text = lastResult?.Text ?? "";
        _latest.IsVisible = showTranscript; _copy.IsVisible = showTranscript;
        _copyOriginal.IsVisible = showTranscript && lastResult is { OriginalText: { } original }
            && !string.IsNullOrWhiteSpace(original) && !string.Equals(original, lastResult.Text, StringComparison.Ordinal);
        _retry.IsVisible = state == DictationState.AwaitingRetry || feedback?.Outcome == DictationOutcome.CaptureFailure;
        _discard.IsVisible = state == DictationState.AwaitingRetry;
        SyncRecording(state, level);
    }

    private void SyncFromEngine()
    {
        if (_composition?.Engine is not null) SyncStatus();
        var elapsed = _startedAt is null ? TimeSpan.Zero : DateTimeOffset.Now - _startedAt.Value;
        _counter.Text = string.Create(CultureInfo.InvariantCulture, $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}");
        if (!IsRecording) _activity.Advance();
    }

    private void SyncRecording(DictationState state, float level)
    {
        IsRecording = state == DictationState.Recording;
        if (IsRecording && _startedAt is null) _startedAt = DateTimeOffset.Now;
        else if (!IsRecording) _startedAt = null;
        var processing = state is DictationState.Preparing or DictationState.Transcribing or DictationState.Recovering or DictationState.Delivering or DictationState.Stopping;
        _recordLamp.IsLit = IsRecording;
        _recordLabel.Text = state switch
        {
            DictationState.Recording => "Stop recording", DictationState.Preparing => "Preparing",
            DictationState.Transcribing => "Transcribing", DictationState.Recovering => "Recovering",
            DictationState.Delivering => "Inserting", DictationState.Stopping => "Finishing", _ => "Record",
        };
        _recordLabel.Foreground = IsRecording ? Tokens.Brushes.Record : Tokens.Brushes.Ink;
        if (_record.Classes.Contains("live") != IsRecording)
        {
            _record.Classes.Set("live", IsRecording);
            CompactTheme.SetDockResources(_record.Resources, IsRecording);
        }
        _activity.IsVisible = IsRecording || processing; _activity.Update(state, level);
        _counter.IsVisible = IsRecording;
        _record.IsEnabled = !processing && state != DictationState.AwaitingRetry;
        var shortcut = HotkeyLabel.Format(_settings?.Data.DictationKeys ?? [0xA3]);
        if (shortcut != _shortcutText)
        {
            _shortcutText = shortcut;
            _shortcut.Content = new KeyLegend(shortcut);
            ToolTip.SetTip(_shortcut, shortcut);
            Avalonia.Automation.AutomationProperties.SetName(_shortcut, "Push-to-talk key: " + shortcut);
        }
    }

    /// <summary>Routes the button through the same engine used by the global hotkey.</summary>
    public void ToggleRecording()
    {
        if (_composition?.Engine?.State == DictationState.Idle && !_composition.IsDictationReady) return;
        if (_composition?.Engine is { } engine) { engine.TogglePushToTalk(); SyncFromEngine(); }
        else SyncRecording(IsRecording ? DictationState.Idle : DictationState.Recording, 0);
    }
    /// <summary>Whether the engine is recording.</summary>
    public bool IsRecording { get; private set; }
    /// <summary>The visible recording dot.</summary>
    public Lamp RecordLamp => _recordLamp;
    /// <inheritdoc />
    protected override void OnClosed(EventArgs e)
    {
        _timer.Stop();
        if (_updates is not null) _updates.Changed -= OnUpdatesChanged;
        base.OnClosed(e);
    }
}
