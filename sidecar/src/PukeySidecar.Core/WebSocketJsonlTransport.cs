using System.Collections.Concurrent;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace PukeySidecar.Core;

/// <summary>
/// WebSocket JSONL (UTF-8, v: 0) Host transport over a blind relay server (IAM-14).
/// Connects outbound to the relay so Host works behind NAT/CGNAT without port forwarding.
/// </summary>
public sealed class WebSocketJsonlHostTransport : IHostPeerTransport
{
    private const int MaxFrameBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Uri _wsUri;
    private readonly TimeSpan _connectTimeout;
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private Task? _receiveLoop;
    private volatile bool _guestPeerConnected;
    private bool _started;
    private bool _disposed;

    public Uri RelayUri => _wsUri;
    public bool IsRelayConnected => _socket.State == WebSocketState.Open;
    public bool IsGuestConnected => _socket.State == WebSocketState.Open && _guestPeerConnected;
    public string TransportDescription => $"WebSocket Relay {_wsUri}";

    public event Action<string>? OnLineReceived;
    public event Action? OnGuestConnected;
    public event Action? OnGuestDisconnected;

    public WebSocketJsonlHostTransport(string relayBaseUrl, string roomId, TimeSpan? connectTimeout = null)
        : this(RelayProtocolConstants.BuildWebSocketUri(relayBaseUrl, roomId, RelayProtocolConstants.RoleHost), connectTimeout)
    {
    }

    public WebSocketJsonlHostTransport(Uri wsUri, TimeSpan? connectTimeout = null)
    {
        _wsUri = wsUri ?? throw new ArgumentNullException(nameof(wsUri));
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeoutCts.CancelAfter(_connectTimeout);
        _socket.ConnectAsync(_wsUri, timeoutCts.Token).GetAwaiter().GetResult();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        if (_disposed || _socket.State != WebSocketState.Open || !_guestPeerConnected)
            return false;

        byte[] payload = Utf8NoBom.GetBytes(jsonLine);
        try
        {
            if (!_sendLock.Wait(TimeSpan.FromSeconds(5), _cts.Token))
                return false;

            try
            {
                if (_socket.State != WebSocketState.Open || !_guestPeerConnected)
                    return false;

                _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, endOfMessage: true, _cts.Token)
                    .GetAwaiter()
                    .GetResult();
                return true;
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (WebSocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                string? text = await ReadTextMessageAsync(_socket, buffer, MaxFrameBytes, ct).ConfigureAwait(false);
                if (text is null)
                    break;

                string trimmed = text.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (TryHandleRelayControl(trimmed))
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (WebSocketException)
        {
            // Relay disconnected.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown.
        }
        finally
        {
            bool wasConnected = _guestPeerConnected;
            _guestPeerConnected = false;
            if (wasConnected)
            {
                OnGuestDisconnected?.Invoke();
            }
        }
    }

    private bool TryHandleRelayControl(string json)
    {
        string? type = ProtocolJson.PeekMessageType(json);
        if (type == RelayProtocolConstants.TypeRelayWelcome)
        {
            bool peerConnected = ParsePeerConnectedFlag(json);
            if (peerConnected && !_guestPeerConnected)
            {
                _guestPeerConnected = true;
                OnGuestConnected?.Invoke();
            }
            return true;
        }

        if (type == RelayProtocolConstants.TypeRelayPeerConnected)
        {
            if (!_guestPeerConnected)
            {
                _guestPeerConnected = true;
                OnGuestConnected?.Invoke();
            }
            return true;
        }

        if (type == RelayProtocolConstants.TypeRelayPeerDisconnected)
        {
            if (_guestPeerConnected)
            {
                _guestPeerConnected = false;
                _inboundLines.Clear();
                OnGuestDisconnected?.Invoke();
            }
            return true;
        }

        return false;
    }

    internal static bool ParsePeerConnectedFlag(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("peerConnected", out var prop) &&
                (prop.ValueKind == JsonValueKind.True || prop.ValueKind == JsonValueKind.False))
            {
                return prop.GetBoolean();
            }
        }
        catch (JsonException)
        {
            // Ignore malformed control payload.
        }

        return false;
    }

    internal static async Task<string?> ReadTextMessageAsync(
        WebSocket socket,
        byte[] buffer,
        int maxBytes,
        CancellationToken ct)
    {
        using var ms = new MemoryStream();
        while (true)
        {
            var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
            if (result.MessageType == WebSocketMessageType.Close)
                return null;

            if (result.Count > 0)
            {
                if (ms.Length + result.Count > maxBytes)
                    throw new InvalidOperationException($"WebSocket frame exceeded limit of {maxBytes} bytes.");
                ms.Write(buffer, 0, result.Count);
            }

            if (result.EndOfMessage)
            {
                if (result.MessageType != WebSocketMessageType.Text)
                    return string.Empty;
                return Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length);
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "host_shutdown", closeCts.Token)
                    .GetAwaiter()
                    .GetResult();
            }
        }
        catch
        {
            // Ignore close handshake errors on dispose.
        }

        try { _socket.Dispose(); } catch { /* ignore */ }
        try { _receiveLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _sendLock.Dispose();
        _cts.Dispose();
    }
}

/// <summary>
/// WebSocket JSONL (UTF-8, v: 0) Guest transport over a blind relay server (IAM-14).
/// </summary>
public sealed class WebSocketJsonlGuestTransport : IGuestPeerTransport
{
    private const int MaxFrameBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly Uri _wsUri;
    private readonly TimeSpan _connectTimeout;
    private readonly ClientWebSocket _socket = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private Task? _receiveLoop;
    private volatile bool _hostPeerConnected;
    private bool _connectedOnce;
    private bool _disposed;

    public Uri RelayUri => _wsUri;
    public bool IsRelayConnected => _socket.State == WebSocketState.Open;
    public bool IsHostConnected => _socket.State == WebSocketState.Open && _hostPeerConnected;
    public bool IsConnected => _socket.State == WebSocketState.Open;
    public string TransportDescription => $"WebSocket Relay {_wsUri}";

    public event Action<string>? OnLineReceived;
    public event Action? OnHostConnected;
    public event Action? OnDisconnected;

    public WebSocketJsonlGuestTransport(string relayBaseUrl, string roomId, TimeSpan? connectTimeout = null)
        : this(RelayProtocolConstants.BuildWebSocketUri(relayBaseUrl, roomId, RelayProtocolConstants.RoleGuest), connectTimeout)
    {
    }

    public WebSocketJsonlGuestTransport(Uri wsUri, TimeSpan? connectTimeout = null)
    {
        _wsUri = wsUri ?? throw new ArgumentNullException(nameof(wsUri));
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(10);
    }

    internal bool RequireHost { get; set; }
    public void Connect()
    {
        if (_connectedOnce)
            return;
        _connectedOnce = true;

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeoutCts.CancelAfter(_connectTimeout);
        _socket.ConnectAsync(RequireHost ? new Uri(_wsUri + "&lobby=1") : _wsUri, timeoutCts.Token).GetAwaiter().GetResult();
        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_cts.Token));
    }

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        if (_disposed || _socket.State != WebSocketState.Open)
            return false;

        byte[] payload = Utf8NoBom.GetBytes(jsonLine);
        try
        {
            if (!_sendLock.Wait(TimeSpan.FromSeconds(5), _cts.Token))
                return false;

            try
            {
                if (_socket.State != WebSocketState.Open)
                    return false;

                _socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, endOfMessage: true, _cts.Token)
                    .GetAwaiter()
                    .GetResult();
                return true;
            }
            finally
            {
                _sendLock.Release();
            }
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (WebSocketException)
        {
            return false;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken ct)
    {
        var buffer = new byte[8192];
        try
        {
            while (!ct.IsCancellationRequested && _socket.State == WebSocketState.Open)
            {
                string? text = await WebSocketJsonlHostTransport.ReadTextMessageAsync(_socket, buffer, MaxFrameBytes, ct).ConfigureAwait(false);
                if (text is null)
                    break;

                string trimmed = text.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (TryHandleRelayControl(trimmed))
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (WebSocketException)
        {
            // Relay disconnected.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown.
        }
        finally
        {
            _hostPeerConnected = false;
            OnDisconnected?.Invoke();
        }
    }

    private bool TryHandleRelayControl(string json)
    {
        string? type = ProtocolJson.PeekMessageType(json);
        if (type == RelayProtocolConstants.TypeRelayWelcome)
        {
            bool peerConnected = WebSocketJsonlHostTransport.ParsePeerConnectedFlag(json);
            if (peerConnected && !_hostPeerConnected)
            {
                _hostPeerConnected = true;
                OnHostConnected?.Invoke();
            }
            return true;
        }

        if (type == RelayProtocolConstants.TypeRelayPeerConnected)
        {
            if (!_hostPeerConnected)
            {
                _hostPeerConnected = true;
                OnHostConnected?.Invoke();
            }
            return true;
        }

        if (type == RelayProtocolConstants.TypeRelayPeerDisconnected)
        {
            if (_hostPeerConnected)
            {
                _hostPeerConnected = false;
                OnDisconnected?.Invoke();
            }
            return true;
        }

        return false;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        try
        {
            if (_socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
            {
                using var closeCts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "guest_shutdown", closeCts.Token)
                    .GetAwaiter()
                    .GetResult();
            }
        }
        catch
        {
            // Ignore close handshake errors on dispose.
        }

        try { _socket.Dispose(); } catch { /* ignore */ }
        try { _receiveLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _sendLock.Dispose();
        _cts.Dispose();
    }
}
