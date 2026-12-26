using System.Collections.Concurrent;
using System.Text;
using Nexer.Core;
using Nexer.Input;
using Nexer.Terminal.Emulation;
using Nexer.Ui;

namespace Nexer.PowerShell;

/// <summary>
/// Shows the formatted records of a <see cref="JobLog"/>, following new output unless scrolled back. The text is
/// kept in a terminal emulator, which takes care of colours, wrapping and wide characters.
/// </summary>
internal sealed class JobOutputView : Widget
{
    private const int MaxLines = 10_000;

    // Formatting is the slow part, so a busy job's older records are skipped when a view (re)starts.
    private const int MaxRestartEntries = 5_000;
    private const int WheelLines = 3;

    private static readonly JobStream[] AllStreams = Enum.GetValues<JobStream>();

    private readonly HashSet<JobStream> visible = [.. AllStreams];
    private JobLog? log;
    private JobFormatter? formatter;
    private ConcurrentQueue<string> formatted = new();
    private VtEmulator? emulator;
    private int next;
    private bool flushed, restart;
    private int scrollOffset;

    public JobOutputView() => TabStop = true;

    public JobLog? Log
    {
        get => log;
        set
        {
            if (ReferenceEquals(log, value)) return;
            log = value;
            restart = true;
            Refresh();
        }
    }

    /// <summary>Lines scrolled back from the end (0 = following output).</summary>
    public int ScrollOffset
    {
        get => scrollOffset;
        private set
        {
            scrollOffset = Math.Clamp(value, 0, emulator?.Buffer.ScrollbackCount ?? 0);
            Invalidate();
        }
    }

    protected override bool FillsWindow => true;

    public bool IsStreamVisible(JobStream stream) => visible.Contains(stream);

    public void ToggleStream(JobStream stream)
    {
        if (!visible.Remove(stream)) visible.Add(stream);
        restart = true;
        Refresh();
    }

    /// <summary>Takes in new records and formatted text. Called periodically on the UI thread.</summary>
    public void Refresh()
    {
        if (Width <= 0 || Height <= 0) return;
        if (restart) Restart();
        if (log is null || formatter is null || emulator is null) return;

        for (; next < log.Entries.Count; next++)
        {
            if (!visible.Contains(log.Entries[next].Stream)) continue;
            formatter.Add(log.Entries[next]);
            flushed = false;
        }

        if (log.IsComplete && !flushed)
        {
            formatter.Flush();
            flushed = true;
        }

        if (formatted.IsEmpty) return;
        long before = emulator.Buffer.DiscardedLines + emulator.Buffer.ScrollbackCount;
        while (formatted.TryDequeue(out var text)) emulator.Feed(text);
        // Hold a scrolled-back view on the text it shows.
        long added = emulator.Buffer.DiscardedLines + emulator.Buffer.ScrollbackCount - before;
        ScrollOffset = scrollOffset == 0 ? 0 : (int)Math.Min(int.MaxValue, scrollOffset + added);
    }

    public void Stop()
    {
        formatter?.Dispose();
        formatter = null;
    }

    // Tables are laid out for a width and filters apply to whole records, so both start over from the log.
    private void Restart()
    {
        restart = false;
        Stop();
        // A new queue each time: the previous formatter may still be finishing a record.
        var output = formatted = new ConcurrentQueue<string>();
        emulator = new VtEmulator(Width, Height, new VtEmulatorOptions { ScrollbackLines = MaxLines });
        emulator.Feed("\e[20h\e[?25l"); // a line feed also returns the carriage
        scrollOffset = 0;
        flushed = false;
        next = 0;
        if (log is not null)
        {
            formatter = new JobFormatter(Width, output.Enqueue);
            next = Math.Max(0, log.Entries.Count - MaxRestartEntries);
            if (next > 0) emulator.Feed($"\e[2m({next} earlier records not shown; use Receive-Job -Keep)\e[0m\n");
        }

        Invalidate();
    }

    // Picked up by the next periodic refresh, so dragging a border does not reformat at every step.
    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        restart = true;
    }

    protected override void OnDetachedFromTree()
    {
        Stop();
        base.OnDetachedFromTree();
    }

    protected override void OnKeypress(KeyEvent key)
    {
        if (key.Modifiers == KeyModifiers.None)
        {
            switch (key.Key)
            {
                case Key.Up: ScrollOffset++; return;
                case Key.Down: ScrollOffset--; return;
                case Key.PageUp: ScrollOffset += Math.Max(1, Height - 1); return;
                case Key.PageDown: ScrollOffset -= Math.Max(1, Height - 1); return;
                case Key.Home: ScrollOffset = int.MaxValue; return;
                case Key.End: ScrollOffset = 0; return;
            }
        }

        base.OnKeypress(key);
    }

    protected override void OnMouseDown(UiMouseEvent mouse)
    {
        if (mouse.IsWheelUp) ScrollOffset += WheelLines;
        else if (mouse.IsWheelDown) ScrollOffset -= WheelLines;
        else base.OnMouseDown(mouse);
    }

    protected override void Draw(DrawContext context)
    {
        context.Clear(default);
        if (emulator is null) return;
        var buffer = emulator.Buffer;
        int history = emulator.IsAlternateScreen ? 0 : buffer.ScrollbackCount;
        int top = history - Math.Min(scrollOffset, history);
        Span<Rune> runes = stackalloc Rune[CellSurface.MaxClusterScalars + 1];
        for (int y = 0; y < Math.Min(Height, buffer.Rows); y++)
        {
            var line = buffer.GetCombined(top + y);
            for (int x = 0; x < Math.Min(Width, line.Length); x++)
            {
                ref readonly var cell = ref line.Cells[x];
                if (cell.IsContinuation) continue;
                int count = 0;
                foreach (var rune in cell.Text.EnumerateRunes())
                {
                    if (count == runes.Length) break;
                    runes[count++] = rune;
                }

                context.PutCluster(x, y, runes[..count], cell.IsWide && x + 1 < line.Length ? 2 : 1, cell.Style);
            }
        }
    }
}
