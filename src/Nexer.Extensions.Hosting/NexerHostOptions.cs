using Nexer.Hosting;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting;

/// <summary>Configuration for a Nexer application running on the generic host (see <see cref="NexerServiceCollectionExtensions"/>).</summary>
public sealed class NexerHostOptions
{
    /// <summary>Options for the default <see cref="ConsoleTerminalHost"/>; ignored when <see cref="TerminalHostFactory"/> is set.</summary>
    public ConsoleTerminalHostOptions Terminal { get; set; } = new();

    /// <summary>
    /// Creates the terminal the application runs on. Default: <see cref="ConsoleTerminalHost.StartAsync"/> with
    /// <see cref="Terminal"/>. Set it to run on another host, e.g. a <c>HeadlessHost</c> in tests. The returned host is
    /// disposed when the application exits.
    /// </summary>
    public Func<IServiceProvider, CancellationToken, Task<ITerminalHost>>? TerminalHostFactory { get; set; }

    /// <summary>Stop the generic host when the application exits (Exit command, <see cref="Application.Exit"/>, end of input). Default true.</summary>
    public bool StopHostOnExit { get; set; } = true;

    /// <summary>
    /// <see cref="Window"/> types resolved from the service provider and added to <see cref="Application.Windows"/>, in
    /// order, before the application starts. Each must be registered (see <see cref="NexerBuilder.AddStartupWindow{TWindow}"/>).
    /// </summary>
    public IList<Type> StartupWindows { get; } = [];
}
