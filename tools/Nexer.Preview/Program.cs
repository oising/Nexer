using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Nexer.Input;
using Nexer.Preview;
using Nexer.Preview.Projection;
using Nexer.Ui;
using Nexer.Xaml;
using Nexer.Xaml.Compiler;

const int maxDocumentLength = 1_000_000;
const int maxCompilations = 100;
const string enterTerminal = "\u001b[?1049h\u001b[?25l\u001b[?1000h\u001b[?1002h\u001b[?1006h\u001b[?1004h\u001b[?2004h";
const string restoreTerminal = "\u001b[?2004l\u001b[?1004l\u001b[?1006l\u001b[?1002l\u001b[?1000l\u001b[m\u001b[?25h\u001b[?1049l";

Console.InputEncoding = Encoding.UTF8;
Console.OutputEncoding = new UTF8Encoding(false);
var protocol = new Protocol();
using var lines = new BlockingCollection<string>();
_ = Task.Run(() =>
{
    try
    {
        while (Console.In.ReadLine() is { } line) lines.Add(line);
    }
    finally
    {
        lines.CompleteAdding();
    }
});

PreviewSession? current = null;
int columns = 80, rows = 25, compilations = 0;
bool initialized = false, restarting = false;
long latestVersion = -1;
var decoder = new InputDecoder(e => current?.Host.Post(e));
try
{
    while (!lines.IsCompleted)
    {
        if (current is not null && current.RunTask.IsCompleted)
        {
            if (current.RunTask.IsFaulted) current.RunTask.GetAwaiter().GetResult();
            throw new InvalidOperationException("The preview UI stopped unexpectedly.");
        }

        if (!lines.TryTake(out var line, 25))
        {
            decoder.ResolveTimeout();
            continue;
        }

        using var message = JsonDocument.Parse(line);
        var root = message.RootElement;
        var type = root.GetProperty("type").GetString();
        if (!initialized)
        {
            if (type != "hello" || root.GetProperty("protocol").GetInt32() != 1)
                throw new InvalidDataException("Expected preview protocol version 1.");
            initialized = true;
            protocol.Send(new { type = "ready", protocol = 1 });
            protocol.Output(enterTerminal);
            continue;
        }

        switch (type)
        {
            case "shutdown":
                return;
            case "input":
                decoder.Feed(Encoding.UTF8.GetBytes(root.GetProperty("data").GetString() ?? ""));
                break;
            case "resize":
                columns = Math.Clamp(root.GetProperty("columns").GetInt32(), 1, 1000);
                rows = Math.Clamp(root.GetProperty("rows").GetInt32(), 1, 1000);
                current?.Host.Resize(columns, rows);
                break;
            case "update":
                {
                    if (restarting) break;
                    var version = root.GetProperty("version").GetInt64();
                    if (version <= latestVersion) break;
                    latestVersion = version;
                    var text = root.GetProperty("text").GetString() ?? "";
                    if (text.Length > maxDocumentLength)
                    {
                        protocol.Send(new { type = "diagnostics", version, items = new[] { new PreviewDiagnostic("error", "Document exceeds the preview size limit.", 1, 1) } });
                        break;
                    }

                    var projection = PreviewProjector.Project(text);
                    var diagnostics = projection.Diagnostics.ToList();
                    if (projection.Xaml is null || diagnostics.Any(d => d.Severity == "error"))
                    {
                        protocol.Send(new { type = "diagnostics", version, items = diagnostics });
                        break;
                    }

                    try
                    {
                        compilations++;
                        var rootObject = XamlLoader.Load(projection.Xaml);
                        var app = rootObject switch
                        {
                            Application application => application,
                            Window window => CreateApplication(window),
                            _ => throw new InvalidDataException("Projected XAML must have a Window or Application root."),
                        };
                        var candidate = new PreviewSession(app, new PreviewTerminalHost(protocol, columns, rows));
                        try
                        {
                            candidate.Start();
                            var completed = Task.WhenAny(candidate.Host.FirstFrame, candidate.RunTask).Wait(TimeSpan.FromSeconds(5));
                            if (!completed || !candidate.Host.FirstFrame.IsCompletedSuccessfully)
                            {
                                if (candidate.RunTask.IsFaulted) candidate.RunTask.GetAwaiter().GetResult();
                                throw new InvalidOperationException("The preview did not produce a frame.");
                            }

                            current?.Host.Deactivate();
                            current?.Dispose();
                            current = candidate;
                            current.Host.Activate();
                        }
                        catch
                        {
                            candidate.Dispose();
                            throw;
                        }

                        protocol.Send(new { type = "diagnostics", version, items = diagnostics });
                        protocol.Send(new { type = "rendered", version });
                    }
                    catch (NexerXamlCompilationException ex)
                    {
                        diagnostics.AddRange(ex.Diagnostics.Select(d =>
                        {
                            var location = projection.MapSourceLocation(d.Line, d.Column);
                            return new PreviewDiagnostic(
                                d.Severity == NexerXamlSeverity.Error ? "error" : "warning",
                                $"Preview projection: {d.Code}: {d.Message}", location.Line, location.Column);
                        }));
                        protocol.Send(new { type = "diagnostics", version, items = diagnostics });
                    }
                    catch (Exception ex) when (ex is not OutOfMemoryException)
                    {
                        diagnostics.Add(new PreviewDiagnostic("error", $"Preview failed: {ex.Message}", 1, 1));
                        protocol.Send(new { type = "diagnostics", version, items = diagnostics });
                    }

                    if (compilations >= maxCompilations && current is not null && !restarting)
                    {
                        restarting = true;
                        protocol.Send(new { type = "restart" });
                    }

                    break;
                }
            default:
                throw new InvalidDataException($"Unknown preview message type: {type}");
        }
    }
}
catch (Exception ex) when (ex is not OutOfMemoryException)
{
    protocol.Send(new { type = "fatal", message = ex.Message });
    Environment.ExitCode = 1;
}
finally
{
    current?.Dispose();
    if (initialized) protocol.Output(restoreTerminal);
}

static Application CreateApplication(Window window)
{
    var app = new Application { ConfirmExit = false };
    app.Windows.Add(window);
    return app;
}

internal sealed class PreviewSession(Application application, PreviewTerminalHost host) : IDisposable
{
    private readonly CancellationTokenSource stop = new();
    public PreviewTerminalHost Host { get; } = host;
    public Task RunTask { get; private set; } = Task.CompletedTask;

    public void Start() => RunTask = application.RunAsync(Host, stop.Token);

    public void Dispose()
    {
        Host.Deactivate();
        stop.Cancel();
        try
        {
            if (!RunTask.Wait(TimeSpan.FromSeconds(5)))
                throw new TimeoutException("The preview UI did not stop.");
        }
        catch (AggregateException ex)
        {
            Console.Error.WriteLine($"Preview UI stopped with an error: {ex.GetBaseException().Message}");
        }
        finally
        {
            Host.DisposeAsync().GetAwaiter().GetResult();
            stop.Dispose();
        }
    }
}
