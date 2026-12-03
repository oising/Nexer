using Microsoft.Extensions.Hosting;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting.Demo.Views;

/// <summary>Shows host information injected from the container.</summary>
public partial class AboutWindow : Window
{
    public AboutWindow(IHostEnvironment environment)
    {
        InitializeComponent();
        AppNameLabel.Text = $"Application: {environment.ApplicationName}";
        EnvironmentLabel.Text = $"Environment: {environment.EnvironmentName}";
    }

    private void OnOk(object? sender, EventArgs e) => Close();
}
