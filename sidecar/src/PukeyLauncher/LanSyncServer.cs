using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PukeyLauncher;

public sealed record SyncFileInfo(string Sha256, long Size);

public sealed record SyncManifest(
    string UpdatedUtc,
    SyncFileInfo? Sidecar,
    SyncFileInfo? MainLua);

/// <summary>
/// Minimal HTTP/1.1 LAN file server built on TcpListener (requires NO Administrator / HTTP URLACL permissions).
/// Serves /manifest.json, /files/PukeySidecar.Cli.exe, and /files/main.lua to the Guest PC.
/// </summary>
public sealed class LanSyncServer : IDisposable
{
    private readonly int _port;
    private readonly Func<string?> _getSidecarPath;
    private readonly Func<string?> _getMainLuaPath;
    private readonly Action<string> _log;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public bool IsRunning => _listener is not null;

    public LanSyncServer(
        int port,
        Func<string?> getSidecarPath,
        Func<string?> getMainLuaPath,
        Action<string> log)
    {
        _port = port;
        _getSidecarPath = getSidecarPath;
        _getMainLuaPath = getMainLuaPath;
        _log = log;
    }

    public void Start()
    {
        if (_listener is not null)
            return;

        _cts = new CancellationTokenSource();
        _listener = new TcpListener(IPAddress.Any, _port);
        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
        _log($"[SYNC] LAN-сервер раздачи запущен на порту {_port} (/manifest.json, /files/...)");
    }

    public void Stop()
    {
        if (_listener is null)
            return;

        try { _cts?.Cancel(); } catch { /* ignore */ }
        try { _listener.Stop(); } catch { /* ignore */ }
        _listener = null;
        _cts?.Dispose();
        _cts = null;
        _log("[SYNC] LAN-сервер раздачи остановлен.");
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        var listener = _listener;
        if (listener is null)
            return;

        while (!ct.IsCancellationRequested)
        {
            TcpClient? client = null;
            try
            {
                client = await listener.AcceptTcpClientAsync(ct);
                _ = Task.Run(() => HandleClientAsync(client, ct), ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception ex)
            {
                client?.Dispose();
                if (!ct.IsCancellationRequested)
                    _log($"[SYNC] Ошибка приёма соединения: {ex.Message}");
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client, CancellationToken ct)
    {
        using (client)
        {
            try
            {
                using var stream = client.GetStream();
                using var reader = new StreamReader(stream, Encoding.ASCII, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);

                string? requestLine = await reader.ReadLineAsync(ct);
                if (string.IsNullOrWhiteSpace(requestLine))
                    return;

                // Drain remaining request headers
                while (true)
                {
                    string? header = await reader.ReadLineAsync(ct);
                    if (string.IsNullOrEmpty(header))
                        break;
                }

                string[] parts = requestLine.Split(' ');
                if (parts.Length < 2 || !string.Equals(parts[0], "GET", StringComparison.OrdinalIgnoreCase))
                {
                    await SendStatusAsync(stream, "405 Method Not Allowed", "Method not allowed", ct);
                    return;
                }

                string path = parts[1].Split('?')[0];
                string remote = client.Client.RemoteEndPoint?.ToString() ?? "unknown";

                if (path == "/manifest.json")
                {
                    var manifest = BuildManifest();
                    byte[] body = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(manifest));
                    await SendBytesAsync(stream, "200 OK", "application/json; charset=utf-8", body, ct);
                    _log($"[SYNC] Отправлен manifest.json -> {remote}");
                }
                else if (path == "/files/PukeySidecar.Cli.exe")
                {
                    string? exePath = _getSidecarPath();
                    if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
                    {
                        await SendStatusAsync(stream, "404 Not Found", "Sidecar exe not found", ct);
                        return;
                    }
                    _log($"[SYNC] Отправка PukeySidecar.Cli.exe -> {remote}...");
                    await SendFileAsync(stream, exePath, "application/octet-stream", ct);
                    _log($"[SYNC] PukeySidecar.Cli.exe отправлен -> {remote}");
                }
                else if (path == "/files/main.lua")
                {
                    string? luaPath = _getMainLuaPath();
                    if (string.IsNullOrWhiteSpace(luaPath) || !File.Exists(luaPath))
                    {
                        await SendStatusAsync(stream, "404 Not Found", "main.lua not found", ct);
                        return;
                    }
                    await SendFileAsync(stream, luaPath, "text/plain; charset=utf-8", ct);
                    _log($"[SYNC] main.lua отправлен -> {remote}");
                }
                else
                {
                    await SendStatusAsync(stream, "404 Not Found", "Not found", ct);
                }
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // Client disconnected or cancelled.
            }
            catch (Exception ex)
            {
                _log($"[SYNC] Ошибка обработки запроса: {ex.Message}");
            }
        }
    }

    private SyncManifest BuildManifest()
    {
        SyncFileInfo? sidecar = null;
        string? exePath = _getSidecarPath();
        if (!string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath))
        {
            var fi = new FileInfo(exePath);
            sidecar = new SyncFileInfo(GameModInstaller.ComputeSha256(exePath), fi.Length);
        }

        SyncFileInfo? lua = null;
        string? luaPath = _getMainLuaPath();
        if (!string.IsNullOrWhiteSpace(luaPath) && File.Exists(luaPath))
        {
            var fi = new FileInfo(luaPath);
            lua = new SyncFileInfo(GameModInstaller.ComputeSha256(luaPath), fi.Length);
        }

        return new SyncManifest(DateTimeOffset.UtcNow.ToString("O"), sidecar, lua);
    }

    private static async Task SendStatusAsync(NetworkStream stream, string status, string text, CancellationToken ct)
    {
        byte[] body = Encoding.UTF8.GetBytes(text);
        await SendBytesAsync(stream, status, "text/plain; charset=utf-8", body, ct);
    }

    private static async Task SendBytesAsync(NetworkStream stream, string status, string contentType, byte[] body, CancellationToken ct)
    {
        string headers = $"HTTP/1.1 {status}\r\nContent-Type: {contentType}\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct);
        await stream.WriteAsync(body, ct);
        await stream.FlushAsync(ct);
    }

    private static async Task SendFileAsync(NetworkStream stream, string filePath, string contentType, CancellationToken ct)
    {
        using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        string headers = $"HTTP/1.1 200 OK\r\nContent-Type: {contentType}\r\nContent-Length: {fs.Length}\r\nConnection: close\r\n\r\n";
        byte[] headerBytes = Encoding.ASCII.GetBytes(headers);
        await stream.WriteAsync(headerBytes, ct);
        await fs.CopyToAsync(stream, 81920, ct);
        await stream.FlushAsync(ct);
    }

    public void Dispose() => Stop();
}
