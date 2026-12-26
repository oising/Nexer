using System.Management.Automation;
using Nexer.Input;
using Nexer.Ui;
using Nexer.Ui.Controls;
using Nexer.Ui.Menus;
using Key = Nexer.Input.Key;

namespace Nexer.PowerShell;

/// <summary>The jobs the viewer shows and what it can do to them.</summary>
internal interface IJobSource
{
    IReadOnlyList<Job> GetJobs();

    /// <summary>Removes a finished job from the session.</summary>
    void Remove(Job job);
}

/// <summary>The full-screen job viewer: a job list beside the live output of the selected job.</summary>
internal sealed class JobViewer : Application
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(50);

    private readonly IJobSource source;
    private readonly Dictionary<Job, JobLog> logs = [];
    private readonly JobListWindow listWindow;
    private readonly JobOutputWindow outputWindow;

    public JobViewer(IJobSource source)
    {
        this.source = source;
        HideMenuBar = true;
        ConfirmExit = false;
        outputWindow = new JobOutputWindow(this, isMain: true);
        listWindow = new JobListWindow(this);
        listWindow.List.SelectionChanged += (_, _) => outputWindow.View.Log = listWindow.List.Selected?.Log;
        listWindow.List.Opened += (_, _) => OpenSelected();
        Windows.Add(outputWindow);
        Windows.Add(listWindow);
        Exiting += (_, _) => Release();
        AddTimer(RefreshInterval, RefreshJobs, recurring: true);
        RefreshJobs();
        // The screen size is known once a host is attached; posted work runs before the first frame.
        Post(Arrange);
    }

    /// <summary>Places the two main windows side by side over the whole desktop.</summary>
    internal void Arrange()
    {
        int height = Math.Max(3, DesktopBottom - DesktopTop);
        int listWidth = Math.Min(Math.Clamp(ScreenWidth / 3, 24, 38), Math.Max(3, ScreenWidth - 10));
        listWindow.SetDimensions(0, DesktopTop, listWidth, height);
        outputWindow.SetDimensions(listWidth, DesktopTop, Math.Max(3, ScreenWidth - listWidth), height);
    }

    protected override bool OnKeypress(KeyEvent key)
    {
        if (ActiveMenu is null && !IsModalActive)
        {
            var gesture = KeyGesture.FromEvent(key);
            if (gesture == KeyGesture.Parse("Ctrl+C") || gesture == KeyGesture.Parse("Q"))
            {
                Exit();
                return true;
            }

            if (key.Key is Key.Tab or Key.BackTab)
            {
                SwitchWindow(key.Key == Key.Tab && (key.Modifiers & KeyModifiers.Shift) == 0);
                return true;
            }

            if (key.Key == Key.Character && key.Modifiers == KeyModifiers.None && key.Char.Value is >= '1' and <= '6')
            {
                ActiveOutput.View.ToggleStream((JobStream)(key.Char.Value - '0'));
                return true;
            }
        }

        return base.OnKeypress(key);
    }

    /// <summary>The output window that keys apply to: the active one, or the main one from the list.</summary>
    private JobOutputWindow ActiveOutput => ActiveWindow as JobOutputWindow ?? outputWindow;

    internal void OpenSelected()
    {
        if (listWindow.List.Selected is not { } row) return;
        var window = new JobOutputWindow(this, isMain: false)
        {
            Width = Math.Max(20, ScreenWidth * 2 / 3),
            Height = Math.Max(6, (DesktopBottom - DesktopTop) * 2 / 3),
            Centered = true,
        };
        Windows.Add(window);
        window.View.Log = row.Log;
        window.Update();
    }

    internal void StopSelected()
    {
        if (ActiveJob is not { } job || JobLog.IsFinished(job)) return;
        // StopJob waits for the job, so keep it off the UI thread. The list shows the outcome.
        _ = Task.Run(() =>
        {
            try
            {
                job.StopJob();
            }
            catch (Exception e)
            {
                Post(() => _ = MessageBox.ShowAsync(this, "Cannot stop job", e.Message));
            }
        });
    }

    internal async void RemoveSelected()
    {
        if (listWindow.List.Selected is not { IsChild: false, Job: var job }) return;
        try
        {
            if (!JobLog.IsFinished(job))
            {
                await MessageBox.ShowAsync(this, "Remove job", $"{job.Name} is still running. Stop it first.");
                return;
            }

            var answer = await MessageBox.ShowAsync(this, "Remove job", $"Remove {job.Name} and its output?", MessageBoxButtons.YesNo);
            if (answer != MessageBoxResult.Yes) return;
            source.Remove(job);
            RefreshJobs();
        }
        catch (Exception e)
        {
            // async void: an exception escaping here would end the UI loop.
            await MessageBox.ShowAsync(this, "Cannot remove job", e.Message);
        }
    }

    private Job? ActiveJob => ActiveWindow is JobOutputWindow { View.Log: { } log } ? log.Job : listWindow.List.Selected?.Job;

    private void RefreshJobs()
    {
        var rows = new List<JobRow>();
        foreach (var job in source.GetJobs())
        {
            rows.Add(new JobRow(LogOf(job), IsChild: false));
            if (job.ChildJobs.Count > 1) rows.AddRange(job.ChildJobs.Select(child => new JobRow(LogOf(child), IsChild: true)));
        }

        foreach (var log in logs.Values) log.Drain();
        listWindow.List.SetRows(rows);

        var current = rows.Select(r => r.Job).ToHashSet();
        foreach (var gone in logs.Keys.Where(j => !current.Contains(j)).ToArray())
        {
            foreach (var window in Windows.OfType<JobOutputWindow>().ToArray())
            {
                if (window.View.Log == logs[gone] && !window.IsMain) window.Close();
            }

            logs[gone].Dispose();
            logs.Remove(gone);
        }

        foreach (var window in Windows.OfType<JobOutputWindow>()) window.Update();
    }

    private JobLog LogOf(Job job)
    {
        if (!logs.TryGetValue(job, out var log)) logs[job] = log = new JobLog(job);
        return log;
    }

    private void Release()
    {
        foreach (var window in Windows.OfType<JobOutputWindow>()) window.View.Stop();
        foreach (var log in logs.Values) log.Dispose();
        logs.Clear();
    }

    internal static StatusKey Shortcut(string key, string text, Action action)
    {
        var shortcut = new StatusKey { Key = KeyGesture.Parse(key), Text = text };
        shortcut.Click += (_, _) => action();
        return shortcut;
    }
}

internal sealed class JobListWindow : Window
{
    private readonly JobViewer viewer;

    public JobListWindow(JobViewer viewer)
    {
        this.viewer = viewer;
        Title = "Jobs";
        AbsolutePosition = true;
        CloseBox = false;
        Children.Add(List);
        StatusBar = new StatusBar
        {
            Keys =
            {
                JobViewer.Shortcut("Esc", "Close", viewer.Exit),
                JobViewer.Shortcut("Enter", "Open", viewer.OpenSelected),
                JobViewer.Shortcut("S", "Stop", viewer.StopSelected),
                JobViewer.Shortcut("Del", "Remove", viewer.RemoveSelected),
            },
            Text = "Tab: output  1-6: streams",
        };
    }

    public JobListView List { get; } = new();

    protected override void OnAddedToApplication()
    {
        base.OnAddedToApplication();
        viewer.Arrange();
    }

    protected override void OnScreenResized() => viewer.Arrange();

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        List.SetDimensions(0, 0, ClientWidth, ClientHeight);
    }
}

internal sealed class JobOutputWindow : Window
{
    private readonly JobViewer viewer;

    /// <param name="isMain">The window beside the list, which follows its selection and cannot be closed.</param>
    public JobOutputWindow(JobViewer viewer, bool isMain)
    {
        this.viewer = viewer;
        IsMain = isMain;
        AbsolutePosition = isMain;
        CloseBox = !isMain;
        Children.Add(View);
        StatusBar = new StatusBar
        {
            Keys =
            {
                JobViewer.Shortcut("Esc", "Close", isMain ? viewer.Exit : Close),
                JobViewer.Shortcut("S", "Stop", viewer.StopSelected),
            },
        };
    }

    public bool IsMain { get; }

    public JobOutputView View { get; } = new();

    /// <summary>Takes in new output and brings the title and stream display up to date.</summary>
    public void Update()
    {
        View.Refresh();
        string title = "Output";
        if (View.Log is { } log)
        {
            title = $"{log.Job.Name} - {JobListView.Describe(log.Job.JobStateInfo.State).Text}";
            if (log.Progress is { } progress) title += $" - {progress}";
            if (View.ScrollOffset > 0) title += $" [-{View.ScrollOffset}]";
        }

        Title = title;
        StatusBar!.Text = "Streams: " + string.Join(' ', Enum.GetValues<JobStream>()
            .Select(s => View.IsStreamVisible(s) ? $"{(int)s}:{s}" : $"{(int)s}:-"));
    }

    protected override void OnScreenResized()
    {
        if (IsMain) viewer.Arrange();
        else base.OnScreenResized();
    }

    protected override void OnSizeChanged()
    {
        base.OnSizeChanged();
        View.SetDimensions(0, 0, ClientWidth, ClientHeight);
    }
}
