using System.Diagnostics;
using Microsoft.Extensions.Hosting;

namespace Nexer.Extensions.Hosting.Demo.Services;

/// <summary>A task list shared by every view model (registered as a singleton).</summary>
public interface ITaskStore
{
    IReadOnlyList<string> GetAll();

    void Add(string title);

    void Remove(string title);
}

internal sealed class InMemoryTaskStore : ITaskStore
{
    private readonly List<string> tasks = ["Buy milk", "Write the README", "Ship it"];
    private readonly Lock gate = new();

    public IReadOnlyList<string> GetAll()
    {
        lock (gate) return [.. tasks];
    }

    public void Add(string title)
    {
        lock (gate) tasks.Add(title);
    }

    public void Remove(string title)
    {
        lock (gate) tasks.Remove(title);
    }
}

/// <summary>Live status shared with the UI; updated by <see cref="UptimeService"/> on a background thread.</summary>
public sealed class SystemStatus : Views.ObservableObject
{
    private string uptime = "0s";

    public string Uptime { get => uptime; set => Set(ref uptime, value); }
}

/// <summary>
/// A hosted service that runs alongside the UI. It sets <see cref="SystemStatus.Uptime"/> from a thread-pool thread;
/// Nexer bindings marshal the change notifications to the UI thread.
/// </summary>
internal sealed class UptimeService(SystemStatus status) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var clock = Stopwatch.StartNew();
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
        {
            status.Uptime = $"{(int)clock.Elapsed.TotalSeconds}s";
        }
    }
}
