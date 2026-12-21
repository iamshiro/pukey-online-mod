using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PukeyLauncher;

public sealed record SyncFileInfo(string Sha256, long Size);

public sealed record SyncManifest(
    int ProtocolVersion,
    string ModVersion,
    string UpdatedUtc,
    SyncFileInfo? Sidecar,
    SyncFileInfo? MainLua,
    SyncFileInfo? SteamDll = null);

/// <summary>
/// Read-only HTTP/1.1 LAN manifest server built on TcpListener (requires NO Administrator / HTTP URLACL permissions).
/// Serves ONLY /manifest.json (protocol version, mod version, and SHA-256 checksums) for safe pre-connect verification.
/// Executable files and scripts are never transferred between peers.
/// </summary>
public sealed class LanSyncServer : IDisposable
{
    private readonly int _port;
    private readonly int _protocolVersion;
    private readonly string _modVersion;
    private readonly Func<string?> _getSidecarPath;
    private readonly Func<string?> _getMainLuaPath;
    private readonly Func<string?>? _getSteamDllPath;
    private readonly Action<string> _log;
    private TcpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptLoop;

    public bool IsRunning => _listener is not null;

    public LanSyncServer(
        int port,
        int protocolVersion,
        string modVersion,
        Func<string?> getSidecarPath,
        Func<string?> getMainLuaPath,
        Action<string> log,
        Func<string?>? getSteamDllPath = null)
    {
        _port = port;
        _protocolVersion = protocolVersion;
        _modVersion = modVersion;
        _getSidecarPath = getSidecarPath;
        _getMainLuaPath = getMainLuaPath;
        _getSteamDllPath = getSteamDllPath;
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
        _log($"[VERIFY] LAN-сервер проверки версий запущен на порту {_port} (только /manifest.json, без передачи файлов)");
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
        _log("[VERIFY] LAN-сервер проверки версий остановлен.");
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
                    _log($"[VERIFY] Ошибка приёма соединения: {ex.Message}");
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
                    _log($"[VERIFY] Отправлен manifest.json (v{_modVersion}, proto={_protocolVersion}) -> {remote}");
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
                _log($"[VERIFY] Ошибка обработки запроса: {ex.Message}");
            }
        }
    }

    private SyncManifest BuildManifest()
    {
        return new SyncManifest(
            ProtocolVersion: _protocolVersion,
            ModVersion: _modVersion,
            UpdatedUtc: DateTimeOffset.UtcNow.ToString("O"),
            Sidecar: DescribeFile(_getSidecarPath()),
            MainLua: DescribeFile(_getMainLuaPath()),
            SteamDll: DescribeFile(_getSteamDllPath?.Invoke()));
    }

    private static SyncFileInfo? DescribeFile(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return null;

        var fi = new FileInfo(filePath);
        return new SyncFileInfo(GameModInstaller.ComputeSha256(filePath), fi.Length);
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

    public void Dispose() => Stop();
}
