using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using PukeySidecar.Core;

namespace PukeyRelay;

/// <summary>
/// Minimal blind WebSocket JSONL relay server for PUKEY Online (IAM-14).
/// Forwards UTF-8 text frames verbatim between Host and Guest inside a roomId
/// without parsing or logging game payload contents (T07 preserved).
/// </summary>
public sealed class PukeyRelayServer : IAsyncDisposable
{
    private const int MaxFrameBytes = 256 * 1024;
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // Serialize upgrades and disconnect notifications for the same room.
    private readonly SemaphoreSlim[] _changes = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1)).ToArray();
    private readonly WebApplication _app;
    private readonly ConcurrentDictionary<string, RelayRoom> _rooms = new(StringComparer.Ordinal);
    private readonly Action<string>? _log;
    private long _forwardedFrameCount;
    private bool _started;
    private bool _disposed;

    public int ActiveRoomCount => _rooms.Count;
    public long ForwardedFrameCount => Interlocked.Read(ref _forwardedFrameCount);
    public string BoundHttpUrl { get; private set; } = string.Empty;
    public string BoundWsBaseUrl { get; private set; } = string.Empty;

    public PukeyRelayServer(IPAddress bindAddress, int port, Action<string>? log = null)
    {
        _log = log;

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
        });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(bindAddress, port);
        });

        _app = builder.Build();
        _app.UseWebSockets(new WebSocketOptions
        {
            KeepAliveInterval = TimeSpan.FromSeconds(20),
        });

        _app.MapGet("/health", () => Results.Ok(new
        {
            status = "ok",
            rooms = _rooms.Count,
            forwardedFrames = Interlocked.Read(ref _forwardedFrameCount),
        }));

        _app.Map("/ws", HandleWebSocketRequestAsync);
    }

    public async Task StartAsync(CancellationToken ct = default)
    {
        if (_started)
            return;
        _started = true;

        await _app.StartAsync(ct).ConfigureAwait(false);
        var server = _app.Services.GetRequiredService<IServer>();
        var addresses = server.Features.Get<IServerAddressesFeature>()?.Addresses;
        string? rawUrl = addresses?.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(rawUrl))
        {
            BoundHttpUrl = rawUrl.TrimEnd('/');
            BoundWsBaseUrl = BoundHttpUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? "wss://" + BoundHttpUrl["https://".Length..]
                : BoundHttpUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                    ? "ws://" + BoundHttpUrl["http://".Length..]
                    : BoundHttpUrl;
        }

        Log($"PukeyRelay listening on {BoundWsBaseUrl}/ws (health: {BoundHttpUrl}/health)");
    }

    public async Task StopAsync(CancellationToken ct = default)
    {
        if (!_started)
            return;

        foreach (var room in _rooms.Values)
        {
            await room.CloseAllAsync("relay_shutdown").ConfigureAwait(false);
        }
        _rooms.Clear();

        await _app.StopAsync(ct).ConfigureAwait(false);
    }

    private async Task HandleWebSocketRequestAsync(HttpContext context)
    {
        if (!context.WebSockets.IsWebSocketRequest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Expected WebSocket upgrade request.").ConfigureAwait(false);
            return;
        }

        string roomId = context.Request.Query["room"].ToString();
        string role = context.Request.Query["role"].ToString().Trim().ToLowerInvariant();

        if (!RelayProtocolConstants.IsValidRoomId(roomId))
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("invalid_code").ConfigureAwait(false);
            return;
        }

        if (role != RelayProtocolConstants.RoleHost && role != RelayProtocolConstants.RoleGuest)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsync("Invalid 'role' query parameter. Expected 'host' or 'guest'.").ConfigureAwait(false);
            return;
        }

        var gate = _changes[(uint)roomId.GetHashCode() % _changes.Length];
        RelayRoom room;
        RelayPeer peer;
        await gate.WaitAsync(context.RequestAborted);
        try
        {
            if (role == "guest" && context.Request.Query["lobby"] == "1" && (!_rooms.TryGetValue(roomId, out var existing) || existing.GetOtherPeer(role) == null))
            {
                context.Response.StatusCode = 404;
                await context.Response.WriteAsync("invalid_code");
                return;
            }
            room = _rooms.GetOrAdd(roomId, id => new RelayRoom(id));
            if (!room.CanAccept(role))
            {
                context.Response.StatusCode = StatusCodes.Status409Conflict;
                await context.Response.WriteAsync("room_full").ConfigureAwait(false);
                return;
            }

            WebSocket socket;
            try { socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false); }
            catch
            {
                if (room.CanAccept("host") && room.CanAccept("guest"))
                    _rooms.TryRemove(roomId, out _);
                throw;
            }
            peer = new RelayPeer(role, socket);

            if (!room.TryAttach(peer, out var otherPeer))
            {
                await peer.CloseSafelyAsync(WebSocketCloseStatus.PolicyViolation, "role_occupied").ConfigureAwait(false);
                return;
            }

            Log($"Room '{roomId}': {role} joined (peerPresent={otherPeer is not null}).");

            string welcome = JsonSerializer.Serialize(new
            {
                v = RelayProtocolConstants.Version,
                type = RelayProtocolConstants.TypeRelayWelcome,
                room = roomId,
                role,
                peerConnected = otherPeer is not null,
            });
            await peer.SendTextAsync(Utf8NoBom.GetBytes(welcome), CancellationToken.None).ConfigureAwait(false);

            if (otherPeer is not null)
            {
                string notify = JsonSerializer.Serialize(new
                {
                    v = RelayProtocolConstants.Version,
                    type = RelayProtocolConstants.TypeRelayPeerConnected,
                    room = roomId,
                    peerRole = role,
                });
                await otherPeer.SendTextAsync(Utf8NoBom.GetBytes(notify), CancellationToken.None).ConfigureAwait(false);
            }
        }
        finally { gate.Release(); }

        using var connection = peer.Socket;
        using var stop = peer.StopReceiving;
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stop.Token, context.RequestAborted);
        try
        {
            await PumpFramesAsync(room, peer, lifetime.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Shutdown or aborted connection.
        }
        catch (WebSocketException)
        {
            // Peer dropped abruptly.
        }
        finally
        {
            await gate.WaitAsync();
            try
            {
                var remainingPeer = room.Detach(peer, out bool roomEmpty);
                Log($"Room '{roomId}': {role} left (roomEmpty={roomEmpty}).");

                if (remainingPeer is not null)
                {
                    string disconnectNotify = JsonSerializer.Serialize(new
                    {
                        v = RelayProtocolConstants.Version,
                        type = RelayProtocolConstants.TypeRelayPeerDisconnected,
                        room = roomId,
                        peerRole = role,
                    });
                    await remainingPeer.SendTextAsync(Utf8NoBom.GetBytes(disconnectNotify), CancellationToken.None).ConfigureAwait(false);
                }

                if (roomEmpty)
                {
                    _rooms.TryRemove(new KeyValuePair<string, RelayRoom>(roomId, room));
                }
            }
            finally { gate.Release(); }
        }
    }

    private async Task PumpFramesAsync(RelayRoom room, RelayPeer sender, CancellationToken ct)
    {
        var buffer = new byte[8192];
        while (!ct.IsCancellationRequested && sender.Socket.State == WebSocketState.Open)
        {
            using var ms = new MemoryStream();
            WebSocketMessageType messageType;

            while (true)
            {
                var result = await sender.Socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;

                if (result.Count > 0)
                {
                    if (ms.Length + result.Count > MaxFrameBytes)
                    {
                        await sender.CloseSafelyAsync(WebSocketCloseStatus.MessageTooBig, "frame_too_large").ConfigureAwait(false);
                        return;
                    }
                    ms.Write(buffer, 0, result.Count);
                }

                if (result.EndOfMessage)
                {
                    messageType = result.MessageType;
                    break;
                }
            }

            if (messageType != WebSocketMessageType.Text || ms.Length == 0)
                continue;

            // Only inspect the envelope. Never log or reserialize game payloads.
            string? type = ProtocolJson.PeekMessageType(Utf8NoBom.GetString(ms.GetBuffer(), 0, (int)ms.Length));
            if (type is "RelayWelcome" or "RelayPeerConnected" or "RelayPeerDisconnected")
                continue;
            if (type == "RoomLeave") return;
            var recipient = room.GetOtherPeer(sender.Role);
            if (recipient is not null)
            {
                byte[] frame = ms.ToArray();
                if (await recipient.SendTextAsync(frame, CancellationToken.None).ConfigureAwait(false))
                {
                    Interlocked.Increment(ref _forwardedFrameCount);
                    if (type == "RoomRejected" && sender.Role == "host")
                    {
                        // End only the rejected guest's receive loop, even if it ignores Close.
                        recipient.Stop();
                    }
                }
            }
        }
    }

    private void Log(string message) => _log?.Invoke($"[RELAY] {message}");

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        try { await StopAsync().ConfigureAwait(false); } catch { /* ignore */ }
        await _app.DisposeAsync().ConfigureAwait(false);
    }

    private sealed class RelayPeer
    {
        private readonly SemaphoreSlim _sendLock = new(1, 1);

        public string Role { get; }
        public WebSocket Socket { get; }
        public CancellationTokenSource StopReceiving { get; } = new();

        public void Stop()
        {
            try { StopReceiving.Cancel(); }
            catch (ObjectDisposedException) { /* Already detached. */ }
        }

        public RelayPeer(string role, WebSocket socket)
        {
            Role = role;
            Socket = socket;
        }

        public async Task<bool> SendTextAsync(byte[] payload, CancellationToken ct)
        {
            if (Socket.State != WebSocketState.Open)
                return false;

            await _sendLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                if (Socket.State != WebSocketState.Open)
                    return false;

                await Socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public async Task CloseSafelyAsync(WebSocketCloseStatus status, string reason)
        {
            try
            {
                if (Socket.State is WebSocketState.Open or WebSocketState.CloseReceived)
                {
                    using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
                    await Socket.CloseAsync(status, reason, cts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Ignore close errors.
            }
        }
    }

    private sealed class RelayRoom
    {
        private readonly object _gate = new();
        private RelayPeer? _host;
        private RelayPeer? _guest;

        public string RoomId { get; }

        public RelayRoom(string roomId) => RoomId = roomId;

        public bool CanAccept(string role)
        {
            lock (_gate)
            {
                return role == RelayProtocolConstants.RoleHost
                    ? _host is null
                    : _guest is null;
            }
        }

        public bool TryAttach(RelayPeer peer, out RelayPeer? otherPeer)
        {
            lock (_gate)
            {
                if (peer.Role == RelayProtocolConstants.RoleHost)
                {
                    if (_host is not null)
                    {
                        otherPeer = null;
                        return false;
                    }
                    _host = peer;
                    otherPeer = _guest;
                    return true;
                }

                if (_guest is not null)
                {
                    otherPeer = null;
                    return false;
                }
                _guest = peer;
                otherPeer = _host;
                return true;
            }
        }

        public RelayPeer? GetOtherPeer(string senderRole)
        {
            lock (_gate)
            {
                return senderRole == RelayProtocolConstants.RoleHost ? _guest : _host;
            }
        }

        public RelayPeer? Detach(RelayPeer peer, out bool roomEmpty)
        {
            lock (_gate)
            {
                if (ReferenceEquals(_host, peer))
                    _host = null;
                else if (ReferenceEquals(_guest, peer))
                    _guest = null;

                roomEmpty = _host is null && _guest is null;
                return _host ?? _guest;
            }
        }

        public async Task CloseAllAsync(string reason)
        {
            RelayPeer? host;
            RelayPeer? guest;
            lock (_gate)
            {
                host = _host;
                guest = _guest;
                _host = null;
                _guest = null;
            }

            if (host is not null)
                await host.CloseSafelyAsync(WebSocketCloseStatus.NormalClosure, reason).ConfigureAwait(false);
            if (guest is not null)
                await guest.CloseSafelyAsync(WebSocketCloseStatus.NormalClosure, reason).ConfigureAwait(false);
        }
    }
}
