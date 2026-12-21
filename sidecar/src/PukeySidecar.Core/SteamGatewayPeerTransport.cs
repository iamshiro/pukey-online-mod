using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PukeySidecar.Core;

/// <summary>
/// Constants for the local loopback JSONL gateway (127.0.0.1:7779) exposed by
/// bridge/PukeySteam/pukey_steam.dll inside the game process (IAM-21).
/// </summary>
public static class SteamGatewayProtocol
{
    public const int Version = 0;
    public const string DefaultHost = "127.0.0.1";
    public const int DefaultPort = 7779;

    // Sidecar -> pukey_steam.dll control commands
    public const string CmdCreateAndInvite = "SteamCreateAndInvite";
    public const string CmdInviteAgain = "SteamInviteAgain";
    public const string CmdLeaveLobby = "SteamLeaveLobby";
    public const string CmdStatus = "SteamStatus";

    // pukey_steam.dll -> Sidecar status events
    public const string EventStatus = "SteamStatus";
    public const string EventLobbyCreated = "SteamLobbyCreated";
    public const string EventLobbyJoined = "SteamLobbyJoined";
    public const string EventPeerJoined = "SteamPeerJoined";
    public const string EventPeerLeft = "SteamPeerLeft";
    public const string EventError = "SteamError";

    public static bool IsSteamControlType(string? type) => type is
        EventStatus or
        EventLobbyCreated or
        EventLobbyJoined or
        EventPeerJoined or
        EventPeerLeft or
        EventError;
}

/// <summary>
/// Snapshot of the in-process Steam Lobby & Valve SDR gateway state.
/// </summary>
public sealed record SteamGatewayState(
    bool GatewayConnected,
    bool SteamReady,
    bool OverlayEnabled,
    string LocalSteamId,
    string LocalName,
    string LobbyId,
    bool IsHost,
    string PeerSteamId,
    string PeerName,
    bool PeerConnected,
    string? LastError)
{
    public static SteamGatewayState Empty { get; } = new(
        GatewayConnected: false,
        SteamReady: false,
        OverlayEnabled: false,
        LocalSteamId: "0",
        LocalName: "",
        LobbyId: "0",
        IsHost: false,
        PeerSteamId: "0",
        PeerName: "",
        PeerConnected: false,
        LastError: null);

    public string FormatStatusLine()
    {
        if (!GatewayConnected)
            return "[STEAM] Шлюз не подключён (запусти игру с PukeyBridge + pukey_steam.dll)";
        if (!SteamReady)
            return "[STEAM] Ожидание steam_api64.dll в процессе игры…";

        string lobby = string.IsNullOrEmpty(LobbyId) || LobbyId == "0" ? "нет" : LobbyId;
        string peer = PeerConnected
            ? $"{(string.IsNullOrWhiteSpace(PeerName) ? PeerSteamId : PeerName)} ({PeerSteamId})"
            : "ожидание друга";
        string overlay = OverlayEnabled ? "on" : "off";
        return $"[STEAM] lobby={lobby} overlay={overlay} peer={peer}";
    }
}

/// <summary>
/// Host peer transport backed by the in-game native Steam SDR gateway (127.0.0.1:7779).
/// Transparently forwards JSONL v0 game/room lines to/from the remote Steam friend
/// without inspecting game secrets (T07).
/// </summary>
public sealed class SteamGatewayHostTransport : IHostPeerTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _gatewayHost;
    private readonly int _gatewayPort;
    private readonly bool _autoCreateLobby;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _reconnectInterval;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly object _writeLock = new();
    private readonly object _stateLock = new();

    private TcpClient? _client;
    private StreamWriter? _writer;
    private Task? _readLoop;
    private volatile bool _peerConnected;
    private bool _started;
    private bool _disposed;
    private SteamGatewayState _state = SteamGatewayState.Empty;

    public bool IsGatewayConnected
    {
        get
        {
            lock (_writeLock)
                return _client is { Connected: true };
        }
    }
    public bool IsGuestConnected => IsGatewayConnected && _peerConnected;
    public SteamGatewayState State { get { lock (_stateLock) return _state; } }
    public string TransportDescription => $"Steam SDR Gateway {_gatewayHost}:{_gatewayPort}";

    public event Action<string>? OnLineReceived;
    public event Action? OnGuestConnected;
    public event Action? OnGuestDisconnected;
    public event Action<string>? OnSteamEvent;
    public event Action<SteamGatewayState>? OnSteamStateChanged;

    public SteamGatewayHostTransport(
        string gatewayHost = SteamGatewayProtocol.DefaultHost,
        int gatewayPort = SteamGatewayProtocol.DefaultPort,
        bool autoCreateLobby = false,
        TimeSpan? connectTimeout = null,
        TimeSpan? reconnectInterval = null)
    {
        _gatewayHost = string.IsNullOrWhiteSpace(gatewayHost) ? SteamGatewayProtocol.DefaultHost : gatewayHost;
        _gatewayPort = gatewayPort > 0 ? gatewayPort : SteamGatewayProtocol.DefaultPort;
        _autoCreateLobby = autoCreateLobby;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5);
        _reconnectInterval = reconnectInterval ?? TimeSpan.FromMilliseconds(800);
    }

    public void Start()
    {
        if (_started)
            return;
        _started = true;

        var client = SteamGatewayHostTransport.ConnectWithRetry(_gatewayHost, _gatewayPort, _connectTimeout, _cts.Token);

        var stream = client.GetStream();
        lock (_writeLock)
        {
            _client = client;
            _writer = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
        }

        UpdateState(s => s with { GatewayConnected = true, LastError = null });
        _readLoop = Task.Run(() => ConnectionLoopAsync(client, stream, _cts.Token));

        RequestStatus();
        if (_autoCreateLobby)
        {
            RequestCreateAndInvite();
        }
    }

    public bool RequestCreateAndInvite() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdCreateAndInvite}\"}}");

    public bool RequestInviteAgain() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdInviteAgain}\"}}");

    public bool RequestLeaveLobby() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdLeaveLobby}\"}}");

    public bool RequestStatus() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdStatus}\"}}");

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        if (_disposed || !_peerConnected)
            return false;

        return SendRawToGateway(jsonLine);
    }

    private bool SendRawToGateway(string jsonLine)
    {
        if (_disposed)
            return false;

        lock (_writeLock)
        {
            if (_writer is null || _client is not { Connected: true })
                return false;

            try
            {
                _writer.WriteLine(jsonLine);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private async Task ConnectionLoopAsync(TcpClient initialClient, NetworkStream initialStream, CancellationToken ct)
    {
        TcpClient? currentClient = initialClient;
        NetworkStream? currentStream = initialStream;

        while (!ct.IsCancellationRequested && !_disposed)
        {
            await ReadLoopOnceAsync(currentStream!, ct).ConfigureAwait(false);

            bool wasConnected = _peerConnected;
            _peerConnected = false;
            _inboundLines.Clear();
            lock (_writeLock)
            {
                try { _writer?.Dispose(); } catch { /* ignore */ }
                _writer = null;
                try { _client?.Dispose(); } catch { /* ignore */ }
                _client = null;
            }
            currentClient = null;
            currentStream = null;

            UpdateState(s => s with
            {
                GatewayConnected = false,
                SteamReady = false,
                PeerConnected = false,
                PeerSteamId = "0",
                PeerName = "",
                LobbyId = "0",
            });
            if (wasConnected)
            {
                OnGuestDisconnected?.Invoke();
            }

            if (ct.IsCancellationRequested || _disposed)
                break;

            OnSteamEvent?.Invoke("[STEAM] Соединение со шлюзом игры потеряно — ожидание перезапуска игры…");

            while (!ct.IsCancellationRequested && !_disposed)
            {
                var reconnected = await TryConnectOnceAsync(_gatewayHost, _gatewayPort, ct).ConfigureAwait(false);
                if (reconnected is not null)
                {
                    currentClient = reconnected;
                    currentStream = reconnected.GetStream();
                    lock (_writeLock)
                    {
                        if (_disposed || ct.IsCancellationRequested)
                        {
                            try { reconnected.Dispose(); } catch { /* ignore */ }
                            return;
                        }
                        _client = reconnected;
                        _writer = new StreamWriter(currentStream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
                    }
                    UpdateState(s => s with { GatewayConnected = true, LastError = null });
                    OnSteamEvent?.Invoke("[STEAM] Шлюз игры переподключён.");
                    RequestStatus();
                    break;
                }

                try
                {
                    await Task.Delay(_reconnectInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ReadLoopOnceAsync(NetworkStream stream, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (TryHandleSteamControl(trimmed))
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Gateway closed.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown.
        }
    }

    internal static async Task<TcpClient?> TryConnectOnceAsync(string host, int port, CancellationToken ct)
    {
        var client = new TcpClient { NoDelay = true };
        try
        {
            using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attemptCts.CancelAfter(TimeSpan.FromMilliseconds(1500));
            await client.ConnectAsync(host, port, attemptCts.Token).ConfigureAwait(false);
            return client;
        }
        catch
        {
            try { client.Dispose(); } catch { /* ignore */ }
            return null;
        }
    }

    private bool TryHandleSteamControl(string json)
    {
        string? type = ProtocolJson.PeekMessageType(json);
        if (!SteamGatewayProtocol.IsSteamControlType(type))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            switch (type)
            {
                case SteamGatewayProtocol.EventStatus:
                {
                    bool steamReady = ReadBool(root, "steamReady");
                    bool overlayEnabled = ReadBool(root, "overlayEnabled");
                    string localId = ReadString(root, "localSteamId");
                    string localName = ReadString(root, "localName");
                    string lobbyId = ReadString(root, "lobbyId");
                    bool isHost = ReadBool(root, "isHost");
                    string peerId = ReadString(root, "peerSteamId");
                    string peerName = ReadString(root, "peerName");
                    bool peerConn = ReadBool(root, "peerConnected");

                    bool prevConnected = _peerConnected;
                    _peerConnected = peerConn;
                    var next = UpdateState(s => s with
                    {
                        GatewayConnected = true,
                        SteamReady = steamReady,
                        OverlayEnabled = overlayEnabled,
                        LocalSteamId = localId,
                        LocalName = localName,
                        LobbyId = lobbyId,
                        IsHost = isHost,
                        PeerSteamId = peerId,
                        PeerName = peerName,
                        PeerConnected = peerConn,
                    });
                    OnSteamEvent?.Invoke(next.FormatStatusLine());

                    if (!prevConnected && peerConn)
                        OnGuestConnected?.Invoke();
                    else if (prevConnected && !peerConn)
                    {
                        _inboundLines.Clear();
                        OnGuestDisconnected?.Invoke();
                    }
                    break;
                }

                case SteamGatewayProtocol.EventLobbyCreated:
                {
                    string lobbyId = ReadString(root, "lobbyId");
                    bool overlayOpened = ReadBool(root, "overlayOpened");
                    var next = UpdateState(s => s with
                    {
                        SteamReady = true,
                        LobbyId = lobbyId,
                        IsHost = true,
                        OverlayEnabled = overlayOpened || s.OverlayEnabled,
                        LastError = null,
                    });
                    OnSteamEvent?.Invoke($"[STEAM] Лобби создано: {lobbyId} (Overlay={(overlayOpened ? "открыт" : "недоступен")})");
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    break;
                }

                case SteamGatewayProtocol.EventPeerJoined:
                {
                    string lobbyId = ReadString(root, "lobbyId");
                    string peerId = ReadString(root, "peerSteamId");
                    string peerName = ReadString(root, "peerName");
                    bool wasConnected = _peerConnected;
                    _peerConnected = true;
                    var next = UpdateState(s => s with
                    {
                        LobbyId = string.IsNullOrEmpty(lobbyId) ? s.LobbyId : lobbyId,
                        PeerSteamId = peerId,
                        PeerName = peerName,
                        PeerConnected = true,
                        LastError = null,
                    });
                    OnSteamEvent?.Invoke($"[STEAM] Друг подключился: {(string.IsNullOrWhiteSpace(peerName) ? peerId : peerName)} ({peerId})");
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    if (!wasConnected)
                        OnGuestConnected?.Invoke();
                    break;
                }

                case SteamGatewayProtocol.EventPeerLeft:
                {
                    string reason = ReadString(root, "reason");
                    bool wasConnected = _peerConnected;
                    _peerConnected = false;
                    _inboundLines.Clear();
                    var next = UpdateState(s => s with
                    {
                        PeerSteamId = "0",
                        PeerName = "",
                        PeerConnected = false,
                    });
                    OnSteamEvent?.Invoke($"[STEAM] Друг вышел из лобби ({reason})");
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    if (wasConnected)
                        OnGuestDisconnected?.Invoke();
                    break;
                }

                case SteamGatewayProtocol.EventError:
                {
                    string code = ReadString(root, "code");
                    string message = ReadString(root, "message");
                    UpdateState(s => s with { LastError = $"{code}: {message}" });
                    OnSteamEvent?.Invoke($"[STEAM ERROR] {code}: {message}");
                    break;
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed control event.
        }

        return true;
    }

    private SteamGatewayState UpdateState(Func<SteamGatewayState, SteamGatewayState> updater)
    {
        SteamGatewayState next;
        lock (_stateLock)
        {
            next = updater(_state);
            _state = next;
        }
        OnSteamStateChanged?.Invoke(next);
        return next;
    }

    internal static TcpClient ConnectWithRetry(string host, int port, TimeSpan timeout, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var client = new TcpClient { NoDelay = true };
            try
            {
                TimeSpan remaining = deadline - DateTime.UtcNow;
                if (remaining <= TimeSpan.Zero)
                    remaining = TimeSpan.FromMilliseconds(200);
                using var attemptCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                attemptCts.CancelAfter(remaining);
                client.ConnectAsync(host, port, attemptCts.Token).AsTask().GetAwaiter().GetResult();
                return client;
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                client.Dispose();
                if (DateTime.UtcNow >= deadline)
                    throw new SocketException((int)SocketError.ConnectionRefused);
                Thread.Sleep(400);
            }
            catch
            {
                client.Dispose();
                throw;
            }
        }
    }

    internal static bool ReadBool(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;

    internal static string ReadString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? (p.GetString() ?? "") : "";

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        lock (_writeLock)
        {
            try { _writer?.Dispose(); } catch { /* ignore */ }
            _writer = null;
            try { _client?.Dispose(); } catch { /* ignore */ }
            _client = null;
        }
        try { _readLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

/// <summary>
/// Guest peer transport backed by the in-game native Steam SDR gateway (127.0.0.1:7779).
/// Waits for Steam invite acceptance (GameLobbyJoinRequested_t / +connect_lobby) and then
/// transparently exchanges JSONL v0 lines with the lobby Host over Valve SDR.
/// </summary>
public sealed class SteamGatewayGuestTransport : IGuestPeerTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly string _gatewayHost;
    private readonly int _gatewayPort;
    private readonly TimeSpan _connectTimeout;
    private readonly TimeSpan _reconnectInterval;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly object _writeLock = new();
    private readonly object _stateLock = new();

    private TcpClient? _client;
    private StreamWriter? _writer;
    private Task? _readLoop;
    private volatile bool _hostConnected;
    private bool _connectedOnce;
    private bool _disposed;
    private SteamGatewayState _state = SteamGatewayState.Empty;

    public bool IsGatewayConnected
    {
        get
        {
            lock (_writeLock)
                return _client is { Connected: true };
        }
    }
    public bool IsHostConnected => IsGatewayConnected && _hostConnected;
    public bool IsConnected => IsGatewayConnected;
    public SteamGatewayState State { get { lock (_stateLock) return _state; } }
    public string TransportDescription => $"Steam SDR Gateway {_gatewayHost}:{_gatewayPort}";

    public event Action<string>? OnLineReceived;
    public event Action? OnHostConnected;
    public event Action? OnDisconnected;
    public event Action<string>? OnSteamEvent;
    public event Action<SteamGatewayState>? OnSteamStateChanged;

    public SteamGatewayGuestTransport(
        string gatewayHost = SteamGatewayProtocol.DefaultHost,
        int gatewayPort = SteamGatewayProtocol.DefaultPort,
        TimeSpan? connectTimeout = null,
        TimeSpan? reconnectInterval = null)
    {
        _gatewayHost = string.IsNullOrWhiteSpace(gatewayHost) ? SteamGatewayProtocol.DefaultHost : gatewayHost;
        _gatewayPort = gatewayPort > 0 ? gatewayPort : SteamGatewayProtocol.DefaultPort;
        _connectTimeout = connectTimeout ?? TimeSpan.FromSeconds(5);
        _reconnectInterval = reconnectInterval ?? TimeSpan.FromMilliseconds(800);
    }

    public void Connect()
    {
        if (_connectedOnce)
            return;
        _connectedOnce = true;

        var client = SteamGatewayHostTransport.ConnectWithRetry(_gatewayHost, _gatewayPort, _connectTimeout, _cts.Token);

        var stream = client.GetStream();
        lock (_writeLock)
        {
            _client = client;
            _writer = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
        }

        UpdateState(s => s with { GatewayConnected = true, LastError = null });
        _readLoop = Task.Run(() => ConnectionLoopAsync(client, stream, _cts.Token));
        RequestStatus();
    }

    public bool RequestLeaveLobby() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdLeaveLobby}\"}}");

    public bool RequestStatus() =>
        SendRawToGateway($"{{\"v\":0,\"type\":\"{SteamGatewayProtocol.CmdStatus}\"}}");

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        if (_disposed || !_hostConnected)
            return false;

        return SendRawToGateway(jsonLine);
    }

    private bool SendRawToGateway(string jsonLine)
    {
        if (_disposed)
            return false;

        lock (_writeLock)
        {
            if (_writer is null || _client is not { Connected: true })
                return false;

            try
            {
                _writer.WriteLine(jsonLine);
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    private async Task ConnectionLoopAsync(TcpClient initialClient, NetworkStream initialStream, CancellationToken ct)
    {
        TcpClient? currentClient = initialClient;
        NetworkStream? currentStream = initialStream;

        while (!ct.IsCancellationRequested && !_disposed)
        {
            await ReadLoopOnceAsync(currentStream!, ct).ConfigureAwait(false);

            _hostConnected = false;
            _inboundLines.Clear();
            lock (_writeLock)
            {
                try { _writer?.Dispose(); } catch { /* ignore */ }
                _writer = null;
                try { _client?.Dispose(); } catch { /* ignore */ }
                _client = null;
            }
            currentClient = null;
            currentStream = null;

            UpdateState(s => s with
            {
                GatewayConnected = false,
                SteamReady = false,
                PeerConnected = false,
                PeerSteamId = "0",
                PeerName = "",
                LobbyId = "0",
            });
            OnDisconnected?.Invoke();

            if (ct.IsCancellationRequested || _disposed)
                break;

            OnSteamEvent?.Invoke("[STEAM] Соединение со шлюзом игры потеряно — ожидание перезапуска игры…");

            while (!ct.IsCancellationRequested && !_disposed)
            {
                var reconnected = await SteamGatewayHostTransport.TryConnectOnceAsync(_gatewayHost, _gatewayPort, ct).ConfigureAwait(false);
                if (reconnected is not null)
                {
                    currentClient = reconnected;
                    currentStream = reconnected.GetStream();
                    lock (_writeLock)
                    {
                        if (_disposed || ct.IsCancellationRequested)
                        {
                            try { reconnected.Dispose(); } catch { /* ignore */ }
                            return;
                        }
                        _client = reconnected;
                        _writer = new StreamWriter(currentStream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
                    }
                    UpdateState(s => s with { GatewayConnected = true, LastError = null });
                    OnSteamEvent?.Invoke("[STEAM] Шлюз игры переподключён.");
                    RequestStatus();
                    break;
                }

                try
                {
                    await Task.Delay(_reconnectInterval, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    private async Task ReadLoopOnceAsync(NetworkStream stream, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(stream, Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 8192, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                if (TryHandleSteamControl(trimmed))
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Gateway closed.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown.
        }
    }

    private bool TryHandleSteamControl(string json)
    {
        string? type = ProtocolJson.PeekMessageType(json);
        if (!SteamGatewayProtocol.IsSteamControlType(type))
            return false;

        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            switch (type)
            {
                case SteamGatewayProtocol.EventStatus:
                {
                    bool steamReady = SteamGatewayHostTransport.ReadBool(root, "steamReady");
                    bool overlayEnabled = SteamGatewayHostTransport.ReadBool(root, "overlayEnabled");
                    string localId = SteamGatewayHostTransport.ReadString(root, "localSteamId");
                    string localName = SteamGatewayHostTransport.ReadString(root, "localName");
                    string lobbyId = SteamGatewayHostTransport.ReadString(root, "lobbyId");
                    bool isHost = SteamGatewayHostTransport.ReadBool(root, "isHost");
                    string peerId = SteamGatewayHostTransport.ReadString(root, "peerSteamId");
                    string peerName = SteamGatewayHostTransport.ReadString(root, "peerName");
                    bool peerConn = SteamGatewayHostTransport.ReadBool(root, "peerConnected");

                    bool prevConnected = _hostConnected;
                    _hostConnected = peerConn;
                    var next = UpdateState(s => s with
                    {
                        GatewayConnected = true,
                        SteamReady = steamReady,
                        OverlayEnabled = overlayEnabled,
                        LocalSteamId = localId,
                        LocalName = localName,
                        LobbyId = lobbyId,
                        IsHost = isHost,
                        PeerSteamId = peerId,
                        PeerName = peerName,
                        PeerConnected = peerConn,
                    });
                    OnSteamEvent?.Invoke(next.FormatStatusLine());

                    if (!prevConnected && peerConn)
                        OnHostConnected?.Invoke();
                    else if (prevConnected && !peerConn)
                    {
                        _inboundLines.Clear();
                        OnDisconnected?.Invoke();
                    }
                    break;
                }

                case SteamGatewayProtocol.EventLobbyJoined:
                {
                    string lobbyId = SteamGatewayHostTransport.ReadString(root, "lobbyId");
                    string hostId = SteamGatewayHostTransport.ReadString(root, "hostSteamId");
                    string hostName = SteamGatewayHostTransport.ReadString(root, "hostName");
                    bool wasConnected = _hostConnected;
                    _hostConnected = true;
                    var next = UpdateState(s => s with
                    {
                        SteamReady = true,
                        LobbyId = lobbyId,
                        IsHost = false,
                        PeerSteamId = hostId,
                        PeerName = hostName,
                        PeerConnected = true,
                        LastError = null,
                    });
                    OnSteamEvent?.Invoke($"[STEAM] Вход в лобби {lobbyId}, хост: {(string.IsNullOrWhiteSpace(hostName) ? hostId : hostName)} ({hostId})");
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    if (!wasConnected)
                        OnHostConnected?.Invoke();
                    break;
                }

                case SteamGatewayProtocol.EventPeerJoined:
                {
                    string lobbyId = SteamGatewayHostTransport.ReadString(root, "lobbyId");
                    string peerId = SteamGatewayHostTransport.ReadString(root, "peerSteamId");
                    string peerName = SteamGatewayHostTransport.ReadString(root, "peerName");
                    bool wasConnected = _hostConnected;
                    _hostConnected = true;
                    var next = UpdateState(s => s with
                    {
                        LobbyId = string.IsNullOrEmpty(lobbyId) ? s.LobbyId : lobbyId,
                        PeerSteamId = peerId,
                        PeerName = peerName,
                        PeerConnected = true,
                        LastError = null,
                    });
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    if (!wasConnected)
                        OnHostConnected?.Invoke();
                    break;
                }

                case SteamGatewayProtocol.EventPeerLeft:
                {
                    string reason = SteamGatewayHostTransport.ReadString(root, "reason");
                    bool wasConnected = _hostConnected;
                    _hostConnected = false;
                    _inboundLines.Clear();
                    var next = UpdateState(s => s with
                    {
                        PeerSteamId = "0",
                        PeerName = "",
                        PeerConnected = false,
                    });
                    OnSteamEvent?.Invoke($"[STEAM] Хост покинул лобби ({reason})");
                    OnSteamEvent?.Invoke(next.FormatStatusLine());
                    if (wasConnected)
                        OnDisconnected?.Invoke();
                    break;
                }

                case SteamGatewayProtocol.EventError:
                {
                    string code = SteamGatewayHostTransport.ReadString(root, "code");
                    string message = SteamGatewayHostTransport.ReadString(root, "message");
                    UpdateState(s => s with { LastError = $"{code}: {message}" });
                    OnSteamEvent?.Invoke($"[STEAM ERROR] {code}: {message}");
                    break;
                }
            }
        }
        catch (JsonException)
        {
            // Ignore malformed control event.
        }

        return true;
    }

    private SteamGatewayState UpdateState(Func<SteamGatewayState, SteamGatewayState> updater)
    {
        SteamGatewayState next;
        lock (_stateLock)
        {
            next = updater(_state);
            _state = next;
        }
        OnSteamStateChanged?.Invoke(next);
        return next;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        lock (_writeLock)
        {
            try { _writer?.Dispose(); } catch { /* ignore */ }
            _writer = null;
            try { _client?.Dispose(); } catch { /* ignore */ }
            _client = null;
        }
        try { _readLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}
