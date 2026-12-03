using Nexer.Terminal;

namespace Nexer.Demo;

/// <summary>
/// An embedded shell (Nexer.Terminal): <c>%COMSPEC%</c> on Windows, <c>$SHELL</c> elsewhere, on a pseudo-terminal.
/// Every key goes to the shell while it runs; Shift+F10 opens the menu bar.
/// </summary>
public partial class DemoTerminalWindow : TerminalWindow
{
    public DemoTerminalWindow() : this(startShell: true)
    {
    }

    /// <param name="startShell">False builds the window without starting a process (smoke test, screenshots).</param>
    public DemoTerminalWindow(bool startShell)
    {
        InitializeComponent();
        if (startShell) Terminal.Command = DefaultShell;
    }

    /// <summary>The user's shell.</summary>
    public static string DefaultShell => OperatingSystem.IsWindows()
        ? Environment.GetEnvironmentVariable("COMSPEC") ?? "cmd.exe"
        : Environment.GetEnvironmentVariable("SHELL") ?? "/bin/sh";
}
