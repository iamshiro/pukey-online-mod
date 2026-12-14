namespace PukeySidecar.Core;

/// <summary>
/// Common peer transport interface for Sidecar Host (A) <-> Sidecar Guest (B).
/// Implemented by both direct LAN TCP (<see cref="TcpJsonlHostServer"/>) and
/// WebSocket Relay (<see cref="WebSocketJsonlHostTransport"/>).
/// </summary>
public interface IHostPeerTransport : IDisposable
{
    bool IsGuestConnected { get; }
    string TransportDescription { get; }

    event Action<string>? OnLineReceived;
    event Action? OnGuestConnected;
    event Action? OnGuestDisconnected;

    void Start();
    bool TryDequeueLine(out string line);
    bool SendLine(string jsonLine);
}

/// <summary>
/// Common peer transport interface for Sidecar Guest (B) <-> Sidecar Host (A).
/// Implemented by both direct LAN TCP (<see cref="TcpJsonlGuestClient"/>) and
/// WebSocket Relay (<see cref="WebSocketJsonlGuestTransport"/>).
/// </summary>
public interface IGuestPeerTransport : IDisposable
{
    bool IsConnected { get; }
    string TransportDescription { get; }

    event Action<string>? OnLineReceived;
    event Action? OnDisconnected;

    bool TryDequeueLine(out string line);
    bool SendLine(string jsonLine);
}

/// <summary>
/// Constants and URI helpers for the blind WebSocket JSONL relay (IAM-14).
/// </summary>
public static class RelayProtocolConstants
{
    public const int Version = 0;

    public const string RoleHost = "host";
    public const string RoleGuest = "guest";

    public const string TypeRelayWelcome = "RelayWelcome";
    public const string TypeRelayPeerConnected = "RelayPeerConnected";
    public const string TypeRelayPeerDisconnected = "RelayPeerDisconnected";

    public static bool IsValidRoomId(string? roomId)
    {
        if (string.IsNullOrWhiteSpace(roomId) || roomId.Length > 64)
            return false;

        foreach (char c in roomId)
        {
            if (!char.IsAsciiLetterOrDigit(c) && c != '-' && c != '_')
                return false;
        }

        return true;
    }

    public static Uri BuildWebSocketUri(string relayBaseUrl, string roomId, string role)
    {
        if (string.IsNullOrWhiteSpace(relayBaseUrl))
            throw new ArgumentException("Relay URL must not be empty.", nameof(relayBaseUrl));
        if (!IsValidRoomId(roomId))
            throw new ArgumentException($"Invalid room ID '{roomId}'. Use 1-64 ASCII letters, digits, '-' or '_'.", nameof(roomId));
        if (!string.Equals(role, RoleHost, StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(role, RoleGuest, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Invalid role '{role}'. Expected 'host' or 'guest'.", nameof(role));
        }

        string normalized = relayBaseUrl.Trim();
        if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            normalized = "ws://" + normalized["http://".Length..];
        else if (normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            normalized = "wss://" + normalized["https://".Length..];
        else if (!normalized.StartsWith("ws://", StringComparison.OrdinalIgnoreCase) &&
                 !normalized.StartsWith("wss://", StringComparison.OrdinalIgnoreCase))
            normalized = "ws://" + normalized;

        var builder = new UriBuilder(normalized);
        if (string.IsNullOrEmpty(builder.Path) || builder.Path == "/")
            builder.Path = "/ws";

        string normalizedRole = role.ToLowerInvariant();
        string query = $"room={Uri.EscapeDataString(roomId)}&role={Uri.EscapeDataString(normalizedRole)}";
        builder.Query = query;
        return builder.Uri;
    }
}
