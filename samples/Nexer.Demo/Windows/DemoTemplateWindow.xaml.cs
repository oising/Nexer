using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Nexer.Ui;

namespace Nexer.Demo;

/// <summary>
/// The data template demo: a long list whose two-line rows are widgets bound to a <see cref="DemoJob"/>. A timer
/// changes the jobs, and the visible rows follow through their bindings (see docs\binding.md).
/// </summary>
public partial class DemoTemplateWindow : Window
{
    private static readonly TimeSpan UpdateInterval = TimeSpan.FromMilliseconds(250);

    private UiTimer? timer;

    /// <summary>Creates the window with a fresh view model as its <see cref="Widget.DataContext"/>.</summary>
    public DemoTemplateWindow()
    {
        InitializeComponent();
        DataContext = new TemplateDemoViewModel();
    }

    /// <summary>The view model.</summary>
    public TemplateDemoViewModel ViewModel => (TemplateDemoViewModel)DataContext!;

    /// <inheritdoc/>
    protected override void OnAddedToApplication()
    {
        base.OnAddedToApplication();
        timer ??= Application!.AddTimer(UpdateInterval, () => ViewModel.Tick(), recurring: true);
    }

    /// <inheritdoc/>
    protected override void OnClosed()
    {
        timer?.Dispose();
        timer = null;
        base.OnClosed();
    }
}

/// <summary>A job in the demo list.</summary>
public sealed partial class DemoJob(string name, int progress, int speed) : ObservableObject
{
    /// <summary>The name.</summary>
    public string Name { get; } = name;

    /// <summary>The progress, 0 to 100.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Status))]
    public partial int Progress { get; private set; } = progress;

    /// <summary>The state shown next to the name.</summary>
    public string Status => Progress switch
    {
        0 => "Queued",
        100 => "Done",
        _ => "Running",
    };

    /// <summary>Moves the job on by one step; a finished job starts again.</summary>
    public void Advance() => Progress = Progress == 100 ? 0 : Math.Min(100, Progress + speed);
}

/// <summary>The view model behind <see cref="DemoTemplateWindow"/>.</summary>
public sealed partial class TemplateDemoViewModel : ObservableObject
{
    private const int JobCount = 200;

    // The "&" is shown as is: labels in a data template have no mnemonics.
    private static readonly string[] Tasks = ["Copy photos", "Index R&D notes", "Build website", "Back up mail", "Encode video"];

    /// <summary>Creates the view model with its jobs.</summary>
    public TemplateDemoViewModel()
    {
        Jobs = [.. Enumerable.Range(1, JobCount).Select(i => new DemoJob(
            string.Create(CultureInfo.InvariantCulture, $"{i:000} {Tasks[(i - 1) % Tasks.Length]}"),
            progress: i * 37 % 100,
            speed: 1 + (i % 4)))];
    }

    /// <summary>The jobs in the list.</summary>
    public IReadOnlyList<DemoJob> Jobs { get; }

    /// <summary>The selected job, if any.</summary>
    [ObservableProperty]
    public partial DemoJob? Selected { get; set; }

    /// <summary>Whether the jobs make progress.</summary>
    [ObservableProperty]
    public partial bool IsLive { get; set; } = true;

    /// <summary>Advances every job while <see cref="IsLive"/>.</summary>
    public void Tick()
    {
        if (!IsLive) return;
        foreach (var job in Jobs) job.Advance();
    }
}
