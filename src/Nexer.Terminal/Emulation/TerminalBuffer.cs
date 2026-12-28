using System.Text;
using Nexer.Core;

namespace Nexer.Terminal.Emulation;

/// <summary>One screen cell. The default value is a blank, single-width cell with the default style.</summary>
public readonly record struct TerminalCell
{
    private readonly int scalar;

    /// <summary>Full grapheme cluster text when it has more than one scalar; otherwise null.</summary>
    public string? Cluster { get; init; }

    public CellStyle Style { get; init; }

    /// <summary>True for the first cell of a double-width character.</summary>
    public bool IsWide { get; init; }

    /// <summary>True for the trailing (second) cell of a double-width character; it carries no text.</summary>
    public bool IsContinuation { get; init; }

    public Rune Rune
    {
        get => scalar == 0 ? new Rune(' ') : new Rune(scalar);
        init => scalar = value.Value == ' ' ? 0 : value.Value;
    }

    public bool IsBlank => scalar == 0 && Cluster is null && !IsContinuation;

    public static TerminalCell Blank(CellStyle style) => new() { Style = style };

    public string Text => IsContinuation ? string.Empty : Cluster ?? Rune.ToString();
}

/// <summary>A row of cells plus the soft-wrap flag (true when the line continues on the next row).</summary>
public sealed class TerminalLine
{
    private TerminalCell[] cells;
    private bool wrapped;
    private int wrapPadding;
    private TerminalCell[]? clipped;
    private bool overwritten;

    public TerminalLine(int columns, CellStyle style = default)
    {
        cells = new TerminalCell[columns];
        if (style != default) Array.Fill(cells, TerminalCell.Blank(style));
    }

    public int Length => cells.Length;

    public bool Wrapped
    {
        get => wrapped;
        set
        {
            wrapped = value;
            wrapPadding = 0;
            overwritten = false;
        }
    }

    /// <summary>
    /// Marks the line as continuing on the next row with its last <paramref name="padding"/> cells unused, for example
    /// because a wide character did not fit. They are not part of the text.
    /// </summary>
    internal void MarkWrapped(int padding)
    {
        wrapped = true;
        wrapPadding = padding;
        overwritten = false;
    }

    /// <summary>
    /// Ends the wrap for a line feed if the line was written to after it wrapped: that is new text with a hard end. A line
    /// feed alone is no reason, since shells also use it to move the cursor around in a wrapped command.
    /// </summary>
    internal void EndWrapIfOverwritten()
    {
        if (overwritten) Wrapped = false;
    }

    /// <summary>
    /// A one-column row for a wide character, which is too narrow to show it: a blank that remembers the character's
    /// two cells until something else is written there.
    /// </summary>
    internal static TerminalLine Clip(ReadOnlySpan<TerminalCell> wide) =>
        new(1, wide[0].Style) { clipped = wide.ToArray() };

    internal ReadOnlySpan<TerminalCell> Clipped => clipped;

    /// <summary>Cells that hold text: all of them, less the padding of a wrapped line that is still blank.</summary>
    internal int ContentLength
    {
        get
        {
            int length = Math.Max(0, cells.Length - wrapPadding);
            for (int i = length; i < cells.Length; i++)
            {
                if (!cells[i].IsBlank) return cells.Length;
            }

            return length;
        }
    }

    /// <summary>Length without the trailing blanks that look like the last cell.</summary>
    internal int TrimmedLength
    {
        get
        {
            int length = cells.Length;
            if (clipped is not null || !cells[^1].IsBlank) return length;
            var tail = cells[^1].Style;
            while (length > 0 && cells[length - 1].IsBlank && BlanksLookAlike(cells[length - 1].Style, tail)) length--;
            return length;
        }
    }

    /// <summary>The style of the blanks at the end of the line, to extend them with; default when it ends in text.</summary>
    internal CellStyle TailStyle => cells[^1].IsBlank && clipped is null ? cells[^1].Style : default;

    internal static bool LooksDefault(CellStyle style) => BlanksLookAlike(style, default);

    // The foreground of a blank shows only through these attributes.
    private static bool BlanksLookAlike(CellStyle a, CellStyle b)
    {
        const CellStyleFlags Visible = CellStyleFlags.Underline | CellStyleFlags.Inverse | CellStyleFlags.Strike;
        return a.Background == b.Background && (a.Flags & Visible) == (b.Flags & Visible) &&
            ((a.Flags & Visible) == 0 || a.Foreground == b.Foreground);
    }

    internal void CopyCells(ReadOnlySpan<TerminalCell> source, int column) => source.CopyTo(cells.AsSpan(column));

    /// <summary>Changes the width of a line whose text fits it, extending a coloured tail.</summary>
    internal void Fit(int columns)
    {
        int old = cells.Length;
        if (columns == old) return;
        var tail = TailStyle;
        Array.Resize(ref cells, columns);
        if (columns > old && !LooksDefault(tail)) Array.Fill(cells, TerminalCell.Blank(tail), old, columns - old);
    }

    public ref TerminalCell this[int column] => ref cells[column];

    public ReadOnlySpan<TerminalCell> Cells => cells;

    internal void Resize(int columns)
    {
        if (columns == cells.Length) return;
        int old = cells.Length;
        clipped = null;
        Array.Resize(ref cells, columns);
        if (columns < old)
        {
            if (columns > 0 && cells[columns - 1].IsWide) cells[columns - 1] = default;
            Wrapped = false;
        }
        else if (wrapped)
        {
            wrapPadding += columns - old;
        }
    }

    /// <summary>Blanks <paramref name="count"/> cells from <paramref name="start"/>, repairing split wide characters.</summary>
    internal void Erase(int start, int count, CellStyle style)
    {
        start = Math.Clamp(start, 0, cells.Length);
        int end = Math.Clamp(start + count, start, cells.Length);
        if (start == end) return;
        clipped = null;
        wrapPadding = Math.Min(wrapPadding, cells.Length - end); // as in Write, and in ConPTY
        FixLeft(start);
        FixRight(end);
        Array.Fill(cells, TerminalCell.Blank(style), start, end - start);
    }

    internal void Clear(CellStyle style)
    {
        clipped = null;
        Array.Fill(cells, TerminalCell.Blank(style));
        Wrapped = false;
    }

    /// <summary>Shifts cells right from <paramref name="column"/> by <paramref name="count"/>, inserting blanks.</summary>
    internal void Insert(int column, int count, CellStyle style)
    {
        if (column < 0 || column >= cells.Length || count <= 0) return;
        count = Math.Min(count, cells.Length - column);
        clipped = null;
        // Text moves into the padding.
        if (column < cells.Length - wrapPadding) wrapPadding = Math.Max(0, wrapPadding - count);
        FixLeft(column);
        Array.Copy(cells, column, cells, column + count, cells.Length - column - count);
        Array.Fill(cells, TerminalCell.Blank(style), column, count);
        if (cells[^1].IsWide) cells[^1] = TerminalCell.Blank(style);
    }

    /// <summary>Removes <paramref name="count"/> cells at <paramref name="column"/>, filling blanks at the end.</summary>
    internal void Delete(int column, int count, CellStyle style)
    {
        if (column < 0 || column >= cells.Length || count <= 0) return;
        count = Math.Min(count, cells.Length - column);
        clipped = null;
        wrapPadding = 0; // the blanks at the end are written, as in Erase
        FixLeft(column);
        FixRight(column + count);
        Array.Copy(cells, column + count, cells, column, cells.Length - column - count);
        Array.Fill(cells, TerminalCell.Blank(style), cells.Length - count, count);
    }

    /// <summary>Writes a cell of the given width, clearing any wide character it overlaps.</summary>
    internal void Write(int column, TerminalCell cell, int width)
    {
        if (column < 0 || column >= cells.Length) return;
        clipped = null;
        overwritten = wrapped;
        // What is written into the padding is text, even a space.
        wrapPadding = Math.Clamp(cells.Length - column - width, 0, wrapPadding);
        FixLeft(column);
        FixRight(column + width);
        if (width == 2 && column + 1 < cells.Length)
        {
            cells[column] = cell with { IsWide = true, IsContinuation = false };
            cells[column + 1] = new TerminalCell { Style = cell.Style, IsContinuation = true };
        }
        else
        {
            cells[column] = cell with { IsWide = false, IsContinuation = false };
        }
    }

    internal void CopyFrom(TerminalLine other)
    {
        if (cells.Length != other.cells.Length) cells = new TerminalCell[other.cells.Length];
        other.cells.CopyTo(cells, 0);
        wrapped = other.wrapped;
        wrapPadding = other.wrapPadding;
        clipped = other.clipped;
        overwritten = other.overwritten;
    }

    // A boundary at `column` must not cut a wide pair: the surviving half becomes a default blank (as CellSurface does).
    private void FixLeft(int column)
    {
        if (column > 0 && column < cells.Length && cells[column].IsContinuation)
        {
            cells[column - 1] = default;
            cells[column] = default;
        }
    }

    private void FixRight(int column)
    {
        if (column > 0 && column < cells.Length && cells[column].IsContinuation)
        {
            cells[column] = default;
            if (cells[column - 1].IsWide) cells[column - 1] = default;
        }
    }

    public override string ToString()
    {
        var builder = new StringBuilder(cells.Length);
        foreach (ref readonly var cell in cells.AsSpan()) builder.Append(cell.Text);
        return builder.ToString().TrimEnd();
    }
}

/// <summary>
/// A screen of <see cref="Rows"/> × <see cref="Columns"/> lines, optionally feeding lines scrolled off the top
/// into a bounded scrollback ring.
/// </summary>
public sealed partial class TerminalBuffer
{
    private TerminalLine[] lines;
    private readonly TerminalLine?[] history;
    private int historyStart, historyCount;

    public TerminalBuffer(int columns, int rows, int scrollbackLimit)
    {
        Columns = Math.Max(1, columns);
        Rows = Math.Max(1, rows);
        lines = new TerminalLine[Rows];
        for (int i = 0; i < Rows; i++) lines[i] = new TerminalLine(Columns);
        history = new TerminalLine?[Math.Max(0, scrollbackLimit)];
    }

    public int Columns { get; private set; }
    public int Rows { get; private set; }

    /// <summary>Number of lines currently held in scrollback.</summary>
    public int ScrollbackCount => historyCount;

    /// <summary>
    /// Total lines dropped from the front of the scrollback (evicted when full, or cleared). Combined-view indices
    /// shift down by this much, so callers can keep positions pointing at the same text.
    /// </summary>
    public long DiscardedLines { get; private set; }

    public TerminalLine this[int row] => lines[row];

    /// <summary>A scrollback line; 0 is the oldest.</summary>
    public TerminalLine GetScrollback(int index)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(index);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(index, historyCount);
        return history[(historyStart + index) % history.Length]!;
    }

    /// <summary>
    /// A line in the combined view where 0..ScrollbackCount-1 are history and the rest are screen rows.
    /// </summary>
    public TerminalLine GetCombined(int index) =>
        index < historyCount ? GetScrollback(index) : lines[index - historyCount];

    public void ClearScrollback()
    {
        DiscardedLines += historyCount;
        Array.Clear(history);
        historyStart = historyCount = 0;
    }

    public void Clear(CellStyle style)
    {
        EndWrapInto(0);
        foreach (var line in lines) line.Clear(style);
    }

    /// <summary>
    /// Ends the soft wrap leading into <paramref name="row"/>, whose text no longer continues the line above it.
    /// </summary>
    internal void EndWrapInto(int row)
    {
        if (row > 0) EndWrapOf(row - 1);
        else if (historyCount > 0) GetScrollback(historyCount - 1).Wrapped = false;
    }

    /// <summary>
    /// The screen is a copy of one that ConPTY keeps, where a wrapped row stays marked as wrapped whatever happens to the
    /// row below it. Doing better here would wrap the screen differently from ConPTY on the next resize.
    /// </summary>
    internal bool MatchConPtyLayout { get; set; }

    private void EndWrapOf(int row)
    {
        if (!MatchConPtyLayout) lines[row].Wrapped = false;
    }

    /// <summary>
    /// Scrolls rows <paramref name="top"/>..<paramref name="bottom"/> up. Lines leaving row 0 go to scrollback
    /// when <paramref name="keepHistory"/> is set.
    /// </summary>
    public void ScrollUp(int top, int bottom, int count, CellStyle style, bool keepHistory = false) =>
        ScrollUp(top, bottom, count, style, keepHistory, wrapping: false);

    /// <param name="wrapping">The scroll makes room for the continuation of the bottom row.</param>
    internal void ScrollUp(int top, int bottom, int count, CellStyle style, bool keepHistory, bool wrapping)
    {
        if (top < 0 || bottom >= Rows || top > bottom || count <= 0) return;
        count = Math.Min(count, bottom - top + 1);
        if (top > 0 || !keepHistory) EndWrapInto(top);
        if (!wrapping) EndWrapOf(bottom);
        // Lines fed into the scrollback move the whole screen up in ConPTY: the line added at its end is really new, and
        // a row blanked above the end takes the place of the one below it. Other scrolls blank rows in place.
        bool[]? kept = !(keepHistory && top == 0) ? WrapsToKeep(bottom - count + 1, count)
            : bottom < Rows - 1 ? WrapsToKeep(bottom + 1, 1)
            : null;
        for (int n = 0; n < count; n++)
        {
            var leaving = lines[top];
            TerminalLine recycled;
            if (keepHistory && top == 0 && history.Length > 0)
            {
                recycled = PushHistory(leaving);
            }
            else
            {
                recycled = leaving;
            }

            Array.Copy(lines, top + 1, lines, top, bottom - top);
            recycled.Resize(Columns);
            recycled.Clear(style);
            lines[bottom] = recycled;
        }

        RestoreWraps(bottom - count + 1, kept);
    }

    public void ScrollDown(int top, int bottom, int count, CellStyle style)
    {
        if (top < 0 || bottom >= Rows || top > bottom || count <= 0) return;
        count = Math.Min(count, bottom - top + 1);
        EndWrapInto(top);
        bool[]? kept = WrapsToKeep(top, count);
        for (int n = 0; n < count; n++)
        {
            var recycled = lines[bottom];
            Array.Copy(lines, top, lines, top + 1, bottom - top);
            recycled.Clear(style);
            lines[top] = recycled;
        }

        EndWrapOf(bottom);
        RestoreWraps(top, kept);
    }

    // ConPTY blanks the rows a scroll leaves empty but keeps the wrap marks that were there.
    private bool[]? WrapsToKeep(int row, int count)
    {
        if (!MatchConPtyLayout) return null;
        var wraps = new bool[count];
        for (int i = 0; i < count; i++) wraps[i] = lines[row + i].Wrapped;
        return wraps;
    }

    private void RestoreWraps(int row, bool[]? wraps)
    {
        for (int i = 0; i < wraps?.Length; i++) lines[row + i].Wrapped = wraps[i];
    }

    /// <summary>
    /// Resizes without reflow. When shrinking rows, lines above the cursor move into scrollback so the cursor
    /// row stays visible; when growing, lines are pulled back from scrollback. Returns the new cursor row.
    /// </summary>
    public int Resize(int columns, int rows, int cursorRow) => Resize(columns, rows, cursorRow, matchConPty: false);

    /// <param name="matchConPty">Move rows as ConPTY does: see <see cref="Reflow"/>.</param>
    internal int Resize(int columns, int rows, int cursorRow, bool matchConPty)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        ResizeGeneration++;
        if (columns != Columns)
        {
            Columns = columns;
            foreach (var line in lines) line.Resize(columns);
        }

        if (rows < Rows)
        {
            int last = cursorRow;
            if (matchConPty)
            {
                for (int i = cursorRow + 1; i < Rows; i++)
                {
                    if (!IsUnused(lines[i])) last = i;
                }

                last = Math.Min(last, cursorRow + rows - 1);
            }

            int drop = Math.Clamp(last + 1 - rows, 0, Rows - rows);
            for (int i = 0; i < drop; i++)
            {
                if (history.Length > 0) PushHistory(lines[i]);
                else DiscardedLines++;
            }

            bool cutBelow = drop + rows < Rows;
            lines = lines[drop..(drop + rows)];
            if (cutBelow && !matchConPty) lines[^1].Wrapped = false;
            cursorRow -= drop;
        }
        else if (rows > Rows)
        {
            int pull = matchConPty ? 0 : Math.Min(historyCount, rows - Rows);
            var grown = new TerminalLine[rows];
            for (int i = 0; i < pull; i++)
            {
                var line = PopHistoryNewest();
                line.Resize(columns);
                grown[pull - 1 - i] = line;
            }

            Array.Copy(lines, 0, grown, pull, Rows);
            for (int i = pull + Rows; i < rows; i++) grown[i] = new TerminalLine(columns);
            lines = grown;
            cursorRow += pull;
        }

        Rows = rows;
        return Math.Clamp(cursorRow, 0, rows - 1);
    }

    // Returns a line object the caller may reuse (the evicted oldest line, or a fresh one).
    private TerminalLine PushHistory(TerminalLine line)
    {
        TerminalLine? evicted = null;
        if (historyCount == history.Length)
        {
            evicted = history[historyStart];
            history[historyStart] = line;
            historyStart = (historyStart + 1) % history.Length;
            DiscardedLines++;
        }
        else
        {
            history[(historyStart + historyCount) % history.Length] = line;
            historyCount++;
        }

        return evicted ?? new TerminalLine(Columns);
    }

    private TerminalLine PopHistoryNewest()
    {
        int index = (historyStart + historyCount - 1) % history.Length;
        var line = history[index]!;
        history[index] = null;
        historyCount--;
        return line;
    }

    public override string ToString() => string.Join('\n', lines.Select(l => l.ToString()));
}
