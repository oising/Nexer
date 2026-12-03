using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Nexer.Extensions.Hosting.Demo.Views;
using Nexer.Ui;

namespace Nexer.Extensions.Hosting.Demo;

/// <summary>The application (menus and status bar in DemoApplication.xaml), constructed by dependency injection.</summary>
public sealed partial class DemoApplication : Application
{
    /// <summary>Matches <c>Command="About"</c> in XAML.</summary>
    public static readonly Command About = new("About");

    private readonly IServiceProvider services;
    private readonly ILogger<DemoApplication> logger;

    public DemoApplication(IServiceProvider services, ILogger<DemoApplication> logger)
    {
        this.services = services;
        this.logger = logger;
        InitializeComponent();
        ConfirmExit = false;
    }

    protected override bool OnCommand(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        if (command == About)
        {
            LogOpeningAbout();
            Windows.Add(services.GetRequiredService<AboutWindow>());
            return true;
        }

        return base.OnCommand(command);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Opening the About window.")]
    private partial void LogOpeningAbout();
}
