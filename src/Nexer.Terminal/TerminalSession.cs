using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Nexer.Terminal.Emulation;
using Nexer.Terminal.Pty;

namespace Nexer.Terminal;

/// <summary>
/// Connects a child application (<see cref="ITerminalConnection"/>) to a <see cref="VtEmulator"/>: pumps output
/// into the emulator on a background reader, queues input and query replies on a background writer, and reports
/// changes. Usable headlessly (automation, tests) or displayed by the <see cref="Terminal"/> widget.
/// </summary>
/// <remarks>
/// Events are raised on background threads. Read emulator state only while holding <see cref="SyncRoot"/>.
/// </remarks>
public sealed class TerminalSession : IDisposable
{
    private static readonly TimeSpan SynchronizedOutputTimeout = TimeSpan.FromMilliseconds(150);
    private static readonly TimeSpan DrainIdleTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan DrainMaxTime = TimeSpan.FromSeconds(5);

    private readonly ITerminalConnection connection;
    private readonly Channel<byte[]> writes = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });
    private readonly CancellationTokenSource stopping = new();
    private readonly TaskCompletionSource<int> exited = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Timer syncTimer;
    private long syncStarted, lastRead;
    private bool feedClosed;
    private int started, disposed;

    public TerminalSession(ITerminalConnection connection, int columns = 80, int rows = 24, VtEmulatorOptions? options = null)
    {
        this.connection = connection ?? throw new ArgumentNullException(nameof(connection));
        Emulator = new VtEmulator(columns, rows, options)
        {
            Respond = Send,
            MatchConPtyLayout = connection is PtyConnection && OperatingSystem.IsWindows(),
        };
        syncTimer = new Timer(OnSyncTimeout);
        Emulator.TitleChanged += (_, _) => TitleChanged?.Invoke(this, EventArgs.Empty);
        Emulator.Bell += (_, _) => Bell?.Invoke(this, EventArgs.Empty);
        Emulator.ClipboardWrite += (_, text) => ClipboardWrite?.Invoke(this, text);
    }

    /// <summary>Starts <paramref name="info"/> on a new pseudo-terminal and begins pumping.</summary>
    public static async Task<TerminalSession> StartAsync(PtyStartInfo info, VtEmulatorOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var connection = await PtyConnection.StartAsync(info, cancellationToken).ConfigureAwait(false);
        TerminalSession session;
        try
        {
            session = new TerminalSession(connection, info.Columns, info.Rows, options);
        }
        catch
        {
            connection.Dispose();
            throw;
        }

        session.Start();
        return session;
    }

    public VtEmulator Emulator { get; }

    public ITerminalConnection Connection => connection;

    /// <summary>Lock guarding <see cref="Emulator"/>; hold it while reading the screen.</summary>
    public object SyncRoot { get; } = new();

    public bool IsRunning => Volatile.Read(ref started) != 0 && !exited.Task.IsCompleted;

    public bool HasExited => exited.Task.IsCompleted;

    /// <summary>Exit code once <see cref="HasExited"/>; otherwise null.</summary>
    public int? ExitCode => exited.Task.IsCompletedSuccessfully ? exited.Task.Result : null;

    /// <summary>Completes with the exit code when the child exits and its output has been drained.</summary>
    public Task<int> Completion => exited.Task;

    /// <summary>
    /// True when the child exited while still producing output and draining was cut short after a few seconds, so
    /// trailing output may be missing from the screen.
    /// </summary>
    public bool OutputTruncated { get; private set; }

    public string Title
    {
        get { lock (SyncRoot) return Emulator.Title; }
    }

    /// <summary>Raised (on a background thread) after output changed the screen. May be raised in bursts.</summary>
    public event EventHandler? Updated;

    public event EventHandler? TitleChanged;
    public event EventHandler? Bell;
    public event EventHandler<string>? ClipboardWrite;

    /// <summary>Raised once when the child has exited; the argument is its exit code.</summary>
    public event EventHandler<int>? Exited;

    public void Start()
    {
        if (Interlocked.Exchange(ref started, 1) != 0) return;
        _ = Task.Run(WriteLoopAsync);
        _ = Task.Run(RunAsync);
    }

    /// <summary>Queues bytes for the child's input.</summary>
    public void Send(byte[] bytes)
    {
        if (bytes.Length == 0 || HasExited) return;
        writes.Writer.TryWrite(bytes);
    }

    public void Send(string text) => Send(Encoding.UTF8.GetBytes(text));

    public void Resize(int columns, int rows) => Resize(columns, rows, null, null);

    /// <summary>
    /// Resizes; <paramref name="capture"/> and <paramref name="restore"/> run under <see cref="SyncRoot"/> around the
    /// change so that a view can keep positions in the primary buffer on their text.
    /// </summary>
    internal void Resize(int columns, int rows, Func<BufferPosition[]>? capture, Action<BufferPosition[]>? restore)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        lock (SyncRoot)
        {
            if (Emulator.Columns == columns && Emulator.Rows == rows) return;
            var positions = capture?.Invoke() ?? [];
            Emulator.Resize(columns, rows, positions);
            restore?.Invoke(positions);
        }

        connection.Resize(columns, rows);
        Updated?.Invoke(this, EventArgs.Empty);
    }

    public void Kill() => connection.Kill();

    /// <summary>The visible screen text (see <see cref="VtEmulator.GetText"/>).</summary>
    public string GetText()
    {
        lock (SyncRoot) return Emulator.GetText();
    }

    /// <summary>Waits until the visible screen contains <paramref name="text"/>.</summary>
    public async Task WaitForTextAsync(string text, TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        using var timeoutSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        // Not disposed: a concurrent event may still release it after we unsubscribe.
        var signal = new SemaphoreSlim(0);
        void OnUpdated(object? sender, EventArgs e) => signal.Release();
        void OnExited(object? sender, int code) => signal.Release();
        Updated += OnUpdated;
        Exited += OnExited;
        try
        {
            while (!GetText().Contains(text, StringComparison.Ordinal))
            {
                if (HasExited && !GetText().Contains(text, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Terminal exited before showing '{text}'. Screen:\n{GetText()}");
                }

                try
                {
                    await signal.WaitAsync(timeoutSource.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    throw new TimeoutException($"Timed out waiting for '{text}'. Screen:\n{GetText()}");
                }
            }
        }
        finally
        {
            Updated -= OnUpdated;
            Exited -= OnExited;
        }
    }

    private async Task RunAsync()
    {
        try
        {
            await RunCoreAsync().ConfigureAwait(false);
        }
        catch (Exception e)
        {
            // A failed reader (e.g. a throwing Updated subscriber) or a faulted exit task must still settle
            // Completion and stop the I/O loops instead of leaving the session pending forever.
            lock (SyncRoot) feedClosed = true;
            stopping.Cancel();
            syncTimer.Dispose();
            writes.Writer.TryComplete();
            connection.Dispose();
            if (exited.TrySetException(e)) Exited?.Invoke(this, -1);
        }
    }

    private async Task RunCoreAsync()
    {
        var reader = ReadLoopAsync();
        var finished = await Task.WhenAny(reader, connection.Exited).ConfigureAwait(false);
        if (finished == reader)
        {
            await reader.ConfigureAwait(false);
            // Output closed first. EOF does not mean the child exited (it may have redirected its descriptors), so
            // wait for the real exit; a stream connection has no process and completes when its output ends.
            if (connection is StreamConnection stream) stream.Complete();
        }
        else
        {
            // Process exited first: drain output until it ends or goes quiet (ConPTY may keep the pipe open).
            long exitObserved = Stopwatch.GetTimestamp();
            while (!reader.IsCompleted)
            {
                long idleSince = Math.Max(Interlocked.Read(ref lastRead), exitObserved);
                if (Stopwatch.GetElapsedTime(idleSince) >= DrainIdleTimeout) break;
                if (Stopwatch.GetElapsedTime(exitObserved) >= DrainMaxTime)
                {
                    OutputTruncated = true;
                    break;
                }

                await Task.WhenAny(reader, Task.Delay(50)).ConfigureAwait(false);
            }

            if (!reader.IsCompleted)
            {
                // The output is still open (ConPTY, or a background job holding the PTY). The process is gone, so
                // close the connection to end the read rather than leave the reader running after completion.
                stopping.Cancel();
                connection.Dispose();
                await Task.WhenAny(reader, Task.Delay(DrainIdleTimeout)).ConfigureAwait(false);
            }

            if (reader.IsFaulted) await reader.ConfigureAwait(false);
        }

        int code = await connection.Exited.ConfigureAwait(false);
        lock (SyncRoot)
        {
            // Stop a reader still blocked in a read from feeding the emulator after completion.
            feedClosed = true;
            Emulator.Complete();
        }

        stopping.Cancel();
        syncTimer.Dispose();
        writes.Writer.TryComplete();
        exited.TrySetResult(code);
        Updated?.Invoke(this, EventArgs.Empty);
        Exited?.Invoke(this, code);
    }

    private async Task ReadLoopAsync()
    {
        var buffer = new byte[16 * 1024];
        var stream = connection.Output;
        while (!stopping.IsCancellationRequested)
        {
            int read;
            try
            {
                read = await stream.ReadAsync(buffer, stopping.Token).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
            {
                break;
            }

            if (read <= 0) break;
            Interlocked.Exchange(ref lastRead, Stopwatch.GetTimestamp());
            bool notify;
            lock (SyncRoot)
            {
                if (feedClosed) break;
                Emulator.Feed(buffer.AsSpan(0, read));
                notify = ShouldNotify();
            }

            if (notify) Updated?.Invoke(this, EventArgs.Empty);
        }
    }

    // Holds back repaints while the application is inside a synchronized update (mode 2026), with a timeout that
    // fires even if no further output arrives. Called under SyncRoot.
    private bool ShouldNotify()
    {
        if (!Emulator.SynchronizedOutput)
        {
            if (syncStarted != 0) syncTimer.Change(Timeout.Infinite, Timeout.Infinite);
            syncStarted = 0;
            return true;
        }

        long now = Stopwatch.GetTimestamp();
        if (syncStarted == 0)
        {
            syncStarted = now;
            syncTimer.Change(SynchronizedOutputTimeout, Timeout.InfiniteTimeSpan);
        }

        return Stopwatch.GetElapsedTime(syncStarted, now) > SynchronizedOutputTimeout;
    }

    private void OnSyncTimeout(object? state)
    {
        lock (SyncRoot)
        {
            if (feedClosed || syncStarted == 0 || !Emulator.SynchronizedOutput) return;
        }

        Updated?.Invoke(this, EventArgs.Empty);
    }

    private async Task WriteLoopAsync()
    {
        var stream = connection.Input;
        var reader = writes.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stopping.Token).ConfigureAwait(false))
            {
                while (reader.TryRead(out var bytes)) await stream.WriteAsync(bytes, stopping.Token).ConfigureAwait(false);
                await stream.FlushAsync(stopping.Token).ConfigureAwait(false);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
        }
        finally
        {
            // Nothing consumes the queue once the writer stops (e.g. the child closed its input), so stop accepting
            // input and release anything already queued.
            writes.Writer.TryComplete();
            while (reader.TryRead(out _)) { }
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        stopping.Cancel();
        lock (SyncRoot) feedClosed = true;
        syncTimer.Dispose();
        writes.Writer.TryComplete();
        connection.Dispose();
        exited.TrySetResult(connection.Exited.IsCompletedSuccessfully ? connection.Exited.Result : -1);
    }
}
