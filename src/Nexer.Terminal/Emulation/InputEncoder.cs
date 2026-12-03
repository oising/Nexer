using System.Text;
using Nexer.Input;

namespace Nexer.Terminal.Emulation;

public enum TerminalMouseAction { Press, Release, Motion, WheelUp, WheelDown, WheelLeft, WheelRight }

public enum TerminalMouseButton { None, Left, Middle, Right }

/// <summary>Translates Nexer input events into the byte sequences an xterm-compatible application expects.</summary>
public static class InputEncoder
{
    private static readonly byte[] Empty = [];

    public static byte[] EncodeKey(KeyEvent key, TerminalInputModes modes)
    {
        var mods = key.Modifiers;
        bool alt = (mods & (KeyModifiers.Alt | KeyModifiers.Meta)) != 0;
        bool ctrl = (mods & KeyModifiers.Ctrl) != 0;
        bool shift = (mods & KeyModifiers.Shift) != 0;
        int modifierParam = 1 + (shift ? 1 : 0) + (alt ? 2 : 0) + (ctrl ? 4 : 0);

        switch (key.Key)
        {
            case Key.Character:
                return EncodeCharacter(key.Char, ctrl, alt);
            case Key.Enter:
                return Prefixed(alt, modes.NewLineMode ? "\r\n" : "\r");
            case Key.Escape:
                return Prefixed(alt, "\e");
            case Key.Tab:
                return shift ? Ascii("\e[Z") : Prefixed(alt, "\t");
            case Key.BackTab:
                return Ascii("\e[Z");
            case Key.Backspace:
                return Prefixed(alt, ctrl ? "\b" : "\x7f");
            case Key.Up: return Cursor('A', modifierParam, modes);
            case Key.Down: return Cursor('B', modifierParam, modes);
            case Key.Right: return Cursor('C', modifierParam, modes);
            case Key.Left: return Cursor('D', modifierParam, modes);
            case Key.Home: return Cursor('H', modifierParam, modes);
            case Key.End: return Cursor('F', modifierParam, modes);
            case Key.Insert: return Tilde(2, modifierParam);
            case Key.Delete: return Tilde(3, modifierParam);
            case Key.PageUp: return Tilde(5, modifierParam);
            case Key.PageDown: return Tilde(6, modifierParam);
            case Key.F1: return Function('P', modifierParam);
            case Key.F2: return Function('Q', modifierParam);
            case Key.F3: return Function('R', modifierParam);
            case Key.F4: return Function('S', modifierParam);
            case Key.F5: return Tilde(15, modifierParam);
            case Key.F6: return Tilde(17, modifierParam);
            case Key.F7: return Tilde(18, modifierParam);
            case Key.F8: return Tilde(19, modifierParam);
            case Key.F9: return Tilde(20, modifierParam);
            case Key.F10: return Tilde(21, modifierParam);
            case Key.F11: return Tilde(23, modifierParam);
            case Key.F12: return Tilde(24, modifierParam);
            default: return Empty;
        }
    }

    private static byte[] EncodeCharacter(System.Text.Rune rune, bool ctrl, bool alt)
    {
        int value = rune.Value;
        if (ctrl)
        {
            int? control = value switch
            {
                >= 'a' and <= 'z' => value - 'a' + 1,
                >= 'A' and <= 'Z' => value - 'A' + 1,
                ' ' or '@' or '2' => 0,
                '[' or '3' => 0x1b,
                '\\' or '4' => 0x1c,
                ']' or '5' => 0x1d,
                '^' or '6' or '~' => 0x1e,
                '_' or '7' or '/' or '-' => 0x1f,
                '?' or '8' => 0x7f,
                _ => null,
            };
            if (control is { } c) return alt ? [0x1b, (byte)c] : [(byte)c];
        }

        Span<byte> utf8 = stackalloc byte[5];
        int offset = 0;
        if (alt) utf8[offset++] = 0x1b;
        offset += rune.EncodeToUtf8(utf8[offset..]);
        return utf8[..offset].ToArray();
    }

    private static byte[] Cursor(char final, int modifierParam, TerminalInputModes modes)
    {
        if (modifierParam > 1) return Ascii($"\e[1;{modifierParam}{final}");
        return Ascii(modes.ApplicationCursorKeys ? $"\eO{final}" : $"\e[{final}");
    }

    private static byte[] Tilde(int code, int modifierParam) =>
        Ascii(modifierParam > 1 ? $"\e[{code};{modifierParam}~" : $"\e[{code}~");

    private static byte[] Function(char final, int modifierParam) =>
        Ascii(modifierParam > 1 ? $"\e[1;{modifierParam}{final}" : $"\eO{final}");

    private static byte[] Prefixed(bool alt, string text) => Ascii(alt ? "\e" + text : text);

    private static byte[] Ascii(string text) => Encoding.ASCII.GetBytes(text);

    /// <summary>
    /// Encodes a mouse event at 0-based cell (<paramref name="x"/>, <paramref name="y"/>), or returns an empty
    /// array when the application's tracking mode does not want it.
    /// </summary>
    /// <param name="heldButton">For motion events, the button currently held (None for hover).</param>
    public static byte[] EncodeMouse(TerminalMouseAction action, TerminalMouseButton button, int x, int y,
        KeyModifiers modifiers, TerminalInputModes modes)
    {
        var tracking = modes.MouseTracking;
        if (tracking == MouseTrackingMode.None || x < 0 || y < 0) return Empty;
        if (tracking == MouseTrackingMode.X10)
        {
            if (action != TerminalMouseAction.Press) return Empty;
            modifiers = KeyModifiers.None;
        }
        else if (action == TerminalMouseAction.Motion)
        {
            if (tracking == MouseTrackingMode.Normal) return Empty;
            if (tracking == MouseTrackingMode.ButtonEvent && button == TerminalMouseButton.None) return Empty;
        }

        int code = action switch
        {
            TerminalMouseAction.WheelUp => 64,
            TerminalMouseAction.WheelDown => 65,
            TerminalMouseAction.WheelLeft => 66,
            TerminalMouseAction.WheelRight => 67,
            _ => button switch
            {
                TerminalMouseButton.Left => 0,
                TerminalMouseButton.Middle => 1,
                TerminalMouseButton.Right => 2,
                _ => 3,
            },
        };

        bool sgr = modes.MouseEncoding == MouseEncoding.Sgr;
        if (action == TerminalMouseAction.Release && !sgr) code = 3;
        if (action == TerminalMouseAction.Motion) code += 32;
        if ((modifiers & KeyModifiers.Shift) != 0) code += 4;
        if ((modifiers & (KeyModifiers.Alt | KeyModifiers.Meta)) != 0) code += 8;
        if ((modifiers & KeyModifiers.Ctrl) != 0) code += 16;

        switch (modes.MouseEncoding)
        {
            case MouseEncoding.Sgr:
                return Ascii($"\e[<{code};{x + 1};{y + 1}{(action == TerminalMouseAction.Release ? 'm' : 'M')}");
            case MouseEncoding.Urxvt:
                return Ascii($"\e[{code + 32};{x + 1};{y + 1}M");
            case MouseEncoding.Utf8:
                {
                    if (x + 33 > 2047 || y + 33 > 2047) return Empty;
                    var builder = new StringBuilder("\e[M");
                    builder.Append((char)(code + 32)).Append((char)(x + 33)).Append((char)(y + 33));
                    return Encoding.UTF8.GetBytes(builder.ToString());
                }
            default:
                if (x + 33 > 255 || y + 33 > 255) return Empty;
                return [0x1b, (byte)'[', (byte)'M', (byte)(code + 32), (byte)(x + 33), (byte)(y + 33)];
        }
    }

    /// <summary>
    /// Encodes pasted text: newlines become CR (as typed), and the text is wrapped in bracketed-paste markers when
    /// the application enabled mode 2004 (any embedded end marker is removed so the paste cannot escape).
    /// </summary>
    public static byte[] EncodePaste(string text, TerminalInputModes modes)
    {
        text = text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');
        if (!modes.BracketedPaste) return Encoding.UTF8.GetBytes(text.Replace("\e", string.Empty, StringComparison.Ordinal));
        text = text.Replace("\e[201~", string.Empty, StringComparison.Ordinal);
        return Encoding.UTF8.GetBytes("\e[200~" + text + "\e[201~");
    }

    public static byte[] EncodeFocus(bool focused, TerminalInputModes modes) =>
        modes.FocusReporting ? Ascii(focused ? "\e[I" : "\e[O") : Empty;

    /// <summary>Arrow keys sent for a wheel notch when alternate scroll (1007) applies.</summary>
    public static byte[] EncodeAlternateScroll(bool up, int lines, TerminalInputModes modes)
    {
        var one = Cursor(up ? 'A' : 'B', 1, modes);
        var result = new byte[one.Length * lines];
        for (int i = 0; i < lines; i++) one.CopyTo(result, i * one.Length);
        return result;
    }
}
