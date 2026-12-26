using System.Diagnostics;
using System.Management.Automation;
using Nexer.Input;
using Nexer.Ui.Testing;

namespace Nexer.PowerShell.Tests;

public sealed class JobViewerTests : IDisposable
{
    private readonly List<JobViewer> viewers = [];

    // Ends the formatter threads.
    public void Dispose() => viewers.ForEach(v => v.Dispose());

    private UiDriver Start(params Job[] jobs) => Start(new FakeJobSource(jobs));

    private UiDriver Start(FakeJobSource source)
    {
        var viewer = new JobViewer(source);
        viewers.Add(viewer);
        return new UiDriver(viewer, 110, 24);
    }

    // The clock is manual but formatting runs on a real thread, so tick until the screen gets there.
    private static void WaitFor(UiDriver driver, Func<string, bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition(driver.Text()))
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15), $"Timed out. Screen:\n{driver.Text()}");
            Thread.Sleep(10);
            driver.Advance(JobViewer.RefreshInterval);
        }
    }

    private static void WaitFor(UiDriver driver, string text) => WaitFor(driver, s => s.Contains(text, StringComparison.Ordinal));

    private static PSObject Row(string name, int size)
    {
        var row = new PSObject();
        row.Properties.Add(new PSNoteProperty("ItemName", name));
        row.Properties.Add(new PSNoteProperty("ItemSize", size));
        return row;
    }

    [Fact]
    public void FormatsObjectsLiveLikePowerShell()
    {
        var job = new FakeJob("build");
        var driver = Start(job);
        Assert.Contains("build", driver.Text());
        Assert.Contains("Running", driver.Text());

        job.Output.Add(Row("alpha", 11));
        WaitFor(driver, "alpha");
        Assert.Contains("ItemName ItemSize", driver.Text());
        Assert.Contains("--------", driver.Text());

        // A later object joins the same table, after a record of another stream.
        job.Warning.Add(new WarningRecord("slow disk"));
        job.Output.Add(Row("beta", 22));
        WaitFor(driver, "beta");
        string text = driver.Text();
        Assert.Contains("WARNING: slow disk", text);
        Assert.Equal(text.IndexOf("ItemName", StringComparison.Ordinal), text.LastIndexOf("ItemName", StringComparison.Ordinal));
        Assert.Contains("1 warn", text);
    }

    [Fact]
    public void KeepsArrivalOrderWhenAWarningFollowsATableRowAtOnce()
    {
        var log = new List<string>();
        using var formatter = new JobFormatter(80, text => { lock (log) log.Add(text); });
        formatter.Add(new JobEntry(JobStream.Output, Row("alpha", 11)));
        formatter.Add(new JobEntry(JobStream.Warning, new WarningRecord("slow disk")));
        formatter.Add(new JobEntry(JobStream.Output, Row("beta", 22)));
        formatter.Flush();
        string Text()
        {
            lock (log) return string.Concat(log);
        }

        Assert.True(SpinWait.SpinUntil(() => Text().Contains("beta") && Text().Contains("slow disk"), TimeSpan.FromSeconds(15)), Text());
        string text = Text();
        int alpha = text.IndexOf("alpha", StringComparison.Ordinal), warning = text.IndexOf("slow disk", StringComparison.Ordinal);
        Assert.True(alpha >= 0 && alpha < warning && warning < text.IndexOf("beta", StringComparison.Ordinal), text);
        Assert.Equal(alpha, text.LastIndexOf("alpha", StringComparison.Ordinal));
        Assert.Equal(text.IndexOf("ItemName", StringComparison.Ordinal), text.LastIndexOf("ItemName", StringComparison.Ordinal));
    }

    [Fact]
    public void LetsGoOfTheJobsWhenItIsClosedWithoutEverRunning()
    {
        var job = new FakeJob("a");
        var viewer = new JobViewer(new FakeJobSource(job));
        var log = viewer.Windows.OfType<JobOutputWindow>().Single().View.Log!;
        viewer.Dispose();
        viewer.Dispose();
        job.Output.Add(new PSObject("later"));
        log.Drain();
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void SelectingAnotherJobShowsItsOutput()
    {
        var first = new FakeJob("first");
        var second = new FakeJob("second");
        first.Output.Add(new PSObject("output of first"));
        second.Output.Add(new PSObject("output of second"));
        var driver = Start(first, second);
        WaitFor(driver, "output of first");
        driver.Key(Key.Down);
        WaitFor(driver, "output of second");
        Assert.DoesNotContain("output of first", driver.Text());
    }

    [Fact]
    public void NumberKeysFilterStreams()
    {
        var job = new FakeJob("a");
        job.Output.Add(new PSObject("plain text"));
        job.Error.Add(new ErrorRecord(new InvalidOperationException("went wrong"), "id", ErrorCategory.NotSpecified, null));
        var driver = Start(job);
        WaitFor(driver, s => s.Contains("plain text") && s.Contains("went wrong"));
        driver.Type("1");
        WaitFor(driver, s => !s.Contains("plain text") && s.Contains("went wrong"));
        driver.Type("1");
        WaitFor(driver, "plain text");
    }

    [Fact]
    public void StatusBarShowsWhichStreamsAreVisible()
    {
        var driver = Start(new FakeJob("a"));
        Assert.Contains("Streams 123456", driver.Row(23));
        driver.Type("3");
        Assert.Contains("Streams 12·456", driver.Row(23));

        // The same view from its own window; a job opened separately has its own filter.
        driver.Key(Key.Tab);
        Assert.Contains("Streams 12·456", driver.Row(23));
        driver.Key(Key.Tab);
        driver.Key(Key.Enter);
        Assert.Contains("Streams 123456", driver.Row(23));
    }

    [Fact]
    public void ShowsWriteHostAndTheReasonAJobFailed()
    {
        var job = new FakeJob("a");
        job.Information.Add(new InformationRecord(new HostInformationMessage { Message = "no ", NoNewLine = true }, "Write-Host"));
        job.Information.Add(new InformationRecord(new HostInformationMessage { Message = "newline", ForegroundColor = ConsoleColor.Red }, "Write-Host"));
        job.Finish(JobState.Failed);
        var driver = Start(job);
        WaitFor(driver, "no newline");
        Assert.Contains("Failed", driver.Text());
    }

    [Fact]
    public void ListsChildJobsByComputerOnlyWhenThereAreSeveral()
    {
        var single = new FakeJob("single", new FakeJob("onlychild"));
        var fanOut = new FakeJob("remote", new FakeJob("c1") { Computer = "server01" }, new FakeJob("c2") { Computer = "server02" });
        fanOut.ChildJobs[1].Output.Add(new PSObject("hello from 02"));
        var driver = Start(single, fanOut);
        Assert.DoesNotContain("onlychild", driver.Text());
        Assert.Contains("server01", driver.Text());
        for (int i = 0; i < 3; i++) driver.Key(Key.Down);
        WaitFor(driver, "hello from 02");
    }

    [Fact]
    public void ScrollsBackAndHoldsPositionWhileOutputArrives()
    {
        var job = new FakeJob("a");
        for (int i = 0; i < 100; i++) job.Output.Add(new PSObject($"line{i:000}"));
        var driver = Start(job);
        WaitFor(driver, "line099");
        driver.Key(Key.Tab);
        driver.Key(Key.Home);
        Assert.Contains("line000", driver.Text());
        job.Output.Add(new PSObject("line100"));
        for (int i = 0; i < 30; i++)
        {
            Thread.Sleep(10);
            driver.Advance(JobViewer.RefreshInterval);
        }

        Assert.Contains("line000", driver.Text());
        driver.Key(Key.End);
        Assert.Contains("line100", driver.Text());
    }

    [Fact]
    public void ReformatsWhenTheTerminalIsResized()
    {
        var job = new FakeJob("a");
        job.Output.Add(new PSObject("still here"));
        var driver = Start(job);
        WaitFor(driver, "still here");
        driver.Resize(60, 15);
        WaitFor(driver, "still here");
        Assert.Contains("Jobs", driver.Text());
    }

    [Fact]
    public void StopsARunningJobAndRemovesItOnConfirmation()
    {
        var job = new FakeJob("doomed");
        var source = new FakeJobSource(job, new FakeJob("other"));
        var driver = Start(source);
        driver.Key(Key.Delete);
        WaitFor(driver, "still running");
        Assert.Contains(job, source.Jobs);
        driver.Key(Key.Enter);

        driver.Type("s");
        WaitFor(driver, "Stopped");
        Assert.True(job.StopRequested);

        driver.Key(Key.Delete);
        WaitFor(driver, "Remove doomed");
        driver.Press("Alt+Y");
        WaitFor(driver, s => !s.Contains("doomed"));
        Assert.DoesNotContain(job, source.Jobs);
        Assert.Contains("other", driver.Text());
    }

    [Fact]
    public void EnterOpensAJobInItsOwnWindowAndEscapeClosesItThenTheViewer()
    {
        var job = new FakeJob("a");
        job.Output.Add(new PSObject("text"));
        var driver = Start(job);
        int windows = driver.Application.Windows.Count;
        driver.Key(Key.Enter);
        Assert.Equal(windows + 1, driver.Application.Windows.Count);
        driver.Key(Key.Escape);
        Assert.Equal(windows, driver.Application.Windows.Count);
        Assert.True(driver.Application.IsRunning);
        driver.Key(Key.Escape);
        Assert.False(driver.Application.IsRunning);
    }

    [Fact]
    public void ALongNameLeavesRoomForTheStateAndCounts()
    {
        var job = new FakeJob("a-job-with-quite-a-long-descriptive-name");
        for (int i = 0; i < 12; i++) job.Warning.Add(new WarningRecord("w"));
        job.Error.Add(new ErrorRecord(new InvalidOperationException("e"), "id", ErrorCategory.NotSpecified, null));
        job.Finish();
        string row = Start(job).Row(1);
        Assert.Contains("a-j", row);
        Assert.Contains("… Completed 1 err 12 warn", row);
    }

    [Fact]
    public void SaysSoWhenThereAreNoJobs() => Assert.Contains("No background jobs", Start().Text());
}
