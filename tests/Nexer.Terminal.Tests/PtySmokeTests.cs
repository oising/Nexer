using Nexer.Terminal.Pty;

namespace Nexer.Terminal.Tests;

/// <summary>Runs a real child on a pseudo-terminal (ConPTY on Windows, forkpty elsewhere).</summary>
public class PtySmokeTests
{
    [Fact]
    public async Task EchoesThroughRealPty()
    {
        var info = OperatingSystem.IsWindows()
            ? new PtyStartInfo { Command = "cmd.exe", Arguments = ["/c", "echo hello-pty && exit 3"], Columns = 60, Rows = 10 }
            : new PtyStartInfo { Command = "/bin/sh", Arguments = ["-c", "printf hello-pty; exit 3"], Columns = 60, Rows = 10 };

        TerminalSession session;
        try
        {
            session = await TerminalSession.StartAsync(info, cancellationToken: TestContext.Current.CancellationToken);
        }
        catch (Exception e) when (e is PlatformNotSupportedException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Only hosts without PTY support (no ConPTY / native library) skip; other startup errors are failures.
            Assert.Skip($"PTY unavailable: {e.Message}");
            return;
        }

        using (session)
        {
            int code = await session.Completion.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.Contains("hello-pty", session.GetText());
            Assert.Equal(3, code);
            Assert.False(session.IsRunning);
        }
    }
}
