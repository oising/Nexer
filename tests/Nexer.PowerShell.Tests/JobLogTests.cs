using System.Management.Automation;

namespace Nexer.PowerShell.Tests;

public class JobLogTests
{
    [Fact]
    public void ListsRecordsOfAllStreamsInArrivalOrderWithoutConsumingThem()
    {
        var job = new FakeJob("a");
        using var log = new JobLog(job);
        job.Output.Add(new PSObject("one"));
        job.Warning.Add(new WarningRecord("careful"));
        job.Output.Add(new PSObject("two"));
        log.Drain();

        Assert.Equal(["one", "careful", "two"], log.Entries.Select(e => e.Value!.ToString()));
        Assert.Equal([JobStream.Output, JobStream.Warning, JobStream.Output], log.Entries.Select(e => e.Stream));
        Assert.Equal(1, log.Count(JobStream.Warning));
        Assert.Equal(2, job.Output.Count);
    }

    [Fact]
    public void IncludesEarlierOutputOnce()
    {
        var job = new FakeJob("a");
        job.Output.Add(new PSObject("before"));
        using var log = new JobLog(job);
        job.Output.Add(new PSObject("after"));
        log.Drain();
        log.Drain();
        Assert.Equal(["before", "after"], log.Entries.Select(e => e.Value!.ToString()));
    }

    [Fact]
    public void ParentMergesChildJobs()
    {
        var one = new FakeJob("c1");
        var two = new FakeJob("c2");
        using var log = new JobLog(new FakeJob("parent", one, two));
        two.Output.Add(new PSObject("from two"));
        one.Output.Add(new PSObject("from one"));
        log.Drain();
        Assert.Equal(["from two", "from one"], log.Entries.Select(e => e.Value!.ToString()));
    }

    [Fact]
    public void SurvivesOutputBeingReceivedElsewhere()
    {
        var job = new FakeJob("a");
        using var log = new JobLog(job);
        job.Output.Add(new PSObject("one"));
        job.Output.Add(new PSObject("two"));
        log.Drain();
        job.Output.ReadAll();
        job.Output.Add(new PSObject("three"));
        log.Drain();
        // Also when it is received before the log gets to it.
        job.Output.Add(new PSObject("four"));
        job.Output.ReadAll();
        job.Output.Add(new PSObject("five"));
        log.Drain();
        Assert.Equal(["one", "two", "three", "four", "five"], log.Entries.Select(e => e.Value!.ToString()));
    }

    [Fact]
    public async Task LosesNothingWhileAJobWritesConcurrently()
    {
        const int total = 20_000;
        var job = new FakeJob("a");
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < total; i++) job.Output.Add(PSObject.AsPSObject(i));
            job.Finish();
        }, TestContext.Current.CancellationToken);
        using var log = new JobLog(job);
        while (!log.IsComplete)
        {
            TestContext.Current.CancellationToken.ThrowIfCancellationRequested();
            log.Drain();
        }

        await writer;
        Assert.Equal(Enumerable.Range(0, total), log.Entries.Select(e => (int)((PSObject)e.Value!).BaseObject));
    }
}
