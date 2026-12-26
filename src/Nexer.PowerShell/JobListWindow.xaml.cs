using Nexer.Ui;

namespace Nexer.PowerShell;

/// <summary>The window with the job list, at the left of the viewer.</summary>
internal sealed partial class JobListWindow : Window
{
    private readonly JobViewer viewer;

    public JobListWindow(JobViewer viewer)
    {
        this.viewer = viewer;
        InitializeComponent();
    }

    protected override void OnScreenResized() => viewer.Arrange();

    private void OnClose(object? sender, EventArgs e) => viewer.Exit();

    private void OnOpen(object? sender, EventArgs e) => viewer.OpenSelected();

    private void OnStop(object? sender, EventArgs e) => viewer.StopSelected();

    private void OnRemove(object? sender, EventArgs e) => viewer.RemoveSelected();

    private void OnNextWindow(object? sender, EventArgs e) => viewer.SwitchWindow(true);
}
