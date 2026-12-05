using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.Abstractions;
using Freehand.App.Controls;
using Freehand.App.Design;
using Freehand.Core;
using Freehand.Speech;

namespace Freehand.App.Views;

/// <summary>Native settings shared by the main tab and tray settings window.</summary>
public sealed class SettingsView : UserControl
{
    private readonly AppSettings _settings;
    private readonly Composition? _composition;
    private readonly bool? _servesGpuModel;
    private readonly bool? _gpuModelFailed;
    private readonly TextBlock _modelName = Panels.Text("");
    private readonly Border _idleRow;
    private readonly HotkeyEditor _key;
    private readonly ToggleSwitch _inject = Switch("Insert text into the focused app");
    private readonly ToggleSwitch _history = Switch("Keep transcript history");
    private readonly ToggleSwitch _cleanup = Switch("Clean up dictated text");
    private readonly ToggleSwitch _recordings = Switch("Save recordings for tuning");
    private readonly ToggleSwitch _login = Switch("Start at Windows login");
    private readonly ToggleSwitch _updates = Switch("Check for updates automatically");
    private readonly NumericUpDown _idle = new() { Minimum = 1, Maximum = 60, Increment = 1, Width = 100 };
    private readonly TextBlock _warning = Panels.Text("", Tokens.Fonts.Label);
    private readonly TextBlock _error = Panels.Text("", Tokens.Fonts.Label);
    private readonly TextBlock _modelStatus = Panels.Text("");
    private readonly TextBlock _modelError = Panels.Text("", Tokens.Fonts.Label);
    private readonly Button _speechFolder = Panels.Button("Open speech folder", quiet: true);
    private readonly Button _bundledModel = Panels.Button("Use bundled speech model", quiet: true);
    private readonly GpuModelDownload? _gpuDownload;
    private readonly Grid _gpuRow;
    private readonly TextBlock _gpuLabel = Panels.Text("");
    private readonly Button _gpuAction = Panels.Button("", primary: true);
    private readonly ProgressBar _gpuProgress = new()
    {
        Minimum = 0, Maximum = 100, Height = Tokens.Space.Tight, MinHeight = Tokens.Space.Tight,
        CornerRadius = new CornerRadius(Tokens.Radius.Chip), Foreground = Tokens.Brushes.Accent, Background = Tokens.Brushes.Seam,
    };
    private readonly DispatcherTimer _modelTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private string _speechDirectory = "";
    private bool _syncing;

    /// <summary>Builds settings using the existing persistence and preference coordinator.</summary>
    public SettingsView(AppSettings settings, Composition? composition = null) : this(settings, composition, composition, gpuDownload: composition?.GpuDownload) { }

    internal SettingsView(AppSettings settings, Composition? composition, IHotkeyRecorder? recorder, bool? servesGpuModel = null,
        GpuModelDownload? gpuDownload = null, bool? gpuModelFailed = null)
    {
        _settings = settings; _composition = composition;
        _servesGpuModel = servesGpuModel; _gpuDownload = gpuDownload; _gpuModelFailed = gpuModelFailed;
        _gpuRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Tokens.Space.Wide, Margin = new Thickness(0, Tokens.Space.Snug, 0, 0) };
        Grid.SetColumn(_gpuAction, 1); _gpuRow.Children.Add(_gpuLabel); _gpuRow.Children.Add(_gpuAction);
        // The GPU model stays loaded, so the idle timeout applies to the CPU model only.
        _idleRow = SettingRow("Release model after idle minutes", _idle);
        _key = new HotkeyEditor(recorder, keys => Save(_settings.Data with { PushToTalkKey = keys[0], PushToTalkKeys = keys.ToArray() }));
        AutomationProperties.SetName(_idle, "Release model after idle minutes");
        _warning.Foreground = Tokens.Brushes.Attention; _error.Foreground = Tokens.Brushes.Attention;
        _modelError.Foreground = Tokens.Brushes.Attention;
        _inject.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { InjectText = _inject.IsChecked == true }); };
        _history.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { KeepHistory = _history.IsChecked == true }); };
        _cleanup.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { CleanupEnabled = _cleanup.IsChecked == true }); };
        _recordings.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { SaveRecordings = _recordings.IsChecked == true }); };
        _login.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { StartAtLogin = _login.IsChecked == true }); };
        _updates.IsCheckedChanged += (_, _) => { if (!_syncing) Save(_settings.Data with { CheckForUpdates = _updates.IsChecked == true }); };
        _idle.ValueChanged += (_, _) => { if (!_syncing && _idle.Value is { } value) Save(_settings.Data with { IdleModelMinutes = (int)value }); };
        _modelTimer.Tick += (_, _) => UpdateModelStatus();
        Content = new ScrollViewer { HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                Content = new StackPanel { Spacing = Tokens.Space.Wide, Margin = new Thickness(Tokens.Space.Gutter, Tokens.Space.Wide), Children =
                {
                    _error,
                    Group("Dictation", new StackPanel { Children =
                    {
                        SettingRow("Push-to-talk key", _key), _warning,
                        SettingRow("Insert text into the focused app", _inject),
                        SettingRow("Keep transcript history", _history),
                        SettingRow("Clean up dictated text", _cleanup),
                        SettingRow("Save recordings for tuning", _recordings),
                    } }),
                    Group("System", new StackPanel { Children =
                    {
                        SettingRow("Start at Windows login", _login),
                        _idleRow,
                    } }),
                    Group("Models", BuildModelsSection()),
                    Group("Updates", new StackPanel { Spacing = Tokens.Space.Base, Children =
                    {
                        SettingRow("Check for updates automatically", _updates), new UpdateView(_composition?.Updates),
                    } }),
                } },
            };
        Synchronize();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e); _settings.Changed += SettingsChanged;
        if (_gpuDownload is not null) _gpuDownload.Changed += SettingsChanged;
        Synchronize(); _modelTimer.Start();
    }
    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _modelTimer.Stop(); _settings.Changed -= SettingsChanged;
        if (_gpuDownload is not null) _gpuDownload.Changed -= SettingsChanged;
        base.OnDetachedFromVisualTree(e);
    }
    private void SettingsChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Synchronize(); else Dispatcher.UIThread.Post(Synchronize);
    }
    private void Synchronize()
    {
        _syncing = true;
        try
        {
            _key.Synchronize(_settings.Data.DictationKeys);
            _inject.IsChecked = _settings.Data.InjectText; _history.IsChecked = _settings.Data.KeepHistory;
            _cleanup.IsChecked = _settings.Data.CleanupEnabled;
            _recordings.IsChecked = _settings.Data.SaveRecordings;
            _login.IsChecked = _settings.Data.StartAtLogin; _idle.Value = _settings.Data.IdleModelMinutes;
            _updates.IsChecked = _settings.Data.CheckForUpdates;
            _warning.Text = _settings.Data.DictationKeys.Contains(0xA5) ? "Right Alt is AltGr on many European layouts. This can interfere with typing @, €, \\ and |." : "";
            _warning.IsVisible = !string.IsNullOrEmpty(_warning.Text);
            _error.Text = _settings.LastError; _error.IsVisible = !string.IsNullOrEmpty(_error.Text);
            UpdateModelStatus();
        }
        finally { _syncing = false; }
    }
    private void Save(SettingsData data) { _settings.TryUpdate(data); Synchronize(); }

    private StackPanel BuildModelsSection()
    {
        _bundledModel.Click += (_, _) => Save(_settings.Data with { ModelDirectory = null });
        var repair = Panels.Button("Repair speech model", quiet: true);
        repair.Click += (_, _) =>
        {
            var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Freehand", "installer", "FreehandSetup.exe");
            _composition?.Desktop?.Open(File.Exists(installer) ? installer : "ms-settings:appsfeatures");
        };
        var logs = Panels.Button("Open diagnostic logs", quiet: true);
        logs.Click += (_, _) =>
        {
            if (_composition is null) return;
            Directory.CreateDirectory(_composition.Logs.DirectoryPath); _composition.Desktop?.Open(_composition.Logs.DirectoryPath);
        };
        _speechFolder.Click += (_, _) => _composition?.Desktop?.Open(_speechDirectory);
        _gpuAction.Click += async (_, _) =>
        {
            if (_gpuDownload?.Phase == GpuDownloadPhase.Downloading) _gpuDownload.Cancel();
            else if (_gpuDownload is not null) await _gpuDownload.StartAsync().ConfigureAwait(true);
        };
        // A standalone headless view cannot launch platform actions.
        repair.IsEnabled = logs.IsEnabled = _composition is not null;
        return new StackPanel { Spacing = Tokens.Space.Base, Children =
        {
            StatusRow(_modelName, _modelStatus), _modelError, _gpuRow, _gpuProgress,
            new Expander { Header = "Manage", HorizontalAlignment = HorizontalAlignment.Stretch,
                Content = new WrapPanel { ItemSpacing = Tokens.Space.Snug, LineSpacing = Tokens.Space.Snug, Children =
                {
                    _speechFolder, _bundledModel, repair, logs,
                } },
            },
        } };
    }
    private void UpdateModelStatus()
    {
        _key.IsEnabled = _composition is null || _composition.IsDictationReady;
        var gpu = _servesGpuModel ?? _composition?.UsesGpuModel == true;
        _modelName.Text = gpu ? ModelResolver.GpuModel.Name : ModelResolver.CpuModel.Name;
        _idleRow.IsVisible = !gpu;
        // The GPU model's files are verified when it loads; a failure serves the CPU model instead.
        var located = gpu ? ServedSpeech.GpuInstall.InstalledDirectory
            : _composition?.Models.ResolvedDirectory ?? _settings.Data.ModelDirectory ?? Path.Combine(AppContext.BaseDirectory, "models", ModelResolver.DirectoryName);
        var found = gpu || (_composition?.Models.IsVerified ?? ParakeetTranscriber.IsComplete(located));
        var state = _composition?.Speech?.State ?? Freehand.Abstractions.ModelState.Unloaded;
        var preparing = _composition?.IsPreparingSpeech == true;
        _modelStatus.Text = preparing ? "Preparing speech model" : found ? state switch
        {
            Freehand.Abstractions.ModelState.Unloaded => gpu ? "Installed · preparing" : "Installed · loads when you dictate",
            Freehand.Abstractions.ModelState.Ready => "Installed · loaded",
            Freehand.Abstractions.ModelState.Starting or Freehand.Abstractions.ModelState.Loading => "Installed · preparing",
            Freehand.Abstractions.ModelState.Stopping => "Installed · releasing memory",
            _ => "Installed · last load failed",
        } : "Model needs verification or repair";
        _modelStatus.Foreground = found || preparing ? Tokens.Brushes.Muted : Tokens.Brushes.Attention;
        _speechDirectory = located;
        _modelError.Text = found || preparing ? "" : _composition?.Models.Error ?? "Run the installer again to verify and repair the bundled model.";
        _modelError.IsVisible = !string.IsNullOrEmpty(_modelError.Text);
        _bundledModel.IsVisible = _settings.Data.ModelDirectory is not null;
        // Opening a missing folder throws from the shell, so only offer folders that exist.
        _speechFolder.IsEnabled = _composition is not null && Directory.Exists(located);
        UpdateGpuModel(gpu);
    }
    private void UpdateGpuModel(bool served)
    {
        var model = ModelResolver.GpuModel.Name;
        var phase = _gpuDownload?.Phase ?? GpuDownloadPhase.Hidden;
        // The installed GPU model failed to load this session and the CPU model is served. The diagnostic log has the reason.
        var failed = !served && (_gpuModelFailed ?? _composition?.GpuModelFailed == true);
        _gpuRow.IsVisible = failed || phase != GpuDownloadPhase.Hidden;
        _gpuAction.IsVisible = !failed;
        _gpuProgress.IsVisible = !failed && phase == GpuDownloadPhase.Downloading;
        if (!_gpuRow.IsVisible) return;
        _gpuLabel.Text = failed ? model + " didn't load" : phase switch
        {
            GpuDownloadPhase.Downloading => "Downloading " + model,
            GpuDownloadPhase.Failed => model + " · download failed",
            _ => model,
        };
        _gpuLabel.Foreground = failed || phase == GpuDownloadPhase.Failed ? Tokens.Brushes.Attention : Tokens.Brushes.Ink;
        if (failed) return;
        _gpuAction.Content = phase switch
        {
            GpuDownloadPhase.Downloading => "Cancel",
            GpuDownloadPhase.Failed => "Retry",
            _ => $"Download {_gpuDownload!.Download.TotalBytes / 1e9:0.0} GB",
        };
        // Cream marks the action to take; cancelling is the plain button.
        _gpuAction.Classes.Set("accent", phase != GpuDownloadPhase.Downloading);
        _gpuProgress.Value = Math.Floor(_gpuDownload!.Progress * 100);
    }
    private static ToggleSwitch Switch(string label)
    {
        var toggle = new ToggleSwitch { OnContent = null, OffContent = null, VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(toggle, label); return toggle;
    }
    private static Border SettingRow(string label, Control input)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Tokens.Space.Wide };
        grid.Children.Add(Panels.Text(label)); Grid.SetColumn(input, 1); grid.Children.Add(input);
        return new Border
        {
            Padding = new Thickness(0, Tokens.Space.Base + Tokens.Space.Hair), Child = grid,
            BorderBrush = Tokens.Brushes.Seam, BorderThickness = new Thickness(0, Tokens.Border.Hairline, 0, 0),
        };
    }
    private static Grid StatusRow(TextBlock name, TextBlock status)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = Tokens.Space.Wide, Margin = new Thickness(0, Tokens.Space.Snug, 0, 0) };
        status.TextAlignment = TextAlignment.Right; status.MaxWidth = 320; Grid.SetColumn(status, 1);
        grid.Children.Add(name); grid.Children.Add(status);
        return grid;
    }
    private static StackPanel Group(string title, Control content)
    {
        // Rows are divided by seams; the first row in a card needs none.
        if (content is Panel { Children: [Border first, ..] }) first.BorderThickness = default;
        var heading = Panels.Serif(title, Tokens.Fonts.Day, muted: true, italic: true);
        heading.Margin = new Thickness(Tokens.Space.Tight, 0, 0, 0);
        return new StackPanel { Spacing = Tokens.Space.Snug, Children =
        {
            heading,
            new Border
            {
                Background = Tokens.Brushes.Panel, CornerRadius = new CornerRadius(Tokens.Radius.Panel),
                Padding = new Thickness(Tokens.Space.Roomy + Tokens.Space.Tight, Tokens.Space.Tight), Child = content,
            },
        } };
    }
}
