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
        for (int row = 0; row < Rows; row++)
        {
            ReadOnlySpan<TerminalCell> source = Buffer[row].Cells;
            for (int column = 0; column < columns; column++)
            {
                TerminalCell cell = source[column];
                if (cell.IsContinuation && column > 0 && source[column - 1].IsWide) continue;

                // An orphaned continuation half is shown as a blank in its style.
                if (cell.IsContinuation) cell = TerminalCell.Blank(cell.Style);
                int width = cell.IsWide && column + 1 < columns ? 2 : 1;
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
