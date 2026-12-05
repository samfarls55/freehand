using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Freehand.App.Controls;
using Freehand.App.Design;
using Freehand.Core;

namespace Freehand.App.Views;

/// <summary>Searchable transcript history using the existing persistent store.</summary>
public sealed class TranscriptionsView : UserControl
{
    private readonly TranscriptStore _store;
    private readonly TextBox _search = Panels.SearchBox("Search history");
    private readonly StackPanel _list = new();
    private readonly Func<string> _shortcut;
    private readonly TextBlock _error = Panels.Text("", Tokens.Fonts.Label);
    private readonly Button _older = Panels.Button("Older", quiet: true);
    private readonly Button _newer = Panels.Button("Newer", quiet: true);
    private readonly StackPanel _pager;
    private int _page;

    /// <summary>Builds the view over the transcript store.</summary>
    public TranscriptionsView(TranscriptStore store, Func<string>? shortcut = null)
    {
        _store = store; _shortcut = shortcut ?? (() => "Right Ctrl");
        _search.TextChanged += (_, _) => { _page = 0; Refresh(); };
        var more = Panels.More("History actions");
        var clear = new MenuItem { Header = "Delete all transcripts" };
        clear.Click += (_, _) => { _store.Clear(); Refresh(); _search.Focus(); };
        more.ContextMenu = new ContextMenu { Items = { clear } };
        more.Click += (_, _) => more.ContextMenu.Open(more);
        _older.Click += (_, _) => { _page++; Refresh(); };
        _newer.Click += (_, _) => { _page = Math.Max(0, _page - 1); Refresh(); };
        _error.Foreground = Tokens.Brushes.Attention; _error.Margin = new Thickness(Tokens.Space.Gutter, 0);
        _pager = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Tight, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(Tokens.Space.Gutter, Tokens.Space.Base), Children = { _newer, _older },
        };
        Content = new DockPanel
        {
            LastChildFill = true,
            Children =
            {
                Panels.Docked(Panels.SearchRow(_search, more), Dock.Top),
                Panels.Docked(_error, Dock.Bottom),
                Panels.Docked(_pager, Dock.Bottom),
                Panels.Column(_list),
            },
        };
        Refresh();
    }

    /// <inheritdoc />
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e); _store.Changed += StoreChanged; Refresh();
    }
    /// <inheritdoc />
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _store.Changed -= StoreChanged; base.OnDetachedFromVisualTree(e);
    }
    private void StoreChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess()) Refresh(); else Dispatcher.UIThread.Post(Refresh);
    }

    private void Refresh()
    {
        var query = _search.Text ?? string.Empty;
        var records = _store.ReadPage(query, _page);
        _list.Children.Clear();
        _newer.IsEnabled = _page > 0; _older.IsEnabled = records.Count == TranscriptStore.PageSize && _store.ReadPage(query, _page + 1).Count > 0;
        _pager.IsVisible = _newer.IsEnabled || _older.IsEnabled;
        _error.Text = _store.LastError; _error.IsVisible = !string.IsNullOrEmpty(_store.LastError);
        if (records.Count == 0)
        {
            _list.Children.Add(string.IsNullOrEmpty(_search.Text) && _page == 0 ? FirstRun() : Panels.EmptyState("No matching transcripts"));
            return;
        }
        DateTime? day = null;
        foreach (var record in records)
        {
            var date = record.At.LocalDateTime.Date;
            if (date != day) { day = date; _list.Children.Add(Panels.Heading(DayName(date))); }
            _list.Children.Add(BuildRow(record));
        }
    }

    private StackPanel FirstRun()
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal, Spacing = Tokens.Space.Base, Children =
        {
            Panels.Serif("Hold", Tokens.Fonts.Empty, muted: true, italic: true),
            new KeyLegend(_shortcut(), Tokens.Fonts.Body),
            Panels.Serif("and speak", Tokens.Fonts.Empty, muted: true, italic: true),
        } };
        var mark = new Image
        {
            Source = new Avalonia.Media.Imaging.Bitmap(Avalonia.Platform.AssetLoader.Open(new Uri("avares://Freehand.App/Assets/brand-mark.png"))),
            Width = Tokens.Material.EmptyMark, Height = Tokens.Material.EmptyMark, Opacity = 0.9,
        };
        RenderOptions.SetBitmapInterpolationMode(mark, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        return new StackPanel { Spacing = Tokens.Space.Wide, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, Tokens.Space.Gutter * 2, 0, 0), Children = { mark, line } };
    }

    private static string DayName(DateTime day) =>
        day == DateTime.Today ? "Today" : day == DateTime.Today.AddDays(-1) ? "Yesterday"
        : day > DateTime.Today.AddDays(-7) ? day.ToString("dddd", CultureInfo.CurrentCulture)
        : day.ToString(day.Year == DateTime.Today.Year ? "dddd, MMMM d" : "MMMM d, yyyy", CultureInfo.CurrentCulture);

    private Border BuildRow(TranscriptRecord record)
    {
        var copy = CopyAction("Copy", record.Text);
        var more = Panels.More("Transcript actions");
        var delete = new MenuItem { Header = "Delete transcript" };
        delete.Click += (_, _) => { _store.Remove(record.Id); _search.Focus(); };
        more.ContextMenu = new ContextMenu { Items = { delete } };
        more.Click += (_, _) => more.ContextMenu.Open(more);
        var time = Panels.Text(record.At.ToLocalTime().ToString("t", CultureInfo.CurrentCulture), Tokens.Fonts.Time, muted: true);
        time.FontFamily = Tokens.Fonts.Mono; time.VerticalAlignment = VerticalAlignment.Top; time.TextWrapping = TextWrapping.NoWrap;
        // Seat the time on the transcript's first baseline.
        time.Margin = new Thickness(0, (Tokens.Fonts.TranscriptLine - Tokens.Fonts.Time) / 2 + 1, 0, 0);
        var body = new StackPanel { Spacing = Tokens.Space.Tight, Children =
        {
            new SelectableTextBlock
            {
                Text = record.Text, FontFamily = Tokens.Fonts.Serif, FontSize = Tokens.Fonts.Transcript,
                LineHeight = Tokens.Fonts.TranscriptLine, Foreground = Tokens.Brushes.Ink, TextWrapping = TextWrapping.Wrap,
                SelectionBrush = Tokens.Brushes.Accent, SelectionForegroundBrush = Tokens.Brushes.AccentInk,
            },
        } };
        if (record.Corrections is { Count: > 0 } corrections)
            body.Children.Add(Panels.Text(string.Join("   ", corrections.Select(c => c.Count > 1
                ? $"{c.From} → {c.To} ×{c.Count}" : $"{c.From} → {c.To}")), Tokens.Fonts.Label, muted: true));
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions($"{Tokens.Material.TimeColumn},*,Auto"), ColumnSpacing = Tokens.Space.Roomy };
        row.Children.Add(time);
        Grid.SetColumn(body, 1); row.Children.Add(body);
        var actions = Panels.Reveal(copy);
        if (!string.IsNullOrWhiteSpace(record.OriginalText) && !string.Equals(record.OriginalText, record.Text, StringComparison.Ordinal))
            actions.Children.Add(CopyAction("Copy original", record.OriginalText));
        actions.Children.Add(more);
        actions.Margin = new Thickness(0, -(Tokens.Size.InputHeight - Tokens.Fonts.TranscriptLine) / 2, 0, 0);
        Grid.SetColumn(actions, 2); row.Children.Add(actions);
        return Panels.Entry(row);
    }

    private Button CopyAction(string label, string text)
    {
        var copy = Panels.Button(label, quiet: true);
        copy.Click += async (_, _) =>
        {
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is null) return;
            await clipboard.SetTextAsync(text).ConfigureAwait(true);
            copy.Content = "Copied";
            await Task.Delay(TimeSpan.FromSeconds(1.4)).ConfigureAwait(true);
            copy.Content = label;
        };
        return copy;
    }
}
