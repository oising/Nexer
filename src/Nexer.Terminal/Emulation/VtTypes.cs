using Nexer.Core;

namespace Nexer.Terminal.Emulation;

public enum MouseTrackingMode { None, X10, Normal, ButtonEvent, AnyEvent }

public enum MouseEncoding { Default, Utf8, Sgr, Urxvt }

/// <summary>Cursor shape requested by DECSCUSR (<c>CSI Ps SP q</c>).</summary>
public enum CursorShape { Default, BlinkingBlock, SteadyBlock, BlinkingUnderline, SteadyUnderline, BlinkingBar, SteadyBar }

public sealed record VtEmulatorOptions
{
    /// <summary>Lines kept for the primary screen's scrollback. 0 disables scrollback.</summary>
    public int ScrollbackLines { get; init; } = 2000;

    /// <summary>
    /// Re-wrap soft-wrapped lines of the primary screen and its scrollback when the width changes. When off, rows are
    /// truncated or padded instead.
    /// </summary>
    public bool ReflowOnResize { get; init; } = true;

    /// <summary>Treat East Asian ambiguous-width characters as double width.</summary>
    public bool AmbiguousIsWide { get; init; }

    /// <summary>Allow applications to set the clipboard with OSC 52. Off by default (security).</summary>
    public bool AllowClipboardWrite { get; init; }

    /// <summary>Colour reported for OSC 10 queries (default foreground).</summary>
    public (byte R, byte G, byte B) DefaultForeground { get; init; } = (0xcc, 0xcc, 0xcc);

    /// <summary>Colour reported for OSC 11 queries (default background).</summary>
    public (byte R, byte G, byte B) DefaultBackground { get; init; } = (0x0c, 0x0c, 0x0c);

    /// <summary>Largest OSC/DCS payload accepted; longer strings are dropped.</summary>
    public int MaxStringBytes { get; init; } = 65536;

    /// <summary>Largest screen (columns × rows) accepted by the constructor and <see cref="VtEmulator.Resize"/>.</summary>
    public int MaxCells { get; init; } = 1_000_000;

    /// <summary>
    /// Budget for multi-scalar cluster text retained by <see cref="VtEmulator.Screen"/>; clusters beyond it show U+FFFD.
    /// </summary>
    public int MaxClusterBytes { get; init; } = 1_048_576;

    /// <summary>Name reported by XTVERSION.</summary>
    public string VersionName { get; init; } = "Nexer.Terminal(1.0)";
}

/// <summary>
/// Event-free description of the state an input encoder needs (kept separate so encoders can be unit-tested
/// without an emulator).
/// </summary>
public readonly record struct TerminalInputModes(
    bool ApplicationCursorKeys = false,
    bool ApplicationKeypad = false,
    bool NewLineMode = false,
    MouseTrackingMode MouseTracking = MouseTrackingMode.None,
    MouseEncoding MouseEncoding = MouseEncoding.Default,
    bool FocusReporting = false,
    bool BracketedPaste = false,
    bool AlternateScroll = false);

/// <param name="Explicit">Saved by the application, rather than the initial state.</param>
/// <param name="AfterText">Right after printed text, so that blanks before it are spaces and not empty cells.</param>
internal readonly record struct SavedCursor(
    int Column, int Row, CellStyle Style, bool Origin, bool AutoWrap, bool WrapPending,
    byte G0, byte G1, byte G2, byte G3, int GlIndex, bool Explicit = false, bool AfterText = false);

/// <summary>Where the primary screen's cursor is while the alternate screen is shown.</summary>
internal readonly record struct PrimaryCursor(int Column, int Row, bool WrapPending);
