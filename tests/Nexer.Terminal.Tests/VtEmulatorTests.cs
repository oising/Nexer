using System.Text;
using Nexer.Core;
using Nexer.Terminal.Emulation;

namespace Nexer.Terminal.Tests;

public class VtEmulatorTests
{
    private static (VtEmulator Emulator, List<string> Replies) Create(int columns = 10, int rows = 4, int scrollback = 100)
    {
        var replies = new List<string>();
        var emulator = new VtEmulator(columns, rows, new VtEmulatorOptions { ScrollbackLines = scrollback });
        emulator.Respond = bytes => replies.Add(Encoding.UTF8.GetString(bytes));
        return (emulator, replies);
    }

    [Fact]
    public void PrintsTextAndHandlesCrLf()
    {
        var (vt, _) = Create();
        vt.Feed("hello\r\nworld");
        Assert.Equal("hello", vt.GetRowText(0));
        Assert.Equal("world", vt.GetRowText(1));
        Assert.Equal((5, 1), (vt.CursorColumn, vt.CursorRow));
    }

    [Fact]
    public void DefersWrapAtLastColumnAndMarksSoftWrap()
    {
        var (vt, _) = Create(columns: 5);
        vt.Feed("abcde");
        Assert.Equal((4, 0), (vt.CursorColumn, vt.CursorRow));
        Assert.True(vt.WrapPending);
        vt.Feed("f");
        Assert.Equal("abcde", vt.GetRowText(0));
        Assert.Equal("f", vt.GetRowText(1));
        Assert.True(vt.Buffer[0].Wrapped);
    }

    [Fact]
    public void LinefeedAtBottomScrollsIntoScrollback()
    {
        var (vt, _) = Create(rows: 2);
        vt.Feed("one\r\ntwo\r\nthree");
        Assert.Equal("two\nthree", vt.GetText());
        Assert.Equal(1, vt.Buffer.ScrollbackCount);
        Assert.Equal("one", vt.Buffer.GetScrollback(0).ToString());
    }

    [Fact]
    public void ScrollRegionDoesNotFeedScrollbackOrMoveOtherRows()
    {
        var (vt, _) = Create(rows: 4);
        vt.Feed("A\r\nB\r\nC\r\nD\e[2;3r\e[3;1Hx\ny");
        Assert.Equal("A\nx\n y\nD", vt.GetText());
        Assert.Equal(0, vt.Buffer.ScrollbackCount);
    }

    [Fact]
    public void WideCharactersOccupyTwoCellsAndWrapEarly()
    {
        var (vt, _) = Create(columns: 5);
        vt.Feed("abcd中");
        Assert.Equal("abcd", vt.GetRowText(0));
        Assert.Equal("中", vt.GetRowText(1));
        Assert.True(vt.Buffer[1][0].IsWide);
        Assert.True(vt.Buffer[1][1].IsContinuation);
        Assert.Equal(2, vt.CursorColumn);
    }

    [Fact]
    public void CombiningSequenceStaysInOneCell()
    {
        var (vt, _) = Create();
        vt.Feed("e\u0301x");
        Assert.Equal("e\u0301", vt.Buffer[0][0].Text);
        Assert.Equal("x", vt.Buffer[0][1].Text);
    }

    [Fact]
    public void LoneCombiningMarksCountTheDottedCircleTowardTheClusterLimit()
    {
        var (vt, _) = Create();
        vt.Feed(new string('\u0301', CellSurface.MaxClusterScalars - 1) + "x");
        Assert.Equal("\u25cc" + new string('\u0301', CellSurface.MaxClusterScalars - 1), vt.Buffer[0][0].Text);

        vt.Feed("\r\n" + new string('\u0301', CellSurface.MaxClusterScalars) + "x");
        Assert.Equal("\uFFFD", vt.Buffer[1][0].Text);
        Assert.Equal("x", vt.Buffer[1][1].Text);
    }

    [Fact]
    public void OverwritingHalfOfWideCharacterBlanksTheOtherHalf()
    {
        var (vt, _) = Create();
        vt.Feed("中\e[1;2Hx");
        Assert.True(vt.Buffer[0][0].IsBlank);
        Assert.Equal("x", vt.Buffer[0][1].Text);
    }

    [Fact]
    public void CursorPositioningAndErase()
    {
        var (vt, _) = Create();
        vt.Feed("0123456789\e[1;4H\e[K");
        Assert.Equal("012", vt.GetRowText(0));
        vt.Feed("\e[2;1Habc\e[2;2H\e[1K");
        Assert.Equal("  c", vt.GetRowText(1));
        vt.Feed("\e[2J");
        Assert.Equal(string.Empty, vt.GetText().Trim());
    }

    [Fact]
    public void InsertAndDeleteCharactersAndLines()
    {
        var (vt, _) = Create();
        vt.Feed("abcdef\e[1;3H\e[2@");
        Assert.Equal("ab  cdef", vt.GetRowText(0));
        vt.Feed("\e[3P");
        Assert.Equal("abdef", vt.GetRowText(0));
        vt.Feed("\e[2;1H2\e[3;1H3\e[1;1H\e[L");
        Assert.Equal("\nabdef\n2\n3", vt.GetText());
        vt.Feed("\e[2M");
        Assert.Equal("2\n3\n\n", vt.GetText());
    }

    [Fact]
    public void InsertModeShiftsText()
    {
        var (vt, _) = Create();
        vt.Feed("abc\r\e[4hX\e[4lY");
        Assert.Equal("XYbc", vt.GetRowText(0));
    }

    [Fact]
    public void InsertModeMakesRoomWhenAClusterWidens()
    {
        var (vt, _) = Create();
        vt.Feed("abcd\r\e[4h\u2665\uFE0F");
        Assert.True(vt.Buffer[0][0].IsWide);
        Assert.Equal("\u2665\uFE0Fabcd", vt.GetRowText(0));
    }

    [Fact]
    public void SgrSetsColoursAndAttributes()
    {
        var (vt, _) = Create();
        vt.Feed("\e[1;31;48;5;200ma\e[38;2;1;2;3;4mb\e[0mc");
        var a = vt.Buffer[0][0].Style;
        Assert.Equal(CellStyleFlags.Bold, a.Flags);
        Assert.Equal(TerminalColor.Indexed(1), a.Foreground);
        Assert.Equal(TerminalColor.Indexed(200), a.Background);
        var b = vt.Buffer[0][1].Style;
        Assert.Equal(TerminalColor.Rgb(1, 2, 3), b.Foreground);
        Assert.True(b.Flags.HasFlag(CellStyleFlags.Underline));
        Assert.Equal(default, vt.Buffer[0][2].Style);
    }

    [Fact]
    public void ColonSeparatedTrueColour()
    {
        var (vt, _) = Create();
        vt.Feed("\e[38:2::10:20:30mx");
        Assert.Equal(TerminalColor.Rgb(10, 20, 30), vt.Buffer[0][0].Style.Foreground);
    }

    [Fact]
    public void AlternateScreenSavesAndRestoresPrimary()
    {
        var (vt, _) = Create();
        vt.Feed("shell$ \e[?1049h");
        Assert.True(vt.IsAlternateScreen);
        Assert.Equal(string.Empty, vt.GetText().Trim());
        vt.Feed("\e[2;2Hvim");
        vt.Feed("\e[?1049l");
        Assert.False(vt.IsAlternateScreen);
        Assert.Equal("shell$", vt.GetRowText(0));
        Assert.Equal((7, 0), (vt.CursorColumn, vt.CursorRow));
        vt.Feed("\e[?1049h");
        Assert.Equal(string.Empty, vt.GetText().Trim());
    }

    [Fact]
    public void DecSpecialGraphicsMapsLineDrawing()
    {
        var (vt, _) = Create();
        vt.Feed("\e(0lqk\e(Bq");
        Assert.Equal("┌─┐q", vt.GetRowText(0));
    }

    [Fact]
    public void ShiftOutSelectsG1()
    {
        var (vt, _) = Create();
        vt.Feed("\e)0\x0eq\x0fq");
        Assert.Equal("─q", vt.GetRowText(0));
    }

    [Fact]
    public void RepeatsLastCharacter()
    {
        var (vt, _) = Create();
        vt.Feed("-\e[4b");
        Assert.Equal("-----", vt.GetRowText(0));
    }

    [Fact]
    public void TabsAndBackTabs()
    {
        var (vt, _) = Create(columns: 20);
        vt.Feed("\tx\e[Zy");
        Assert.Equal("        y", vt.GetRowText(0));
    }

    [Fact]
    public void AnswersDeviceQueries()
    {
        var (vt, replies) = Create();
        vt.Feed("\e[2;3H\e[6n\e[5n\e[c\e[>c\e[?2004$p\e[?2004h\e[?2004$p\e[18t");
        Assert.Equal(
        [
            "\e[2;3R", "\e[0n", "\e[?62;22c", "\e[>1;10;0c", "\e[?2004;2$y", "\e[?2004;1$y", "\e[8;4;10t",
        ], replies);
    }

    [Fact]
    public void AnswersXtVersionAndColourQueries()
    {
        var (vt, replies) = Create();
        vt.Feed("\e[>q\e]11;?\e\\\e]4;1;?\a");
        Assert.StartsWith("\eP>|Nexer.Terminal", replies[0]);
        Assert.Equal("\e]11;rgb:0c0c/0c0c/0c0c\e\\", replies[1]);
        Assert.Equal("\e]4;1;rgb:cdcd/0000/0000\e\\", replies[2]);
    }

    [Fact]
    public void OscSetsTitleAndTitleStack()
    {
        var (vt, _) = Create();
        int changes = 0;
        vt.TitleChanged += (_, _) => changes++;
        vt.Feed("\e]0;first\a\e[22t\e]2;second\e\\");
        Assert.Equal("second", vt.Title);
        vt.Feed("\e[23t");
        Assert.Equal("first", vt.Title);
        Assert.Equal(3, changes);
    }

    [Fact]
    public void ClipboardWriteRequiresOptIn()
    {
        var blocked = new VtEmulator(10, 2);
        var allowed = new VtEmulator(10, 2, new VtEmulatorOptions { AllowClipboardWrite = true });
        string? blockedText = null, allowedText = null;
        blocked.ClipboardWrite += (_, t) => blockedText = t;
        allowed.ClipboardWrite += (_, t) => allowedText = t;
        string osc = "\e]52;c;" + Convert.ToBase64String(Encoding.UTF8.GetBytes("hi")) + "\a";
        blocked.Feed(osc);
        allowed.Feed(osc);
        Assert.Null(blockedText);
        Assert.Equal("hi", allowedText);
    }

    [Fact]
    public void TracksInputModes()
    {
        var (vt, _) = Create();
        vt.Feed("\e[?1h\e[?1002h\e[?1006h\e[?2004h\e[?1004h");
        var modes = vt.InputModes;
        Assert.True(modes.ApplicationCursorKeys);
        Assert.Equal(MouseTrackingMode.ButtonEvent, modes.MouseTracking);
        Assert.Equal(MouseEncoding.Sgr, modes.MouseEncoding);
        Assert.True(modes.BracketedPaste);
        Assert.True(modes.FocusReporting);
        vt.Feed("\ec");
        Assert.Equal(new TerminalInputModes(), vt.InputModes);
    }

    [Fact]
    public void SaveRestoreCursorIncludesStyle()
    {
        var (vt, _) = Create();
        vt.Feed("\e[2;3H\e[1m\e7\e[0m\e[4;1H\e8x");
        Assert.Equal(CellStyleFlags.Bold, vt.Buffer[1][2].Style.Flags);
    }

    [Fact]
    public void OriginModeIsRelativeToMargins()
    {
        var (vt, replies) = Create(rows: 6);
        vt.Feed("\e[2;5r\e[?6h\e[1;1Hx\e[6n");
        Assert.Equal("x", vt.GetRowText(1));
        Assert.Equal("\e[1;2R", replies[^1]);
    }

    [Fact]
    public void RestoredOriginModeCursorIsClampedToNewMargins()
    {
        var (vt, _) = Create(rows: 6);
        vt.Feed("\e[2;4r\e[?6h\e[3;1H\e7\e[2;3r\e8");
        Assert.True(vt.OriginMode);
        Assert.Equal(2, vt.CursorRow);
    }

    [Fact]
    public void ResizeShrinkKeepsCursorRowVisible()
    {
        var (vt, _) = Create(rows: 4);
        vt.Feed("1\r\n2\r\n3\r\n4");
        vt.Resize(10, 2);
        Assert.Equal("3\n4", vt.GetText());
        Assert.Equal(1, vt.CursorRow);
        Assert.Equal(2, vt.Buffer.ScrollbackCount);
        vt.Resize(10, 4);
        Assert.Equal("1\n2\n3\n4", vt.GetText());
        Assert.Equal(3, vt.CursorRow);
    }

    [Fact]
    public void ResizeNarrowerTruncatesLinesWithoutReflow()
    {
        var vt = new VtEmulator(10, 4, new VtEmulatorOptions { ReflowOnResize = false });
        vt.Feed("0123456789");
        vt.Resize(4, 4);
        Assert.Equal("0123", vt.GetRowText(0));
        Assert.Equal(3, vt.CursorColumn);
    }

    [Fact]
    public void EraseDisplayThreeClearsScrollback()
    {
        var (vt, _) = Create(rows: 1);
        vt.Feed("a\r\nb\e[3J");
        Assert.Equal(0, vt.Buffer.ScrollbackCount);
    }

    [Fact]
    public void ScrollbackIsBounded()
    {
        var (vt, _) = Create(rows: 1, scrollback: 3);
        for (int i = 0; i < 10; i++) vt.Feed($"{i}\r\n");
        Assert.Equal(3, vt.Buffer.ScrollbackCount);
        Assert.Equal("7", vt.Buffer.GetScrollback(0).ToString());
    }

    [Fact]
    public void SplitSequencesAcrossFeeds()
    {
        var (vt, _) = Create();
        foreach (byte b in Encoding.UTF8.GetBytes("\e[31m中\e[0m")) vt.Feed([b]);
        Assert.Equal("中", vt.GetRowText(0));
        Assert.Equal(TerminalColor.Indexed(1), vt.Buffer[0][0].Style.Foreground);
    }

    [Fact]
    public void ScreenFollowsTheActiveBufferAndOnlyDamagesChangedRows()
    {
        var (vt, _) = Create(4, 2);
        vt.Feed("ab\r\ncd");
        Assert.Equal("ab", vt.Screen.GetText(0, 0) + vt.Screen.GetText(1, 0));
        ulong top = vt.Screen.GetRowVersion(0);

        vt.Feed("\e[?1049h\e[2;1HZ");
        Assert.Equal("Z", vt.Screen.GetText(0, 1));
        Assert.Equal(" ", vt.Screen.GetText(0, 0));

        vt.Feed("\e[?1049l");
        Assert.Equal("c", vt.Screen.GetText(0, 1));
        ulong version = vt.Screen.Version;
        vt.Feed("\e[1;1H");
        Assert.Equal(version, vt.Screen.Version);
        Assert.True(vt.Screen.GetRowVersion(0) > top);
    }

    [Fact]
    public void ScreenTracksResize()
    {
        var (vt, _) = Create(4, 2);
        vt.Feed("abcd");
        vt.Resize(6, 3);
        Assert.Equal((6, 3), (vt.Screen.Columns, vt.Screen.Rows));
        Assert.Equal("d", vt.Screen.GetText(3, 0));
    }

    [Fact]
    public void ScreenReleasesStaleClustersBeforeWritingNewOnes()
    {
        // Room for one 3-byte cluster: the old one must be released before the new one, wherever they are.
        var vt = new VtEmulator(4, 2, new VtEmulatorOptions { MaxClusterBytes = 4 });
        vt.Feed("\e[1;2He\u0301");
        Assert.Equal("e\u0301", vt.Screen.GetText(1, 0));
        vt.Feed("\e[2J\e[Ho\u0301");
        Assert.Equal("o\u0301", vt.Screen.GetText(0, 0));
        Assert.Equal(" ", vt.Screen.GetText(1, 0));
    }

    [Fact]
    public void XtGetTcapWithInvalidHexDoesNotEchoTheRequest()
    {
        var (vt, replies) = Create();
        vt.Feed("\eP+qzz;echo\e\\");
        Assert.Equal(2, replies.Count);
        Assert.All(replies, r => Assert.Equal(FakeChild.Escape("\eP0+r\e\\"), FakeChild.Escape(r)));
    }

    [Fact]
    public void CellLimitRejectsOversizedScreens()
    {
        var options = new VtEmulatorOptions { MaxCells = 100 };
        Assert.Throws<ArgumentOutOfRangeException>(() => new VtEmulator(20, 6, options));
        var vt = new VtEmulator(10, 10, options);
        Assert.Throws<ArgumentOutOfRangeException>(() => vt.Resize(11, 10));
        Assert.Equal((10, 10), (vt.Columns, vt.Rows));
    }
}
