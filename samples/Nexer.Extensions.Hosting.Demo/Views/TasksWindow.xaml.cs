using Nexer.Ui;

namespace Nexer.Extensions.Hosting.Demo.Views;

public partial class TasksWindow : Window
{
    public TasksWindow(TasksViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
    }

    private void OnSubmitted(object? sender, EventArgs e)
    {
        var vm = (TasksViewModel)DataContext!;
        if (vm.AddCommand.CanExecute(null)) vm.AddCommand.Execute(null);
    }
}
