using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Nexer.Preview.Tests;

public class PreviewProtocolTests
{
    [Fact]
    public async Task RendersEditsAndKeepsLastPreviewOnInvalidXaml()
    {
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 1 });
        await ReadUntil(host, m => Type(m) == "ready");
        await Send(host, new { type = "resize", columns = 80, rows = 25 });
        await Send(host, new
        {
            type = "update",
            version = 1,
            uri = "file:///test.xaml",
            text = "<Window xmlns='https://nexer.dev/ui' Title='First' Width='40' Height='10'><Field Width='10' /></Window>",
        });
        var first = await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 1);
        Assert.Contains(first, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("First"));

        await Send(host, new { type = "input", data = "z" });
        var input = await ReadUntil(host, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("z"));
        Assert.NotEmpty(input);

        await Send(host, new { type = "update", version = 2, uri = "file:///test.xaml", text = "<Window" });
        var invalid = await ReadUntil(host, m => Type(m) == "diagnostics" && Version(m) == 2);
        var diagnostic = invalid[^1].GetProperty("items").EnumerateArray().ToArray();
        Assert.Contains(diagnostic, item => item.GetProperty("severity").GetString() == "error");
        Assert.DoesNotContain(invalid, m => Type(m) == "rendered");
        await Send(host, new { type = "input", data = "q" });
        await ReadUntil(host, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("q"));

        await Send(host, new
        {
            type = "update",
            version = 3,
            uri = "file:///test.xaml",
            text = "<Window xmlns='https://nexer.dev/ui' Title='Second' Width='40' Height='10' />",
        });
        var second = await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 3);
        Assert.Contains(second, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("Second"));
        await Send(host, new { type = "shutdown" });
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task RendersApplicationMenusAndHandlesResize()
    {
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 1 });
        await ReadUntil(host, m => Type(m) == "ready");
        await Send(host, new
        {
            type = "update",
            version = 1,
            uri = "file:///app.xaml",
            text = "<Application xmlns='https://nexer.dev/ui'><Application.Menus><Menu Title='File'><MenuItem Text='Open' /></Menu></Application.Menus></Application>",
        });
        var rendered = await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 1);
        Assert.Contains(rendered, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("File"));
        await Send(host, new { type = "resize", columns = 40, rows = 12 });
        await ReadUntil(host, m => Type(m) == "output" && m.GetProperty("data").GetString()!.Contains("File"));
        await Send(host, new { type = "shutdown" });
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task RejectsWrongProtocolVersion()
    {
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 999 });
        await ReadUntil(host, m => Type(m) == "fatal");
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.NotEqual(0, host.ExitCode);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BoundsDiagnosticsAndPreservesOmittedErrors(bool failToRender)
    {
        var attributes = string.Concat(Enumerable.Range(0, 199).Select(i => $" A{i:D3}='x'"));
        var labels = string.Concat(Enumerable.Repeat($"<Label{attributes}/>", 100));
        var invalidSplit = failToRender ? "<SplitPane><Panel/><Panel/><Panel/></SplitPane>" : "";
        var source = $"<Window xmlns='https://nexer.dev/ui' Width='40' Height='10'>{labels}{invalidSplit}</Window>";
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 1 });
        await ReadUntil(host, m => Type(m) == "ready");
        await Send(host, new { type = "update", version = 1, uri = "file:///test.xaml", text = source });

        var messages = await ReadUntil(host, m => Type(m) == "diagnostics" && Version(m) == 1);
        var frame = messages[^1];
        Assert.True(frame.GetRawText().Length <= 1024 * 1024);
        var items = frame.GetProperty("items").EnumerateArray().ToArray();
        var omission = Assert.Single(items, item => item.GetProperty("message").GetString()!.Contains("diagnostics omitted"));
        Assert.Equal(failToRender ? "error" : "warning", omission.GetProperty("severity").GetString());
        if (!failToRender)
            await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 1);

        await Send(host, new
        {
            type = "update",
            version = 2,
            uri = "file:///test.xaml",
            text = "<Window xmlns='https://nexer.dev/ui' Width='20' Height='5' />",
        });
        await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 2);
        await Send(host, new { type = "shutdown" });
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, host.ExitCode);
    }

    [Fact]
    public async Task RequestsRestartAfterBoundedDistinctLoads()
    {
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 1 });
        await ReadUntil(host, m => Type(m) == "ready");
        for (var version = 1; version <= 100; version++)
        {
            await Send(host, new
            {
                type = "update",
                version,
                uri = "file:///test.xaml",
                text = $"<Window xmlns='https://nexer.dev/ui' Title='Window {version}' Width='20' Height='5' />",
            });
            await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == version);
        }

        await ReadUntil(host, m => Type(m) == "restart");
        await Send(host, new { type = "shutdown" });
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, host.ExitCode);
    }

    [Theory]
    [InlineData("Windows\\DemoCheckBoxWindow.xaml", "Check box example 1")]
    [InlineData("Windows\\DemoScrollableWindow.xaml", "Scrollable Window")]
    [InlineData("DemoApplication.xaml", "File")]
    public async Task RendersRepositoryExamples(string relativePath, string expectedText)
    {
        var source = await File.ReadAllTextAsync(
            Path.Combine(RepositoryPath(), "samples", "Nexer.Demo", relativePath.Replace('\\', Path.DirectorySeparatorChar)),
            TestContext.Current.CancellationToken);
        using var host = StartHost();
        await Send(host, new { type = "hello", protocol = 1 });
        await ReadUntil(host, m => Type(m) == "ready");
        await Send(host, new { type = "update", version = 1, uri = "file:///sample.xaml", text = source });
        var messages = await ReadUntil(host, m => Type(m) == "rendered" && Version(m) == 1);
        var terminalOutput = string.Concat(messages.Where(m => Type(m) == "output")
            .Select(m => m.GetProperty("data").GetString()));
        var text = Regex.Replace(terminalOutput, @"\x1b\[[0-?]*[ -/]*[@-~]", "");
        Assert.True(text.Contains(expectedText), $"Expected sample to render '{expectedText}'.");
        await Send(host, new { type = "shutdown" });
        await host.WaitForExitAsync(TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.Equal(0, host.ExitCode);
    }

    private static Process StartHost()
    {
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name;
        var helper = Path.Combine(RepositoryPath(), "tools", "Nexer.Preview", "bin", configuration, "net10.0", "Nexer.Preview.dll");
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
        };
        start.ArgumentList.Add(helper);
        return Process.Start(start) ?? throw new InvalidOperationException("Could not start preview host.");
    }

    private static string RepositoryPath() =>
        Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));

    private static async Task Send(Process process, object message)
    {
        await process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message));
        await process.StandardInput.FlushAsync();
    }

    private static async Task<List<JsonElement>> ReadUntil(Process process, Func<JsonElement, bool> predicate)
    {
        var messages = new List<JsonElement>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (true)
        {
            var line = await process.StandardOutput.ReadLineAsync(timeout.Token);
            Assert.NotNull(line);
            using var json = JsonDocument.Parse(line);
            var item = json.RootElement.Clone();
            messages.Add(item);
            if (predicate(item)) return messages;
            Assert.NotEqual("fatal", Type(item));
            if (Type(item) == "diagnostics")
                Assert.DoesNotContain(item.GetProperty("items").EnumerateArray(),
                    diagnostic => diagnostic.GetProperty("severity").GetString() == "error");
        }
    }

    private static string? Type(JsonElement element) => element.GetProperty("type").GetString();
    private static long Version(JsonElement element) => element.GetProperty("version").GetInt64();
}
