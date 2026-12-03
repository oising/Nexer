using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using Microsoft.Extensions.Logging;
using Nexer.Extensions.Hosting.Demo.Services;

namespace Nexer.Extensions.Hosting.Demo.Views;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    protected void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;

    public bool CanExecute(object? parameter) => canExecute?.Invoke(parameter) ?? true;

    public void Execute(object? parameter) => execute(parameter);

    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>View model for <see cref="TasksWindow"/>; its dependencies come from the container.</summary>
public sealed partial class TasksViewModel : ObservableObject
{
    private readonly ITaskStore store;
    private readonly ILogger<TasksViewModel> logger;
    private string newTask = "";
    private string? selected;

    public TasksViewModel(ITaskStore store, SystemStatus status, ILogger<TasksViewModel> logger)
    {
        this.store = store;
        this.logger = logger;
        Status = status;
        Tasks = [.. store.GetAll()];
        AddCommand = new RelayCommand(_ => Add(), _ => !string.IsNullOrWhiteSpace(NewTask));
        RemoveCommand = new RelayCommand(p => Remove((string)p!), p => p is string);
        Tasks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    public SystemStatus Status { get; }

    public ObservableCollection<string> Tasks { get; }

    public string NewTask
    {
        get => newTask;
        set
        {
            if (Set(ref newTask, value)) AddCommand.RaiseCanExecuteChanged();
        }
    }

    public string? Selected { get => selected; set => Set(ref selected, value); }

    public string Summary => Tasks.Count == 1 ? "1 task" : $"{Tasks.Count} tasks";

    public RelayCommand AddCommand { get; }

    public RelayCommand RemoveCommand { get; }

    private void Add()
    {
        var title = NewTask.Trim();
        store.Add(title);
        Tasks.Add(title);
        NewTask = "";
        LogAdded(title);
    }

    private void Remove(string title)
    {
        store.Remove(title);
        Tasks.Remove(title);
        LogRemoved(title);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Added task '{Title}'.")]
    private partial void LogAdded(string title);

    [LoggerMessage(Level = LogLevel.Information, Message = "Removed task '{Title}'.")]
    private partial void LogRemoved(string title);
}
