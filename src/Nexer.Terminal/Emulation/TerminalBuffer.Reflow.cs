using System.Runtime.InteropServices;
using Nexer.Core;

namespace Nexer.Terminal.Emulation;

/// <summary>
/// A cell position in the combined view (see <see cref="TerminalBuffer.GetCombined"/>). A column equal to the width
/// means "just past the end of a full row", where a cursor with a pending wrap logically is.
/// </summary>
internal record struct BufferPosition(int Line, int Column);

public sealed partial class TerminalBuffer
{
    /// <summary>Incremented by every resize, which can cut text or move it to other combined-view positions.</summary>
    internal long ResizeGeneration { get; private set; }

    /// <summary>
    /// Re-wraps soft-wrapped lines of the scrollback and the screen to a new width, and moves
    /// <paramref name="positions"/> along with their text. Entry 0 is the cursor. A position after the text may end
    /// up just past a full row, and one may land in the scrollback, or become negative when its line is evicted from
    /// there.
    /// </summary>
    /// <param name="matchConPty">
    /// Lay the screen out as ConPTY lays out its own copy, which has no scrollback: the screen is wrapped on its own
    /// and scrollback is never pulled back in. ConPTY does not repaint after a resize but keeps addressing rows
    /// absolutely, so a different layout would put later output on the wrong rows.
    /// </param>
    internal void Reflow(int columns, int rows, bool matchConPty, Span<BufferPosition> positions)
    {
        int history0 = historyCount, total = historyCount + Rows;
        int last = Math.Clamp(positions[0].Line, 0, total - 1);
        for (int i = total - 1; i > last; i--)
        {
            if (!IsUnused(GetCombined(i))) last = i;
        }

        bool screenFull = last == total - 1;
        var output = new List<TerminalLine>(last + 1);
        var moved = new BufferPosition[positions.Length];
        for (int i = 0; i < moved.Length; i++)
        {
            // Positions below the content keep their distance from it; the rest are set by ReflowLine.
            moved[i] = new BufferPosition(positions[i].Line - last - 1, Math.Min(positions[i].Column, columns - 1));
        }

        var scratch = new List<TerminalCell>();
        int oldTop = 0;
        for (int first = 0; first <= last;)
        {
            int end = first;
            while (end < last && GetCombined(end).Wrapped && !(matchConPty && end == history0 - 1)) end++;
            bool continues = matchConPty && end == history0 - 1 && GetCombined(end).Wrapped;
            int start = output.Count;
            int topOffset = ReflowLine(first, end, continues, columns, history0, positions, moved, scratch, output);
            if (first <= history0 && history0 <= end) oldTop = start + topOffset;
            first = end + 1;
        }

        for (int i = 0; i < moved.Length; i++)
        {
            if (positions[i].Line > last) moved[i].Line += output.Count;
        }

        // A full screen stays full (scrollback comes back when lines get shorter). Otherwise the text at the top stays
        // there, so a cleared screen is not refilled with history.
        int overflow = Math.Max(0, output.Count - rows);
        int top;
        if (matchConPty)
        {
            top = Math.Min(Math.Max(oldTop, overflow), moved[0].Line);
        }
        else
        {
            top = Math.Max(0, output.Count - Rows);
            if (!screenFull) top = Math.Max(oldTop, top);
            // As when only the height changes: a taller screen pulls lines back in.
            top = Math.Max(overflow, top - Math.Max(0, rows - Rows));
            // With text below it that does not fit, the cursor's row goes to the scrollback rather than losing that
            // text. Without scrollback something is lost either way, so the cursor's row stays.
            if (history.Length == 0) top = Math.Min(top, moved[0].Line);
        }

        var screen = new TerminalLine[rows];
        for (int row = 0; row < rows; row++)
        {
            screen[row] = top + row < output.Count ? output[top + row] : new TerminalLine(columns);
            screen[row].Fit(columns);
        }

        Array.Clear(history);
        historyStart = 0;
        historyCount = Math.Min(top, history.Length);
        int evicted = top - historyCount;
        for (int i = 0; i < historyCount; i++) history[i] = output[evicted + i];
        DiscardedLines += evicted;
        lines = screen;
        Columns = columns;
        Rows = rows;
        ResizeGeneration++;
        for (int i = 0; i < positions.Length; i++) positions[i] = moved[i] with { Line = moved[i].Line - evicted };
    }

    // Re-wraps rows first..end, one logical line, and appends the result to `output`. Returns how many rows down the
    // text of the old top screen row (`oldTop`) now is, when it is part of this line.
    private int ReflowLine(int first, int end, bool continues, int columns, int oldTop,
        ReadOnlySpan<BufferPosition> positions, Span<BufferPosition> moved, List<TerminalCell> scratch,
        List<TerminalLine> output)
    {
        var final = GetCombined(end);
        var tail = final.TailStyle;
        int finalLength = continues ? final.ContentLength : final.TrimmedLength;
        if (positions[0].Line == end) finalLength = Math.Max(finalLength, Math.Min(positions[0].Column, final.Length));

        int origin = output.Count;
        bool cursorAfterText = MatchConPtyLayout && positions[0].Line == end && positions[0].Column >= finalLength;
        if (first == end && finalLength <= columns && !continues && !(cursorAfterText && finalLength == columns) &&
            (final.Clipped.IsEmpty || columns == 1))
        {
            final.Wrapped = false;
            if (!TerminalLine.LooksDefault(tail)) final.Fit(columns);
            output.Add(final);
            for (int i = 0; i < positions.Length; i++)
            {
                if (positions[i].Line == end)
                    moved[i] = new BufferPosition(origin, Math.Min(positions[i].Column, columns));
            }

            return 0;
        }

        // Where each old row starts within the joined text.
        scratch.Clear();
        Span<int> offsets = positions.Length <= 16 ? stackalloc int[positions.Length] : new int[positions.Length];
        offsets.Fill(-1);
        int topOffset = 0;
        for (int index = first; index <= end; index++)
        {
            var line = GetCombined(index);
            var text = line.Clipped.IsEmpty ? line.Cells[..(index == end ? finalLength : line.ContentLength)] : line.Clipped;
            if (index == oldTop) topOffset = scratch.Count;
            for (int i = 0; i < positions.Length; i++)
            {
                if (positions[i].Line == index) offsets[i] = scratch.Count + (positions[i].Column >= line.Length ? text.Length : Math.Clamp(positions[i].Column, 0, text.Length));
            }

            scratch.AddRange(text);
        }

        var cells = CollectionsMarshal.AsSpan(scratch);
        int start = 0, topRow = 0;
        bool more;
        do
        {
            TerminalLine row;
            int next = Math.Min(start + columns, cells.Length), used;
            if (columns == 1 && start < cells.Length && cells[start].IsWide)
            {
                // A wide character cannot fit at all: shown as a blank, as when printing, until there is room again.
                next = Math.Min(start + 2, cells.Length);
                row = TerminalLine.Clip(cells[start..next]);
                used = 1;
            }
            else
            {
                if (next < cells.Length && next > start + 1 && cells[next].IsContinuation && cells[next - 1].IsWide) next--;
                used = next - start;
                row = new TerminalLine(columns, tail);
                row.CopyCells(cells[start..next]);
            }

            bool lastRow = next >= cells.Length;
            // ConPTY moves a cursor that ends up after a full row to a new one.
            more = !lastRow || (cursorAfterText && used == columns);
            if (more || continues) row.MarkWrapped(columns - used);
            for (int i = 0; i < offsets.Length; i++)
            {
                if (offsets[i] >= start && (offsets[i] < next || !more))
                    moved[i] = new BufferPosition(output.Count, Math.Min(offsets[i] - start, columns));
            }

            if (topOffset >= start) topRow = output.Count - origin;
            output.Add(row);
            start = next;
        }
        while (more);

        return topRow;
    }

    private static bool IsUnused(TerminalLine line) => line.TrimmedLength == 0 && TerminalLine.LooksDefault(line.Cells[^1].Style);
}
