using System.IO.Pipes;
using System.Text;
using Nexer.Core;
using Nexer.Input;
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
        driver.Pump();
        Assert.Equal("Shell - vim [exited 3]", window.Title);
        Assert.False(window.Terminal.IsRunning);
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
}

