using System.Runtime.ExceptionServices;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Nexer.Hosting;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting;

/// <summary>Runs the registered <see cref="Application"/> on a terminal for the lifetime of the host.</summary>
internal sealed partial class NexerHostedService(
    IServiceProvider services,
    IOptions<NexerHostOptions> options,
    IHostApplicationLifetime lifetime,
    ILogger<NexerHostedService> logger) : IHostedService, IDisposable
{
    private readonly CancellationTokenSource stopping = new();
    private Task run = Task.CompletedTask;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        var o = options.Value;
        var app = services.GetRequiredService<Application>();
        foreach (var type in o.StartupWindows)
        {
            if (!typeof(Window).IsAssignableFrom(type))
            {
                throw new InvalidOperationException($"Startup window type '{type}' does not derive from {typeof(Window)}.");
            }

            app.Windows.Add((Window)services.GetRequiredService(type));
        }

        // Start the terminal last so a failure above never leaves the console in raw mode.
        var terminal = o.TerminalHostFactory != null
            ? await o.TerminalHostFactory(services, cancellationToken).ConfigureAwait(false)
            : await ConsoleTerminalHost.StartAsync(o.Terminal, cancellationToken).ConfigureAwait(false);
        run = RunAsync(app, terminal, o.StopHostOnExit);
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        await stopping.CancelAsync().ConfigureAwait(false);
        await run.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    public void Dispose() => stopping.Dispose();

    private async Task RunAsync(Application app, ITerminalHost terminal, bool stopHostOnExit)
    {
        Exception? error = null;
        try
        {
            await app.RunAsync(terminal, stopping.Token).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            error = ex;
        }

        // Restore the terminal before anything is logged or the host shuts down.
        await terminal.DisposeAsync().ConfigureAwait(false);
        if (error != null) LogFaulted(error);
        if (error != null || stopHostOnExit) lifetime.StopApplication();
        if (error != null) ExceptionDispatchInfo.Throw(error);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The Nexer application failed.")]
    private partial void LogFaulted(Exception exception);
}
