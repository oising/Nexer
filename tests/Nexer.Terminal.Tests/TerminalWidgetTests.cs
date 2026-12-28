using System.IO.Pipes;
using System.Text;
using Nexer.Core;
using Nexer.Input;
using Nexer.Terminal.Emulation;
using Nexer.Terminal.Pty;
using Nexer.Ui;
using Nexer.Ui.Testing;

namespace Nexer.Terminal.Tests;

/// <summary>A fake child process: what it writes appears in the terminal, what the terminal sends can be read back.</summary>
internal sealed class FakeChild : IDisposable
{
    private readonly AnonymousPipeServerStream toTerminal = new(PipeDirection.Out);
    private readonly AnonymousPipeServerStream fromTerminal = new(PipeDirection.In);
    private readonly StringBuilder received = new();

    public FakeChild()
    {
        Connection = new StreamConnection(
            new AnonymousPipeClientStream(PipeDirection.In, toTerminal.ClientSafePipeHandle),
            new AnonymousPipeClientStream(PipeDirection.Out, fromTerminal.ClientSafePipeHandle));
        _ = PumpInputAsync();
    }

    public StreamConnection Connection { get; }

    public void Write(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        toTerminal.Write(bytes);
        toTerminal.Flush();
    }

    public void Exit(int code)
    {
        Connection.Complete(code);
        toTerminal.Dispose();
    }

    public async Task<string> WaitForInputAsync(string expected)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            lock (received)
            {
                if (received.ToString().Contains(expected, StringComparison.Ordinal)) return received.ToString();
            }

            await Task.Delay(10);
        }

        lock (received) throw new TimeoutException($"Expected input '{Escape(expected)}', got '{Escape(received.ToString())}'.");
    }

    /// <summary>Makes control characters visible (and keeps test reports serialisable).</summary>
    public static string Escape(string text)
    {
        var builder = new StringBuilder();
        foreach (char c in text) builder.Append(c < 0x20 || c == 0x7f ? $"\\x{(int)c:x2}" : c.ToString());
        return builder.ToString();
    }

    public string Received
    {
        get { lock (received) return received.ToString(); }
    }

    private async Task PumpInputAsync()
    {
        var buffer = new byte[1024];
        try
        {
            int n;
            while ((n = await fromTerminal.ReadAsync(buffer)) > 0)
            {
                lock (received) received.Append(Encoding.UTF8.GetString(buffer, 0, n));
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        toTerminal.Dispose();
        fromTerminal.Dispose();
        Connection.Dispose();
    }
}

public class TerminalWidgetTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    private static (UiDriver Driver, TerminalWindow Window, TerminalSession Session, FakeChild Child) Create()
    {
        var child = new FakeChild();
        var session = new TerminalSession(child.Connection, 38, 8);
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, X = 0, Y = 0, Width = 40, Height = 10 };
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        return (driver, window, session, child);
    }

    private static async Task ShowAsync(UiDriver driver, TerminalSession session, FakeChild child, string text, string waitFor)
    {
        child.Write(text);
        await session.WaitForTextAsync(waitFor, Timeout);
        await RenderedAsync(driver, d => d.Text().Contains(waitFor, StringComparison.Ordinal));
    }

    /// <summary>Session events are posted from the reader thread; pump until the UI has caught up.</summary>
    private static async Task RenderedAsync(UiDriver driver, Func<UiDriver, bool> condition)
    {
        var deadline = DateTime.UtcNow + Timeout;
        while (true)
        {
            driver.Pump();
            if (condition(driver)) return;
            if (DateTime.UtcNow > deadline) throw new TimeoutException("UI did not update:\n" + driver.Text());
            await Task.Delay(10);
        }
    }

    [Fact]
    public void ChildOutputIsDrawnInsideTheWindow() => UiThread.Run(async () =>
    {
        var (driver, _, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "\e[31mhello\e[0m\r\nworld", "world");
        Assert.Equal("hello", driver.Row(2, 1, 5));
        Assert.Equal("world", driver.Row(3, 1, 5));
        Assert.Equal(TerminalColor.Indexed(1), driver.Style(1, 2).Foreground);
    });

    [Fact]
    public void KeysIncludingShortcutsReachTheChild() => UiThread.Run(async () =>
    {
        var (driver, _, _, child) = Create();
        using var _ = child;
        driver.Type("ls");
        driver.Key(Key.Enter);
        driver.Key(Key.Tab);
        driver.Key(Key.F10);
        driver.Press("Alt+X");
        driver.Press("Ctrl+C");
        await child.WaitForInputAsync("\x03");
        Assert.Equal(FakeChild.Escape("ls\r\t\e[21~\ex\x03"), FakeChild.Escape(child.Received));
    });

    [Fact]
    public void WindowResizePropagatesToConnection()
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        window.Width = 50;
        window.Height = 12;
        driver.Pump();
        Assert.Equal((48, 10), child.Connection.Size);
        Assert.Equal((48, 10), (session.Emulator.Columns, session.Emulator.Rows));
    }

    [Fact]
    public void ShiftPageUpScrollsBackAndTypingSnapsToBottom() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        var lines = string.Join("\r\n", Enumerable.Range(0, 20).Select(i => $"line{i}"));
        await ShowAsync(driver, session, child, lines, "line19");
        Assert.Equal("line19", driver.Row(9, 1, 6));
        driver.Key(Key.PageUp, KeyModifiers.Shift);
        Assert.Equal(7, window.Terminal.ScrollOffset);
        Assert.Equal("line5", driver.Row(2, 1, 5));
        driver.Type("q");
        Assert.Equal(0, window.Terminal.ScrollOffset);
        Assert.Equal("line12", driver.Row(2, 1, 6));
    });

    [Fact]
    public void PasteIsBracketedWhenChildAsks() => UiThread.Run(async () =>
    {
        var (driver, _, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "\e[?2004hready", "ready");
        driver.Paste("echo hi\n");
        await child.WaitForInputAsync("\e[201~");
        Assert.Equal(FakeChild.Escape("\e[200~echo hi\r\e[201~"), FakeChild.Escape(child.Received));
    });

    [Fact]
    public void TitleFollowsOscAndExit() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "\e]0;vim\aok", "ok");
        Assert.Equal("Shell - vim", window.Title);
        child.Exit(3);
        await session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        // Completion is set before the session raises Exited, so wait for the UI to receive it.
        await RenderedAsync(driver, _ => !window.Terminal.IsRunning);
        Assert.Equal("Shell - vim [exited 3]", window.Title);
    });

    [Fact]
    public void MouseClicksForwardedOnlyWhenTracking() => UiThread.Run(async () =>
    {
        var (driver, _, session, child) = Create();
        using var _ = child;
        driver.Click(3, 2);
        await ShowAsync(driver, session, child, "\e[?1000h\e[?1006hready", "ready");
        driver.Click(3, 2);
        await child.WaitForInputAsync("m");
        Assert.Equal(FakeChild.Escape("\e[<0;3;1M\e[<0;3;1m"), FakeChild.Escape(child.Received));
    });

    [Fact]
    public void DragSelectsTextWhenNotTracking() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "hello world", "world");
        string? selected = null;
        window.Terminal.TextSelected += (_, t) => selected = t;
        driver.Drag(7, 2, 11, 2);
        Assert.Equal("world", selected);
        Assert.True(driver.Style(9, 2).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    /// <summary>A process connection whose output ends independently of its exit.</summary>
    private sealed class DetachedOutputConnection(string output) : ITerminalConnection
    {
        public TaskCompletionSource<int> Exit { get; } = new();
        public Stream Output { get; } = new MemoryStream(Encoding.UTF8.GetBytes(output));
        public Stream Input { get; } = Stream.Null;
        public Task<int> Exited => Exit.Task;
        public void Resize(int columns, int rows) { }
        public void Kill() => Exit.TrySetResult(-1);
        public void Dispose() => Exit.TrySetResult(-1);
    }

    [Fact]
    public async Task OutputEofDoesNotReportExitBeforeTheProcessExits()
    {
        var connection = new DetachedOutputConnection("hi");
        using var session = new TerminalSession(connection, 10, 2);
        session.Start();
        await session.WaitForTextAsync("hi", Timeout, TestContext.Current.CancellationToken);
        // Longer than the old 2 s fallback that reported a successful exit on output EOF.
        await Task.Delay(2200, TestContext.Current.CancellationToken);
        Assert.False(session.HasExited);
        connection.Exit.SetResult(7);
        Assert.Equal(7, await session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SynchronizedOutputTimesOutWithoutFurtherOutput()
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 10, 2);
        var updated = new TaskCompletionSource();
        session.Updated += (_, _) => updated.TrySetResult();
        session.Start();
        child.Write("\e[?2026hX");
        await updated.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.Equal("X", session.GetText().Trim());
    }

    [Fact]
    public async Task ApplicationExitDisposesOwnedSessionsOnly()
    {
        using var ownedChild = new FakeChild();
        using var sharedChild = new FakeChild();
        var owned = new TerminalSession(ownedChild.Connection, 38, 8);
        using var shared = new TerminalSession(sharedChild.Connection, 38, 8);
        owned.Start();
        shared.Start();
        var app = new Application();
        app.Windows.Add(new TerminalWindow(owned, "Owned") { Width = 40, Height = 10 });
        app.Windows.Add(new TerminalWindow(shared, "Shared") { Width = 40, Height = 10, OwnsSession = false });
        var run = app.RunAsync(new HeadlessHost(60, 20, TimeProvider.System), TestContext.Current.CancellationToken);
        await Task.Delay(100, TestContext.Current.CancellationToken);
        app.Exit();
        await run.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(owned.HasExited);
        Assert.False(shared.HasExited);
    }

    /// <summary>Output that never ends, like a background job still writing to the PTY after the shell exited.</summary>
    private sealed class EndlessStream : Stream
    {
        private int reads, disposed;
        public int Reads => Volatile.Read(ref reads);
        public bool IsDisposed => Volatile.Read(ref disposed) != 0;
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(20, CancellationToken.None);
            ObjectDisposedException.ThrowIf(IsDisposed, this);
            Interlocked.Increment(ref reads);
            buffer.Span[0] = (byte)'x';
            return 1;
        }

        protected override void Dispose(bool disposing)
        {
            Volatile.Write(ref disposed, 1);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task DrainAfterExitIsBoundedAndStopsTheReader()
    {
        var output = new EndlessStream();
        var connection = new StreamConnection(output, Stream.Null);
        using var session = new TerminalSession(connection, 10, 2);
        session.Start();
        connection.Complete(3);
        Assert.Equal(3, await session.Completion.WaitAsync(TimeSpan.FromSeconds(15), TestContext.Current.CancellationToken));
        Assert.True(session.OutputTruncated);
        Assert.True(output.IsDisposed);
        int reads = output.Reads;
        await Task.Delay(200, TestContext.Current.CancellationToken);
        Assert.Equal(reads, output.Reads);
    }

    [Fact]
    public void ClosingTheWindowDisposesItsOwnedSession() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        window.Close();
        driver.Pump();
        Assert.True(session.HasExited);
        await session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
    });

    [Fact]
    public void ClosingTheWindowDisposesOwnedSessionsThatWereReplacedOrCleared() => UiThread.Run(async () =>
    {
        var (driver, window, original, child) = Create();
        using var _ = child;
        using var otherChild = new FakeChild();
        var replacement = new TerminalSession(otherChild.Connection, 38, 8);
        replacement.Start();
        window.Terminal.Session = replacement;
        window.Terminal.Session = null;
        driver.Pump();
        window.Close();
        driver.Pump();
        await original.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        await replacement.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
    });

    [Fact]
    public void SessionThatExitedBeforeTheWindowWasShownStillReportsExit() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        var session = new TerminalSession(child.Connection, 38, 8);
        session.Start();
        child.Exit(5);
        await session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var window = new TerminalWindow(session, "Shell") { Centered = false, Width = 40, Height = 10, CloseOnExit = true };
        int? code = null;
        window.Terminal.Exited += (_, c) => code = c;
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        await RenderedAsync(driver, _ => code is not null);
        Assert.Equal(5, code);
        Assert.Empty(app.Windows);
    });

    [Fact]
    public void ExitOfAReplacedSessionIsIgnored() => UiThread.Run(async () =>
    {
        var (driver, window, running, child) = Create();
        using var _ = child;
        using var other = new FakeChild();
        using var exited = new TerminalSession(other.Connection, 38, 8);
        exited.Start();
        other.Exit(9);
        await exited.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        bool raised = false;
        window.Terminal.Exited += (_, _) => raised = true;
        window.Terminal.Session = exited;
        window.Terminal.Session = running;
        driver.Pump();
        driver.Pump();
        Assert.False(raised);
        Assert.True(window.Terminal.IsRunning);
        Assert.Null(window.Terminal.ExitCode);
    });

    [Fact]
    public void ClearingTheSessionResetsStateAndStopsCapturingKeys() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "\e]0;vim\aok", "ok");
        window.Terminal.Session = null;
        driver.Pump();
        Assert.False(window.Terminal.IsRunning);
        Assert.Equal(string.Empty, window.Terminal.Title);
        Assert.Equal("Shell", window.Title);
        Assert.Equal("  ", driver.Row(2, 1, 2));
    });

    [Fact]
    public void ClipboardWriteFromADetachedSessionIsIgnored() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 38, 8, new VtEmulatorOptions { AllowClipboardWrite = true });
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, Width = 40, Height = 10 };
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        string? copied = null;
        window.Terminal.ClipboardWrite += (_, text) => copied = text;
        var written = new TaskCompletionSource();
        session.ClipboardWrite += (_, _) => written.TrySetResult();
        child.Write("\e]52;c;aGk=\a");
        await written.Task.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        window.Terminal.Session = null;
        driver.Pump();
        Assert.Null(copied);
    });

    [Fact]
    public void SelectionFollowsTextWhenScrollbackEvicts() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 38, 8, new VtEmulatorOptions { ScrollbackLines = 2 });
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, X = 0, Y = 0, Width = 40, Height = 10 };
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        await ShowAsync(driver, session, child, string.Join("\r\n", Enumerable.Range(0, 8).Select(i => $"a{i}")), "a7");
        driver.Drag(1, 5, 2, 5);
        Assert.Equal("a3", window.Terminal.SelectedText);

        // a0-a3 scroll into a two-line history, evicting a0 and a1.
        await ShowAsync(driver, session, child, "\r\na8\r\na9\r\na10\r\na11", "a11");
        driver.Key(Key.Home, KeyModifiers.Shift);
        Assert.Equal("a3", driver.Row(3, 1, 2));
        Assert.True(driver.Style(1, 3).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.False(driver.Style(1, 2).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.False(driver.Style(1, 5).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    private static (UiDriver Driver, TerminalWindow Window, TerminalSession Session, FakeChild Child) CreateNarrow(bool reflow = true)
    {
        var child = new FakeChild();
        var session = new TerminalSession(child.Connection, 38, 8, new VtEmulatorOptions { ReflowOnResize = reflow });
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, X = 0, Y = 0, Width = 40, Height = 10 };
        var app = new Application();
        app.Windows.Add(window);
        return (new UiDriver(app, 60, 20), window, session, child);
    }

    [Fact]
    public void ScrolledBackViewAndSelectionStayOnTheirTextWhenReflowed() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        string text = string.Join("\r\n", Enumerable.Range(10, 20).Select(i => $"L{i} " + new string('x', 30)));
        await ShowAsync(driver, session, child, text, "L29");
        window.Terminal.ScrollOffset = 8;
        driver.Pump();
        Assert.Equal("L14", driver.Row(2, 1, 3));
        driver.Drag(1, 3, 3, 3);
        Assert.Equal("L15", window.Terminal.SelectedText);

        window.Width = 22; // 20 columns: every line takes two rows
        driver.Pump();
        Assert.Equal("L14", driver.Row(2, 1, 3));
        Assert.Equal("L15", driver.Row(4, 1, 3));
        Assert.True(driver.Style(1, 4).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.True(driver.Style(3, 4).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.False(driver.Style(4, 4).Flags.HasFlag(CellStyleFlags.Inverse));

        window.Width = 40;
        driver.Pump();
        Assert.Equal("L14", driver.Row(2, 1, 3));
        Assert.True(driver.Style(1, 3).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.Equal(8, window.Terminal.ScrollOffset);
    });

    [Fact]
    public void FollowingViewKeepsFollowingWhenReflowed() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, string.Concat(Enumerable.Repeat("0123456789", 30)) + "end", "end");
        window.Width = 22;
        driver.Pump();
        Assert.Equal(0, window.Terminal.ScrollOffset);
        Assert.Contains("end", driver.Text());
    });

    [Fact]
    public void ReflowOutsideTheControlClearsTheSelection() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "hello world", "world");
        driver.Drag(1, 2, 5, 2);
        Assert.Equal("hello", window.Terminal.SelectedText);
        session.Resize(20, 8);
        driver.Pump();
        Assert.Equal(string.Empty, window.Terminal.SelectedText);
    });

    [Theory]
    [InlineData(true, 38, 4)]
    [InlineData(false, 38, 4)]
    [InlineData(false, 20, 8)]
    public void AnyResizeOutsideTheControlClearsTheSelection(bool reflow, int columns, int rows) => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow(reflow);
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "1\r\n2\r\n3\r\n4\r\n5\r\nhello\e[H", "hello");
        driver.Drag(1, 7, 5, 7);
        Assert.Equal("hello", window.Terminal.SelectedText);
        session.Resize(columns, rows);
        driver.Pump();
        Assert.Equal(string.Empty, window.Terminal.SelectedText);
        Assert.False(driver.Style(1, 7).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Fact]
    public void SelectionOnRowsCutByTheControlIsCleared() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "1\r\n2\r\n3\r\n4\r\n5\r\nhello\e[H", "hello");
        driver.Drag(1, 7, 5, 7);
        window.Height = 6;
        driver.Pump();
        window.Height = 10;
        driver.Pump();
        Assert.Equal(string.Empty, window.Terminal.SelectedText);
        Assert.False(driver.Style(1, 7).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Fact]
    public void SelectedTextFollowsASelectionCutByAShorterControl() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        // Without scrollback on the alternate screen, the rows below the cursor are lost.
        await ShowAsync(driver, session, child, "\e[?1049hone\r\ntwo\r\nthree\e[H", "three");
        driver.Drag(1, 2, 5, 4);
        Assert.Equal("one\ntwo\nthree", window.Terminal.SelectedText);
        window.Height = 4;
        driver.Pump();
        Assert.Equal(2, session.Emulator.Rows);
        Assert.Equal("one\ntwo", window.Terminal.SelectedText);
    });

    [Fact]
    public void SelectedTextFollowsASelectionCutOnThePrimaryScreen() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "1\r\n2\r\n3\r\n4\r\n5\e[H", "5");
        driver.Drag(1, 4, 1, 6);
        Assert.Equal("3\n4\n5", window.Terminal.SelectedText);
        window.Height = 6;
        driver.Pump();
        Assert.Equal("3\n4", window.Terminal.SelectedText);
    });

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "\e[?1049h")]
    public void SelectionOfColumnsThatWereCutDoesNotComeBack(bool reflow, string prefix) => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow(reflow);
        using var _ = child;
        using var __ = session;
        string text = new string('a', 20) + "bcdef";
        await ShowAsync(driver, session, child, prefix + text, "def");
        driver.Drag(22, 2, 25, 2); // all of it is cut
        window.Width = 22;
        driver.Pump();
        window.Width = 40;
        driver.Pump();
        Assert.Equal(string.Empty, window.Terminal.SelectedText);
        Assert.False(driver.Style(22, 2).Flags.HasFlag(CellStyleFlags.Inverse));

        driver.Drag(19, 2, 25, 2); // part of it is cut
        window.Width = 22;
        driver.Pump();
        window.Width = 40;
        driver.Pump();
        Assert.Equal("aa", window.Terminal.SelectedText);
        Assert.True(driver.Style(20, 2).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.False(driver.Style(21, 2).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Theory]
    [InlineData(false, "", 1, 25)]
    [InlineData(false, "", 25, 1)]
    [InlineData(true, "\e[?1049h", 1, 25)]
    [InlineData(true, "\e[?1049h", 25, 1)]
    public void SelectionIsClippedToTheColumnsLeftInEitherDirection(bool reflow, string prefix, int from, int to) => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow(reflow);
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, prefix + "0123456789012345678901234", "234");
        driver.Drag(from, 2, to, 2);
        window.Width = 22;
        driver.Pump();
        window.Width = 40;
        driver.Pump();
        Assert.Equal("01234567890123456789", window.Terminal.SelectedText);
        Assert.All(Enumerable.Range(1, 20), x => Assert.True(driver.Style(x, 2).Flags.HasFlag(CellStyleFlags.Inverse)));
        Assert.All(Enumerable.Range(21, 5), x => Assert.False(driver.Style(x, 2).Flags.HasFlag(CellStyleFlags.Inverse)));
    });

    [Fact]
    public void ScrolledBackViewStaysOnItsTextWhenReflowedBehindTheAlternateScreen() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        string text = string.Join("\r\n", Enumerable.Range(10, 20).Select(i => $"L{i} " + new string('x', 30)));
        await ShowAsync(driver, session, child, text, "L29");
        window.Terminal.ScrollOffset = 8;
        driver.Pump();
        Assert.Equal("L14", driver.Row(2, 1, 3));
        await ShowAsync(driver, session, child, "\e[?1049h\e[Halternate", "alternate");
        window.Width = 22;
        driver.Pump();
        Assert.Equal("alternate", driver.Row(2, 1, 9));
        child.Write("\e[?1049l");
        await session.WaitForTextAsync("L29", Timeout);
        await RenderedAsync(driver, d => d.Text().Contains("L14", StringComparison.Ordinal));
        Assert.Equal("L14", driver.Row(2, 1, 3));
    });

    [Fact]
    public void WindowResizesTheTerminalInOneStep() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 38, 4, new VtEmulatorOptions { ScrollbackLines = 0 });
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, X = 0, Y = 0, Width = 40, Height = 6 };
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        string line = new('x', 30);
        await ShowAsync(driver, session, child, $"1{line}\r\n2{line}\r\n3{line}\r\n4{line}", "4x");
        window.SetDimensions(window.X, window.Y, 22, 10);
        driver.Pump();
        Assert.Equal((20, 8), (session.Emulator.Columns, session.Emulator.Rows));
        Assert.Equal("1xx", driver.Row(2, 1, 3));
        Assert.Equal("4xx", driver.Row(8, 1, 3));
    });

    [Fact]
    public void SelectedTextFollowsASelectionCutByEviction() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 38, 8, new VtEmulatorOptions { ScrollbackLines = 1 });
        session.Start();
        var window = new TerminalWindow(session, "Shell") { Centered = false, X = 0, Y = 0, Width = 40, Height = 10 };
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        string text = string.Join("\r\n", Enumerable.Range(0, 8).Select(i => $"L{i} " + new string('x', 27)));
        await ShowAsync(driver, session, child, text, "L7");
        driver.Drag(1, 2, 2, 9);
        Assert.StartsWith("L0 ", window.Terminal.SelectedText);

        window.Width = 22; // 16 rows, of which 9 stay
        driver.Pump();
        string x = new('x', 27);
        Assert.Equal($"{x[..10]}\nL4 {x}\nL5 {x}\nL6 {x}\nL7", window.Terminal.SelectedText);
    });

    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "\e[?1049h")]
    public void SelectedTextFollowsRowsCutNarrower(bool reflow, string prefix) => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow(reflow);
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, prefix + "0123456789012345678901234", "234");
        driver.Drag(1, 2, 25, 2);
        Assert.Equal(25, window.Terminal.SelectedText.Length);
        window.Width = 22;
        driver.Pump();
        Assert.Equal("01234567890123456789", window.Terminal.SelectedText);
    });

    [Fact]
    public void SelectionOnTheAlternateScreenSurvivesTheControlsResize() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, "\e[?1049hhello", "hello");
        driver.Drag(1, 2, 5, 2);
        window.Width = 42;
        driver.Pump();
        Assert.Equal("hello", window.Terminal.SelectedText);
        Assert.True(driver.Style(1, 2).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Fact]
    public void SelectionEndingInWrapPaddingGainsNoText() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, new string('a', 37) + "中b", "中b");
        driver.Drag(1, 2, 38, 2);
        Assert.Equal(new string('a', 37), window.Terminal.SelectedText);
        window.Width = 44;
        driver.Pump();
        Assert.Equal("中", driver.Row(2, 38, 2).Trim());
        Assert.True(driver.Style(37, 2).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.False(driver.Style(38, 2).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Fact]
    public void SelectionStartingAfterTheTextGainsNoText() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, new string('a', 20) + "\r\nworld", "world");
        driver.Drag(30, 2, 5, 3);
        Assert.Equal("\nworld", window.Terminal.SelectedText);
        window.Width = 22; // the text now ends exactly at the border
        driver.Pump();
        Assert.False(driver.Style(20, 2).Flags.HasFlag(CellStyleFlags.Inverse));
        Assert.True(driver.Style(1, 3).Flags.HasFlag(CellStyleFlags.Inverse));
    });

    [Fact]
    public void SelectionAcrossAWideCharacterWrapHasNoPaddingSpace() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = CreateNarrow();
        using var _ = child;
        using var __ = session;
        await ShowAsync(driver, session, child, new string('a', 37) + "中b", "中b");
        driver.Drag(37, 2, 3, 3);
        Assert.Equal("a中b", window.Terminal.SelectedText);
    });

    [Fact]
    public void SelectionDragReleasedOverTheCloseBoxDoesNotCloseTheWindow() => UiThread.Run(async () =>
    {
        var (driver, window, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "hello world", "world");
        string? selected = null;
        window.Terminal.TextSelected += (_, t) => selected = t;
        driver.Drag(7, 2, 3, 0);
        Assert.Contains(window, driver.Application.Windows);
        Assert.NotNull(selected);
    });

    [Fact]
    public void MouseReleaseWithShiftIsStillForwarded() => UiThread.Run(async () =>
    {
        var (driver, _, session, child) = Create();
        using var _ = child;
        await ShowAsync(driver, session, child, "\e[?1000h\e[?1006hready", "ready");
        driver.Mouse(MouseEventKind.Down, 3, 2);
        driver.Host.EnqueueMouse(MouseEventKind.Up, 3, 2, modifiers: KeyModifiers.Shift);
        driver.Pump();
        string received = await child.WaitForInputAsync("m");
        Assert.EndsWith(";3;1m", received);
    });

    [Fact]
    public async Task ThrowingUpdatedHandlerFaultsCompletion()
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 10, 2);
        session.Updated += (_, _) => throw new InvalidOperationException("boom");
        session.Start();
        child.Write("x");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void AttachingAFaultedSessionReportsFailure() => UiThread.Run(async () =>
    {
        using var child = new FakeChild();
        using var session = new TerminalSession(child.Connection, 38, 8);
        EventHandler boom = (_, _) => throw new InvalidOperationException("boom");
        session.Updated += boom;
        session.Start();
        child.Write("x");
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => session.Completion.WaitAsync(Timeout, TestContext.Current.CancellationToken));
        session.Updated -= boom;
        var window = new TerminalWindow(session, "Shell") { Centered = false, Width = 40, Height = 10 };
        int? code = null;
        window.Terminal.Exited += (_, c) => code = c;
        var app = new Application();
        app.Windows.Add(window);
        var driver = new UiDriver(app, 60, 20);
        await RenderedAsync(driver, _ => code is not null);
        Assert.Equal(-1, code);
    });

    private static (UiDriver Driver, Window Window, Terminal Terminal, FakeChild Child) CreatePlain()
    {
        var child = new FakeChild();
        var session = new TerminalSession(child.Connection, 38, 8);
        session.Start();
        var terminal = new Terminal { X = 0, Y = 0, Width = 38, Height = 8, Session = session };
        var window = new Window { Title = "Plain", X = 0, Y = 0, Width = 40, Height = 10 };
        window.Children.Add(terminal);
        var app = new Application();
        app.Windows.Add(window);
        return (new UiDriver(app, 60, 20), window, terminal, child);
    }

    [Fact]
    public void TerminalInAPlainWindowCapturesWindowShortcuts() => UiThread.Run(async () =>
    {
        var (driver, window, terminal, child) = CreatePlain();
        using var _ = child;
        using var __ = terminal.Session;
        driver.Press("Ctrl+W");
        driver.Key(Key.F6);
        driver.Key(Key.F5);
        driver.Key(Key.Tab);
        await child.WaitForInputAsync("\t");
        Assert.Equal(FakeChild.Escape("\x17\e[17~\e[15~\t"), FakeChild.Escape(child.Received));
        Assert.Contains(window, driver.Application.Windows);
        Assert.False(window.IsMaximized);
    });

    [Fact]
    public void HostFocusChangesReachTheFocusedTerminal() => UiThread.Run(async () =>
    {
        var (driver, _, terminal, child) = CreatePlain();
        using var _ = child;
        using var __ = terminal.Session;
        child.Write("\e[?1004hready");
        await terminal.Session!.WaitForTextAsync("ready", Timeout, TestContext.Current.CancellationToken);
        driver.Host.Enqueue(new FocusEvent(false));
        driver.Pump();
        driver.Host.Enqueue(new FocusEvent(true));
        driver.Pump();
        await child.WaitForInputAsync("\e[I");
        Assert.Equal(FakeChild.Escape("\e[O\e[I"), FakeChild.Escape(child.Received));
    });

    [Fact]
    public void KeyboardWindowMoveIsNotCapturedByTheChild()
    {
        var (driver, window, _, child) = Create();
        using var _ = child;
        int x = window.X;
        window.Application!.ExecuteCommand(Command.WindowMove);
        driver.Key(Key.Right);
        driver.Key(Key.Enter);
        Thread.Sleep(100);
        Assert.Equal(x + 1, window.X);
        Assert.False(window.IsInMovement);
        Assert.Equal(string.Empty, child.Received);
    }
}

