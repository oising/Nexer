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
    ILogger<NexerHostedService> logger) : IHostedService, IAsyncDisposable, IDisposable
{
    // Bounds how long disposal waits for a UI thread that ignores the exit request; the console host still restores the
    // terminal on process exit.
    private static readonly TimeSpan DisposeTimeout = TimeSpan.FromSeconds(5);

    private readonly CancellationTokenSource stopping = new();
    private Task run = Task.CompletedTask;
    private int disposed;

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

    /// <summary>
    /// Exits the application and restores the terminal even when <see cref="StopAsync"/> was never called, e.g. when
    /// another hosted service fails to start and the host is disposed without being stopped.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        await stopping.CancelAsync().ConfigureAwait(false);
        try
        {
            await run.WaitAsync(DisposeTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Failures were logged by RunAsync (or surfaced by StopAsync); a timeout leaves cleanup to process exit.
        }

        stopping.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();

    private async Task RunAsync(Application app, ITerminalHost terminal, bool stopHostOnExit)
    {
        List<Exception>? errors = null;
        try
        {
            using var registration = stopping.Token.Register(() => app.Post(app.Exit));
            await app.RunAsync(terminal).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }

        // Restore the terminal before anything is logged or the host shuts down.
        try
        {
            await terminal.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            (errors ??= []).Add(ex);
        }

        var error = errors switch
        {
            null => null,
            [var single] => single,
            _ => new AggregateException(errors),
        };
        if (error != null)
        {
            try
            {
                LogFaulted(error);
            }
            catch (Exception loggingError)
            {
                error = new AggregateException(error, loggingError);
            }
        }
        if (error != null || stopHostOnExit) lifetime.StopApplication();
        if (error != null) ExceptionDispatchInfo.Throw(error);
    }

    [LoggerMessage(Level = LogLevel.Critical, Message = "The Nexer application failed.")]
    private partial void LogFaulted(Exception exception);
}
