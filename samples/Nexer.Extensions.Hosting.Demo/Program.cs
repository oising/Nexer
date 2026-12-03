using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Nexer.Extensions.Hosting;
using Nexer.Extensions.Hosting.Demo;
using Nexer.Extensions.Hosting.Demo.Services;
using Nexer.Extensions.Hosting.Demo.Views;
using Nexer.Hosting;
using Nexer.Ui.Testing;

// --smoke runs the app on a headless terminal, renders one frame, prints it and exits (no interactive terminal needed).
bool smoke = args.Contains("--smoke");
var headless = smoke ? new HeadlessHost(80, 25) : null;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.AddSingleton<ITaskStore, InMemoryTaskStore>();
builder.Services.AddSingleton<SystemStatus>();
builder.Services.AddHostedService<UptimeService>();
builder.Services.AddTransient<TasksViewModel>();

builder.AddNexer<DemoApplication>(o =>
    {
        o.Terminal = new ConsoleTerminalHostOptions { MouseMotion = true };
        if (headless != null) o.TerminalHostFactory = (_, _) => Task.FromResult<ITerminalHost>(headless);
    })
    .AddStartupWindow<TasksWindow>()
    .AddWindow<AboutWindow>();

using var host = builder.Build();

if (headless != null)
{
    host.Services.GetRequiredService<AboutWindow>();
    var app = host.Services.GetRequiredService<DemoApplication>();
    headless.Presented += (_, _) => app.Exit();
}

try
{
    await host.RunAsync();
}
catch (Exception ex) when (!smoke && ex is InvalidOperationException or PlatformNotSupportedException)
{
    Console.Error.WriteLine($"Cannot start the terminal host: {ex.Message}");
    Console.Error.WriteLine("Run the demo in an interactive terminal, or pass --smoke for a headless check.");
    return 2;
}

if (headless != null)
{
    var screen = headless.ScreenText();
    Console.WriteLine(screen);
    return screen.Contains("Tasks", StringComparison.Ordinal) && screen.Contains("Buy milk", StringComparison.Ordinal) ? 0 : 1;
}

return 0;
