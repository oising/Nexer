using System.Text.Json;
using Nexer.Preview.Projection;

namespace Nexer.Preview;

internal sealed class Protocol
{
    private readonly object gate = new();
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);

    public void Send<T>(T message)
    {
        lock (gate)
        {
            Console.Out.WriteLine(JsonSerializer.Serialize(message, Options));
            Console.Out.Flush();
        }
    }

    public void Output(string data)
    {
        const int maxChunkLength = 32_768;
        for (var start = 0; start < data.Length;)
        {
            var length = Math.Min(maxChunkLength, data.Length - start);
            if (start + length < data.Length && char.IsHighSurrogate(data[start + length - 1]))
                length--;
            Send(new { type = "output", data = data.Substring(start, length) });
            start += length;
        }
    }

    public void Diagnostics(long version, IReadOnlyList<PreviewDiagnostic> diagnostics)
    {
        const int maxItemsLength = 1_000_000;
        var items = new List<PreviewDiagnostic>();
        var length = 0;
        var omitted = 0;
        var omittedError = false;
        foreach (var diagnostic in diagnostics)
        {
            var itemLength = JsonSerializer.Serialize(diagnostic, Options).Length + 1;
            if (omitted > 0 || length + itemLength > maxItemsLength)
            {
                omitted++;
                omittedError |= diagnostic.Severity == "error";
                continue;
            }

            items.Add(diagnostic);
            length += itemLength;
        }

        if (omitted > 0)
            items.Add(new PreviewDiagnostic(omittedError ? "error" : "warning",
                $"{omitted} additional preview diagnostics omitted.", 1, 1));

        Send(new { type = "diagnostics", version, items });
    }
}
