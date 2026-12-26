using System.Management.Automation;
using Nexer.Core;
using Nexer.Input;
using Nexer.Ui;

namespace Nexer.PowerShell;

/// <summary>A row of the job list: a job, or a child job when its parent has several (e.g. one per computer).</summary>
internal sealed record JobRow(JobLog Log, bool IsChild)
{
    public Job Job => Log.Job;
}

/// <summary>The list of jobs with their state and error/warning counts.</summary>
internal sealed class JobListView : Widget
{
    private IReadOnlyList<JobRow> rows = [];
    private int selected, top;

    public JobListView() => TabStop = true;

    public event EventHandler? SelectionChanged;

    /// <summary>Raised by Enter or a double click.</summary>
    public event EventHandler? Opened;

    public JobRow? Selected => selected < rows.Count ? rows[selected] : null;

    protected override bool UpDownSwitchesWidget => false;

    protected override bool FillsWindow => true;

    /// <summary>Replaces the rows, keeping the selected job selected if it is still there.</summary>
    public void SetRows(IReadOnlyList<JobRow> value)
    {
        var current = Selected?.Job;
        rows = value;
        int index = current is null ? 0 : rows.ToList().FindIndex(r => ReferenceEquals(r.Job, current));
        selected = index >= 0 ? index : Math.Clamp(selected, 0, Math.Max(0, rows.Count - 1));
        if (!ReferenceEquals(current, Selected?.Job)) SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    public void Select(int index)
    {
        index = Math.Clamp(index, 0, Math.Max(0, rows.Count - 1));
        if (index == selected) return;
        selected = index;
        SelectionChanged?.Invoke(this, EventArgs.Empty);
        Invalidate();
    }

    protected override void OnKeypress(KeyEvent key)
    {
        if (key.Modifiers == KeyModifiers.None)
        {
            switch (key.Key)
            {
                case Key.Up: Select(selected - 1); return;
                case Key.Down: Select(selected + 1); return;
                case Key.PageUp: Select(selected - Math.Max(1, Height - 1)); return;
                case Key.PageDown: Select(selected + Math.Max(1, Height - 1)); return;
                case Key.Home: Select(0); return;
                case Key.End: Select(rows.Count - 1); return;
                case Key.Enter: Opened?.Invoke(this, EventArgs.Empty); return;
            }
        }

        base.OnKeypress(key);
    }

    protected override void OnMouseDown(UiMouseEvent mouse)
    {
        if (mouse.IsWheelUp) Select(selected - 1);
        else if (mouse.IsWheelDown) Select(selected + 1);
        else if (mouse.IsLeft && top + mouse.Y < rows.Count) Select(top + mouse.Y);
    }

    protected override void OnMouseDoubleClick(UiMouseEvent mouse)
    {
        if (top + mouse.Y < rows.Count) Opened?.Invoke(this, EventArgs.Empty);
    }

    protected override void Draw(DrawContext context)
    {
        var normal = GetColor("tlist");
        context.Clear(normal);
        if (rows.Count == 0)
        {
            context.PutString(1, 0, "No background jobs", normal);
            return;
        }

        top = Math.Clamp(top, Math.Max(0, selected - Height + 1), selected);
        for (int y = 0; y < Height && top + y < rows.Count; y++)
        {
            var row = rows[top + y];
            bool isSelected = top + y == selected;
            var style = !isSelected ? normal : GetColor(IsAbsoluteActive ? "tlist.selected" : "tlist.selected.inactive");
            if (isSelected) context.HLine(0, y, Width, ' ', style);

            CellStyle Accent(byte color) => isSelected ? style : style with { Foreground = TerminalColor.Indexed(color) };
            var (glyph, text, accent) = Describe(row.Job.JobStateInfo.State);
            int x = row.IsChild ? 3 : 1;
            context.PutChar(x, y, glyph, Accent(accent));
            // A child of a remote job is best known by its computer.
            string name = row.IsChild && !string.IsNullOrEmpty(row.Job.Location) ? row.Job.Location : row.Job.Name;
            x += 2;
            x += context.PutString(x, y, $"{row.Job.Id} {name}", style) + 1;
            x += context.PutString(x, y, text, Accent(accent)) + 1;
            if (row.Log.Count(JobStream.Error) is > 0 and var errors) x += context.PutString(x, y, $"{errors} err", Accent(9)) + 1;
            if (row.Log.Count(JobStream.Warning) is > 0 and var warnings) context.PutString(x, y, $"{warnings} warn", Accent(11));
        }
    }

    internal static (char Glyph, string Text, byte Color) Describe(JobState state) => state switch
    {
        JobState.NotStarted => ('○', "Queued", 7),
        JobState.Completed => ('✓', "Completed", 10),
        JobState.Failed => ('✗', "Failed", 9),
        JobState.Stopped => ('■', "Stopped", 7),
        JobState.Blocked => ('?', "Needs input", 11),
        _ => ('●', state.ToString(), 14),
    };
}
