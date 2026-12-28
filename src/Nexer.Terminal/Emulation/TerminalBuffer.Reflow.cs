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
    /// <paramref name="positions"/> along with their text. Entry 0 is the cursor, and entry 1 the saved cursor. A position after the text may end
    /// up just past a full row, and one may land in the scrollback, or become negative when its line is evicted from
    /// there.
    /// </summary>
    /// <param name="matchConPty">
    /// Lay the screen out as ConPTY lays out its own copy, which has no scrollback: the screen is wrapped on its own
    /// and scrollback is never pulled back in. ConPTY does not repaint after a resize but keeps addressing rows
    /// absolutely, so a different layout would put later output on the wrong rows.
    /// </param>
    /// <remarks>
    /// Works in two passes, because narrowing can produce far more rows than the scrollback keeps: the first only counts
    /// rows and moves positions, the second builds the rows that stay.
    /// </remarks>
    internal void Reflow(int columns, int rows, bool matchConPty, Span<BufferPosition> positions)
    {
        int history0 = historyCount, total = historyCount + Rows;
        int last = Math.Clamp(positions[0].Line, 0, total - 1);
        for (int i = total - 1; i > last; i--)
        {
            if (!IsUnused(GetCombined(i))) last = i;
        }

        bool screenFull = last == total - 1;
        var logicalLines = new List<LogicalLine>(last + 1);
        var moved = new BufferPosition[positions.Length];
        for (int i = 0; i < moved.Length; i++)
        {
            // Positions below the content keep their distance from it; the rest are set by ReflowLine.
            moved[i] = new BufferPosition(positions[i].Line - last - 1, Math.Min(positions[i].Column, columns - 1));
        }

        int oldTop = 0, count = 0;
        for (int first = 0; first <= last;)
        {
            int end = first;
            while (end < last && GetCombined(end).Wrapped && !(matchConPty && end == history0 - 1)) end++;
            bool continues = matchConPty && end == history0 - 1 && GetCombined(end).Wrapped;
            var line = Measure(first, end, continues, count, columns, positions[0]);
            logicalLines.Add(line);
            int topRow = LayOut(line, columns, history0, positions, moved, ref count);
            if (first <= history0 && history0 <= end) oldTop = topRow;
            first = end + 1;
        }

        for (int i = 0; i < moved.Length; i++)
        {
            if (positions[i].Line > last) moved[i].Line += count;
        }

        // A full screen stays full (scrollback comes back when lines get shorter). Otherwise the text at the top stays
        // there, so a cleared screen is not refilled with history.
        int overflow = Math.Max(0, count - rows);
        int top;
        if (matchConPty)
        {
            top = Math.Min(Math.Max(oldTop, overflow), moved[0].Line);
        }
        else
        {
            top = Math.Max(0, count - Rows);
            if (!screenFull) top = Math.Max(oldTop, top);
            // As when only the height changes: a taller screen pulls lines back in.
            top = Math.Max(overflow, top - Math.Max(0, rows - Rows));
            // With text below it that does not fit, the cursor's row goes to the scrollback rather than losing that
            // text. Without scrollback something is lost either way, so the cursor's row stays.
            if (history.Length == 0) top = Math.Min(top, moved[0].Line);
        }

        int kept = Math.Min(top, history.Length);
        int evicted = top - kept;
        var output = new TerminalLine?[kept + rows];
        foreach (var line in logicalLines) Build(line, columns, evicted, output);

        Array.Clear(history);
        historyStart = 0;
        historyCount = kept;
        Array.Copy(output, history, kept);
        var screen = new TerminalLine[rows];
        for (int row = 0; row < rows; row++)
        {
            screen[row] = output[kept + row] ?? new TerminalLine(columns);
            screen[row].Fit(columns);
        }

        // The rest of the last row's line may have been cut.
        if (!matchConPty && top + rows < count) screen[^1].Wrapped = false;
        DiscardedLines += evicted;
        lines = screen;
        Columns = columns;
        Rows = rows;
        ResizeGeneration++;
        for (int i = 0; i < positions.Length; i++) positions[i] = moved[i] with { Line = moved[i].Line - evicted };
    }

    /// <summary>Rows First..End, which soft wraps join into one line, and the row its text will start on.</summary>
    /// <param name="FinalLength">Cells of the last row that count as text.</param>
    /// <param name="Continues">Stays wrapped at its end, although the text after it is laid out separately.</param>
    /// <param name="NewRowAfterFull">When the text ends in a full row, an empty one follows.</param>
    /// <param name="Reused">The line fits as it is.</param>
    private readonly record struct LogicalLine(int First, int End, int Start, int FinalLength, bool Continues,
        bool NewRowAfterFull, bool Reused);

    private LogicalLine Measure(int first, int end, bool continues, int start, int columns, BufferPosition cursor)
    {
        var final = GetCombined(end);
        int length = continues ? final.ContentLength : final.TrimmedLength;
        if (cursor.Line == end) length = Math.Max(length, Math.Min(cursor.Column, final.Length));
        // ConPTY moves a cursor that ends up after a full row to a new one.
        bool newRowAfterFull = MatchConPtyLayout && cursor.Line == end && cursor.Column >= length;
        bool reused = first == end && length <= columns && !continues && !(newRowAfterFull && length == columns) &&
            (final.Clipped.IsEmpty || columns == 1);
        return new LogicalLine(first, end, start, length, continues, newRowAfterFull, reused);
    }

    // Moves the positions in a line, and adds its rows to `count`. Returns the row that the text of the old top screen
    // row (`oldTop`) is on now, when it is part of this line.
    private int LayOut(in LogicalLine line, int columns, int oldTop, ReadOnlySpan<BufferPosition> positions,
        Span<BufferPosition> moved, ref int count)
    {
        if (line.Reused)
        {
            for (int i = 0; i < positions.Length; i++)
            {
                if (positions[i].Line == line.End)
                    moved[i] = new BufferPosition(count, ToColumn(i, positions[i].Column, columns));
            }

            return count++;
        }

        // Where the positions are within the joined text.
        Span<int> offsets = positions.Length <= 16 ? stackalloc int[positions.Length] : new int[positions.Length];
        offsets.Fill(-1);
        int topOffset = 0, length = 0;
        for (int index = line.First; index <= line.End; index++)
        {
            int text = TextOf(line, index).Length;
            bool clipped = !GetCombined(index).Clipped.IsEmpty;
            if (index == oldTop) topOffset = length;
            for (int i = 0; i < positions.Length; i++)
            {
                if (positions[i].Line != index) continue;
                if (i == SavedCursor && index == line.End && !clipped)
                {
                    offsets[i] = length + positions[i].Column;
                    continue;
                }

                offsets[i] = length + (positions[i].Column >= GetCombined(index).Length ? text : Math.Clamp(positions[i].Column, 0, text));
            }

            length += text;
        }

        int topRow = count;
        var rows = new RowSplitter(this, line, columns);
        while (rows.MoveNext())
        {
            for (int i = 0; i < offsets.Length; i++)
            {
                if (offsets[i] >= rows.Start && (offsets[i] < rows.Next || rows.IsLast))
                    moved[i] = new BufferPosition(count, ToColumn(i, offsets[i] - rows.Start, columns));
            }

            if (topOffset >= rows.Start) topRow = count;
            count++;
        }

        return topRow;
    }

    private const int SavedCursor = 1;

    // The saved cursor keeps its distance from the end of the text, but the blanks up to it are not text: it may be an
    // old one, far to the right. Then it goes to the last column, without a pending wrap.
    private static int ToColumn(int position, int column, int columns) =>
        position == SavedCursor && column > columns ? columns - 1 : Math.Min(column, columns);

    // Builds those rows of a line that fall within `output`, whose first element is row `from`.
    private void Build(in LogicalLine line, int columns, int from, Span<TerminalLine?> output)
    {
        int row = line.Start - from;
        if (row >= output.Length) return;
        var final = GetCombined(line.End);
        var tail = final.TailStyle;
        if (line.Reused)
        {
            if (row < 0) return;
            final.Wrapped = false;
            if (!TerminalLine.LooksDefault(tail)) final.Fit(columns);
            output[row] = final;
            return;
        }

        var rows = new RowSplitter(this, line, columns);
        for (; row < output.Length && rows.MoveNext(); row++)
        {
            if (row >= 0) output[row] = rows.Build(tail);
        }
    }

    private ReadOnlySpan<TerminalCell> TextOf(scoped in LogicalLine line, int index)
    {
        var row = GetCombined(index);
        return !row.Clipped.IsEmpty ? row.Clipped : row.Cells[..(index == line.End ? line.FinalLength : row.ContentLength)];
    }

    /// <summary>
    /// Splits the joined text of a line into rows of the new width. Reads the old rows in place: a line can be as long
    /// as the whole scrollback.
    /// </summary>
    private ref struct RowSplitter
    {
        private readonly TerminalBuffer buffer;
        private readonly LogicalLine line;
        private readonly int columns;
        private ReadOnlySpan<TerminalCell> text; // of old row `index`, which starts at `textStart`
        private int index, textStart;
        private int used; // columns of the new row
        private int firstIndex, firstColumn; // where the text at Start is

        public RowSplitter(TerminalBuffer buffer, in LogicalLine line, int columns)
        {
            this.buffer = buffer;
            this.line = line;
            this.columns = columns;
            index = line.First;
            text = buffer.TextOf(line, index);
        }

        /// <summary>The row holds the text from here up to <see cref="Next"/>.</summary>
        public int Start { get; private set; }

        public int Next { get; private set; }

        public bool IsLast { get; private set; }

        public bool MoveNext()
        {
            if (IsLast) return false;
            Start = Next;
            used = 0;
            bool any = Seek(Start);
            (firstIndex, firstColumn) = (index, Start - textStart);
            if (any && columns == 1)
            {
                used = 1;
                Next += text[firstColumn].IsWide && firstColumn + 1 < text.Length ? 2 : 1;
            }
            else if (any)
            {
                // Both halves of a wide character are always in the same old row.
                int last = Start + columns - 1;
                if (!Seek(last)) used = textStart + text.Length - Start;
                else if (text[last - textStart].IsWide && last + 1 < textStart + text.Length) used = columns - 1;
                else used = columns;
                Next = Start + used;
            }

            IsLast = !Seek(Next) && !(line.NewRowAfterFull && used == columns);
            return true;
        }

        public readonly TerminalLine Build(CellStyle tail)
        {
            var source = buffer.TextOf(line, firstIndex)[firstColumn..];
            TerminalLine row;
            if (Next - Start > columns)
            {
                // A wide character cannot fit at all: shown as a blank, as when printing, until there is room again.
                row = TerminalLine.Clip(source[..2]);
            }
            else
            {
                row = new TerminalLine(columns, tail);
                for (int column = 0, from = firstIndex; column < used;)
                {
                    int length = Math.Min(source.Length, used - column);
                    row.CopyCells(source[..length], column);
                    column += length;
                    if (column < used) source = buffer.TextOf(line, ++from);
                }
            }

            if (!IsLast || line.Continues) row.MarkWrapped(columns - used);
            return row;
        }

        // Moves to the old row that holds `offset`; false, staying in the last one, when the text ends before it.
        private bool Seek(int offset)
        {
            while (offset >= textStart + text.Length)
            {
                if (index == line.End) return false;
                textStart += text.Length;
                text = buffer.TextOf(line, ++index);
            }

            return true;
        }
    }

    private static bool IsUnused(TerminalLine line) => line.TrimmedLength == 0 && TerminalLine.LooksDefault(line.Cells[^1].Style);
}
