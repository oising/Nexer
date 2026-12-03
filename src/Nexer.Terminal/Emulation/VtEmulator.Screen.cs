using System.Text;
using Nexer.Core;

namespace Nexer.Terminal.Emulation;

public sealed partial class VtEmulator
{
    private CellSurface? screen;
    private long screenVersion = -1;

    /// <summary>
    /// The active screen as a Nexer <see cref="IReadOnlyCellSurface"/>, for comparing against rendered frames.
    /// It is synchronised lazily when read: only cells that differ are rewritten, so its <c>Version</c> and row
    /// versions advance only for real damage since the previous read.
    /// </summary>
    public IReadOnlyCellSurface Screen
    {
        get
        {
            if (screen is null || screen.Columns != Columns || screen.Rows != Rows)
            {
                screen = new CellSurface(Columns, Rows, options.MaxCells, options.MaxClusterBytes);
                screenVersion = -1;
            }

            if (screenVersion != Version)
            {
                SyncScreen(screen);
                screenVersion = Version;
            }

            return screen;
        }
    }

    private void SyncScreen(CellSurface target)
    {
        Span<Rune> runes = stackalloc Rune[CellSurface.MaxClusterScalars];
        int columns = Columns;

        // Release clusters of cells about to change first, so the shared cluster budget is not exhausted by
        // obsolete text and the result does not depend on when the screen was last read.
        for (int row = 0; row < Rows; row++)
        {
            ReadOnlySpan<TerminalCell> source = Buffer[row].Cells;
            for (int column = 0; column < columns; column++)
            {
                bool hasSource = TryGetSource(source, column, columns, out var cell, out int width);
                if (target.GetRow(row)[column].HasCluster &&
                    (!hasSource || !Matches(target, column, row, cell, width)))
                {
                    target.Write(column, row, new Rune(' '), 1, cell.Style);
                }
            }
        }

        for (int row = 0; row < Rows; row++)
        {
            ReadOnlySpan<TerminalCell> source = Buffer[row].Cells;
            for (int column = 0; column < columns; column++)
            {
                if (!TryGetSource(source, column, columns, out var cell, out int width)) continue;
                if (Matches(target, column, row, cell, width)) continue;

                if (cell.Cluster is null)
                {
                    target.Write(column, row, cell.Rune, width, cell.Style);
                    continue;
                }

                int count = 0;
                foreach (Rune rune in cell.Cluster.EnumerateRunes())
                {
                    if (count == runes.Length) { count = -1; break; }
                    runes[count++] = rune;
                }

                if (count < 0) target.Write(column, row, Rune.ReplacementChar, width, cell.Style);
                else target.WriteCluster(column, row, runes[..count], width, cell.Style);
            }
        }
    }

    private static bool TryGetSource(ReadOnlySpan<TerminalCell> source, int column, int columns, out TerminalCell cell, out int width)
    {
        cell = source[column];
        width = 1;
        if (cell.IsContinuation && column > 0 && source[column - 1].IsWide) return false;

        // An orphaned continuation half is shown as a blank in its style.
        if (cell.IsContinuation) cell = TerminalCell.Blank(cell.Style);
        width = cell.IsWide && column + 1 < columns ? 2 : 1;
        return true;
    }

    private static bool Matches(CellSurface target, int column, int row, TerminalCell cell, int width)
    {
        ReadOnlySpan<Cell> current = target.GetRow(row);
        Cell existing = current[column];
        if (existing.Style != cell.Style || existing.Role != (width == 2 ? CellRole.WideLead : CellRole.Single))
            return false;
        if (width == 2 && current[column + 1].Role != CellRole.WideContinuation) return false;
        if (cell.Cluster is null) return !existing.HasCluster && existing.Glyph == cell.Rune;
        return existing.HasCluster && target.GetText(column, row) == cell.Cluster;
    }
}
