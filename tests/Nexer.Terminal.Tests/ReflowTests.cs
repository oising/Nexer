using System.Text;
using Nexer.Core;
using Nexer.Terminal.Emulation;

namespace Nexer.Terminal.Tests;

public class ReflowTests
{
    private static VtEmulator Create(int columns, int rows, string text, int scrollback = 1000, bool conPty = false)
    {
        var vt = new VtEmulator(columns, rows, new VtEmulatorOptions { ScrollbackLines = scrollback })
        {
            MatchConPtyLayout = conPty,
        };
        vt.Feed(text);
        return vt;
    }

    /// <summary>The whole text, scrollback included, with soft wraps joined and trailing spaces trimmed.</summary>
    private static string Joined(VtEmulator vt)
    {
        var builder = new StringBuilder();
        var logical = new StringBuilder();
        var buffer = vt.Buffer;
        for (int i = 0; i < buffer.ScrollbackCount + buffer.Rows; i++)
        {
            var line = buffer.GetCombined(i);
            foreach (var cell in line.Cells[..line.ContentLength]) logical.Append(cell.Text);
            if (line.Wrapped) continue;
            builder.Append(logical.ToString().TrimEnd()).Append('\n');
            logical.Clear();
        }

        return builder.ToString().TrimEnd();
    }

    private static (int, int) Cursor(VtEmulator vt) => (vt.CursorColumn, vt.CursorRow);

    [Fact]
    public void NarrowingWrapsAndWideningRestores()
    {
        var vt = Create(10, 4, "012345\e[31m6789\e[0m\r\nab");
        vt.Resize(4, 4);
        Assert.Equal("0123\n4567\n89\nab", vt.GetText());
        Assert.Equal((2, 3), Cursor(vt));
        Assert.Equal(TerminalColor.Indexed(1), vt.Buffer[1][2].Style.Foreground);
        Assert.Equal(default, vt.Buffer[1][1].Style);
        vt.Resize(10, 4);
        Assert.Equal("0123456789\nab\n\n", vt.GetText());
        Assert.Equal((2, 1), Cursor(vt));
        Assert.Equal(TerminalColor.Indexed(1), vt.Buffer[0][6].Style.Foreground);
    }

    [Fact]
    public void ReflowsAcrossTheScrollbackBoundary()
    {
        var vt = Create(10, 2, "0123456789abcdefghijABCDEFGHIJ\r\n$ ");
        Assert.Equal(2, vt.Buffer.ScrollbackCount);
        vt.Resize(15, 2);
        Assert.Equal("fghijABCDEFGHIJ\n$", vt.GetText());
        Assert.Equal("0123456789abcde", vt.Buffer.GetScrollback(0).ToString());
        Assert.Equal((2, 1), Cursor(vt));
        vt.Resize(10, 2);
        Assert.Equal("ABCDEFGHIJ\n$", vt.GetText());
        Assert.Equal((2, 1), Cursor(vt));
    }

    [Fact]
    public void HardNewlinesAndBlankLinesAreKept()
    {
        var vt = Create(5, 6, "abcde\r\nfg\r\n\r\nhi");
        vt.Resize(20, 6);
        Assert.Equal("abcde\nfg\n\nhi\n\n", vt.GetText());
        Assert.Equal((2, 3), Cursor(vt));
    }

    [Fact]
    public void PromptSpaceBeforeTheCursorSurvives()
    {
        var vt = Create(10, 4, "abc $ ");
        vt.Resize(3, 4);
        Assert.Equal((2, 1), Cursor(vt));
        Assert.True(vt.WrapPending);
        vt.Feed("x");
        vt.Resize(10, 4);
        Assert.Equal("abc $ x", vt.GetRowText(0));
    }

    [Fact]
    public void ColouredTailStretchesInsteadOfWrapping()
    {
        var blue = TerminalColor.Indexed(4);
        var vt = Create(10, 3, "\e[44mbar\e[K\e[0m\r\nx");
        vt.Resize(5, 3);
        Assert.Equal("bar\nx\n", vt.GetText());
        vt.Resize(12, 3);
        Assert.Equal("bar\nx\n", vt.GetText());
        Assert.Equal(blue, vt.Buffer[0][11].Style.Background);
        vt.Resize(2, 3);
        Assert.Equal("ba\nr\nx", vt.GetText());
        Assert.Equal(blue, vt.Buffer[1][1].Style.Background);
    }

    [Fact]
    public void WideCharactersAreNotSplitAndLeaveNoPaddingBehind()
    {
        var vt = Create(10, 6, "a中文e\u0301字");
        vt.Resize(4, 6);
        Assert.Equal("a中\n文e\u0301\n字\n\n\n", vt.GetText());
        vt.Resize(3, 6);
        Assert.Equal("a中\n文e\u0301\n字\n\n\n", vt.GetText());
        vt.Resize(10, 6);
        Assert.Equal("a中文e\u0301字", vt.GetRowText(0));

        // The same when the emulator itself moved the character to the next row.
        vt = Create(4, 3, "abc中");
        vt.Resize(10, 3);
        Assert.Equal("abc中", vt.GetRowText(0));
        vt = Create(4, 3, "abc 中");
        vt.Resize(10, 3);
        Assert.Equal("abc 中", vt.GetRowText(0));
    }

    [Fact]
    public void WidthOneClipsWideCharacters()
    {
        var vt = Create(4, 4, "a中b");
        vt.Resize(1, 4);
        Assert.Equal("a\n\nb\n", vt.GetText());
    }

    [Fact]
    public void PendingWrapIsPreserved()
    {
        var vt = Create(5, 3, "abcde");
        Assert.True(vt.WrapPending);
        vt.Resize(8, 3);
        Assert.False(vt.WrapPending);
        vt.Feed("f");
        Assert.Equal("abcdef", vt.GetRowText(0));

        vt = Create(8, 3, "abcdefgh");
        vt.Resize(4, 3);
        Assert.True(vt.WrapPending);
        vt.Feed("i");
        Assert.Equal("abcd\nefgh\ni", vt.GetText());
    }

    [Fact]
    public void SavedCursorFollowsItsText()
    {
        var vt = Create(10, 4, "01234567\e7\r\nx");
        vt.Resize(5, 4);
        vt.Feed("\e8!");
        Assert.Equal("01234\n567!\nx\n", vt.GetText());
    }

    [Fact]
    public void PrimaryReflowsBehindTheAlternateScreen()
    {
        var vt = Create(10, 4, "0123456789\r\n$ \e[?1049h\e[Hfullscreen");
        vt.Resize(5, 4);
        Assert.Equal("fulls\n\n\n", vt.GetText());
        vt.Feed("\e[?1049lx");
        Assert.Equal("01234\n56789\n$ x\n", vt.GetText());
    }

    [Theory]
    [InlineData("\e[H\e[2J")]
    [InlineData("\e[H\e[J")]
    [InlineData("\e[4;5H\e[1J\e[H")]
    public void ClearedScreenIsNotRefilledOrJoinedToHistory(string clear)
    {
        var vt = Create(4, 4, "abcdefghijklmnopqrstuvwxyz" + clear + "$ ");
        int history = vt.Buffer.ScrollbackCount;
        Assert.True(history > 0);
        Assert.False(vt.Buffer.GetScrollback(history - 1).Wrapped);
        vt.Resize(20, 4);
        Assert.Equal("$\n\n\n", vt.GetText());
        Assert.Equal((2, 0), Cursor(vt));
    }

    [Theory]
    [InlineData("\e[2;1H\e[M", "abc\nghijkl\n\n")] // delete line
    [InlineData("\e[2;1H\e[L", "abc\n\ndefghi\n")] // insert line
    [InlineData("\e[2;3r\e[S", "abc\nghi\n\njkl")] // region scrolled up
    [InlineData("\e[2;3r\e[T", "abc\n\ndef\njkl")] // region scrolled down
    public void MovedLinesDoNotStayJoined(string change, string expected)
    {
        var vt = Create(3, 4, "abcdefghijkl" + change);
        vt.Resize(12, 4);
        Assert.Equal(expected, vt.GetText());
    }

    [Fact]
    public void ScrollbackStaysBounded()
    {
        var vt = Create(10, 2, string.Join("\r\n", Enumerable.Range(0, 7).Select(i => $"{i}bcdefghij")), scrollback: 5);
        long discarded = vt.Buffer.DiscardedLines;
        vt.Resize(5, 2);
        Assert.Equal(5, vt.Buffer.ScrollbackCount);
        Assert.Equal("fghij", vt.Buffer.GetScrollback(0).ToString());
        Assert.Equal("6bcde\nfghij", vt.GetText());
        Assert.Equal(discarded + 7, vt.Buffer.DiscardedLines);
        for (int i = 0; i < 10; i++) vt.Feed($"\r\n{i}");
        Assert.Equal(5, vt.Buffer.ScrollbackCount);
        Assert.Equal("3", vt.Buffer.GetScrollback(0).ToString());
    }

    [Fact]
    public void WorksWithoutScrollback()
    {
        var vt = Create(6, 2, "abcdef\r\nghijkl", scrollback: 0);
        vt.Resize(3, 2);
        Assert.Equal("ghi\njkl", vt.GetText());
        vt.Resize(6, 3);
        Assert.Equal("ghijkl\n\n", vt.GetText());
    }

    [Fact]
    public void TrackedPositionsFollowTheirCells()
    {
        var vt = Create(10, 2, "0123456789abc\r\nx\r\ny");
        BufferPosition[] track = [new(0, 7), new(1, 2)];
        vt.Resize(4, 3, track);
        Assert.Equal([new(1, 3), new(3, 0)], track);
        Assert.Equal("c", vt.Buffer.GetCombined(3)[0].Text);
    }

    [Fact]
    public void RandomTextSurvivesAnySequenceOfSizes()
    {
        for (int seed = 0; seed < 60; seed++)
        {
            var random = new Random(seed);
            string[] pieces = ["a", "bc", " ", "中", "e\u0301", "word ", "\r\n", "\e[4", "1mq\e[0m"];
            var text = new StringBuilder();
            for (int i = 0; i < 300; i++)
            {
                int pick = random.Next(8);
                text.Append(pick == 7 ? pieces[7] + pieces[8] : pieces[pick]);
            }

            var vt = Create(random.Next(2, 30), random.Next(1, 12), text + "|", scrollback: 5000, conPty: seed % 2 == 1);
            string expected = Joined(vt);
            for (int i = 0; i < 12; i++)
            {
                vt.Resize(random.Next(1, 40), random.Next(1, 15));
                if (vt.Columns == 1) continue; // wide characters are hidden, but must come back
                Assert.Equal(expected, Joined(vt));
                Assert.All(Enumerable.Range(0, vt.Rows), row => Assert.Equal(vt.Columns, vt.Buffer[row].Length));
                // Right after the marker (on ConPTY perhaps in the next row), or on it: with a wrap pending, or once
                // ConPTY has forgotten one.
                var cursorRow = vt.Buffer[vt.CursorRow];
                if (vt.CursorColumn == 0 && cursorRow[0].Text != "|")
                {
                    Assert.True(vt.MatchConPtyLayout);
                    var above = vt.Buffer.GetCombined(vt.Buffer.ScrollbackCount + vt.CursorRow - 1);
                    Assert.Equal("|", above[above.ContentLength - 1].Text);
                }
                else if (cursorRow[vt.CursorColumn].Text != "|")
                {
                    Assert.Equal("|", cursorRow[vt.CursorColumn - 1].Text);
                }

                _ = vt.Screen;
            }
        }
    }

    [Theory]
    [InlineData(6, 2, 0)] // cut by the reflow
    [InlineData(3, 4, 0)] // cut when only the height changes
    [InlineData(3, 4, 100)]
    public void RowsCutAtTheBottomEndTheWrapAboveThem(int columns, int rows, int scrollback)
    {
        var vt = Create(columns, rows, "abcdefghijkl\e[H", scrollback);
        vt.Resize(3, 2);
        vt.Resize(3, 3);
        vt.Feed("\e[3;1HXYZ");
        vt.Resize(12, 3);
        Assert.Equal("abcdef\nXYZ", Joined(vt));
    }

    [Fact]
    public void SavedCursorAfterTrailingSpacesKeepsItsPlace()
    {
        var vt = Create(10, 4, "abc $ \e7\r\nx");
        vt.Resize(3, 4);
        vt.Feed("\e8!");
        Assert.Equal("abc $ !", Joined(vt));

        // It is not text: an old one far to the right adds no rows.
        vt = Create(40, 4, "abc\e[1;30H\e7\e[2;1Hx");
        vt.Resize(10, 4);
        Assert.Equal("abc\nx\n\n", vt.GetText());
        vt.Feed("\e8!");
        Assert.Equal("abc      !", vt.GetRowText(0));
    }

    [Fact]
    public void SavedCursorInEmptySpaceDoesNotWrap()
    {
        foreach (int[] widths in new int[][] { [4], [7, 5, 4], [4, 10, 4] })
        {
            var vt = Create(10, 4, "abc\e[1;5H\e7\e[2;1Hx");
            foreach (int width in widths) vt.Resize(width, 4);
            vt.Feed("\e8!");
            Assert.Equal("abc!\nx\n\n", vt.GetText());

            // After a space that was printed, it does.
            vt = Create(10, 4, "abc \e7\e[3;1Hx");
            foreach (int width in widths) vt.Resize(width, 4);
            vt.Feed("\e8!");
            Assert.Equal("abc\n!\nx\n", vt.GetText());
        }

        // Nor may it overwrite the last character of a full row.
        var full = Create(10, 4, "abcd\e[2;1H\e[1;5H\e7");
        full.Resize(4, 4);
        full.Feed("\e8!");
        Assert.Equal("abcd\n!\n\n", full.GetText());
    }

    [Fact]
    public void CursorSavedAtHomeFollowsItsText()
    {
        var vt = Create(4, 2, "abcdefghij\e[H\e7\e[2;3H");
        vt.Resize(8, 2);
        vt.Feed("\e8!");
        Assert.Equal("abcd!fgh\nij", vt.GetText());

        // One that was never saved is the corner of the screen.
        vt = Create(4, 2, "abcdefghij");
        vt.Resize(8, 2);
        vt.Feed("\e8!");
        Assert.Equal("!bcdefgh\nij", vt.GetText());
    }

    [Fact]
    public void LineFeedAfterOverwritingAWrappedRowEndsTheWrap()
    {
        var vt = Create(3, 3, "abcdef\e[H12\r\n34");
        vt.Resize(9, 3);
        Assert.Equal("12c\n34f\n", vt.GetText());

        // Readline moves around in a wrapped command with line feeds, which must not split it.
        vt = Create(3, 3, "abcdef\e[H\r\n\e[C");
        vt.Resize(9, 3);
        Assert.Equal("abcdef\n\n", vt.GetText());

        // Rewriting the row and wrapping again keeps it whole.
        vt = Create(3, 3, "abcdef\e[H12345\e[H\r\n");
        vt.Resize(9, 3);
        Assert.Equal("12345f\n\n", vt.GetText());
    }

    [Theory]
    [InlineData("\r\n")]
    [InlineData("")]
    public void OnlyRowsThatStayAreBuilt(string separator)
    {
        string text = string.Join(separator, Enumerable.Range(0, 520).Select(i => new string((char)('a' + i % 26), 500)));
        var vt = Create(500, 20, text, scrollback: 500);
        long before = GC.GetAllocatedBytesForCurrentThread();
        vt.Resize(1, 20);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.InRange(allocated, 0, 1_000_000); // 260,000 rows would take over 25 MB
        Assert.Equal(500, vt.Buffer.ScrollbackCount);
        Assert.Equal(520 * 500 - 520, vt.Buffer.DiscardedLines);
        Assert.Equal(new string('z', 500), Joined(vt).Replace("\n", "")[^500..]);
    }

    [Fact]
    public void TextBelowAHomedCursorIsKept()
    {
        var vt = Create(10, 2, "abcdefghij\r\nklmnopqrst\e[H");
        vt.Resize(5, 2);
        Assert.Equal("klmno\npqrst", vt.GetText());
        Assert.Equal("abcdefghij\nklmnopqrst", Joined(vt));
        Assert.Equal((0, 0), Cursor(vt));
    }

    [Fact]
    public void NarrowerAndTallerKeepsWhatFitsTheNewSize()
    {
        var vt = Create(6, 2, "abcdef\r\nghijkl", scrollback: 0);
        vt.Resize(3, 4);
        Assert.Equal("abc\ndef\nghi\njkl", vt.GetText());
        Assert.Equal(0, vt.Buffer.DiscardedLines);
    }

    [Theory]
    [InlineData(47)]
    [InlineData(1047)]
    public void PrimaryBehindTheAlternateScreenIsAnchoredToItsOwnCursor(int mode)
    {
        var vt = Create(10, 2, $"abcdefghij\r\nklmnopqrst\e[?{mode}h\e[H", scrollback: 0);
        vt.Resize(5, 2);
        vt.Feed($"\e[?{mode}l");
        Assert.Equal("klmno\npqrst", vt.GetText());

        vt = Create(10, 4, $"1\r\n2\r\n3\r\n4\e[?{mode}h\e[H");
        vt.Resize(10, 2);
        vt.Feed($"\e[?{mode}l");
        Assert.Equal("3\n4", vt.GetText());
    }

    [Fact]
    public void AlternateScreenAutoWrapDoesNotAffectThePrimaryCursor()
    {
        var vt = Create(8, 4, "abcdefgh\e[?1049h\e[?7l");
        vt.Resize(4, 4);
        vt.Feed("\e[?1049lx");
        Assert.Equal("abcd\nefgh\nx\n", vt.GetText());
    }

    [Fact]
    public void SavedCursorKeepsItsPendingWrap()
    {
        var vt = Create(10, 4, "0123456789\e7\r\nx");
        vt.Resize(5, 4);
        vt.Feed("\e8!");
        Assert.Equal("01234\n56789\n!\n", vt.GetText());

        vt = Create(1, 4, "a\e7\r\nx");
        vt.Resize(4, 4);
        vt.Feed("\e8!");
        Assert.Equal("a!\nx\n\n", vt.GetText());
    }

    [Theory]
    [InlineData("\e[2;1H\e[JX")]
    [InlineData("\e[2;1H\e[KX")]
    [InlineData("\e[2;3H\e[2K\rX")]
    [InlineData("\e[2;4H\e[1K\rX")]
    [InlineData("\e[2;1H\e[4XX")]
    public void ErasedContinuationRowIsNotJoined(string erase)
    {
        var vt = Create(4, 3, "abcdefgh" + erase);
        vt.Resize(10, 3);
        Assert.Equal("abcd\nX\n", vt.GetText());

        // ConPTY keeps such rows joined in its own copy of the screen.
        vt = Create(4, 3, "abcdefgh" + erase, conPty: true);
        vt.Resize(10, 3);
        Assert.Equal("abcdX\n\n", vt.GetText());
    }

    [Fact]
    public void RowErasedByEraseLineIsNotJoined()
    {
        var vt = Create(4, 3, "abcdefgh\e[2;1H\e[2Kxyz");
        vt.Resize(10, 3);
        Assert.Equal("abcd\nxyz\n", vt.GetText());
    }

    [Theory]
    [InlineData("\e[1J")]
    [InlineData("\e[1K")]
    [InlineData("\r\e[3X")]
    public void ErasedRowDoesNotContinueOnTheNext(string erase)
    {
        var vt = Create(3, 3, "abcdef\e[1;3H" + erase);
        vt.Resize(6, 3);
        Assert.Equal("\ndef\n", vt.GetText());
    }

    [Fact]
    public void OnlyBlankTailsExtendTheirColour()
    {
        var red = TerminalColor.Indexed(1);
        var vt = Create(5, 4, "abcd\e[41me\e[0m\r\nx\e[41m\e[K\e[0m");
        vt.Resize(8, 4);
        Assert.Equal(red, vt.Buffer[0][4].Style.Background);
        Assert.Equal(default, vt.Buffer[0][5].Style);
        Assert.Equal(red, vt.Buffer[1][7].Style.Background);
        vt.Resize(3, 4);
        Assert.Equal(red, vt.Buffer[1][1].Style.Background);
        Assert.Equal(default, vt.Buffer[1][2].Style);
    }

    [Fact]
    public void WideCharactersSurviveWidthOne()
    {
        var vt = Create(4, 4, "a\e[31m中\e[0mb");
        vt.Resize(1, 4);
        Assert.Equal("a\n\nb\n", vt.GetText());
        vt.Resize(1, 5);
        vt.Resize(4, 4);
        Assert.Equal("a中b", vt.GetRowText(0));
        Assert.True(vt.Buffer[0][2].IsContinuation);
        Assert.Equal(TerminalColor.Indexed(1), vt.Buffer[0][1].Style.Foreground);
        Assert.Equal((3, 0), Cursor(vt));

        // Alone on its line, and gone once something else is written there.
        vt = Create(4, 4, "中\r\n文\r\nx");
        vt.Resize(1, 4);
        vt.Feed("\e[1;1H ");
        vt.Resize(4, 4);
        Assert.Equal("\n文\nx\n", vt.GetText());
    }

    [Fact]
    public void TextWrittenIntoWideCharacterPaddingIsKept()
    {
        var vt = Create(4, 4, "abc中\e[1;4H ");
        vt.Resize(8, 4);
        Assert.Equal("abc 中", vt.GetRowText(0));

        // An erased cell counts as written too.
        vt = Create(4, 4, "abc中\e[1;4H\e[X");
        vt.Resize(8, 4);
        Assert.Equal("abc 中", vt.GetRowText(0));

        // So do the blanks that deleting leaves at the end.
        vt = Create(4, 4, "abc中\e[1;4H\e[P");
        vt.Resize(8, 4);
        Assert.Equal("abc 中", vt.GetRowText(0));

        // Inserting moves a space into the padding.
        vt = Create(4, 4, "ab 中\e[1;1H\e[@");
        vt.Resize(8, 4);
        Assert.Equal(" ab 中", vt.GetRowText(0));
    }

    [Theory]
    [InlineData("abcde")]
    [InlineData("abcdefghij")]
    public void ConPtyMovesTheCursorOffAFullRow(string text)
    {
        var vt = Create(12, 6, text, conPty: true);
        vt.Resize(5, 6);
        Assert.Equal((0, text.Length / 5), Cursor(vt));
        Assert.False(vt.WrapPending);
        vt.Resize(12, 6);
        Assert.Equal((text.Length, 0), Cursor(vt));
        Assert.Equal(text, vt.GetRowText(0));

        vt = Create(12, 6, text);
        vt.Resize(5, 6);
        Assert.Equal((4, text.Length / 5 - 1), Cursor(vt));
        Assert.True(vt.WrapPending);
    }

    // Recorded like the layouts below: ConPTY's wrap marks survive most changes to the rows after them.
    [Theory]
    [InlineData("\e[2;1H\e[M", "012343456012\n3456\n\n\n\n")]
    [InlineData("\e[2;1H\e[L", "01234     56\n012345601234\n56\n\n\n")]
    [InlineData("\e[2;3r\e[3;1H\n\e[r", "0123434560\n\n123456\n\n\n")]
    [InlineData("\e[2;2H\n", "0123456012\n34560123456\n\n\n\n")]
    public void ConPtyWrapMarksAreFollowed(string change, string expected)
    {
        var vt = Create(5, 6, "0123456" + "0123456" + "0123456" + change, conPty: true);
        vt.Resize(12, 6);
        Assert.Equal(expected, vt.GetText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ConPtyHeightChangesNeverPullScrollback(bool reflow)
    {
        var vt = new VtEmulator(10, 3, new VtEmulatorOptions { ReflowOnResize = reflow }) { MatchConPtyLayout = true };
        vt.Feed("1\r\n2\r\n3\r\n4\r\n5");
        vt.Resize(10, 5);
        Assert.Equal("3\n4\n5\n\n", vt.GetText());
        Assert.Equal((1, 2), Cursor(vt));
        vt.Resize(12, 6);
        Assert.Equal("3\n4\n5\n\n\n", vt.GetText());
        vt.Resize(12, 2);
        Assert.Equal("4\n5", vt.GetText());
        Assert.Equal((1, 1), Cursor(vt));
    }

    // Layouts recorded from the child's side of a real ConPTY (Microsoft.Windows.Console.ConPTY 1.24).
    [Fact]
    public void ConPtyLayoutKeepsScrollbackOutOfTheScreen()
    {
        string text = string.Concat(Enumerable.Range(1, 15).Select(i => $"row{i}\r\n"));
        var vt = Create(40, 10, text + "$ ", conPty: true);
        vt.Resize(60, 14);
        Assert.Equal("row7", vt.GetRowText(0));
        Assert.Equal((2, 9), Cursor(vt));
        vt.Resize(60, 6);
        Assert.Equal((2, 5), Cursor(vt));
        vt.Resize(60, 10);
        Assert.Equal((2, 5), Cursor(vt));
    }

    [Fact]
    public void ConPtyLayoutWrapsTheScreenSeparatelyFromHistory()
    {
        var vt = Create(4, 2, "abcdefghijkl", conPty: true);
        vt.Resize(6, 2);
        Assert.Equal("efghij\nkl", vt.GetText());
        Assert.Equal("abcd", vt.Buffer.GetScrollback(0).ToString());
        Assert.Equal("abcdefghijkl", Joined(vt));
    }
}
