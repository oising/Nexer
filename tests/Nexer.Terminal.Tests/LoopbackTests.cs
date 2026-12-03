using System.Text;
using Nexer.Core;
using Nexer.Core.Text;
using Nexer.Rendering;
using Nexer.Terminal.Emulation;

namespace Nexer.Terminal.Tests;

/// <summary>Nexer renders a surface to VT bytes; the emulator must reconstruct exactly the same grid.</summary>
public class LoopbackTests
{
    private const int Columns = 30, Rows = 8;

    private static void Render(VtRenderer renderer, CellSurface surface, VtEmulator emulator, RenderCursor cursor)
    {
        using var frame = renderer.Prepare(surface, cursor);
        emulator.Feed(frame.Bytes.Span);
        frame.Commit();
    }

    private static void AssertSameGrid(CellSurface surface, VtEmulator emulator)
    {
        for (int y = 0; y < Rows; y++)
        {
            var row = surface.GetRow(y);
            for (int x = 0; x < Columns; x++)
            {
                var expected = row[x];
                var actual = emulator.Buffer[y][x];
                string where = $"cell ({x},{y})";
                Assert.True(expected.Role == CellRole.WideContinuation == actual.IsContinuation, where + " continuation");
                if (actual.IsContinuation) continue;
                Assert.True(expected.Role == CellRole.WideLead == actual.IsWide, where + " wide");
                Assert.Equal(Blank(surface.GetText(x, y)), Blank(actual.Text));
                Assert.True(expected.Style == actual.Style, $"{where} style {expected.Style} != {actual.Style}");
            }
        }
    }

    private static string Blank(string text) => text.Length == 0 ? " " : text;

    private static void Text(CellSurface surface, int x, int y, string text, CellStyle style = default)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            int width = UnicodeText.GetWidth([rune], false);
            surface.Write(x, y, rune, width, style);
            x += width;
        }
    }

    [Fact]
    public void FullAndIncrementalFramesRoundTrip()
    {
        var surface = new CellSurface(Columns, Rows);
        var renderer = new VtRenderer(Columns, Rows, new RendererOptions { Colors = ColorMode.TrueColor });
        var emulator = new VtEmulator(Columns, Rows);

        var frameStyle = new CellStyle(TerminalColor.Indexed(15), TerminalColor.Indexed(4), CellStyleFlags.Bold);
        Text(surface, 0, 0, "╔══ Nexer ══════════╗", frameStyle);
        Text(surface, 0, 1, "║", frameStyle);
        Text(surface, 2, 1, "plain ", default);
        Text(surface, 8, 1, "rgb", new CellStyle(TerminalColor.Rgb(255, 128, 0), TerminalColor.Default, CellStyleFlags.Italic | CellStyleFlags.Underline));
        Text(surface, 12, 1, "inv", new CellStyle(Flags: CellStyleFlags.Inverse | CellStyleFlags.Strike));
        Text(surface, 0, 2, "wide: 中文 ok", new CellStyle(TerminalColor.Indexed(196), TerminalColor.Indexed(236)));
        Text(surface, 0, 3, "faint", new CellStyle(Flags: CellStyleFlags.Faint));
        surface.Erase(0, 5, Columns, new CellStyle(Background: TerminalColor.Indexed(2)));
        Text(surface, Columns - 3, Rows - 1, "end");

        Render(renderer, surface, emulator, new RenderCursor(true, 4, 3));
        AssertSameGrid(surface, emulator);
        Assert.Equal((4, 3), (emulator.CursorColumn, emulator.CursorRow));
        Assert.True(emulator.CursorVisible);

        Text(surface, 2, 1, "PLAIN", new CellStyle(TerminalColor.Indexed(3), TerminalColor.Default));
        Text(surface, 6, 2, "x", default);
        surface.Erase(0, 0, 10);
        Render(renderer, surface, emulator, new RenderCursor(false, 0, 0));
        AssertSameGrid(surface, emulator);
        Assert.False(emulator.CursorVisible);
    }
}
