using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;
using Nexer.Terminal;
using Nexer.Terminal.Pty;

namespace Nexer.PowerShell.Tests;

/// <summary>Opens and closes the viewer in a real interactive pwsh, on a pseudo-terminal.</summary>
public class RealShellTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(20);

    [Fact]
    public async Task OpensFromAKeyAtThePromptAndHandsTheTerminalBack()
    {
        var cancellation = TestContext.Current.CancellationToken;
        SkipWithoutPowerShell();
        string manifest = Path.Combine(typeof(RealShellTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .Single(a => a.Key == "ModuleDirectory").Value!, "Nexer.PowerShell.psd1");
        Assert.True(File.Exists(manifest), manifest);

        using var session = await TerminalSession.StartAsync(new PtyStartInfo
        {
            Command = "pwsh",
            // Keeps the user's own command history out of the test, and the test out of their history. The prompts are
            // numbered (by history, where this command is 1) so the test can wait for each: what is typed before the
            // shell reads again can get lost.
            Arguments =
            [
                "-NoLogo", "-NoProfile", "-NoExit", "-Command",
                "Set-PSReadLineOption -HistorySaveStyle SaveNothing -PredictionSource None; function prompt { 'PS#' + (Get-History -Count 1).Id + '> ' }",
            ],
            Columns = 120,
            Rows = 30,
        }, cancellationToken: cancellation);
        await session.WaitForTextAsync("PS#1>", Timeout, cancellation);

        session.Send($"Import-Module '{Path.GetFullPath(manifest)}'; Set-NexerJobKeyHandler -Chord Ctrl+t; 'rea' + 'dy'\r");
        await session.WaitForTextAsync("PS#2>", Timeout, cancellation);
        Assert.Contains("ready", session.GetText());
        session.Send("$job = Start-ThreadJob -Name ticker { 1..600 | % { \"tick$_\"; Start-Sleep -Milliseconds 100 } }; 'star' + 'ted'\r");
        await session.WaitForTextAsync("PS#3>", Timeout, cancellation);
        Assert.Contains("started", session.GetText());

        // Twice, with a half-typed line that has to survive.
        session.Send("'kept' + ");
        await session.WaitForTextAsync("'kept' +", Timeout, cancellation);
        for (int round = 0; round < 2; round++)
        {
            // A single byte: on a busy machine Alt+J (ESC, j) can arrive as two separate keys.
            session.Send("\x14");
            await session.WaitForTextAsync("ticker - Running", Timeout, cancellation);
            await WaitUntilAsync(() => Regex.IsMatch(session.GetText(), @"tick\d"), session, cancellation);
            Assert.True(IsAlternateScreen(session));
            await Task.Delay(300, cancellation);
            session.Send("q");
            await WaitUntilAsync(() => !IsAlternateScreen(session), session, cancellation);
            await session.WaitForTextAsync("'kept' +", Timeout, cancellation);
        }

        session.Send("'line'\r");
        await session.WaitForTextAsync("PS#4>", Timeout, cancellation);
        Assert.Contains("keptline", session.GetText());
        // The job kept running and its output was not consumed.
        session.Send("@(Receive-Job $job)[0] + '-' + $job.State\r");
        await session.WaitForTextAsync("PS#5>", Timeout, cancellation);
        Assert.Contains("tick1-Running", session.GetText());
        session.Send("exit 7\r");
        Assert.Equal(7, await session.Completion.WaitAsync(Timeout, cancellation));
    }

    private static bool IsAlternateScreen(TerminalSession session)
    {
        lock (session.SyncRoot) return session.Emulator.IsAlternateScreen;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, TerminalSession session, CancellationToken cancellation)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < Timeout, $"Timed out. Screen:\n{session.GetText()}");
            await Task.Delay(20, cancellation);
        }
    }

    private static void SkipWithoutPowerShell()
    {
        string version;
        try
        {
            using var process = Process.Start(new ProcessStartInfo("pwsh", "-NoLogo -NoProfile -Command \"$v = $PSVersionTable.PSVersion; [string]$v.Major + '.' + $v.Minor\"")
            {
                RedirectStandardOutput = true,
            })!;
            version = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit();
        }
        catch (Win32Exception)
        {
            Assert.Skip("pwsh is not installed.");
            return;
        }

        if (!Version.TryParse(version, out var parsed) || parsed < new Version(7, 6)) Assert.Skip($"The module needs pwsh 7.6 or later (found '{version}').");
    }
}
