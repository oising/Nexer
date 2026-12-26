using Nexer.Ui;

namespace Nexer.PowerShell;

/// <summary>A window with a job's live output.</summary>
internal sealed partial class JobOutputWindow : Window
{
    private readonly JobViewer viewer;

    /// <param name="isMain">The window beside the list, which follows its selection and cannot be closed.</param>
    public JobOutputWindow(JobViewer viewer, bool isMain)
    {
        this.viewer = viewer;
        InitializeComponent();
        IsMain = isMain;
        AbsolutePosition = isMain;
        CloseBox = !isMain;
    }

    public bool IsMain { get; }

    /// <summary>The numbers of the streams shown, with a dot for each hidden one, e.g. <c>"Streams 12·456"</c>.</summary>
    public string StreamIndicator => "Streams " + string.Concat(Enum.GetValues<JobStream>()
        .Select(s => View.IsStreamVisible(s) ? (char)('0' + (int)s) : '·'));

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
        StatusBar!.Text = StreamIndicator;
    }

    protected override void OnScreenResized()
    {
        if (IsMain) viewer.Arrange();
        else base.OnScreenResized();
    }

    private void OnClose(object? sender, EventArgs e)
    {
        if (IsMain) viewer.Exit();
        else Close();
    }

    private void OnStop(object? sender, EventArgs e) => viewer.StopSelected();
}
