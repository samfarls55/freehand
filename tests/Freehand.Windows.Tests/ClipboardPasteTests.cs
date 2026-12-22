using System.Runtime.InteropServices;
using System.Text;
using Freehand.Abstractions;
using Freehand.Platform.Windows;
using Xunit;

namespace Freehand.Windows.Tests;

[Collection("Native text delivery")]
public sealed class ClipboardPasteTests
{
    [Theory]
    [InlineData(0, 1, "Opened")]
    [InlineData(2, 3, "Recovered")]
    [InlineData(6, 6, "Busy")]
    public void Only_a_busy_clipboard_is_retried(int failures, int attempts, string expected)
    {
        var calls = 0;
        var events = new List<string>();
        var result = WindowsClipboardPaste.OpenForPaste(() => ++calls > failures, () => true, events.Add, CancellationToken.None);
        Assert.Equal(expected, result.ToString());
        Assert.Equal(attempts, calls);
        if (failures == 0) Assert.Empty(events);
        else Assert.Equal("clipboard-open-retry", Assert.Single(events));
    }

    [Fact]
    public void Losing_focus_during_contention_aborts_before_reopening()
    {
        var calls = 0;
        var result = WindowsClipboardPaste.OpenForPaste(() => ++calls > 1, () => false, null, CancellationToken.None);
        Assert.Equal(WindowsClipboardPaste.OpenResult.TargetChanged, result);
        Assert.Equal(1, calls);
    }

    [Fact]
    public void Cancellation_during_contention_aborts_before_reopening()
    {
        using var stop = new CancellationTokenSource();
        var calls = 0;
        Assert.Throws<OperationCanceledException>(() =>
            WindowsClipboardPaste.OpenForPaste(() => ++calls > 1, () => true, _ => stop.Cancel(), stop.Token));
        Assert.Equal(1, calls);
    }

    [DesktopTheory]
    [InlineData(true, "clipboard-open-recovered")]
    [InlineData(false, "typing-fallback-clipboard-busy")]
    public async Task Clipboard_contention_delivers_once_and_reports_the_route(bool releaseEarly, string expected)
    {
        using var field = new WindowsDeliveryProbe();
        var target = field.BeginTrial();
        var events = new List<string>();
        using var release = new ManualResetEventSlim();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        const string text = "Only once.";
        // Keep the clipboard open on this thread until the injector on a different thread
        // has seen the lock, or exhausted its retries. No timing race with the first open.
        Assert.True(OpenClipboard(0));
        Task<DeliveryOutcome> delivery;
        try
        {
            delivery = Task.Run(async () => await new ClipboardPasteTextInjector().InjectAsync(text, target, deadline.Token,
                name =>
                {
                    events.Add(name);
                    if (name == (releaseEarly ? "clipboard-open-retry" : expected)) release.Set();
                }));
            release.Wait(deadline.Token);
        }
        finally { CloseClipboard(); }

        Assert.Equal(DeliveryOutcome.Delivered, await delivery);
        Assert.Equal(["clipboard-open-retry", expected], events);
        while (field.ReadText() != text && !deadline.IsCancellationRequested) await Task.Delay(20);
        Assert.Equal(text, field.ReadText());
    }

    [DesktopFact]
    public async Task Ole_and_app_specific_clipboard_formats_are_pasted_and_come_back()
    {
        // Avalonia, WinForms and Office copy through OLE, which adds its ownership formats.
        var custom = RegisterClipboardFormat("Freehand.Tests.AppSpecific");
        uint[] ole = [RegisterClipboardFormat("DataObject"), RegisterClipboardFormat("Ole Private Data")];
        byte[] payload = [1, 2, 3, 250];
        Assert.True(OpenClipboard(0));
        try
        {
            Assert.True(EmptyClipboard());
            Assert.NotEqual(0, SetClipboardData(13, Global(Encoding.Unicode.GetBytes("copied before\0"))));
            Assert.NotEqual(0, SetClipboardData(custom, Global(payload)));
            foreach (var format in ole) Assert.NotEqual(0, SetClipboardData(format, Global([0, 0, 0, 0])));
        }
        finally { CloseClipboard(); }

        using var field = new WindowsDeliveryProbe();
        var target = field.BeginTrial();
        using (var paste = new WindowsClipboardPaste(target))
        {
            // Null would mean "can't preserve the clipboard" and send the text through per-key typing.
            Assert.Equal(DeliveryOutcome.Delivered, paste.Deliver("Pasted, not typed.", CancellationToken.None));
        }
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (field.ReadText() != "Pasted, not typed." && !deadline.IsCancellationRequested) await Task.Delay(20);
        Assert.Equal("Pasted, not typed.", field.ReadText());

        Assert.True(OpenClipboard(0));
        try
        {
            Assert.Equal("copied before", Encoding.Unicode.GetString(Read(13)).Split('\0')[0]);
            Assert.Equal(payload, Read(custom)[..payload.Length]); // GlobalSize may round up
            foreach (var format in ole) Assert.False(IsClipboardFormatAvailable(format));
        }
        finally { CloseClipboard(); }
    }

    [DesktopFact]
    public async Task An_unreadable_format_is_skipped_and_the_rest_comes_back()
    {
        // Setting a format to null lists it without any data behind it.
        var unreadable = RegisterClipboardFormat("Freehand.Tests.Never Supplied");
        var marker = RegisterClipboardFormat("CanIncludeInClipboardHistory");
        Assert.True(OpenClipboard(0));
        try
        {
            Assert.True(EmptyClipboard());
            _ = SetClipboardData(unreadable, 0);
            _ = SetClipboardData(marker, 0);
            Assert.NotEqual(0, SetClipboardData(13, Global(Encoding.Unicode.GetBytes("copied before\0"))));
            Assert.True(IsClipboardFormatAvailable(unreadable));
            Assert.Equal(0, GetClipboardData(unreadable));
        }
        finally { CloseClipboard(); }

        using var field = new WindowsDeliveryProbe();
        var target = field.BeginTrial();
        var events = new List<string>();
        using (var paste = new WindowsClipboardPaste(target, events.Add))
        {
            Assert.Equal(DeliveryOutcome.Delivered, paste.Deliver("Pasted, not typed.", CancellationToken.None));
        }
        Assert.Contains("clipboard-skipped-Freehand-Tests-Never-Supplied", events);
        Assert.DoesNotContain(events, name => name.StartsWith("typing-fallback", StringComparison.Ordinal));
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        while (field.ReadText() != "Pasted, not typed." && !deadline.IsCancellationRequested) await Task.Delay(20);
        Assert.Equal("Pasted, not typed.", field.ReadText());

        Assert.True(OpenClipboard(0));
        try
        {
            Assert.Equal("copied before", Encoding.Unicode.GetString(Read(13)).Split('\0')[0]);
            Assert.False(IsClipboardFormatAvailable(unreadable));
            Assert.Equal(new byte[4], Read(marker)[..4]); // zero keeps the copy out of clipboard history
        }
        finally { CloseClipboard(); }
    }

    [DesktopFact]
    public void A_clipboard_with_nothing_readable_is_left_alone()
    {
        Assert.True(OpenClipboard(0));
        try
        {
            Assert.True(EmptyClipboard());
            _ = SetClipboardData(13, 0);
        }
        finally { CloseClipboard(); }

        using var field = new WindowsDeliveryProbe();
        var target = field.BeginTrial();
        var events = new List<string>();
        using (var paste = new WindowsClipboardPaste(target, events.Add))
        {
            Assert.Null(paste.Deliver("Typed instead.", CancellationToken.None));
        }
        Assert.Contains("clipboard-skipped-format-13", events);
        Assert.Contains("typing-fallback-read-format", events);
        Assert.True(IsClipboardFormatAvailable(13));
    }

    [DesktopFact]
    public void A_slow_clipboard_owner_is_asked_for_only_one_format()
    {
        var requests = 0;
        nint original = 0;
        WindowProcedure slow = (window, message, wParam, lParam) =>
        {
            if (message != 0x0305) return CallWindowProc(original, window, message, wParam, lParam);
            requests++; // WM_RENDERFORMAT: answer late, without supplying the data
            Thread.Sleep(TimeSpan.FromSeconds(1.1));
            return 0;
        };
        var owner = CreateWindow(0, "STATIC", "", 0, 0, 0, 0, 0, new nint(-3), 0, 0, 0);
        original = SetWindowLongPtr(owner, -4, Marshal.GetFunctionPointerForDelegate(slow));
        try
        {
            Assert.True(OpenClipboard(owner));
            try
            {
                Assert.True(EmptyClipboard());
                _ = SetClipboardData(RegisterClipboardFormat("Freehand.Tests.Slow"), 0);
                _ = SetClipboardData(RegisterClipboardFormat("CanIncludeInClipboardHistory"), 0);
                _ = SetClipboardData(13, 0);
            }
            finally { CloseClipboard(); }

            using var field = new WindowsDeliveryProbe();
            var target = field.BeginTrial();
            var events = new List<string>();
            using (var paste = new WindowsClipboardPaste(target, events.Add))
            {
                Assert.Null(paste.Deliver("Typed instead.", CancellationToken.None));
            }
            Assert.Equal(1, requests);
            Assert.Equal(["clipboard-slow-Freehand-Tests-Slow", "typing-fallback-read-format"],
                events.Where(name => !name.StartsWith("clipboard-open", StringComparison.Ordinal)));
        }
        finally
        {
            DestroyWindow(owner);
            GC.KeepAlive(slow);
        }
    }

    private static nint Global(byte[] bytes)
    {
        var memory = GlobalAlloc(0x42, (nuint)bytes.Length);
        Marshal.Copy(bytes, 0, GlobalLock(memory), bytes.Length);
        _ = GlobalUnlock(memory);
        return memory;
    }

    private static byte[] Read(uint format)
    {
        var memory = GetClipboardData(format);
        Assert.NotEqual(0, memory);
        var bytes = new byte[checked((int)GlobalSize(memory))];
        Marshal.Copy(GlobalLock(memory), bytes, 0, bytes.Length);
        _ = GlobalUnlock(memory);
        return bytes;
    }

    private delegate nint WindowProcedure(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll", EntryPoint = "CreateWindowExW", CharSet = CharSet.Unicode)] private static extern nint CreateWindow(uint ex, string cls, string title, uint style, int x, int y, int width, int height, nint parent, nint menu, nint instance, nint param);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern nint SetWindowLongPtr(nint window, int index, nint value);
    [DllImport("user32.dll", EntryPoint = "CallWindowProcW")] private static extern nint CallWindowProc(nint proc, nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DestroyWindow(nint window);
    [DllImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool OpenClipboard(nint window);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool EmptyClipboard();
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern nint SetClipboardData(uint format, nint memory);
    [DllImport("user32.dll")] private static extern nint GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nint GlobalAlloc(uint flags, nuint size);
    [DllImport("kernel32.dll")] private static extern nint GlobalLock(nint memory);
    [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GlobalUnlock(nint memory);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(nint memory);
}
