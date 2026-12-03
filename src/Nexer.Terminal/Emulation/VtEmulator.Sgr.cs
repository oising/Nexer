using System.Text;
using Nexer.Core;

namespace Nexer.Terminal.Emulation;

public sealed partial class VtEmulator
{
    private void ApplySgr(ReadOnlySpan<byte> bytes)
    {
        Span<int> values = stackalloc int[32];
        Span<byte> separators = stackalloc byte[32];
        values.Fill(-1);
        int count = 1;
        separators[0] = 0;
        foreach (byte value in bytes)
        {
            if (value is (byte)';' or (byte)':')
            {
                if (count == values.Length) return;
                separators[count++] = value;
            }
            else if (value is >= (byte)'0' and <= (byte)'9')
            {
                int next = Math.Max(0, values[count - 1]) * 10 + value - '0';
                if (next > 1_000_000) return;
                values[count - 1] = next;
            }
            else return;
        }

        for (int i = 0; i < count; i++)
        {
            int code = Math.Max(0, values[i]);
            int end = i + 1;
            while (end < count && separators[end] == (byte)':') end++;
            if (end > i + 1)
            {
                ApplyColonSgr(code, values[(i + 1)..end]);
                i = end - 1;
                continue;
            }

            if (code is 38 or 48)
            {
                int needed = i + 1 < count ? values[i + 1] switch { 5 => 2, 2 => 4, _ => 0 } : 0;
                if (needed == 0 || count - i - 1 < needed) return;
                if (!TryColor(values.Slice(i + 1, needed), out TerminalColor color)) return;
                SetColor(code, color);
                i += needed;
                continue;
            }

            if (code is 58) return; // underline colour (not representable) consumes the rest

            CellStyleFlags flags = CurrentStyle.Flags;
            switch (code)
            {
                case 0: CurrentStyle = default; break;
                case 1: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Bold }; break;
                case 2: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Faint }; break;
                case 3: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Italic }; break;
                case 4: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Underline }; break;
                case 5 or 6: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Blink }; break;
                case 7: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Inverse }; break;
                case 8: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Conceal }; break;
                case 9: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Strike }; break;
                case 21: CurrentStyle = CurrentStyle with { Flags = flags | CellStyleFlags.Underline }; break;
                case 22: CurrentStyle = CurrentStyle with { Flags = flags & ~(CellStyleFlags.Bold | CellStyleFlags.Faint) }; break;
                case 23: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Italic }; break;
                case 24: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Underline }; break;
                case 25: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Blink }; break;
                case 27: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Inverse }; break;
                case 28: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Conceal }; break;
                case 29: CurrentStyle = CurrentStyle with { Flags = flags & ~CellStyleFlags.Strike }; break;
                case 39: CurrentStyle = CurrentStyle with { Foreground = default }; break;
                case 49: CurrentStyle = CurrentStyle with { Background = default }; break;
                case >= 30 and <= 37: CurrentStyle = CurrentStyle with { Foreground = TerminalColor.Indexed((byte)(code - 30)) }; break;
                case >= 40 and <= 47: CurrentStyle = CurrentStyle with { Background = TerminalColor.Indexed((byte)(code - 40)) }; break;
                case >= 90 and <= 97: CurrentStyle = CurrentStyle with { Foreground = TerminalColor.Indexed((byte)(code - 90 + 8)) }; break;
                case >= 100 and <= 107: CurrentStyle = CurrentStyle with { Background = TerminalColor.Indexed((byte)(code - 100 + 8)) }; break;
            }
        }
    }

    private void ApplyColonSgr(int code, scoped ReadOnlySpan<int> parts)
    {
        if (code == 4 && parts.Length == 1)
        {
            CurrentStyle = CurrentStyle with
            {
                Flags = parts[0] == 0 ? CurrentStyle.Flags & ~CellStyleFlags.Underline
                    : CurrentStyle.Flags | CellStyleFlags.Underline
            };
        }
        else if (code is 38 or 48)
        {
            Span<int> normalized = stackalloc int[4];
            if (parts.Length >= 5 && parts[0] == 2)
            {
                // 38:2:<colour-space>:r:g:b[:...]
                normalized[0] = 2;
                parts.Slice(2, 3).CopyTo(normalized[1..]);
                parts = normalized;
            }

            if (TryColor(parts, out TerminalColor color)) SetColor(code, color);
        }
    }

    private static bool TryColor(ReadOnlySpan<int> parts, out TerminalColor color)
    {
        color = default;
        if (parts.Length == 2 && parts[0] == 5 && parts[1] is >= 0 and <= 255)
        {
            color = TerminalColor.Indexed((byte)parts[1]);
            return true;
        }

        if (parts.Length == 4 && parts[0] == 2 &&
            parts[1] is >= 0 and <= 255 && parts[2] is >= 0 and <= 255 && parts[3] is >= 0 and <= 255)
        {
            color = TerminalColor.Rgb((byte)parts[1], (byte)parts[2], (byte)parts[3]);
            return true;
        }

        return false;
    }

    private void SetColor(int code, TerminalColor color)
    {
        CurrentStyle = code == 38 ? CurrentStyle with { Foreground = color }
            : CurrentStyle with { Background = color };
    }

    private void DispatchOsc(ReadOnlySpan<byte> payload)
    {
        string text = Encoding.UTF8.GetString(payload);
        int separator = text.IndexOf(';');
        string command = separator < 0 ? text : text[..separator];
        string argument = separator < 0 ? string.Empty : text[(separator + 1)..];
        if (!int.TryParse(command, out int code)) return;

        switch (code)
        {
            case 0: SetTitle(argument, icon: true, window: true); break;
            case 1: SetTitle(argument, icon: true, window: false); break;
            case 2: SetTitle(argument, icon: false, window: true); break;
            case 4: QueryPalette(argument); break;
            case 10 or 11 or 12: QueryDynamicColors(code, argument); break;
            case 52: SetClipboard(argument); break;
        }
    }

    private void SetTitle(string title, bool icon, bool window)
    {
        title = SanitizeTitle(title);
        if (icon) IconTitle = title;
        if (window && title != Title)
        {
            Title = title;
            TitleChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private static string SanitizeTitle(string title)
    {
        if (title.Length > 256) title = title[..256];
        foreach (char c in title)
        {
            if (char.IsControl(c)) return new string([.. title.Where(ch => !char.IsControl(ch))]);
        }

        return title;
    }

    private void QueryPalette(string argument)
    {
        var parts = argument.Split(';');
        for (int i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i + 1] == "?" && int.TryParse(parts[i], out int index) && index is >= 0 and <= 255)
            {
                var (r, g, b) = Palette(index);
                Reply($"\e]4;{index};{RgbSpec(r, g, b)}\e\\");
            }
        }
    }

    private void QueryDynamicColors(int code, string argument)
    {
        foreach (var part in argument.Split(';'))
        {
            if (code > 12) break;
            if (part == "?")
            {
                var (r, g, b) = code == 11 ? options.DefaultBackground : options.DefaultForeground;
                Reply($"\e]{code};{RgbSpec(r, g, b)}\e\\");
            }

            code++;
        }
    }

    private static string RgbSpec(byte r, byte g, byte b) => $"rgb:{r:x2}{r:x2}/{g:x2}{g:x2}/{b:x2}{b:x2}";

    /// <summary>The standard xterm 256-colour palette.</summary>
    public static (byte R, byte G, byte B) Palette(int index)
    {
        ReadOnlySpan<byte> basic =
        [
            0, 0, 0, 205, 0, 0, 0, 205, 0, 205, 205, 0, 0, 0, 238, 205, 0, 205, 0, 205, 205, 229, 229, 229,
            127, 127, 127, 255, 0, 0, 0, 255, 0, 255, 255, 0, 92, 92, 255, 255, 0, 255, 0, 255, 255, 255, 255, 255,
        ];
        if (index < 16) return (basic[index * 3], basic[index * 3 + 1], basic[index * 3 + 2]);
        if (index < 232)
        {
            int n = index - 16;
            static byte Level(int v) => (byte)(v == 0 ? 0 : 55 + v * 40);
            return (Level(n / 36), Level(n / 6 % 6), Level(n % 6));
        }

        byte gray = (byte)(8 + (index - 232) * 10);
        return (gray, gray, gray);
    }

    private void SetClipboard(string argument)
    {
        if (!options.AllowClipboardWrite) return;
        int separator = argument.IndexOf(';');
        if (separator < 0) return;
        string data = argument[(separator + 1)..];
        if (data == "?") return;
        try
        {
            ClipboardWrite?.Invoke(this, Encoding.UTF8.GetString(Convert.FromBase64String(data)));
        }
        catch (FormatException)
        {
        }
    }

    private void DispatchDcs(ReadOnlySpan<byte> payload)
    {
        string text = Encoding.UTF8.GetString(payload);
        if (text.StartsWith("$q", StringComparison.Ordinal))
        {
            string? value = text[2..] switch
            {
                "m" => SgrReport() + "m",
                "r" => $"{ScrollTop + 1};{ScrollBottom + 1}r",
                " q" => $"{(int)CursorShape} q",
                "\"q" => "0\"q",
                "\"p" => "62;1\"p",
                _ => null,
            };
            Reply(value is null ? "\eP0$r\e\\" : $"\eP1$r{value}\e\\");
        }
        else if (text.StartsWith("+q", StringComparison.Ordinal))
        {
            foreach (var hex in text[2..].Split(';'))
            {
                string? name = DecodeHex(hex);
                // Only validated hex is echoed: the payload may contain CR or other controls that the shell would
                // execute if reflected back as input.
                if (name is null)
                {
                    Reply("\eP0+r\e\\");
                    continue;
                }

                string? value = name switch
                {
                    "TN" or "name" => "xterm-256color",
                    "Co" or "colors" => "256",
                    "RGB" => "8/8/8",
                    _ => null,
                };
                Reply(value is null ? $"\eP0+r{hex}\e\\" : $"\eP1+r{hex}={EncodeHex(value)}\e\\");
            }
        }
    }

    private string SgrReport()
    {
        var builder = new StringBuilder("0");
        var style = CurrentStyle;
        void Flag(CellStyleFlags flag, int code)
        {
            if ((style.Flags & flag) != 0) builder.Append(';').Append(code);
        }

        Flag(CellStyleFlags.Bold, 1);
        Flag(CellStyleFlags.Faint, 2);
        Flag(CellStyleFlags.Italic, 3);
        Flag(CellStyleFlags.Underline, 4);
        Flag(CellStyleFlags.Blink, 5);
        Flag(CellStyleFlags.Inverse, 7);
        Flag(CellStyleFlags.Conceal, 8);
        Flag(CellStyleFlags.Strike, 9);
        AppendColor(builder, style.Foreground, 38);
        AppendColor(builder, style.Background, 48);
        return builder.ToString();
    }

    private static void AppendColor(StringBuilder builder, TerminalColor color, int code)
    {
        if (color.Kind == TerminalColorKind.Indexed) builder.Append($";{code};5;{color.Value}");
        else if (color.Kind == TerminalColorKind.Rgb)
        {
            builder.Append($";{code};2;{(color.Value >> 16) & 0xff};{(color.Value >> 8) & 0xff};{color.Value & 0xff}");
        }
    }

    private static string? DecodeHex(string hex)
    {
        try { return Encoding.UTF8.GetString(Convert.FromHexString(hex)); }
        catch (FormatException) { return null; }
    }

    private static string EncodeHex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));
}
