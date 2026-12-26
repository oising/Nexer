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
/// Jobs write on their own threads, possibly while holding a collection's lock. Handlers therefore only queue a
/// notice (which stream, up to which index) and <see cref="Drain"/>, called on the UI thread, does the reading.
/// </remarks>
internal sealed class JobLog : IDisposable
{
    private readonly ConcurrentQueue<(Source Source, int Index)> notices = new();
    private readonly List<Source> sources = [];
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
        while (notices.TryDequeue(out var notice))
        {
            while (notice.Source.Next <= notice.Index)
            {
                if (!notice.Source.Read(notice.Source.Next, out var value))
                {
                    // Something else received (removed) the job's output; carry on after what is left.
                    notice.Source.Next = notice.Source.Count;
                    break;
                }

                notice.Source.Next++;
                Add(notice.Source.Stream, value);
            }
        }

        foreach (var leaf in leaves)
        {
            if (leaf.JobStateInfo is not { State: JobState.Failed, Reason: { } reason } || !failuresReported.Add(leaf)) continue;
            // Some job types also write the terminating error to the error stream.
            if (!entries.Any(e => e.Stream == JobStream.Error && e.Value?.ToString() == reason.Message)) Add(JobStream.Error, reason.Message);
        }

        if (finished && notices.IsEmpty) IsComplete = true;
    }

    public void Dispose()
    {
        foreach (var source in sources) source.Detach();
        sources.Clear();
    }

    private void Add(JobStream stream, object? value)
    {
        entries.Add(new JobEntry(stream, value));
        counts[(int)stream]++;
    }

    private void Attach<T>(JobStream stream, PSDataCollection<T> collection)
    {
        var source = new Source<T>(stream, collection, notices);
        sources.Add(source);
        // After subscribing, so nothing falls in between; Drain ignores indexes it has already passed.
        if (source.Count is > 0 and var count) notices.Enqueue((source, count - 1));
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

    private abstract class Source(JobStream stream)
    {
        public JobStream Stream { get; } = stream;
        public int Next { get; set; }
        public abstract int Count { get; }
        public abstract bool Read(int index, out object? value);
        public abstract void Detach();
    }

    private sealed class Source<T> : Source
    {
        private readonly PSDataCollection<T> collection;
        private readonly ConcurrentQueue<(Source, int)> notices;

        public Source(JobStream stream, PSDataCollection<T> collection, ConcurrentQueue<(Source, int)> notices) : base(stream)
        {
            this.collection = collection;
            this.notices = notices;
            collection.DataAdded += OnDataAdded;
        }

        public override int Count => collection.Count;

        public override bool Read(int index, out object? value)
        {
            bool read = TryRead(collection, index, out var item);
            value = item;
            return read;
        }

        public override void Detach() => collection.DataAdded -= OnDataAdded;

        private void OnDataAdded(object? sender, DataAddedEventArgs e) => notices.Enqueue((this, e.Index));
    }
}
