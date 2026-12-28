using System.Text;
using Nexer.Core;
using Nexer.Input;
using Nexer.Terminal.Emulation;
using Nexer.Terminal.Pty;
using Nexer.Ui;

namespace Nexer.Terminal;

/// <summary>
/// A terminal emulator control. Bind <see cref="Session"/> to a <see cref="TerminalSession"/> (whose lifetime the
/// owner controls), or set <see cref="Command"/>/<see cref="Arguments"/> to start a child on a pseudo-terminal the
/// first time the control is shown (disposed when it is detached).
/// </summary>
/// <remarks>
/// While focused it sends every key to the child. Shift+PgUp/PgDn/Home/End and the mouse wheel scroll back
/// through history (the wheel is forwarded instead when the application tracks the mouse); dragging selects text
/// unless the application tracks the mouse (hold Shift to select anyway).
/// </remarks>
public class Terminal : Widget
{
    private TerminalSession? session;
    private bool ownsSession, startRequested, exitDelivered;
    private int updatePending, startGeneration;
    private Application? uiApplication;
    private string command = string.Empty, arguments = string.Empty, title = string.Empty;
    private string? workingDirectory;
    private bool closeOnExit, isRunning;
    private int? exitCode;
    private int scrollOffset;
    private TerminalMouseButton heldButton;
    private (int Line, int Column)? selectionAnchor, selectionEnd;
    private TerminalBuffer? selectionBuffer;
    private long selectionDiscarded, selectionResize;
    private bool selecting;

    public Terminal()
    {
        TabStop = true;
    }

    /// <summary>The session displayed and driven by this control.</summary>
    public TerminalSession? Session
    {
        get => session;
        set
        {
            if (ReferenceEquals(session, value)) return;
            // An explicit session supersedes any PTY startup still in flight.
            startGeneration++;
            Detach(disposeOwned: true);
            session = value;
            ownsSession = false;
            if (value is not null) AttachSession(value);
            Invalidate();
            OnPropertyChanged();
        }
    }

    /// <summary>Program to run when no <see cref="Session"/> is supplied.</summary>
    public string Command
    {
        get => command;
        set => SetProperty(ref command, value ?? string.Empty);
    }

    /// <summary>Command-line arguments for <see cref="Command"/> (split like a shell: spaces, quotes).</summary>
    public string Arguments
    {
        get => arguments;
        set => SetProperty(ref arguments, value ?? string.Empty);
    }

    public string? WorkingDirectory
    {
        get => workingDirectory;
        set => SetProperty(ref workingDirectory, value);
    }

    /// <summary>Close the containing window when the child exits.</summary>
    public bool CloseOnExit
    {
        get => closeOnExit;
        set => SetProperty(ref closeOnExit, value);
    }

    /// <summary>Lines of history for sessions this control creates.</summary>
    public int ScrollbackLines { get; set; } = 2000;

    /// <summary>Allow OSC 52 clipboard writes for sessions this control creates.</summary>
    public bool AllowClipboardWrite { get; set; }

    /// <summary>The window title most recently set by the application (OSC 0/2).</summary>
    public string Title
    {
        get => title;
        private set => SetProperty(ref title, value);
    }

    public bool IsRunning
    {
        get => isRunning;
        private set => SetProperty(ref isRunning, value);
    }

    public int? ExitCode
    {
        get => exitCode;
        private set => SetProperty(ref exitCode, value);
    }

    /// <summary>Lines scrolled back from the live screen (0 = following output).</summary>
    public int ScrollOffset
    {
        get => scrollOffset;
        set
        {
            int max = 0;
            if (session is { } s)
            {
                lock (s.SyncRoot) max = s.Emulator.IsAlternateScreen ? 0 : s.Emulator.Buffer.ScrollbackCount;
            }

            if (SetProperty(ref scrollOffset, Math.Clamp(value, 0, max))) Invalidate();
        }
    }

    /// <summary>Text of the current mouse selection, or empty.</summary>
    public string SelectedText { get; private set; } = string.Empty;

    /// <summary>Raised on the UI thread when a mouse selection completes (e.g. to copy it).</summary>
    public event EventHandler<string>? TextSelected;

    /// <summary>Raised on the UI thread when the child exits.</summary>
    public event EventHandler<int>? Exited;

    /// <summary>Raised on the UI thread for OSC 52 clipboard writes (only when allowed).</summary>
    public event EventHandler<string>? ClipboardWrite;

    /// <summary>Raised on the UI thread when the session fails to start.</summary>
    public event EventHandler<Exception>? StartFailed;

    /// <summary>Sends text to the child as if typed.</summary>
    public void Send(string text) => session?.Send(text);

    /// <summary>Delivers focus-in/out reports (mode 1004); called by <see cref="TerminalWindow"/>.</summary>
    public void NotifyFocus(bool focused)
    {
        if (session is null) return;
        session.Send(InputEncoder.EncodeFocus(focused, Modes()));
    }

    // The host window gaining or losing focus is reported to the child when this terminal has the keyboard.
    private void OnHostFocusChanged(object? sender, EventArgs e)
    {
        if (sender is Application app && ReferenceEquals(app.FocusedWidget, this)) NotifyFocus(app.HostFocused);
    }

    protected override void OnAttachedToTree()
    {
        base.OnAttachedToTree();
        // Cached for session callbacks raised on background threads; refreshed on every attachment so a control
        // moved to another application never posts to the previous one.
        uiApplication = Application;
        Volatile.Write(ref updatePending, 0);
        if (uiApplication is not null)
        {
            uiApplication.Exiting += OnApplicationExiting;
            uiApplication.HostFocusChanged += OnHostFocusChanged;
        }
    }

    protected override void OnDetachedFromTree()
    {
        if (uiApplication is not null)
        {
            uiApplication.Exiting -= OnApplicationExiting;
            uiApplication.HostFocusChanged -= OnHostFocusChanged;
        }
        uiApplication = null;
        // Any owned process is disposed below; a later re-attach starts Command afresh.
        startGeneration++;
        startRequested = false;
        Detach(disposeOwned: true);
        base.OnDetachedFromTree();
    }

    // Shutdown does not close windows, so owned processes (and startups still in flight) are released here.
    private void OnApplicationExiting(object? sender, EventArgs e)
    {
        startGeneration++;
        Detach(disposeOwned: true);
    }

    // Fits the session to the control, keeping a scrolled-back view and the selection on their text.
    private void ResizeSession()
    {
        if (session is not { } target || Width <= 0 || Height <= 0) return;
        int offset = scrollOffset;
        bool narrowed = false; // rows were cut at the right rather than wrapped
        target.Resize(Width, Height, () =>
        {
            var emulator = target.Emulator;
            SyncSelection(emulator.Buffer);
            narrowed = Width < emulator.Columns && (emulator.IsAlternateScreen || !emulator.ReflowOnResize);
            // The scroll position is that of the primary screen, which also reflows behind the alternate one.
            var top = new BufferPosition(Math.Max(0, emulator.PrimaryBuffer.ScrollbackCount - scrollOffset), 0);
            if (emulator.IsAlternateScreen) return [top];
            TrimSelectionEnd(emulator.Buffer);
            return selectionAnchor is { } anchor && selectionEnd is { } end
                ? [top, new(anchor.Line, anchor.Column), new(end.Line, end.Column)]
                : [top];
        },
        positions =>
        {
            var emulator = target.Emulator;
            var buffer = emulator.Buffer;
            int history = emulator.PrimaryBuffer.ScrollbackCount;
            if (offset > 0) offset = Math.Clamp(history - positions[0].Line, 0, history);

            bool cut = narrowed;
            selectionResize = buffer.ResizeGeneration;
            if (emulator.IsAlternateScreen)
            {
                // It does not reflow; rows it lost at the top are in DiscardedLines.
                cut |= buffer.DiscardedLines != selectionDiscarded;
                SyncSelection(buffer);
            }
            else
            {
                selectionDiscarded = buffer.DiscardedLines;
                if (positions.Length == 3)
                {
                    SetSelection((positions[1].Line, positions[1].Column), (positions[2].Line, positions[2].Column));
                    cut |= positions[1].Line < 0 || positions[2].Line < 0;
                }
            }

            cut |= CutSelection(buffer, narrowed);
            if (cut) RefreshSelectedText();
        });
        if (SetProperty(ref scrollOffset, offset, nameof(ScrollOffset))) Invalidate();
    }

    // An end in the padding of a wrapped line would move to the first character of the next row, selecting it too.
    private void TrimSelectionEnd(TerminalBuffer buffer)
    {
        if (selectionAnchor is not { } anchor || selectionEnd is not { } end) return;
        bool reversed = Compare(anchor, end) > 0;
        var last = reversed ? anchor : end;
        if (last.Line >= buffer.ScrollbackCount + buffer.Rows) return;
        var line = buffer.GetCombined(last.Line);
        if (!line.Wrapped || last.Column < line.ContentLength) return;
        last.Column = line.ContentLength - 1;
        if (Compare(reversed ? end : anchor, last) > 0) ResetSelection(); // nothing but padding
        else if (reversed) selectionAnchor = last;
        else selectionEnd = last;
    }

    // Rows below the cursor are cut when the screen gets shorter, and columns when it gets narrower without reflow.
    private bool CutSelection(TerminalBuffer buffer, bool narrowed)
    {
        if (selectionAnchor is not { } anchor || selectionEnd is not { } end) return false;
        int lines = buffer.ScrollbackCount + buffer.Rows;
        bool reversed = Compare(anchor, end) > 0;
        var (first, last) = reversed ? (end, anchor) : (anchor, end);
        if (last.Line >= lines) last = (lines - 1, int.MaxValue);
        if (narrowed && first.Line < lines && first.Column >= buffer.GetCombined(first.Line).Length) first = (first.Line + 1, 0);
        if (narrowed) last.Column = Math.Min(last.Column, buffer.GetCombined(last.Line).Length - 1);
        if (Compare(first, last) > 0)
        {
            ResetSelection();
            return true;
        }

        var (newAnchor, newEnd) = reversed ? (last, first) : (first, last);
        if (newAnchor == anchor && newEnd == end) return false;
        (selectionAnchor, selectionEnd) = (newAnchor, newEnd);
        return true;
    }

    // Text that a resize removed is no longer selected.
    private void RefreshSelectedText()
    {
        if (selecting || selectionAnchor is null || SelectedText.Length == 0) return;
        string text = ExtractSelection();
        if (text.Length == 0) ResetSelection();
        else SelectedText = text;
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        ResizeSession();
    }

    protected override void Draw(DrawContext context)
    {
        if (session is null)
        {
            context.Clear(default);
            CursorVisible = false;
            if (!startRequested && !string.IsNullOrWhiteSpace(Command)) _ = StartOwnedSessionAsync();
            return;
        }

        if (Width > 0 && Height > 0 && (session.Emulator.Columns != Width || session.Emulator.Rows != Height))
        {
            ResizeSession();
        }

        if (!exitDelivered && session.HasExited)
        {
            var exited = session;
            Post(() => HandleExit(exited, exited.ExitCode ?? -1));
        }
        else if (session.Title != Title)
        {
            Post(() => { if (session is not null) Title = session.Title; });
        }

        Span<Rune> runes = stackalloc Rune[CellSurface.MaxClusterScalars + 1];
        lock (session.SyncRoot)
        {
            var emulator = session.Emulator;
            var buffer = emulator.Buffer;
            SyncSelection(buffer);
            int history = emulator.IsAlternateScreen ? 0 : buffer.ScrollbackCount;
            int offset = Math.Min(scrollOffset, history);
            int top = history - offset;
            var (selStart, selEnd) = SelectionRange();

            for (int y = 0; y < Height; y++)
            {
                int lineIndex = top + y;
                if (y >= buffer.Rows)
                {
                    context.Fill(0, y, Width, 1, new Rune(' '), default);
                    continue;
                }

                var line = buffer.GetCombined(lineIndex);
                int x = 0;
                for (; x < Width && x < line.Length; x++)
                {
                    ref readonly var cell = ref line.Cells[x];
                    if (cell.IsContinuation) continue;
                    var style = cell.Style;
                    bool selected = selStart is not null && Compare((lineIndex, x), selStart.Value) >= 0
                        && Compare((lineIndex, x), selEnd!.Value) <= 0;
                    if (emulator.ReverseVideo ^ selected) style = style with { Flags = style.Flags ^ CellStyleFlags.Inverse };
                    int width = cell.IsWide && x + 1 < line.Length ? 2 : 1;
                    int count = 0;
                    if (cell.Cluster is { } text)
                    {
                        foreach (var rune in text.EnumerateRunes())
                        {
                            if (count == runes.Length) break;
                            runes[count++] = rune;
                        }
                    }
                    else
                    {
                        runes[count++] = cell.Rune;
                    }

                    context.PutCluster(x, y, runes[..count], width, style);
                }

                if (x < Width)
                {
                    var blank = emulator.ReverseVideo ? new CellStyle(Flags: CellStyleFlags.Inverse) : default;
                    context.Fill(x, y, Width - x, 1, new Rune(' '), blank);
                }
            }

            int cursorLine = emulator.CursorRow + offset;
            CursorVisible = emulator.CursorVisible && !session.HasExited && cursorLine < Height
                && emulator.CursorColumn < Width;
            CursorX = emulator.CursorColumn;
            CursorY = cursorLine;
        }
    }

    /// <summary>
    /// Key that leaves the terminal and opens the menu bar. Every other key goes to the running child, ahead of
    /// menu accelerators and window shortcuts such as Ctrl+W and F6.
    /// </summary>
    public KeyEvent EscapeKey { get; set; } = new(Key.F10, default, KeyModifiers.Shift);

    internal bool IsEscapeKey(KeyEvent key) =>
        key.Key == EscapeKey.Key && key.Modifiers == EscapeKey.Modifiers &&
        (key.Key != Key.Character || key.Char == EscapeKey.Char);

    protected override bool CapturesKey(KeyEvent key) => IsRunning;

    protected override void OnKeypress(KeyEvent key)
    {
        if (IsEscapeKey(key) && Application is { } app)
        {
            app.ExecuteCommand(Nexer.Ui.Command.Menu);
            return;
        }

        ProcessKey(key);
    }

    internal void ProcessKey(KeyEvent key)
    {
        if (session is null || session.HasExited)
        {
            base.OnKeypress(key);
            return;
        }

        bool primaryScreen;
        lock (session.SyncRoot) primaryScreen = !session.Emulator.IsAlternateScreen;
        if (primaryScreen && key.Modifiers == KeyModifiers.Shift)
        {
            switch (key.Key)
            {
                case Key.PageUp: ScrollOffset += Math.Max(1, Height - 1); return;
                case Key.PageDown: ScrollOffset -= Math.Max(1, Height - 1); return;
                case Key.Home: ScrollOffset = int.MaxValue; return;
                case Key.End: ScrollOffset = 0; return;
            }
        }

        ScrollOffset = 0;
        ClearSelection();
        session.Send(InputEncoder.EncodeKey(key, Modes()));
    }

    protected override void OnPaste(string text)
    {
        if (session is null || session.HasExited) return;
        ScrollOffset = 0;
        session.Send(InputEncoder.EncodePaste(text, Modes()));
    }

    protected override void OnMouseDown(UiMouseEvent mouse)
    {
        if (session is null) return;
        var modes = Modes();
        if (mouse.IsWheelUp || mouse.IsWheelDown)
        {
            bool up = mouse.IsWheelUp;
            if (modes.MouseTracking != MouseTrackingMode.None)
            {
                Forward(up ? TerminalMouseAction.WheelUp : TerminalMouseAction.WheelDown, TerminalMouseButton.None, mouse, modes);
            }
            else if (modes.AlternateScroll)
            {
                session.Send(InputEncoder.EncodeAlternateScroll(up, 3, modes));
            }
            else
            {
                ScrollOffset += up ? 3 : -3;
            }

            return;
        }

        var button = Map(mouse.Button);
        if (Tracks(modes, mouse))
        {
            heldButton = button;
            Forward(TerminalMouseAction.Press, button, mouse, modes);
            return;
        }

        if (button == TerminalMouseButton.Left)
        {
            ClearSelection();
            selectionAnchor = selectionEnd = ToBufferPosition(mouse.X, mouse.Y);
            selecting = true;
            Invalidate();
        }
    }

    protected override void OnMouseMotion(UiMouseEvent mouse)
    {
        if (session is null) return;
        var modes = Modes();
        if (selecting)
        {
            selectionEnd = ToBufferPosition(Math.Clamp(mouse.X, 0, Math.Max(0, Width - 1)), Math.Clamp(mouse.Y, 0, Math.Max(0, Height - 1)));
            Invalidate();
            return;
        }

        if (mouse.X < 0 || mouse.Y < 0 || mouse.X >= Width || mouse.Y >= Height) return;
        if (Tracks(modes, mouse)) Forward(TerminalMouseAction.Motion, heldButton, mouse, modes);
    }

    protected override void OnMouseUp(UiMouseEvent mouse)
    {
        if (session is null) return;
        if (selecting)
        {
            selecting = false;
            SelectedText = ExtractSelection();
            if (SelectedText.Length > 0) TextSelected?.Invoke(this, SelectedText);
            else ClearSelection();
            return;
        }

        var modes = Modes();
        // A forwarded press always gets its release (even if Shift is now held), clamped to the terminal.
        if (heldButton != TerminalMouseButton.None || Tracks(modes, mouse))
        {
            var button = heldButton != TerminalMouseButton.None ? heldButton : Map(mouse.Button);
            var clamped = mouse with { X = Math.Clamp(mouse.X, 0, Math.Max(0, Width - 1)), Y = Math.Clamp(mouse.Y, 0, Math.Max(0, Height - 1)) };
            if (modes.MouseTracking != MouseTrackingMode.None) Forward(TerminalMouseAction.Release, button, clamped, modes);
        }

        heldButton = TerminalMouseButton.None;
    }

    private static bool Tracks(TerminalInputModes modes, UiMouseEvent mouse) =>
        modes.MouseTracking != MouseTrackingMode.None && (mouse.Modifiers & KeyModifiers.Shift) == 0;

    private void Forward(TerminalMouseAction action, TerminalMouseButton button, UiMouseEvent mouse, TerminalInputModes modes) =>
        session?.Send(InputEncoder.EncodeMouse(action, button, mouse.X, mouse.Y, mouse.Modifiers, modes));

    private static TerminalMouseButton Map(MouseButton button) => button switch
    {
        MouseButton.Left => TerminalMouseButton.Left,
        MouseButton.Middle => TerminalMouseButton.Middle,
        MouseButton.Right => TerminalMouseButton.Right,
        _ => TerminalMouseButton.None,
    };

    private TerminalInputModes Modes()
    {
        if (session is null) return default;
        lock (session.SyncRoot) return session.Emulator.InputModes;
    }

    // Selection positions are in combined (scrollback + screen) line coordinates so they survive scrolling.
    private (int Line, int Column) ToBufferPosition(int x, int y)
    {
        lock (session!.SyncRoot)
        {
            var emulator = session.Emulator;
            SyncSelection(emulator.Buffer);
            int history = emulator.IsAlternateScreen ? 0 : emulator.Buffer.ScrollbackCount;
            return (history - Math.Min(scrollOffset, history) + y, x);
        }
    }

    // Keeps selection endpoints on the same text when the bounded history drops lines from its front, and drops
    // the selection when its text is gone or the emulator switched screens. Call under the session's SyncRoot.
    private void SyncSelection(TerminalBuffer buffer)
    {
        long discarded = buffer.DiscardedLines;
        if (selectionAnchor is not { } anchor || selectionEnd is not { } end)
        {
            selectionBuffer = buffer;
            selectionDiscarded = discarded;
            selectionResize = buffer.ResizeGeneration;
            return;
        }

        // A resize that did not go through ResizeSession cut the text or moved it to unknown positions.
        if (!ReferenceEquals(buffer, selectionBuffer) || buffer.ResizeGeneration != selectionResize)
        {
            ResetSelection();
            selectionBuffer = buffer;
            selectionDiscarded = discarded;
            selectionResize = buffer.ResizeGeneration;
            return;
        }

        if (discarded == selectionDiscarded) return;
        int shift = (int)Math.Min(int.MaxValue, discarded - selectionDiscarded);
        selectionDiscarded = discarded;
        SetSelection((anchor.Line - shift, anchor.Column), (end.Line - shift, end.Column));
    }

    // Lines before the start of the history are gone: the selection is cut there, or dropped when nothing is left.
    private void SetSelection((int Line, int Column) anchor, (int Line, int Column) end)
    {
        if (anchor.Line < 0 && end.Line < 0)
        {
            ResetSelection();
            return;
        }

        selectionAnchor = anchor.Line < 0 ? (0, 0) : anchor;
        selectionEnd = end.Line < 0 ? (0, 0) : end;
    }

    private void ResetSelection()
    {
        selectionAnchor = selectionEnd = null;
        selecting = false;
        SelectedText = string.Empty;
    }

    private static int Compare((int Line, int Column) a, (int Line, int Column) b) =>
        a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column);

    private ((int Line, int Column)? Start, (int Line, int Column)? End) SelectionRange()
    {
        if (selectionAnchor is not { } a || selectionEnd is not { } b || a == b && !selecting && SelectedText.Length == 0) return (null, null);
        return Compare(a, b) <= 0 ? (a, b) : (b, a);
    }

    private string ExtractSelection()
    {
        if (session is null) return string.Empty;
        var builder = new StringBuilder();
        lock (session.SyncRoot)
        {
            var buffer = session.Emulator.Buffer;
            SyncSelection(buffer);
            var (start, end) = SelectionRange();
            if (start is null || end is null) return string.Empty;
            int total = (session.Emulator.IsAlternateScreen ? 0 : buffer.ScrollbackCount) + buffer.Rows;
            for (int lineIndex = start.Value.Line; lineIndex <= end.Value.Line && lineIndex < total; lineIndex++)
            {
                var line = buffer.GetCombined(lineIndex);
                int from = lineIndex == start.Value.Line ? start.Value.Column : 0;
                int to = lineIndex == end.Value.Line ? Math.Min(end.Value.Column, line.ContentLength - 1) : line.ContentLength - 1;
                var row = new StringBuilder();
                for (int x = from; x <= to; x++) row.Append(line.Cells[x].Text);
                builder.Append(line.Wrapped && lineIndex != end.Value.Line ? row.ToString() : row.ToString().TrimEnd());
                if (lineIndex != end.Value.Line && !line.Wrapped) builder.Append('\n');
            }
        }

        return builder.ToString();
    }

    private void ClearSelection()
    {
        if (selectionAnchor is null && SelectedText.Length == 0) return;
        selectionAnchor = selectionEnd = null;
        selecting = false;
        SelectedText = string.Empty;
        Invalidate();
    }

    private async Task StartOwnedSessionAsync()
    {
        startRequested = true;
        int generation = startGeneration;
        var app = uiApplication;
        TerminalSession? started = null;
        try
        {
            var info = new PtyStartInfo
            {
                Command = Command,
                Arguments = SplitArguments(Arguments),
                WorkingDirectory = WorkingDirectory,
                Columns = Math.Max(1, Width),
                Rows = Math.Max(1, Height),
            };
            var options = new VtEmulatorOptions { ScrollbackLines = ScrollbackLines, AllowClipboardWrite = AllowClipboardWrite };
            started = await TerminalSession.StartAsync(info, options).ConfigureAwait(false);
            if (app is null) { started.Dispose(); return; }
            // Settled by the UI thread (adopted or not) or by application exit, after which posted work never runs.
            var adoption = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            void Abandon(object? sender, EventArgs e) => adoption.TrySetResult(false);
            app.Exiting += Abandon;
            try
            {
                if (!app.IsRunning) adoption.TrySetResult(false);
                else app.Post(() =>
                {
                    // Discard the process if the control was detached, moved or given another session meanwhile.
                    if (adoption.Task.IsCompleted || generation != startGeneration || session is not null ||
                        !IsAttachedToTree || !ReferenceEquals(Application, app))
                    {
                        adoption.TrySetResult(false);
                        return;
                    }

                    Session = started;
                    ownsSession = true;
                    adoption.TrySetResult(true);
                });
                if (!await adoption.Task.ConfigureAwait(false)) started.Dispose();
            }
            finally
            {
                app.Exiting -= Abandon;
            }
        }
        catch (Exception e)
        {
            started?.Dispose();
            if (app is not null && generation == startGeneration) app.Post(() => StartFailed?.Invoke(this, e));
        }
    }

    private void AttachSession(TerminalSession value)
    {
        value.Updated += OnSessionUpdated;
        value.TitleChanged += OnSessionUpdated;
        value.Exited += OnSessionExited;
        value.ClipboardWrite += OnSessionClipboard;
        exitDelivered = false;
        Title = value.Title;
        IsRunning = !value.HasExited;
        ExitCode = value.ExitCode;
        scrollOffset = 0;
        ResizeSession();
        // Delivered here if there is an application, otherwise by the first Draw.
        if (value.HasExited) Post(() => HandleExit(value, value.ExitCode ?? -1));
        Invalidate();
    }

    private void Detach(bool disposeOwned)
    {
        if (session is null) return;
        session.Updated -= OnSessionUpdated;
        session.TitleChanged -= OnSessionUpdated;
        session.Exited -= OnSessionExited;
        session.ClipboardWrite -= OnSessionClipboard;
        if (disposeOwned && ownsSession) session.Dispose();
        session = null;
        ownsSession = false;
        exitDelivered = false;
        ClearSelection();
        Title = string.Empty;
        IsRunning = false;
        ExitCode = null;
        scrollOffset = 0;
    }

    private void OnSessionUpdated(object? sender, EventArgs e)
    {
        // Before the control has an application the first Draw renders current state anyway.
        var app = uiApplication ?? Application;
        if (app is null || Interlocked.Exchange(ref updatePending, 1) != 0) return;
        app.Post(() =>
        {
            Volatile.Write(ref updatePending, 0);
            if (session is not null) Title = session.Title;
            Invalidate();
        });
    }

    private void OnSessionExited(object? sender, int code) => Post(() =>
    {
        if (sender is TerminalSession exited) HandleExit(exited, code);
    });

    private void OnSessionClipboard(object? sender, string text) => Post(() =>
    {
        // Ignore writes queued by a session that has since been replaced or cleared.
        if (ReferenceEquals(sender, session)) ClipboardWrite?.Invoke(this, text);
    });

    // Delivers a session's exit once, and only while it is still the displayed session.
    private void HandleExit(TerminalSession exited, int code)
    {
        if (!ReferenceEquals(exited, session) || exitDelivered) return;
        exitDelivered = true;
        IsRunning = false;
        ExitCode = code;
        Invalidate();
        Exited?.Invoke(this, code);
        if (CloseOnExit) Window?.Close();
    }

    private void Post(Action action)
    {
        var app = uiApplication ?? Application;
        if (app is null) return;
        app.Post(action);
    }

    /// <summary>Splits a command line into arguments (whitespace separated; single or double quotes group).</summary>
    public static IReadOnlyList<string> SplitArguments(string? commandLine)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(commandLine)) return result;
        var current = new StringBuilder();
        char quote = '\0';
        bool any = false;
        foreach (char c in commandLine)
        {
            if (quote != '\0')
            {
                if (c == quote) quote = '\0';
                else current.Append(c);
            }
            else if (c is '"' or '\'')
            {
                quote = c;
                any = true;
            }
            else if (char.IsWhiteSpace(c))
            {
                if (any || current.Length > 0) result.Add(current.ToString());
                current.Clear();
                any = false;
            }
            else
            {
                current.Append(c);
            }
        }

        if (any || current.Length > 0) result.Add(current.ToString());
        return result;
    }
}
