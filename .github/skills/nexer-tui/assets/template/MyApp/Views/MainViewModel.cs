using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace MyApp.Views;

// View models use CommunityToolkit.Mvvm: its source generators emit plain properties and commands (no reflection),
// so they are trim/AOT safe and bind like hand-written code.
public sealed partial class TaskItem(string title) : ObservableObject
{
    [ObservableProperty]
    public partial string Title { get; set; } = title;
}

public sealed partial class MainViewModel : ObservableObject
{
    public MainViewModel()
    {
        Tasks.CollectionChanged += (_, _) => OnPropertyChanged(nameof(Summary));
    }

    public ObservableCollection<TaskItem> Tasks { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AddCommand))]
    public partial string NewTask { get; set; } = "";

    [ObservableProperty]
    public partial TaskItem? Selected { get; set; }

    public string Summary => Tasks.Count == 1 ? "1 task" : $"{Tasks.Count} tasks";

    // Generates AddCommand (IRelayCommand).
    [RelayCommand(CanExecute = nameof(CanAdd))]
    private void Add()
    {
        Tasks.Add(new TaskItem(NewTask.Trim()));
        NewTask = "";
    }

    private bool CanAdd() => !string.IsNullOrWhiteSpace(NewTask);

    // Generates RemoveCommand (IRelayCommand<TaskItem?>); bind CommandParameter="{Binding Selected}".
    [RelayCommand(CanExecute = nameof(CanRemove))]
    private void Remove(TaskItem? task) => Tasks.Remove(task!);

    private static bool CanRemove(TaskItem? task) => task is not null;
}
