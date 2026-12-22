using System.Text.Json;

namespace PukeySidecar.Core;

/// <summary>One instance per local session. Only the host publishes state and starts a match.</summary>
public sealed class RoomLobby
{
    public const string CurrentMod = "0.1.3";
    // Transport disconnects arrive on a reader thread, commands on the session thread.
    private readonly object _gate = new();
    private readonly string _code;
    private readonly string _mod;
    private readonly Func<string, bool> _send;
    private readonly string? _match;
    private readonly Action? _drop;
    private bool IsHost => _match != null;
    public string RoomCode => _code;
    public string ModVersion => _mod;
    public bool HostConnected { get; private set; }
    public bool GuestConnected { get; private set; }
    public bool HostReady { get; private set; }
    public bool GuestReady { get; private set; }
    public bool MatchStarted { get; private set; }
    public bool IsPaused { get; private set; }
    public string? PauseReason { get; private set; }
    public string? Reason { get; private set; }
    public event Action<string>? Changed;
    public event Action? OnLeaveReceived;
    public string Status => $"[ROOM] {_code} mod={_mod} v=0 host={State(HostConnected, HostReady)} guest={State(GuestConnected, GuestReady)} " +
        (IsPaused ? $"PAUSED({PauseReason ?? ProtocolConstants.PauseReasonGuestDisconnected})" : (Reason ?? (MatchStarted ? "MatchStarted" : "waiting")));

    private static string State(bool connected, bool ready) => !connected ? "offline" : ready ? "ready" : "online";

    internal RoomLobby(string code, string mod, Func<string, bool> send, string? match = null, Action? drop = null)
    {
        if (!RelayProtocolConstants.IsValidRoomId(code)) throw new ArgumentException("invalid_code");
        _code = code;
        _mod = mod;
        _send = send;
        _match = match;
        _drop = drop;
        HostConnected = IsHost;
    }

    internal static string Rejection(string roomCode, string reason) =>
        JsonSerializer.Serialize(new { v = 0, type = "RoomRejected", roomCode, reason });

    private bool Send(object message) => _send(JsonSerializer.Serialize(message));

    internal void Join() => Send(new { v = 0, type = "RoomJoin", roomCode = _code,
        modVersion = _mod, protocolVersion = 0, playerName = "B" });

    public void Leave()
    {
        Send(new { v = 0, type = "RoomLeave", roomCode = _code });
        lock (_gate) Reset();
    }

    internal void Disconnect()
    {
        lock (_gate)
        {
            if (MatchStarted)
            {
                if (IsHost)
                {
                    GuestConnected = false;
                }
                else
                {
                    HostConnected = false;
                    GuestConnected = false;
                }
                IsPaused = true;
                PauseReason ??= ProtocolConstants.PauseReasonGuestDisconnected;
                Changed?.Invoke(Status);
                return;
            }
            Reset();
        }
    }

    internal void MarkPaused(string reason)
    {
        lock (_gate)
        {
            IsPaused = true;
            PauseReason = reason;
            Changed?.Invoke(Status);
        }
    }

    internal void MarkReconnected()
    {
        lock (_gate)
        {
            HostConnected = true;
            GuestConnected = true;
            HostReady = true;
            GuestReady = true;
            MatchStarted = true;
            IsPaused = false;
            PauseReason = null;
            Reason = null;
            Changed?.Invoke(Status);
        }
    }

    internal void ResetForExit()
    {
        lock (_gate) Reset();
    }

    private void Reset()
    {
        HostConnected = IsHost;
        GuestConnected = HostReady = GuestReady = MatchStarted = IsPaused = false;
        PauseReason = null;
        Changed?.Invoke(Status);
    }

    public bool Ready(bool ready)
    {
        lock (_gate) return SetReady(ready);
    }

    private bool SetReady(bool ready)
    {
        if (MatchStarted || !HostConnected) return false;
        if (!IsHost)
            return GuestConnected && Send(new { v = 0, type = "RoomReady", roomCode = _code, ready });
        HostReady = ready;
        Publish();
        return true;
    }

    private void Publish()
    {
        if (GuestConnected)
        {
            if (!MatchStarted && HostReady && GuestReady)
                MatchStarted = Send(new { v = 0, type = "MatchStarted", roomCode = _code, match = _match, modVersion = _mod });
            Send(new { v = 0, type = "RoomState", roomCode = _code, hostConnected = true,
                guestConnected = true, hostReady = HostReady, guestReady = GuestReady,
                matchStarted = MatchStarted, modVersion = _mod });
        }
        Changed?.Invoke(Status);
    }

    internal void DrainHost(IHostPeerTransport transport, Action<string> play)
    {
        lock (_gate)
        {
            while (transport.TryDequeueLine(out var line))
                if (!Consume(line)) play(line);
        }
    }

    // True means the line is consumed and must never reach the game.
    internal bool Consume(string line)
    {
        string? type = ProtocolJson.PeekMessageType(line);
        if (type is ProtocolConstants.TypeReconnectAccepted or ProtocolConstants.TypeMatchPaused)
            return false;
        if (type is not ("RoomJoin" or "RoomReady" or "RoomLeave" or "RoomState" or "RoomRejected" or "MatchStarted" or ProtocolConstants.TypeReconnectRequest))
            return !MatchStarted;

        using var doc = JsonDocument.Parse(line);
        var root = doc.RootElement;
        JsonElement Field(string name) => root.TryGetProperty(name, out var value) ? value : default;
        bool Zero(string name) => Field(name).ValueKind == JsonValueKind.Number && Field(name).TryGetInt32(out int n) && n == 0;
        bool Flag(string name) => Field(name).ValueKind == JsonValueKind.True;
        bool EqualsText(string name, string text) => Field(name).ValueKind == JsonValueKind.String && Field(name).ValueEquals(text);
        bool codeOk = EqualsText("roomCode", _code);
        bool compatible = Zero("v") && EqualsText("modVersion", _mod);
        if (IsHost && type == ProtocolConstants.TypeReconnectRequest)
        {
            if (!codeOk || !compatible || !Zero("protocolVersion"))
            {
                Reason = codeOk ? "version_mismatch" : "invalid_code";
                string requested = Field("roomCode").ValueKind == JsonValueKind.String ? Field("roomCode").ToString() : "";
                _send(Rejection(RelayProtocolConstants.IsValidRoomId(requested) ? requested : "", Reason));
                Changed?.Invoke(Status);
                _drop?.Invoke();
                return true;
            }
            if (!MatchStarted)
            {
                return true;
            }
            Reason = null;
            GuestConnected = true;
            Changed?.Invoke(Status);
            return false;
        }
        if (IsHost && type == "RoomJoin" && !GuestConnected)
        {
            if (!codeOk || !compatible || !Zero("protocolVersion"))
            {
                Reason = codeOk ? "version_mismatch" : "invalid_code";
                string requested = Field("roomCode").ValueKind == JsonValueKind.String ? Field("roomCode").ToString() : "";
                _send(Rejection(RelayProtocolConstants.IsValidRoomId(requested) ? requested : "", Reason));
                Changed?.Invoke(Status);
                _drop?.Invoke();
            }
            else if (MatchStarted)
            {
                // Guest reconnected with RoomJoin while an active match is paused; wait for ReconnectRequest.
                Reason = null;
                GuestConnected = true;
                Changed?.Invoke(Status);
            }
            else
            {
                Reason = null;
                GuestConnected = true;
                Publish();
            }
            return true;
        }
        if (!Zero("v") || !codeOk) return true;
        if (type == "RoomLeave")
        {
            Reset();
            _drop?.Invoke();
            OnLeaveReceived?.Invoke();
        }
        else if (IsHost)
        {
            if (GuestConnected && !MatchStarted && type == "RoomReady" &&
                Field("ready").ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                GuestReady = Flag("ready");
                Publish();
            }
        }
        else if (type == "RoomRejected")
        {
            Reason = Field("reason").ToString() switch
            {
                "room_full" => "room_full",
                "version_mismatch" => "version_mismatch",
                _ => "invalid_code"
            };
            Disconnect();
        }
        else if (compatible && type == "RoomState")
        {
            if (MatchStarted) return true;
            HostConnected = Flag("hostConnected");
            GuestConnected = Flag("guestConnected");
            HostReady = Flag("hostReady");
            GuestReady = Flag("guestReady");
            Changed?.Invoke(Status);
        }
        else if (compatible && type == "MatchStarted" && GuestConnected && !MatchStarted)
        {
            HostReady = GuestReady = MatchStarted = true;
            Changed?.Invoke(Status);
        }
        return true;
    }
}
