using System.Diagnostics;
using System.Management.Automation;
using Nexer.Hosting;

namespace Nexer.PowerShell;

/// <summary>
/// <para type="synopsis">Shows background jobs and their live output in a full-screen viewer.</para>
/// </summary>
/// <remarks>
/// The viewer runs on the pipeline thread, so the prompt waits while it is open; jobs carry on. It reads job
/// output without consuming it.
/// </remarks>
[Cmdlet(VerbsCommon.Show, "NexerJob")]
public sealed class ShowNexerJobCommand : PSCmdlet
{
    private readonly List<Job> jobs = [];
    private volatile JobViewer? viewer;
    private volatile bool stopping;

    /// <summary>Jobs to show. By default, all jobs of the session.</summary>
    [Parameter(Position = 0, ValueFromPipeline = true)]
    [ValidateNotNull]
    public Job[]? Job { get; set; }

    /// <inheritdoc/>
    protected override void ProcessRecord()
    {
        if (Job is not null) jobs.AddRange(Job);
    }

    /// <inheritdoc/>
    protected override void EndProcessing()
    {
        // An empty selection (Get-Job x | Show-NexerJob, or -Job @()) is not a request for every job.
        if (jobs.Count == 0 && (MyInvocation.ExpectingInput || MyInvocation.BoundParameters.ContainsKey(nameof(Job)))) return;
        if (Console.IsInputRedirected || Console.IsOutputRedirected)
        {
            ThrowTerminatingError(new ErrorRecord(
                new InvalidOperationException("Show-NexerJob needs an interactive terminal; standard input or output is redirected."),
                "NotInteractive", ErrorCategory.InvalidOperation, null));
        }

        // Out-String drops colours unless told to keep them. The setting is shared by the whole process.
        var style = PSStyle.Instance;
        var rendering = style.OutputRendering;
        style.OutputRendering = OutputRendering.Ansi;
        try
        {
            viewer = new JobViewer(new SessionJobs(this, jobs));
            if (stopping) return;
            var host = ConsoleTerminalHost.StartAsync().GetAwaiter().GetResult();
            try
            {
                viewer.Run(host);
            }
            finally
            {
                host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        }
        finally
        {
            viewer?.Dispose();
            viewer = null;
            style.OutputRendering = rendering;
        }
    }

    /// <inheritdoc/>
    protected override void StopProcessing()
    {
        stopping = true;
        var current = viewer;
        current?.Post(current.Exit);
    }

    // Everything here runs on the UI thread, which is the pipeline thread, so running commands is allowed.
    private sealed class SessionJobs(ShowNexerJobCommand command, List<Job> chosen) : IJobSource
    {
        private static readonly TimeSpan ListInterval = TimeSpan.FromSeconds(1);

        private readonly bool all = chosen.Count == 0;
        private IReadOnlyList<Job>? listed;
        private long listedAt;

        // Through Get-Job, since PSCmdlet.JobRepository leaves out jobs of other job managers, such as thread jobs.
        // The prompt is waiting, so new jobs are rare (event actions, timers) and need no quick polling.
        public IReadOnlyList<Job> GetJobs()
        {
            if (!all) return [.. chosen];
            if (listed is null || Stopwatch.GetElapsedTime(listedAt) >= ListInterval)
            {
                listed = [.. command.InvokeCommand.InvokeScript("Microsoft.PowerShell.Core\\Get-Job")
                    .Select(o => o.BaseObject).OfType<Job>().OrderBy(j => j.Id)];
                listedAt = Stopwatch.GetTimestamp();
            }

            return listed;
        }

        public void Remove(Job job)
        {
            command.InvokeCommand.InvokeScript("param($job) Microsoft.PowerShell.Core\\Remove-Job -Job $job -Force -ErrorAction Stop", job);
            chosen.Remove(job);
            listed = null;
        }
    }
}
