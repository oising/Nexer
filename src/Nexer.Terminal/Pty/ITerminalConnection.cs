namespace Nexer.Terminal.Pty;

/// <summary>
/// A bidirectional byte channel to a terminal application: the child's output is read from <see cref="Output"/>,
/// keystrokes are written to <see cref="Input"/>. Implemented over a PTY (<see cref="PtyConnection"/>) or a plain
/// stream pair (<see cref="StreamConnection"/>).
/// </summary>
public interface ITerminalConnection : IDisposable
{
    /// <summary>Bytes produced by the child (its stdout/stderr as seen through the terminal).</summary>
    Stream Output { get; }

    /// <summary>Bytes delivered to the child's stdin.</summary>
    Stream Input { get; }

    /// <summary>Informs the child of a new terminal size. No-op for connections without a PTY.</summary>
    void Resize(int columns, int rows);

    /// <summary>Completes when the child exits; the result is its exit code.</summary>
    Task<int> Exited { get; }

    /// <summary>Terminates the child process, if any.</summary>
    void Kill();
}
