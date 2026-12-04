using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.Logging;
using Nexer.Extensions.Hosting.Demo.Services;

namespace Nexer.Extensions.Hosting.Demo.Views;

/// <summary>View model for <see cref="TasksWindow"/>; its dependencies come from the container.</summary>
public sealed partial class TasksViewModel : ObservableObject
{
    private readonly ITaskStore store;
    private readonly ILogger<TasksViewModel> logger;

    public TasksViewModel(ITaskStore store, SystemStatus status, ILogger<TasksViewModel> logger)
    {
        this.store = store;
        this.logger = logger;
        Status = status;
        Tasks = [.. store.GetAll()];
        Tasks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    public SystemStatus Status { get; }

    public ObservableCollection<string> Tasks { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string NewTask { get; set; } = "";

    [ObservableProperty]
    public partial string? Selected { get; set; }

    public string Summary => Tasks.Count == 1 ? "1 task" : $"{Tasks.Count} tasks";

    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        var title = NewTask.Trim();
        store.Add(title);
        Tasks.Add(title);
        NewTask = "";
        LogAdded(title);
    }

    private bool CanAdd() => !string.IsNullOrWhiteSpace(NewTask);

    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove(string? title)
    {
        store.Remove(title!);
        Tasks.Remove(title!);
        LogRemoved(title!);
    }

    private static bool CanRemove(string? title) => title is not null;

    [LoggerMessage(Level = LogLevel.Information, Message = "Added task '{Title}'.")]
    private partial void LogAdded(string title);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed task '{Title}'.")]
    private partial void LogRemoved(string title);
}
