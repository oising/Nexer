using System.Text;
using Nexer.Input;
using Nexer.Terminal.Emulation;

namespace Nexer.Terminal.Tests;

public class InputEncoderTests
{
    private static string Key(Key key, KeyModifiers mods = KeyModifiers.None, char ch = '\0', TerminalInputModes modes = default) =>
        Encoding.UTF8.GetString(InputEncoder.EncodeKey(new KeyEvent(key, ch == '\0' ? default : new Rune(ch), mods), modes));

    [Theory]
    [InlineData(Nexer.Input.Key.Up, false, "\e[A")]
    [InlineData(Nexer.Input.Key.Up, true, "\eOA")]
    [InlineData(Nexer.Input.Key.Home, false, "\e[H")]
    [InlineData(Nexer.Input.Key.End, true, "\eOF")]
    [InlineData(Nexer.Input.Key.Delete, true, "\e[3~")]
    [InlineData(Nexer.Input.Key.F1, false, "\eOP")]
    [InlineData(Nexer.Input.Key.F5, false, "\e[15~")]
    [InlineData(Nexer.Input.Key.F12, false, "\e[24~")]
    [InlineData(Nexer.Input.Key.Enter, false, "\r")]
    [InlineData(Nexer.Input.Key.Backspace, false, "\x7f")]
    [InlineData(Nexer.Input.Key.Tab, false, "\t")]
    [InlineData(Nexer.Input.Key.BackTab, false, "\e[Z")]
    public void EncodesUnmodifiedKeys(Key key, bool applicationCursor, string expected) =>
        Assert.Equal(expected, Key(key, modes: new TerminalInputModes(ApplicationCursorKeys: applicationCursor)));

    [Theory]
    [InlineData(Nexer.Input.Key.Left, KeyModifiers.Ctrl, "\e[1;5D")]
    [InlineData(Nexer.Input.Key.Right, KeyModifiers.Shift | KeyModifiers.Alt, "\e[1;4C")]
    [InlineData(Nexer.Input.Key.PageUp, KeyModifiers.Shift, "\e[5;2~")]
    [InlineData(Nexer.Input.Key.F2, KeyModifiers.Ctrl, "\e[1;5Q")]
    [InlineData(Nexer.Input.Key.Backspace, KeyModifiers.Alt, "\e\x7f")]
    [InlineData(Nexer.Input.Key.Backspace, KeyModifiers.Ctrl, "\b")]
    public void EncodesModifiedKeys(Key key, KeyModifiers mods, string expected) =>
        Assert.Equal(expected, Key(key, mods));

    [Theory]
    [InlineData('c', KeyModifiers.Ctrl, "\x03")]
    [InlineData('a', KeyModifiers.Ctrl | KeyModifiers.Alt, "\e\x01")]
    [InlineData(' ', KeyModifiers.Ctrl, "\0")]
    [InlineData('[', KeyModifiers.Ctrl, "\e")]
    [InlineData('x', KeyModifiers.Alt, "\ex")]
    [InlineData('é', KeyModifiers.None, "é")]
    public void EncodesCharacters(char ch, KeyModifiers mods, string expected) =>
        Assert.Equal(expected, Key(Nexer.Input.Key.Character, mods, ch));

    [Fact]
    public void EnterSendsCrLfInNewLineMode() =>
        Assert.Equal("\r\n", Key(Nexer.Input.Key.Enter, modes: new TerminalInputModes(NewLineMode: true)));

    private static string Mouse(TerminalMouseAction action, TerminalMouseButton button, int x, int y,
        MouseTrackingMode tracking, MouseEncoding encoding, KeyModifiers mods = KeyModifiers.None) =>
        Encoding.Latin1.GetString(InputEncoder.EncodeMouse(action, button, x, y, mods,
            new TerminalInputModes(MouseTracking: tracking, MouseEncoding: encoding)));

    [Fact]
    public void EncodesSgrMouse()
    {
        Assert.Equal("\e[<0;3;5M", Mouse(TerminalMouseAction.Press, TerminalMouseButton.Left, 2, 4, MouseTrackingMode.Normal, MouseEncoding.Sgr));
        Assert.Equal("\e[<2;1;1m", Mouse(TerminalMouseAction.Release, TerminalMouseButton.Right, 0, 0, MouseTrackingMode.Normal, MouseEncoding.Sgr));
        Assert.Equal("\e[<64;1;1M", Mouse(TerminalMouseAction.WheelUp, TerminalMouseButton.None, 0, 0, MouseTrackingMode.Normal, MouseEncoding.Sgr));
        Assert.Equal("\e[<48;2;2M", Mouse(TerminalMouseAction.Motion, TerminalMouseButton.Left, 1, 1, MouseTrackingMode.ButtonEvent, MouseEncoding.Sgr, KeyModifiers.Ctrl));
    }

    [Fact]
    public void EncodesX10StyleMouse()
    {
        Assert.Equal("\e[M !!", Mouse(TerminalMouseAction.Press, TerminalMouseButton.Left, 0, 0, MouseTrackingMode.Normal, MouseEncoding.Default));
        Assert.Equal("\e[M#!!", Mouse(TerminalMouseAction.Release, TerminalMouseButton.Left, 0, 0, MouseTrackingMode.Normal, MouseEncoding.Default));
        Assert.Equal(string.Empty, Mouse(TerminalMouseAction.Press, TerminalMouseButton.Left, 300, 0, MouseTrackingMode.Normal, MouseEncoding.Default));
    }

    [Fact]
    public void MotionFilteredByTrackingMode()
    {
        Assert.Equal(string.Empty, Mouse(TerminalMouseAction.Motion, TerminalMouseButton.Left, 0, 0, MouseTrackingMode.Normal, MouseEncoding.Sgr));
        Assert.Equal(string.Empty, Mouse(TerminalMouseAction.Motion, TerminalMouseButton.None, 0, 0, MouseTrackingMode.ButtonEvent, MouseEncoding.Sgr));
        Assert.Equal("\e[<35;1;1M", Mouse(TerminalMouseAction.Motion, TerminalMouseButton.None, 0, 0, MouseTrackingMode.AnyEvent, MouseEncoding.Sgr));
        Assert.Equal(string.Empty, Mouse(TerminalMouseAction.Press, TerminalMouseButton.Left, 0, 0, MouseTrackingMode.None, MouseEncoding.Sgr));
    }

    [Fact]
    public void PasteIsBracketedAndSanitised()
    {
        var bracketed = new TerminalInputModes(BracketedPaste: true);
        Assert.Equal("\e[200~a\rb\r[201~\e[201~", Encoding.UTF8.GetString(InputEncoder.EncodePaste("a\r\nb\n\e[201~", bracketed)));
        // Removing one marker must not assemble another from the pieces around it.
        Assert.Equal("\e[200~[20[201~1~echo injected\r\e[201~",
            Encoding.UTF8.GetString(InputEncoder.EncodePaste("\e[20\e[201~1~echo injected\n", bracketed)));
        Assert.Equal("a\rb", Encoding.UTF8.GetString(InputEncoder.EncodePaste("a\nb", default)));
    }

    [Fact]
    public void FocusReportsOnlyWhenEnabled()
    {
        Assert.Empty(InputEncoder.EncodeFocus(true, default));
        Assert.Equal("\e[O", Encoding.ASCII.GetString(InputEncoder.EncodeFocus(false, new TerminalInputModes(FocusReporting: true))));
    }
}
