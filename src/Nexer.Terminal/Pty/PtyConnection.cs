using Porta.Pty;

namespace Nexer.Terminal.Pty;

/// <summary>Options for starting a child process on a pseudo-terminal.</summary>
public sealed record PtyStartInfo
{
    /// <summary>Executable name or path (resolved through PATH by the platform).</summary>
    public required string Command { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    public string? WorkingDirectory { get; init; }

    /// <summary>Extra environment variables. TERM and COLORTERM are added unless specified here.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public int Columns { get; init; } = 80;
    public int Rows { get; init; } = 24;
}

/// <summary>A child process attached to a real pseudo-terminal (ConPTY on Windows, forkpty on Unix).</summary>
public sealed class PtyConnection : ITerminalConnection
{
    private readonly IPtyConnection pty;
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int disposed;

    private PtyConnection(IPtyConnection pty)
    {
        this.pty = pty;
        pty.ProcessExited += (_, e) => exited.TrySetResult(e.ExitCode);
        // A short-lived child can exit (and raise ProcessExited) before the handler above is attached.
        if (pty.HasExited) exited.TrySetResult(pty.ExitCode);
    }

    public Stream Output => pty.ReaderStream;
    public Stream Input => pty.WriterStream;
    public Task<int> Exited => exited.Task;
    public int ProcessId => pty.Pid;

    public static async Task<PtyConnection> StartAsync(PtyStartInfo info, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(info);
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["TERM"] = "xterm-256color",
            ["COLORTERM"] = "truecolor",
        };
        if (info.Environment is not null)
        {
            foreach (var (key, value) in info.Environment) environment[key] = value;
        }

        var options = new PtyOptions
        {
            Name = "Nexer.Terminal",
            Cols = Math.Max(1, info.Columns),
            Rows = Math.Max(1, info.Rows),
            Cwd = info.WorkingDirectory ?? System.Environment.CurrentDirectory,
            App = info.Command,
            CommandLine = [.. info.Arguments],
            Environment = environment,
        };

        var pty = await PtyProvider.SpawnAsync(options, cancellationToken).ConfigureAwait(false);
        return new PtyConnection(pty);
    }

    public void Resize(int columns, int rows)
    {
        if (Volatile.Read(ref disposed) != 0 || exited.Task.IsCompleted) return;
        try { pty.Resize(Math.Max(1, columns), Math.Max(1, rows)); }
        catch (Exception e) when (e is InvalidOperationException or IOException or ObjectDisposedException) { }
    }

    public void Kill()
    {
        if (exited.Task.IsCompleted) return;
        try { pty.Kill(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or ObjectDisposedException) { }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        Kill();
        pty.Dispose();
        exited.TrySetResult(-1);
    }
}
