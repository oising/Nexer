using System.Collections;
using System.Collections.Concurrent;
using System.Management.Automation;

namespace Nexer.PowerShell;

/// <summary>A PowerShell stream, numbered as in redirection operators (<c>2&gt;</c>, <c>3&gt;</c>, ...).</summary>
internal enum JobStream
{
    Output = 1,
    Error,
    Warning,
    Verbose,
    Debug,
    Information,
}

/// <summary>One record of a job, in the order it was seen.</summary>
internal readonly record struct JobEntry(JobStream Stream, object? Value);

/// <summary>
/// Follows the streams of a job (and its child jobs) without consuming them, so <c>Receive-Job</c> still returns
/// everything. Records are listed in arrival order from the moment the log is attached; what a job produced
/// earlier is listed stream by stream, since PowerShell does not record the order between streams.
/// </summary>
/// <remarks>
/// Jobs write on their own threads, while holding a collection's lock. Handlers therefore only queue the record, and
/// <see cref="Drain"/>, called on the UI thread, takes it from there. Records are taken as they are added rather than
/// read by index later: indexes start over whenever something else receives (removes) the job's output.
/// </remarks>
internal sealed class JobLog : IDisposable
{
    private readonly ConcurrentQueue<JobEntry> arrived = new();
    private readonly List<Action> detach = [];
    private readonly List<JobEntry> entries = [];
    private readonly HashSet<Job> failuresReported = [];
    private readonly Job[] leaves;
    private readonly int[] counts = new int[(int)JobStream.Information + 1];

    public JobLog(Job job)
    {
        Job = job;
        leaves = job.ChildJobs.Count > 0 ? [.. job.ChildJobs] : [job];
        foreach (var leaf in leaves)
        {
            Attach(JobStream.Output, leaf.Output);
            Attach(JobStream.Error, leaf.Error);
            Attach(JobStream.Warning, leaf.Warning);
            Attach(JobStream.Verbose, leaf.Verbose);
            Attach(JobStream.Debug, leaf.Debug);
            Attach(JobStream.Information, leaf.Information);
        }
    }

    public Job Job { get; }

    /// <summary>Everything read so far. UI thread only.</summary>
    public IReadOnlyList<JobEntry> Entries => entries;

    /// <summary>True when the job can produce no more output and all of it has been read.</summary>
    public bool IsComplete { get; private set; }

    public int Count(JobStream stream) => counts[(int)stream];

    /// <summary>The latest progress of a running job, e.g. <c>"Copying 40%"</c>, or null.</summary>
    public string? Progress
    {
        get
        {
            if (IsFinished(Job)) return null;
            foreach (var leaf in leaves)
            {
                var progress = leaf.Progress;
                int count = progress.Count;
                if (count == 0 || !TryRead(progress, count - 1, out var record) || record is null ||
                    record.RecordType == ProgressRecordType.Completed)
                {
                    continue;
                }

                return record.PercentComplete >= 0 ? $"{record.Activity} {record.PercentComplete}%" : record.Activity;
            }

            return null;
        }
    }

    public static bool IsFinished(Job job) =>
        job.JobStateInfo.State is JobState.Completed or JobState.Failed or JobState.Stopped;

    /// <summary>Reads what the job has produced since the last call. UI thread only.</summary>
    public void Drain()
    {
        // Sampled first: records written before the job finished are then certain to be read below.
        bool finished = IsFinished(Job);
        while (arrived.TryDequeue(out var entry)) Add(entry.Stream, entry.Value);

        foreach (var leaf in leaves)
        {
            if (leaf.JobStateInfo is not { State: JobState.Failed, Reason: { } reason } || !failuresReported.Add(leaf)) continue;
            // Some job types also write the terminating error to the error stream.
            if (!entries.Any(e => e.Stream == JobStream.Error && e.Value?.ToString() == reason.Message)) Add(JobStream.Error, reason.Message);
        }

        if (finished && arrived.IsEmpty) IsComplete = true;
    }

    public void Dispose()
    {
        foreach (var action in detach) action();
        detach.Clear();
    }

    private void Add(JobStream stream, object? value)
    {
        entries.Add(new JobEntry(stream, value));
        counts[(int)stream]++;
    }

    private void Attach<T>(JobStream stream, PSDataCollection<T> collection)
    {
        void OnDataAdding(object? sender, DataAddingEventArgs e) => arrived.Enqueue(new JobEntry(stream, e.ItemAdded));

        // The lock under which records are added and DataAdding is raised, so each is either already there or announced.
        lock (((ICollection)collection).SyncRoot)
        {
            for (int i = 0; i < collection.Count; i++) arrived.Enqueue(new JobEntry(stream, collection[i]));
            collection.DataAdding += OnDataAdding;
        }

        detach.Add(() => collection.DataAdding -= OnDataAdding);
    }

    private static bool TryRead<T>(PSDataCollection<T> collection, int index, out T? value)
    {
        try
        {
            value = collection[index];
            return true;
        }
        catch (Exception e) when (e is ArgumentOutOfRangeException or ObjectDisposedException)
        {
            value = default;
            return false;
        }
    }
}
