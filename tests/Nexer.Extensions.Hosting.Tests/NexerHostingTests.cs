using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Nexer.Ui;
using Nexer.Ui.Controls;
using Nexer.Ui.Testing;

namespace Nexer.Extensions.Hosting.Tests;

public sealed class NexerHostingTests
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    [Fact]
    public async Task Startup_windows_are_constructed_by_DI_and_drawn()
    {
        var (host, terminal) = Build(b => b.AddStartupWindow<GreetingWindow>());
        var drawn = FirstFrame(terminal);

        await host.StartAsync(TestContext.Current.CancellationToken);
        await drawn.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        var app = host.Services.GetRequiredService<TestApplication>();
        Assert.Same(app, host.Services.GetRequiredService<Application>());
        Assert.Contains("Hello from DI", terminal.ScreenText());
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Application_exit_stops_the_host_and_disposes_the_terminal()
    {
        var (host, terminal) = Build();
        var drawn = FirstFrame(terminal);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await drawn.WaitAsync(Timeout, TestContext.Current.CancellationToken);

        host.Services.GetRequiredService<Application>().Exit();

        await host.WaitForShutdownAsync(TestContext.Current.CancellationToken).WaitAsync(Timeout, TestContext.Current.CancellationToken);
        Assert.True(terminal.Input.Completion.IsCompleted);
    }

    [Fact]
    public async Task Stopping_the_host_exits_the_application()
    {
        var (host, terminal) = Build();
        var drawn = FirstFrame(terminal);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await drawn.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var app = host.Services.GetRequiredService<Application>();

        await host.StopAsync(TestContext.Current.CancellationToken).WaitAsync(Timeout, TestContext.Current.CancellationToken);

        Assert.False(app.IsRunning);
        Assert.True(terminal.Input.Completion.IsCompleted);
    }

    [Fact]
    public async Task Exit_with_StopHostOnExit_false_leaves_the_host_running()
    {
        var (host, terminal) = Build(b => b.Configure(o => o.StopHostOnExit = false));
        var drawn = FirstFrame(terminal);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await drawn.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

        host.Services.GetRequiredService<Application>().Exit();
        await WaitUntil(() => terminal.Input.Completion.IsCompleted);

        Assert.False(lifetime.ApplicationStopping.IsCancellationRequested);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_failing_application_restores_the_terminal_stops_the_host_and_surfaces_the_error()
    {
        var (host, terminal) = Build();
        var drawn = FirstFrame(terminal);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await drawn.WaitAsync(Timeout, TestContext.Current.CancellationToken);
        var lifetime = host.Services.GetRequiredService<IHostApplicationLifetime>();

        host.Services.GetRequiredService<Application>().Post(() => throw new InvalidOperationException("boom"));

        await WaitUntil(() => lifetime.ApplicationStopping.IsCancellationRequested);
        Assert.True(terminal.Input.Completion.IsCompleted);
        var ex = await Assert.ThrowsAnyAsync<Exception>(() => host.StopAsync(TestContext.Current.CancellationToken));
        Assert.Contains("boom", ex.ToString());
    }

    [Fact]
    public void Builder_overload_removes_the_console_logger_only()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Logging.AddConsole().AddDebug();

        builder.AddNexer<TestApplication>();

        var providers = builder.Services.Where(d => d.ServiceType == typeof(ILoggerProvider)).Select(d => d.ImplementationType?.Name).ToList();
        Assert.DoesNotContain("ConsoleLoggerProvider", providers);
        Assert.Contains("DebugLoggerProvider", providers);
    }

    [Fact]
    public void AddNexer_twice_throws()
    {
        var services = new ServiceCollection();
        services.AddNexer<TestApplication>();

        Assert.Throws<InvalidOperationException>(() => services.AddNexer<Application>());
    }

    private static (IHost Host, HeadlessHost Terminal) Build(Action<NexerBuilder>? configure = null)
    {
        var terminal = new HeadlessHost(60, 20);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
        builder.Services.AddSingleton(new Greeter("Hello from DI"));
        var nexer = builder.AddNexer<TestApplication>(o => o.TerminalHostFactory = (_, _) => Task.FromResult<Nexer.Hosting.ITerminalHost>(terminal));
        configure?.Invoke(nexer);
        return (builder.Build(), terminal);
    }

    private static Task FirstFrame(HeadlessHost terminal)
    {
        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        terminal.Presented += (_, _) => tcs.TrySetResult();
        return tcs.Task;
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(Timeout);
        while (!condition())
        {
            await Task.Delay(10, cts.Token);
        }
    }

    public sealed record Greeter(string Message);

    public sealed class TestApplication : Application
    {
        public TestApplication() => ConfirmExit = false;
    }

    public sealed class GreetingWindow : Window
    {
        public GreetingWindow(Greeter greeter)
        {
            Title = "Greeting";
            Width = 30;
            Height = 5;
            Children.Add(new Label { Text = greeter.Message });
        }
    }
}
