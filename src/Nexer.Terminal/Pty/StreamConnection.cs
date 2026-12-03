namespace Nexer.Terminal.Pty;

/// <summary>
/// A connection over an arbitrary pair of streams (tests, sockets, pipes). <see cref="Exited"/> completes with
/// exit code 0 when <see cref="Complete"/> is called or the output stream reaches end-of-file (observed by the
/// session), or when the connection is disposed.
/// </summary>
public sealed class StreamConnection : ITerminalConnection
{
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public StreamConnection(Stream output, Stream input)
    {
        Output = output ?? throw new ArgumentNullException(nameof(output));
        Input = input ?? throw new ArgumentNullException(nameof(input));
    }

    public Stream Output { get; }
    public Stream Input { get; }
    public Task<int> Exited => exited.Task;

    /// <summary>Last size requested through <see cref="Resize"/>.</summary>
    public (int Columns, int Rows) Size { get; private set; }

    public event EventHandler? Resized;

    public void Resize(int columns, int rows)
    {
        Size = (columns, rows);
        Resized?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Marks the remote side as finished with the given exit code.</summary>
    public void Complete(int exitCode = 0) => exited.TrySetResult(exitCode);

    public void Kill() => Complete(-1);

    public void Dispose()
    {
        Complete();
        Output.Dispose();
        Input.Dispose();
    }
}
