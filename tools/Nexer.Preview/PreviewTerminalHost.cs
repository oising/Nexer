using System.Text;
using System.Threading.Channels;
using Nexer.Core;
using Nexer.Hosting;
using Nexer.Input;
using Nexer.Rendering;

namespace Nexer.Preview;

internal sealed class PreviewTerminalHost : ITerminalHost
{
    private readonly object gate = new();
    private readonly Channel<InputEvent> input = Channel.CreateUnbounded<InputEvent>();
    private readonly Protocol protocol;
    private readonly VtRenderer renderer;
    private readonly StringBuilder pendingOutput = new();
    private readonly TaskCompletionSource firstFrame = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TerminalSize size;
    private bool active;
    private bool disposed;

    public PreviewTerminalHost(Protocol protocol, int columns, int rows)
    {
        this.protocol = protocol;
        size = new(columns, rows);
        renderer = new(columns, rows);
    }

    public Task FirstFrame => firstFrame.Task;
    public TerminalSize Size { get { lock (gate) return size; } }
    public ChannelReader<InputEvent> Input => input.Reader;
    public TimeProvider Time => TimeProvider.System;

    public void Present(IReadOnlyCellSurface surface, CursorState cursor)
    {
        lock (gate)
        {
            if (disposed) return;
            using var frame = renderer.Prepare(surface, new RenderCursor(cursor.Visible, cursor.Column, cursor.Row));
            if (!frame.IsEmpty)
            {
                var text = Encoding.UTF8.GetString(frame.Bytes.Span);
                if (active) protocol.Output(text);
                else pendingOutput.Append(text);
            }

            frame.Commit();
            firstFrame.TrySetResult();
        }
    }

    public void Activate()
    {
        lock (gate)
        {
            if (disposed) return;
            active = true;
            if (pendingOutput.Length > 0)
            {
                protocol.Output(pendingOutput.ToString());
                pendingOutput.Clear();
            }
        }
    }

    public void Deactivate()
    {
        lock (gate) active = false;
    }

    public void Post(InputEvent value) => input.Writer.TryWrite(value);

    public void Resize(int columns, int rows)
    {
        lock (gate)
        {
            if (disposed || size == new TerminalSize(columns, rows)) return;
            size = new(columns, rows);
            renderer.Resize(columns, rows);
            input.Writer.TryWrite(new ResizeEvent(columns, rows) { Timestamp = Time.GetTimestamp() });
        }
    }

    public ValueTask DisposeAsync()
    {
        lock (gate)
        {
            disposed = true;
            input.Writer.TryComplete();
        }

        return ValueTask.CompletedTask;
    }
}
