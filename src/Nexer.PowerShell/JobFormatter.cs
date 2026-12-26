using System.Collections.Concurrent;
using System.Management.Automation;
using System.Management.Automation.Runspaces;

namespace Nexer.PowerShell;

/// <summary>
/// Turns job records into terminal text on a thread of its own: objects go through PowerShell's formatters
/// (<c>Out-String -Stream</c>, which formats like <c>Out-Default</c> but returns the text), other streams are
/// written as the console host would. One queue for all of them keeps the records in order.
/// </summary>
internal sealed class JobFormatter : IDisposable
{
    private const string Reset = "\e[0m";

    private static readonly TimeSpan PreviewDelay = TimeSpan.FromMilliseconds(300);

    private readonly BlockingCollection<JobEntry?> queue = [];
    private readonly Action<string> write;
    private readonly int width;
    private volatile bool disposed;

    // Formatter thread only. The formatters hold back the first objects of a table until a later one arrives, which
    // in a live view looks like missing output. After a pause the held objects are therefore shown through a throwaway
    // pipeline; when the real one lets go, the lines already shown are skipped so the table simply continues.
    private SteppablePipeline? pipeline;
    private bool tableStarted;
    private readonly List<object?> held = [];
    private readonly List<string> released = [];
    private List<string>? preview;
    private int previewed; // how many of the held objects the preview shows

    /// <param name="width">Width to format for.</param>
    /// <param name="write">Receives text, with <c>\n</c> line ends and SGR colours, on the formatter's thread.</param>
    public JobFormatter(int width, Action<string> write)
    {
        this.width = Math.Max(1, width);
        this.write = write;
        new Thread(Run) { IsBackground = true, Name = "Nexer job formatter" }.Start();
    }

    public void Add(JobEntry entry) => queue.Add(entry);

    /// <summary>Writes out anything the formatters hold back (e.g. for auto-sized tables).</summary>
    public void Flush() => queue.Add(null);

    /// <summary>Stops after the record being formatted. Does not wait for it: formatting may run a job object's code.</summary>
    public void Dispose()
    {
        disposed = true;
        queue.CompleteAdding();
    }

    private void Run()
    {
        try
        {
            using var runspace = RunspaceFactory.CreateRunspace(InitialSessionState.CreateDefault2());
            runspace.Open();
            // Thread-affine: script properties and format scripts evaluated below run in this runspace.
            Runspace.DefaultRunspace = runspace;
            while (!disposed && !queue.IsCompleted)
            {
                bool canPreview = held.Count > previewed;
                if (!queue.TryTake(out var entry, canPreview ? PreviewDelay : Timeout.InfiniteTimeSpan))
                {
                    if (canPreview && !queue.IsCompleted) Preview();
                }
                else if (entry is null) End();
                else if (entry.Value.Stream == JobStream.Output) FormatObject(entry.Value.Value);
                else
                {
                    // Objects still held arrived first, so they have to be shown first.
                    if (held.Count > previewed) Preview();
                    Emit(FormatRecord(entry.Value));
                }
            }

            pipeline?.Dispose();
        }
        catch (Exception e)
        {
            // Nothing above this frame can report it, and an unhandled exception would end the user's shell.
            Emit($"\e[31mCannot format job output: {e.Message}{Reset}\n");
        }
        finally
        {
            Runspace.DefaultRunspace = null;
        }
    }

    private SteppablePipeline CreatePipeline()
    {
        var created = ScriptBlock.Create($"Microsoft.PowerShell.Utility\\Out-String -Stream -Width {width}").GetSteppablePipeline();
        created.Begin(true);
        return created;
    }

    private void FormatObject(object? value)
    {
        try
        {
            pipeline ??= CreatePipeline();
            AddLines(released, pipeline.Process(value));
            bool isText = value is null or string or PSObject { BaseObject: string };
            // Once a table or list has started, nothing is held back any more.
            if (!tableStarted && !(isText && held.Count == 0))
            {
                if (released.TrueForAll(string.IsNullOrWhiteSpace))
                {
                    // At most the blank line above the table has come out.
                    held.Add(value);
                    return;
                }

                // Numbers and the like are written as plain text, without that line, and a table can still follow.
                tableStarted = held.Count > 0 || string.IsNullOrWhiteSpace(released[0]);
            }

            Release();
        }
        catch (Exception e) when (e is RuntimeException or InvalidOperationException)
        {
            // Typically raw format objects out of sequence. Start over with a new pipeline for the next object.
            Discard();
            Emit($"{value}{Reset}\n");
        }
    }

    private void Preview()
    {
        List<string> lines = [];
        try
        {
            using var throwaway = CreatePipeline();
            foreach (var value in held) AddLines(lines, throwaway.Process(value));
            AddLines(lines, throwaway.End());
        }
        catch (Exception e) when (e is RuntimeException or InvalidOperationException)
        {
            lines.Clear();
        }

        // The end of a table adds blank lines that a table still growing does not have yet.
        while (lines.Count > 0 && string.IsNullOrWhiteSpace(lines[^1])) lines.RemoveAt(lines.Count - 1);
        int shown = ShownOf(lines);
        preview = lines;
        previewed = held.Count;
        foreach (string line in lines.Skip(shown)) Emit($"{line}{Reset}\n");
    }

    private void End()
    {
        if (pipeline is null) return;
        try
        {
            AddLines(released, pipeline.End());
            Release();
        }
        catch (Exception e) when (e is RuntimeException or InvalidOperationException)
        {
            Emit($"\e[31m{e.Message}{Reset}\n");
        }

        Discard();
    }

    private void Discard()
    {
        pipeline?.Dispose();
        pipeline = null;
        tableStarted = false;
        held.Clear();
        released.Clear();
        preview = null;
        previewed = 0;
    }

    // Writes what the formatters let go of, except for what the preview has already shown.
    private void Release()
    {
        foreach (string line in released.Skip(ShownOf(released))) Emit($"{line}{Reset}\n");
        released.Clear();
        held.Clear();
        preview = null;
        previewed = 0;
    }

    // How many of these lines the preview has already shown. If the layout changed after all (say, wider columns), none:
    // show the table again rather than half of it. The number of blank lines above depends on what came before.
    private int ShownOf(List<string> lines)
    {
        if (preview is null || preview.Count == 0) return 0;
        string[] seen = [.. preview.SkipWhile(string.IsNullOrWhiteSpace)];
        int above = lines.TakeWhile(string.IsNullOrWhiteSpace).Count();
        return lines.Skip(above).Take(seen.Length).SequenceEqual(seen) ? above + seen.Length : 0;
    }

    private static void AddLines(List<string> lines, Array output)
    {
        foreach (object? line in output) lines.Add(line?.ToString() ?? "");
    }

    private void Emit(string text)
    {
        if (!disposed) write(text);
    }

    private static string FormatRecord(JobEntry entry)
    {
        var style = PSStyle.Instance.Formatting;
        return entry.Stream switch
        {
            JobStream.Error => $"{style.Error}{entry.Value}{Reset}\n",
            JobStream.Warning => $"{style.Warning}WARNING: {entry.Value}{Reset}\n",
            JobStream.Verbose => $"{style.Verbose}VERBOSE: {entry.Value}{Reset}\n",
            JobStream.Debug => $"{style.Debug}DEBUG: {entry.Value}{Reset}\n",
            _ => FormatInformation(entry.Value as InformationRecord),
        };
    }

    // Write-Host arrives here with its colours and -NoNewline.
    private static string FormatInformation(InformationRecord? record)
    {
        object? data = record?.MessageData;
        var message = data as HostInformationMessage ?? (data as PSObject)?.BaseObject as HostInformationMessage;
        if (message is null) return $"{data}{Reset}\n";
        string foreground = message.ForegroundColor is { } f ? PSStyle.Instance.Foreground.FromConsoleColor(f) : "";
        string background = message.BackgroundColor is { } b ? PSStyle.Instance.Background.FromConsoleColor(b) : "";
        return $"{foreground}{background}{message.Message}{Reset}{(message.NoNewLine == true ? "" : "\n")}";
    }
}
