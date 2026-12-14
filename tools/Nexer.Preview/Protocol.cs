using System.Text.Json;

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
}
