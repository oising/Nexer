using System.Management.Automation.Runspaces;

namespace Nexer.PowerShell.Tests;

public class ShowNexerJobCommandTests
{
    // Showing any job here fails, as the test process has no terminal.
    [Theory]
    [InlineData("Show-NexerJob -Job @()")]
    [InlineData("Show-NexerJob @()")]
    [InlineData("@() | Show-NexerJob")]
    public void AnEmptySelectionIsNotARequestForEveryJob(string script)
    {
        var state = InitialSessionState.CreateDefault2();
        state.Commands.Add(new SessionStateCmdletEntry("Show-NexerJob", typeof(ShowNexerJobCommand), null));
        using var shell = System.Management.Automation.PowerShell.Create(state);
        Assert.Empty(shell.AddScript(script).Invoke());
        Assert.Empty(shell.Streams.Error);
    }
}
