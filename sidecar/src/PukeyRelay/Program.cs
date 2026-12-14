using System.Net;
using PukeyRelay;

int port = 8080;
IPAddress bindAddress = IPAddress.Any;

for (int i = 0; i < args.Length; i++)
{
    switch (args[i])
    {
        case "--port" when i + 1 < args.Length && int.TryParse(args[i + 1], out int parsedPort) && parsedPort > 0 && parsedPort <= 65535:
            port = parsedPort;
            i++;
            break;
        case "--bind" when i + 1 < args.Length && IPAddress.TryParse(args[i + 1], out var parsedIp):
            bindAddress = parsedIp;
            i++;
            break;
    }
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cts.Cancel();
};

await using var relay = new PukeyRelayServer(bindAddress, port, Console.WriteLine);
await relay.StartAsync(cts.Token);

Console.WriteLine("=== PUKEY Online Blind WebSocket Relay (IAM-14) ===");
Console.WriteLine($"Endpoint: {relay.BoundWsBaseUrl}/ws?room=<roomId>&role=<host|guest>");
Console.WriteLine($"Health  : {relay.BoundHttpUrl}/health");
Console.WriteLine("Press Ctrl+C to stop.");

try
{
    await Task.Delay(Timeout.Infinite, cts.Token);
}
catch (OperationCanceledException)
{
    // Graceful shutdown.
}

await relay.StopAsync();
