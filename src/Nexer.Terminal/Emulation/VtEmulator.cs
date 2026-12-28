// Behaviour modelled on xterm's ctlseqs and on Jexer's ECMA48 emulator (MIT, Autumn Lamonte); written for Nexer.
using System.Text;
using Nexer.Core;
using Nexer.Core.Protocol;
using Nexer.Core.Text;

namespace Nexer.Terminal.Emulation;

/// <summary>
/// An xterm-compatible VT emulator: feed it the child's output bytes and it maintains primary/alternate screens,
/// scrollback, cursor and modes, and produces replies to terminal queries via <see cref="Respond"/>.
/// </summary>
/// <remarks>Not thread-safe: callers serialise <see cref="Feed"/>, <see cref="Resize"/> and reads.</remarks>
public sealed partial class VtEmulator : IVtSink
{
    private const byte CharsetAscii = 0, CharsetGraphics = 1;

    private readonly VtEmulatorOptions options;
    private readonly VtScanner scanner;
    private readonly TerminalBuffer primary;
    private readonly TerminalBuffer alternate;
    private readonly Rune[] cluster = new Rune[CellSurface.MaxClusterScalars];
    private readonly byte[] charsets = new byte[4];
    private readonly Stack<string> titleStack = new();
    private bool[] tabs;
    private GraphemeSegmenter segmenter;
    private int clusterLength, anchorColumn, anchorRow, glIndex, insertedWidth;
    private bool clusterOverflow;
    private Rune? lastPrinted;
    private SavedCursor savedPrimary, savedAlternate;
    private PrimaryCursor primaryCursor;
    private (int Column, int Row) printedEnd = (-1, -1); // where the cursor was after the last printed character

    public VtEmulator(int columns, int rows, VtEmulatorOptions? options = null)
    {
        this.options = options ?? new VtEmulatorOptions();
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        EnsureWithinCellLimit(columns, rows);
        primary = new TerminalBuffer(columns, rows, this.options.ScrollbackLines);
        alternate = new TerminalBuffer(columns, rows, 0);
        Buffer = primary;
        tabs = new bool[columns];
        scanner = new VtScanner(this, maxSequenceBytes: 256, maxStringBytes: this.options.MaxStringBytes);
        ResetState();
    }

    public VtEmulatorOptions Options => options;

    /// <summary>The active screen (primary or alternate).</summary>
    public TerminalBuffer Buffer { get; private set; }

    public bool IsAlternateScreen => ReferenceEquals(Buffer, alternate);
    public int Columns => Buffer.Columns;
    public int Rows => Buffer.Rows;
    public int CursorColumn { get; private set; }
    public int CursorRow { get; private set; }
    public bool WrapPending { get; private set; }
    public CellStyle CurrentStyle { get; private set; }
    public int ScrollTop { get; private set; }
    public int ScrollBottom { get; private set; }

    public bool CursorVisible { get; private set; }
    public bool CursorBlink { get; private set; }
    public CursorShape CursorShape { get; private set; }
    public bool AutoWrap { get; private set; }
    public bool OriginMode { get; private set; }
    public bool InsertMode { get; private set; }
    public bool NewLineMode { get; private set; }
    public bool ReverseVideo { get; private set; }
    public bool ApplicationCursorKeys { get; private set; }
    public bool ApplicationKeypad { get; private set; }
    public MouseTrackingMode MouseTracking { get; private set; }
    public MouseEncoding MouseEncoding { get; private set; }
    public bool FocusReporting { get; private set; }
    public bool BracketedPaste { get; private set; }
    public bool AlternateScroll { get; private set; }

    /// <summary>True between <c>CSI ? 2026 h</c> and <c>l</c>: the host should defer repainting.</summary>
    public bool SynchronizedOutput { get; private set; }

    public string Title { get; private set; } = string.Empty;
    public string IconTitle { get; private set; } = string.Empty;

    /// <summary>Incremented on every change that may affect rendering.</summary>
    public long Version { get; private set; }

    public TerminalInputModes InputModes => new(ApplicationCursorKeys, ApplicationKeypad, NewLineMode,
        MouseTracking, MouseEncoding, FocusReporting, BracketedPaste, AlternateScroll && IsAlternateScreen);

    /// <summary>Receives bytes that must be sent back to the application (query replies).</summary>
    public Action<byte[]>? Respond { get; set; }

    public event EventHandler? Bell;
    public event EventHandler? TitleChanged;

    /// <summary>Raised for OSC 52 clipboard writes when <see cref="VtEmulatorOptions.AllowClipboardWrite"/> is set.</summary>
    public event EventHandler<string>? ClipboardWrite;

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty) return;
        scanner.Feed(bytes);
        Version++;
    }

    public void Feed(string text) => Feed(Encoding.UTF8.GetBytes(text));

    /// <summary>Ends the stream: flushes partial UTF-8 and discards incomplete sequences.</summary>
    public void Complete()
    {
        scanner.Complete();
        BreakCluster();
        Version++;
    }

    /// <summary>Set when the child runs on ConPTY; see <see cref="TerminalBuffer.Reflow"/>.</summary>
    internal bool MatchConPtyLayout
    {
        get => primary.MatchConPtyLayout;
        set => primary.MatchConPtyLayout = value;
    }

    public void Resize(int columns, int rows) => Resize(columns, rows, []);

    internal bool ReflowOnResize => options.ReflowOnResize;

    /// <summary>The primary screen and its scrollback, also while the alternate screen is shown.</summary>
    internal TerminalBuffer PrimaryBuffer => primary;

    /// <summary>
    /// Resizes and moves <paramref name="track"/>, positions in the primary buffer's combined view, along with the
    /// text they refer to. A line that left the scrollback becomes negative.
    /// </summary>
    internal void Resize(int columns, int rows, Span<BufferPosition> track)
    {
        columns = Math.Max(1, columns);
        rows = Math.Max(1, rows);
        if (columns == Columns && rows == Rows) return;
        EnsureWithinCellLimit(columns, rows);
        BreakCluster();
        // The primary screen follows its own cursor: the live one, or the one it had when the alternate screen opened.
        // The saved cursor may be elsewhere, or never set (modes 47 and 1047 do not save it).
        var cursor = IsAlternateScreen ? primaryCursor : new PrimaryCursor(CursorColumn, CursorRow, WrapPending);
        bool reflow = ReflowOnResize && (columns != Columns || MatchConPtyLayout);
        if (reflow)
        {
            cursor = ResizeWithReflow(columns, rows, cursor, track);
        }
        else
        {
            long discarded = primary.DiscardedLines;
            int row = primary.Resize(columns, rows, cursor.Row, MatchConPtyLayout);
            if (IsAlternateScreen && !MatchConPtyLayout)
            {
                savedPrimary = savedPrimary with { Row = Math.Clamp(savedPrimary.Row + row - cursor.Row, 0, rows - 1) };
            }

            cursor = new PrimaryCursor(Math.Min(cursor.Column, columns - 1), row, WrapPending: false);
            int evicted = (int)(primary.DiscardedLines - discarded);
            foreach (ref var position in track) position.Line -= evicted;
        }

        if (IsAlternateScreen) primaryCursor = cursor;
        else (CursorColumn, CursorRow, WrapPending) = (cursor.Column, cursor.Row, cursor.WrapPending && AutoWrap);

        int altCursor = IsAlternateScreen ? CursorRow : 0;
        int newAltRow = alternate.Resize(columns, rows, altCursor);
        if (IsAlternateScreen)
        {
            CursorRow = newAltRow;
            CursorColumn = Math.Min(CursorColumn, columns - 1);
            WrapPending = false;
        }

        var grown = new bool[columns];
        Array.Copy(tabs, grown, Math.Min(tabs.Length, columns));
        for (int column = tabs.Length; column < columns; column++) grown[column] = column % 8 == 0;
        tabs = grown;
        ScrollTop = 0;
        ScrollBottom = rows - 1;
        Version++;
    }

    private PrimaryCursor ResizeWithReflow(int columns, int rows, PrimaryCursor cursor, Span<BufferPosition> track)
    {
        int history = primary.ScrollbackCount;
        // ConPTY forgets a pending wrap when resized: its cursor stays on the last character.
        int pendingColumn = MatchConPtyLayout ? primary.Columns - 1 : primary.Columns;
        var positions = new BufferPosition[track.Length + 2];
        positions[0] = new(history + cursor.Row, cursor.WrapPending ? pendingColumn : cursor.Column);
        positions[1] = new(history + Math.Min(savedPrimary.Row, primary.Rows - 1),
            savedPrimary.WrapPending ? pendingColumn : savedPrimary.Column);
        track.CopyTo(positions.AsSpan(2));

        primary.Reflow(columns, rows, MatchConPtyLayout, positions);

        positions.AsSpan(2).CopyTo(track);
        // A cursor that was never saved is the corner of the screen, whatever text is there.
        if (MatchConPtyLayout)
        {
            // ConPTY does not move it.
            savedPrimary = savedPrimary with { WrapPending = false };
        }
        else if (savedPrimary.Explicit)
        {
            var saved = ToScreen(positions[1]);
            // In empty space it stays in the last column; a wrap would put the next character on the row below.
            bool wrap = saved.WrapPending &&
                (savedPrimary.AfterText || savedPrimary.WrapPending || !primary[saved.Row][saved.Column].IsBlank);
            savedPrimary = savedPrimary with { Row = saved.Row, Column = saved.Column, WrapPending = wrap };
        }

        return ToScreen(positions[0]);

        PrimaryCursor ToScreen(BufferPosition position) => new(Math.Min(position.Column, columns - 1),
            Math.Clamp(position.Line - primary.ScrollbackCount, 0, rows - 1), position.Column >= columns);
    }

    private void EnsureWithinCellLimit(int columns, int rows)
    {
        if ((long)columns * rows > options.MaxCells)
            throw new ArgumentOutOfRangeException(nameof(columns), "Screen exceeds the configured cell limit.");
    }

    /// <summary>The visible text of the active screen, rows separated by '\n', trailing spaces trimmed.</summary>
    public string GetText() => Buffer.ToString();

    public string GetRowText(int row) => Buffer[row].ToString();

    void IVtSink.Boundary() => BreakCluster();

    void IVtSink.Print(Rune value)
    {
        if (Rune.IsControl(value))
        {
            BreakCluster();
            return;
        }

        if (charsets[glIndex] == CharsetGraphics && value.Value is >= 0x5f and <= 0x7e)
        {
            value = new Rune(DecSpecialGraphics.Map(value.Value));
        }

        PrintRune(value);
    }

    private void PrintRune(Rune value)
    {
        bool newCluster = segmenter.Push(value);
        if (newCluster)
        {
            clusterLength = 0;
            clusterOverflow = false;
        }
        else if (clusterOverflow)
        {
            return;
        }

        if (clusterLength == cluster.Length) clusterOverflow = true;
        else cluster[clusterLength++] = value;

        scoped ReadOnlySpan<Rune> text = cluster.AsSpan(0, clusterLength);
        Span<Rune> fallback = stackalloc Rune[CellSurface.MaxClusterScalars + 1];
        int width = clusterOverflow ? 1 : UnicodeText.GetWidth(text, options.AmbiguousIsWide);
        if (!clusterOverflow && width == 0 && text.Length + 1 > CellSurface.MaxClusterScalars)
        {
            // The synthetic dotted-circle base counts toward the cluster limit too.
            clusterOverflow = true;
            width = 1;
        }

        if (clusterOverflow)
        {
            fallback[0] = Rune.ReplacementChar;
            text = fallback[..1];
        }
        else if (width == 0)
        {
            // A lone combining mark: show it on a dotted circle so it stays visible.
            width = 1;
            fallback[0] = new Rune(0x25cc);
            text.CopyTo(fallback[1..]);
            text = fallback[..(text.Length + 1)];
        }

        int columns = Columns;
        if (newCluster)
        {
            if (WrapPending)
            {
                if (AutoWrap)
                {
                    Buffer[CursorRow].Wrapped = true;
                    CursorColumn = 0;
                    Index(wrapping: true);
                }

                WrapPending = false;
            }

            if (width == 2 && CursorColumn == columns - 1 && AutoWrap && columns > 1)
            {
                Buffer[CursorRow].MarkWrapped(padding: 1);
                CursorColumn = 0;
                Index(wrapping: true);
            }

            if (InsertMode) Buffer[CursorRow].Insert(CursorColumn, width, EraseStyle);
            insertedWidth = InsertMode ? width : 0;
            anchorColumn = CursorColumn;
            anchorRow = CursorRow;
            lastPrinted = value;
        }
        else if (width == 2 && anchorColumn == columns - 1 && AutoWrap && columns > 1)
        {
            // The cluster became wide at the last column: move it to the next line.
            Buffer[anchorRow].Erase(anchorColumn, 1, EraseStyle);
            Buffer[anchorRow].MarkWrapped(padding: 1);
            CursorRow = anchorRow;
            CursorColumn = 0;
            Index(wrapping: true);
            anchorColumn = CursorColumn;
            anchorRow = CursorRow;
            insertedWidth = 0;
        }

        // A wide glyph that cannot fit in the last column is clipped to a blank (as CellSurface does).
        bool clipped = width == 2 && anchorColumn == columns - 1;
        if (clipped) width = 1;
        if (InsertMode && !newCluster && width != insertedWidth)
        {
            // The cluster's width changed after its cells were inserted: grow or shrink the gap to match.
            if (width > insertedWidth) Buffer[anchorRow].Insert(anchorColumn + insertedWidth, width - insertedWidth, EraseStyle);
            else Buffer[anchorRow].Delete(anchorColumn + width, insertedWidth - width, EraseStyle);
            insertedWidth = width;
        }
        var cell = clipped ? TerminalCell.Blank(CurrentStyle) : new TerminalCell
        {
            Rune = text[0],
            Cluster = text.Length > 1 ? RunesToString(text) : null,
            Style = CurrentStyle,
        };
        Buffer[anchorRow].Write(anchorColumn, cell, width);
        CursorRow = anchorRow;
        CursorColumn = Math.Min(anchorColumn + width, columns - 1);
        WrapPending = AutoWrap && anchorColumn + width >= columns;
        if (!AutoWrap && anchorColumn + width >= columns) CursorColumn = columns - 1;
        printedEnd = (CursorColumn, CursorRow);
    }

    private static string RunesToString(ReadOnlySpan<Rune> runes)
    {
        var builder = new StringBuilder(runes.Length * 2);
        foreach (var rune in runes) builder.Append(rune.ToString());
        return builder.ToString();
    }

    void IVtSink.Execute(byte control)
    {
        BreakCluster();
        switch (control)
        {
            case 0x07:
                Bell?.Invoke(this, EventArgs.Empty);
                break;
            case 0x08:
                if (WrapPending) WrapPending = false;
                else CursorColumn = Math.Max(0, CursorColumn - 1);
                break;
            case 0x09:
                TabForward(1);
                break;
            case 0x0a:
            case 0x0b:
            case 0x0c:
                Index();
                if (NewLineMode) CursorColumn = 0;
                WrapPending = false;
                break;
            case 0x0d:
                CursorColumn = 0;
                WrapPending = false;
                break;
            case 0x0e:
                glIndex = 1;
                break;
            case 0x0f:
                glIndex = 0;
                break;
        }
    }

    void IVtSink.Dispatch(VtSequenceKind kind, ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> intermediates, byte final)
    {
        BreakCluster();
        if (kind == VtSequenceKind.Escape) DispatchEscape(intermediates, final);
        else DispatchCsi(parameters, intermediates, final);
    }

    void IVtSink.String(VtStringKind kind, ReadOnlySpan<byte> payload)
    {
        BreakCluster();
        if (kind == VtStringKind.Osc) DispatchOsc(payload);
        else if (kind == VtStringKind.Dcs) DispatchDcs(payload);
    }

    private void DispatchEscape(ReadOnlySpan<byte> intermediates, byte final)
    {
        if (!intermediates.IsEmpty)
        {
            switch (intermediates[0])
            {
                case (byte)'(': charsets[0] = Charset(final); break;
                case (byte)')': charsets[1] = Charset(final); break;
                case (byte)'*': charsets[2] = Charset(final); break;
                case (byte)'+': charsets[3] = Charset(final); break;
                case (byte)'#' when final == (byte)'8': ScreenAlignment(); break;
            }

            return;
        }

        switch (final)
        {
            case (byte)'7': SaveCursor(); break;
            case (byte)'8': RestoreCursor(); break;
            case (byte)'D': Index(); WrapPending = false; break;
            case (byte)'E': CursorColumn = 0; Index(); WrapPending = false; break;
            case (byte)'H': tabs[CursorColumn] = true; break;
            case (byte)'M': ReverseIndex(); break;
            case (byte)'Z': Reply("\e[?62;22c"); break;
            case (byte)'c': FullReset(); break;
            case (byte)'=': ApplicationKeypad = true; break;
            case (byte)'>': ApplicationKeypad = false; break;
            case (byte)'n': glIndex = 2; break;
            case (byte)'o': glIndex = 3; break;
        }
    }

    private static byte Charset(byte final) => final == (byte)'0' ? CharsetGraphics : CharsetAscii;

    private void DispatchCsi(ReadOnlySpan<byte> parameters, ReadOnlySpan<byte> intermediates, byte final)
    {
        byte prefix = 0;
        if (!parameters.IsEmpty && parameters[0] is (byte)'?' or (byte)'>' or (byte)'<' or (byte)'=')
        {
            prefix = parameters[0];
            parameters = parameters[1..];
        }

        if (final == (byte)'m' && prefix == 0 && intermediates.IsEmpty)
        {
            ApplySgr(parameters);
            return;
        }

        Span<int> values = stackalloc int[32];
        if (!TryParseParameters(parameters, values, out int count)) return;
        var args = values[..count];
        int first = Math.Max(1, values[0]);

        if (!intermediates.IsEmpty)
        {
            DispatchCsiIntermediate(prefix, args, intermediates, final);
            return;
        }

        if (prefix == (byte)'?')
        {
            switch (final)
            {
                case (byte)'h': SetPrivateModes(args, true); break;
                case (byte)'l': SetPrivateModes(args, false); break;
                case (byte)'J': EraseDisplay(values[0]); break;
                case (byte)'K': EraseLine(values[0]); break;
                case (byte)'n' when values[0] == 6:
                    Reply($"\e[?{ReportedRow + 1};{CursorColumn + 1}R");
                    break;
            }

            return;
        }

        if (prefix == (byte)'>')
        {
            if (final == (byte)'c') Reply("\e[>1;10;0c");
            else if (final == (byte)'q') Reply($"\eP>|{options.VersionName}\e\\");
            return;
        }

        if (prefix != 0) return;

        switch (final)
        {
            case (byte)'@': Buffer[CursorRow].Insert(CursorColumn, first, EraseStyle); WrapPending = false; break;
            case (byte)'A': CursorUp(first); break;
            case (byte)'B':
            case (byte)'e': CursorDown(first); break;
            case (byte)'C':
            case (byte)'a': Move(CursorColumn + first, CursorRow); break;
            case (byte)'D': Move(CursorColumn - first, CursorRow); break;
            case (byte)'E': CursorDown(first); CursorColumn = 0; break;
            case (byte)'F': CursorUp(first); CursorColumn = 0; break;
            case (byte)'G':
            case (byte)'`': Move(first - 1, CursorRow); break;
            case (byte)'H':
            case (byte)'f': MoveAbsolute((count > 1 ? Math.Max(1, values[1]) : 1) - 1, first - 1); break;
            case (byte)'I': TabForward(first); break;
            case (byte)'J': EraseDisplay(values[0]); break;
            case (byte)'K': EraseLine(values[0]); break;
            case (byte)'L': InsertLines(first); break;
            case (byte)'M': DeleteLines(first); break;
            case (byte)'P': Buffer[CursorRow].Delete(CursorColumn, first, EraseStyle); WrapPending = false; break;
            case (byte)'S': Buffer.ScrollUp(ScrollTop, ScrollBottom, first, EraseStyle); WrapPending = false; break;
            case (byte)'T' when count == 1: Buffer.ScrollDown(ScrollTop, ScrollBottom, first, EraseStyle); WrapPending = false; break;
            case (byte)'X': EndWrapIfErased(CursorColumn, first); Buffer[CursorRow].Erase(CursorColumn, first, EraseStyle); WrapPending = false; break;
            case (byte)'Z': TabBackward(first); break;
            case (byte)'b': Repeat(first); break;
            case (byte)'c' when values[0] == 0: Reply("\e[?62;22c"); break;
            case (byte)'d': MoveAbsolute(CursorColumn, first - 1); break;
            case (byte)'g':
                if (values[0] == 0) tabs[CursorColumn] = false;
                else if (values[0] == 3) Array.Clear(tabs);
                break;
            case (byte)'h': SetAnsiModes(args, true); break;
            case (byte)'l': SetAnsiModes(args, false); break;
            case (byte)'n':
                if (values[0] == 5) Reply("\e[0n");
                else if (values[0] == 6) Reply($"\e[{ReportedRow + 1};{CursorColumn + 1}R");
                break;
            case (byte)'r': SetScrollRegion(values[0], count > 1 ? values[1] : 0); break;
            case (byte)'s': SaveCursor(); break;
            case (byte)'t': WindowOps(args); break;
            case (byte)'u': RestoreCursor(); break;
        }
    }

    private void DispatchCsiIntermediate(byte prefix, ReadOnlySpan<int> args, ReadOnlySpan<byte> intermediates, byte final)
    {
        byte intermediate = intermediates[0];
        if (intermediate == (byte)' ' && final == (byte)'q' && prefix == 0)
        {
            CursorShape = args[0] is >= 0 and <= 6 ? (CursorShape)args[0] : CursorShape.Default;
        }
        else if (intermediate == (byte)'!' && final == (byte)'p')
        {
            SoftReset();
        }
        else if (intermediate == (byte)'$' && final == (byte)'p')
        {
            int mode = args[0];
            int state = prefix == (byte)'?' ? QueryPrivateMode(mode) : prefix == 0 ? QueryAnsiMode(mode) : 0;
            Reply(prefix == (byte)'?' ? $"\e[?{mode};{state}$y" : $"\e[{mode};{state}$y");
        }
    }

    private int ReportedRow => OriginMode ? CursorRow - ScrollTop : CursorRow;

    private CellStyle EraseStyle => new(CurrentStyle.Foreground, CurrentStyle.Background);

    private void Index(bool wrapping = false)
    {
        // In ConPTY's copy of the screen a line feed ends the wrap of the row it leaves, wherever that is.
        if (MatchConPtyLayout && !wrapping) Buffer[CursorRow].Wrapped = false;
        else if (!wrapping) Buffer[CursorRow].EndWrapIfOverwritten();
        if (CursorRow == ScrollBottom)
        {
            Buffer.ScrollUp(ScrollTop, ScrollBottom, 1, EraseStyle, keepHistory: !IsAlternateScreen, wrapping);
        }
        else if (CursorRow < Rows - 1)
        {
            CursorRow++;
        }
    }

    private void ReverseIndex()
    {
        if (CursorRow == ScrollTop) Buffer.ScrollDown(ScrollTop, ScrollBottom, 1, EraseStyle);
        else if (CursorRow > 0) CursorRow--;
        WrapPending = false;
    }

    private void CursorUp(int n) =>
        Move(CursorColumn, Math.Max(CursorRow >= ScrollTop ? ScrollTop : 0, CursorRow - n));

    private void CursorDown(int n) =>
        Move(CursorColumn, Math.Min(CursorRow <= ScrollBottom ? ScrollBottom : Rows - 1, CursorRow + n));

    private void Move(int column, int row)
    {
        CursorColumn = Math.Clamp(column, 0, Columns - 1);
        CursorRow = Math.Clamp(row, 0, Rows - 1);
        WrapPending = false;
    }

    private void MoveAbsolute(int column, int row) =>
        Move(column, OriginMode ? Math.Clamp(row + ScrollTop, ScrollTop, ScrollBottom) : row);

    private void TabForward(int n)
    {
        int column = CursorColumn;
        for (int i = 0; i < n && column < Columns - 1; i++)
        {
            column++;
            while (column < Columns - 1 && !tabs[column]) column++;
        }

        CursorColumn = column;
        WrapPending = false;
    }

    private void TabBackward(int n)
    {
        int column = CursorColumn;
        for (int i = 0; i < n && column > 0; i++)
        {
            column--;
            while (column > 0 && !tabs[column]) column--;
        }

        CursorColumn = column;
        WrapPending = false;
    }

    private void Repeat(int n)
    {
        if (lastPrinted is not { } rune) return;
        n = Math.Min(n, Columns * Rows);
        for (int i = 0; i < n; i++)
        {
            BreakCluster();
            PrintRune(rune);
        }

        BreakCluster();
    }

    private void InsertLines(int n)
    {
        if (CursorRow < ScrollTop || CursorRow > ScrollBottom) return;
        Buffer.ScrollDown(CursorRow, ScrollBottom, n, EraseStyle);
        CursorColumn = 0;
        WrapPending = false;
    }

    private void DeleteLines(int n)
    {
        if (CursorRow < ScrollTop || CursorRow > ScrollBottom) return;
        Buffer.ScrollUp(CursorRow, ScrollBottom, n, EraseStyle);
        CursorColumn = 0;
        WrapPending = false;
    }

    private void SetScrollRegion(int top, int bottom)
    {
        top = Math.Max(1, top);
        bottom = bottom <= 0 ? Rows : Math.Min(bottom, Rows);
        if (top >= bottom) return;
        ScrollTop = top - 1;
        ScrollBottom = bottom - 1;
        MoveAbsolute(0, 0);
    }

    private void EraseDisplay(int mode)
    {
        var buffer = Buffer;
        switch (mode)
        {
            case 0:
                if (CursorRow == 0 && CursorColumn == 0) buffer.EndWrapInto(0);
                EndWrapIfErased(CursorColumn, Columns - CursorColumn);
                buffer[CursorRow].Erase(CursorColumn, Columns - CursorColumn, EraseStyle);
                buffer[CursorRow].Wrapped = false;
                for (int row = CursorRow + 1; row < Rows; row++) buffer[row].Clear(EraseStyle);
                break;
            case 1:
                buffer.EndWrapInto(0);
                EndWrapIfErased(0, CursorColumn + 1);
                for (int row = 0; row < CursorRow; row++)
                {
                    if (MatchConPtyLayout) buffer[row].Erase(0, Columns, EraseStyle); // stays wrapped, as in ConPTY
                    else buffer[row].Clear(EraseStyle);
                }

                buffer[CursorRow].Erase(0, CursorColumn + 1, EraseStyle);
                break;
            case 2:
                buffer.Clear(EraseStyle);
                break;
            case 3:
                buffer.ClearScrollback();
                break;
            default:
                return;
        }

        WrapPending = false;
    }

    // What is written to a row after erasing all of it, such as the next state of a progress line, does not continue the
    // row above, nor does the row below continue it.
    private void EndWrapIfErased(int column, int count)
    {
        if (column != 0 || count < Columns) return;
        Buffer.EndWrapInto(CursorRow);
        Buffer.EndWrapInto(CursorRow + 1);
    }

    private void EraseLine(int mode)
    {
        var line = Buffer[CursorRow];
        switch (mode)
        {
            case 0: EndWrapIfErased(CursorColumn, Columns - CursorColumn); line.Erase(CursorColumn, Columns - CursorColumn, EraseStyle); line.Wrapped = false; break;
            case 1: EndWrapIfErased(0, CursorColumn + 1); line.Erase(0, CursorColumn + 1, EraseStyle); break;
            case 2: EndWrapIfErased(0, Columns); line.Clear(EraseStyle); break;
            default: return;
        }

        WrapPending = false;
    }

    private void ScreenAlignment()
    {
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        for (int row = 0; row < Rows; row++)
        {
            var line = Buffer[row];
            line.Clear(default);
            for (int column = 0; column < Columns; column++)
            {
                line[column] = new TerminalCell { Rune = new Rune('E') };
            }
        }

        Move(0, 0);
    }

    private ref SavedCursor SavedSlot => ref IsAlternateScreen ? ref savedAlternate : ref savedPrimary;

    private void SaveCursor() =>
        SavedSlot = new(CursorColumn, CursorRow, CurrentStyle, OriginMode, AutoWrap, WrapPending,
            charsets[0], charsets[1], charsets[2], charsets[3], glIndex, Explicit: true,
            AfterText: printedEnd == (CursorColumn, CursorRow));

    private void RestoreCursor()
    {
        var saved = SavedSlot;
        CurrentStyle = saved.Style;
        OriginMode = saved.Origin;
        AutoWrap = saved.AutoWrap;
        charsets[0] = saved.G0;
        charsets[1] = saved.G1;
        charsets[2] = saved.G2;
        charsets[3] = saved.G3;
        glIndex = saved.GlIndex;
        Move(saved.Column, OriginMode ? Math.Clamp(saved.Row, ScrollTop, ScrollBottom) : saved.Row);
        WrapPending = saved.WrapPending && AutoWrap;
    }

    private void SwitchScreen(bool toAlternate, bool clearAlternate)
    {
        if (toAlternate == IsAlternateScreen)
        {
            if (toAlternate && clearAlternate) alternate.Clear(default);
            return;
        }

        if (toAlternate)
        {
            primaryCursor = new PrimaryCursor(CursorColumn, CursorRow, WrapPending);
            Buffer = alternate;
            if (clearAlternate) alternate.Clear(default);
        }
        else
        {
            if (clearAlternate) alternate.Clear(default);
            Buffer = primary;
        }

        CursorRow = Math.Min(CursorRow, Rows - 1);
        CursorColumn = Math.Min(CursorColumn, Columns - 1);
        WrapPending = false;
    }

    private void SetPrivateModes(ReadOnlySpan<int> modes, bool enabled)
    {
        foreach (int mode in modes)
        {
            switch (mode)
            {
                case 1: ApplicationCursorKeys = enabled; break;
                case 5: ReverseVideo = enabled; break;
                case 6: OriginMode = enabled; MoveAbsolute(0, 0); break;
                case 7: AutoWrap = enabled; WrapPending = false; break;
                case 9: SetTracking(MouseTrackingMode.X10, enabled); break;
                case 12: CursorBlink = enabled; break;
                case 25: CursorVisible = enabled; break;
                case 47: SwitchScreen(enabled, clearAlternate: false); break;
                case 66: ApplicationKeypad = enabled; break;
                case 1000: SetTracking(MouseTrackingMode.Normal, enabled); break;
                case 1002: SetTracking(MouseTrackingMode.ButtonEvent, enabled); break;
                case 1003: SetTracking(MouseTrackingMode.AnyEvent, enabled); break;
                case 1004: FocusReporting = enabled; break;
                case 1005: SetEncoding(MouseEncoding.Utf8, enabled); break;
                case 1006: SetEncoding(MouseEncoding.Sgr, enabled); break;
                case 1007: AlternateScroll = enabled; break;
                case 1015: SetEncoding(MouseEncoding.Urxvt, enabled); break;
                case 1047:
                    if (enabled) SwitchScreen(true, clearAlternate: false);
                    else SwitchScreen(false, clearAlternate: true);
                    break;
                case 1048:
                    if (enabled) SaveCursor();
                    else RestoreCursor();
                    break;
                case 1049:
                    if (enabled)
                    {
                        if (!IsAlternateScreen) SaveCursor();
                        SwitchScreen(true, clearAlternate: true);
                    }
                    else if (IsAlternateScreen)
                    {
                        SwitchScreen(false, clearAlternate: false);
                        RestoreCursor();
                    }
                    break;
                case 2004: BracketedPaste = enabled; break;
                case 2026: SynchronizedOutput = enabled; break;
            }
        }
    }

    private int QueryPrivateMode(int mode)
    {
        static int State(bool value) => value ? 1 : 2;
        return mode switch
        {
            1 => State(ApplicationCursorKeys),
            5 => State(ReverseVideo),
            6 => State(OriginMode),
            7 => State(AutoWrap),
            9 => State(MouseTracking == MouseTrackingMode.X10),
            12 => State(CursorBlink),
            25 => State(CursorVisible),
            47 or 1047 or 1049 => State(IsAlternateScreen),
            66 => State(ApplicationKeypad),
            1000 => State(MouseTracking == MouseTrackingMode.Normal),
            1002 => State(MouseTracking == MouseTrackingMode.ButtonEvent),
            1003 => State(MouseTracking == MouseTrackingMode.AnyEvent),
            1004 => State(FocusReporting),
            1005 => State(MouseEncoding == MouseEncoding.Utf8),
            1006 => State(MouseEncoding == MouseEncoding.Sgr),
            1007 => State(AlternateScroll),
            1015 => State(MouseEncoding == MouseEncoding.Urxvt),
            2004 => State(BracketedPaste),
            2026 => State(SynchronizedOutput),
            _ => 0,
        };
    }

    private void SetAnsiModes(ReadOnlySpan<int> modes, bool enabled)
    {
        foreach (int mode in modes)
        {
            if (mode == 4) InsertMode = enabled;
            else if (mode == 20) NewLineMode = enabled;
        }
    }

    private int QueryAnsiMode(int mode) => mode switch
    {
        4 => InsertMode ? 1 : 2,
        20 => NewLineMode ? 1 : 2,
        _ => 0,
    };

    private void SetTracking(MouseTrackingMode mode, bool enabled)
    {
        if (enabled) MouseTracking = mode;
        else if (MouseTracking == mode) MouseTracking = MouseTrackingMode.None;
    }

    private void SetEncoding(MouseEncoding encoding, bool enabled)
    {
        if (enabled) MouseEncoding = encoding;
        else if (MouseEncoding == encoding) MouseEncoding = MouseEncoding.Default;
    }

    private void WindowOps(ReadOnlySpan<int> args)
    {
        switch (args[0])
        {
            case 11: Reply("\e[1t"); break;
            case 14: Reply($"\e[4;{Rows * 16};{Columns * 8}t"); break;
            case 16: Reply("\e[6;16;8t"); break;
            case 18: Reply($"\e[8;{Rows};{Columns}t"); break;
            case 19: Reply($"\e[9;{Rows};{Columns}t"); break;
            case 22:
                if (titleStack.Count < 10) titleStack.Push(Title);
                break;
            case 23:
                if (titleStack.TryPop(out var title)) SetTitle(title, icon: false, window: true);
                break;
        }
    }

    private void SoftReset()
    {
        CursorVisible = true;
        InsertMode = false;
        OriginMode = false;
        AutoWrap = true;
        ApplicationCursorKeys = false;
        ApplicationKeypad = false;
        ScrollTop = 0;
        ScrollBottom = Rows - 1;
        Array.Clear(charsets);
        glIndex = 0;
        CurrentStyle = default;
        WrapPending = false;
        savedPrimary = savedAlternate = new(0, 0, default, false, true, false, 0, 0, 0, 0, 0);
    }

    private void FullReset()
    {
        SwitchScreen(false, clearAlternate: true);
        primary.Clear(default);
        ResetState();
    }

    private void ResetState()
    {
        SoftReset();
        CursorColumn = CursorRow = 0;
        CursorBlink = false;
        CursorShape = CursorShape.Default;
        NewLineMode = false;
        ReverseVideo = false;
        MouseTracking = MouseTrackingMode.None;
        MouseEncoding = MouseEncoding.Default;
        FocusReporting = false;
        BracketedPaste = false;
        SynchronizedOutput = false;
        AlternateScroll = true;
        lastPrinted = null;
        for (int column = 0; column < tabs.Length; column++) tabs[column] = column > 0 && column % 8 == 0;
        BreakCluster();
    }

    private void BreakCluster()
    {
        segmenter = default;
        clusterLength = 0;
        clusterOverflow = false;
    }

    private void Reply(string text) => Respond?.Invoke(Encoding.UTF8.GetBytes(text));

    private static bool TryParseParameters(ReadOnlySpan<byte> bytes, Span<int> values, out int count)
    {
        count = 1;
        values[0] = 0;
        foreach (byte value in bytes)
        {
            if (value == (byte)';')
            {
                if (count == values.Length) return false;
                values[count++] = 0;
            }
            else if (value is >= (byte)'0' and <= (byte)'9')
            {
                int next = values[count - 1] * 10 + value - '0';
                if (next > 1_000_000) return false;
                values[count - 1] = next;
            }
            else return false;
        }

        return true;
    }
}
