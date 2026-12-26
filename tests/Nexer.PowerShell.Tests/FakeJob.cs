using System.Management.Automation;

namespace Nexer.PowerShell.Tests;

/// <summary>A job whose output and state are scripted by the test.</summary>
internal sealed class FakeJob : Job
{
    public FakeJob(string name, params Job[] children) : base("fake", name)
    {
        PSJobTypeName = "Fake";
        foreach (var child in children) ChildJobs.Add(child);
        SetJobState(JobState.Running);
    }

    public string Computer { get; init; } = "";
    public bool StopRequested { get; private set; }
    public override bool HasMoreData => Output.Count > 0;
    public override string Location => Computer;
    public override string StatusMessage => "";

    public void Finish(JobState state = JobState.Completed) => SetJobState(state);

    public override void StopJob()
    {
        StopRequested = true;
        SetJobState(JobState.Stopped);
    }
}

internal sealed class FakeJobSource(params Job[] jobs) : IJobSource
{
    public List<Job> Jobs { get; } = [.. jobs];
    public IReadOnlyList<Job> GetJobs() => [.. Jobs];
    public void Remove(Job job) => Jobs.Remove(job);
}
