using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace PukeySidecar.Core;

/// <summary>
/// Simple TCP JSONL (UTF-8, LF-delimited, v: 0) server for Sidecar Host (A) <-> Sidecar Guest (B).
/// Supports loopback (127.0.0.1:7777) for two copies on one PC and LAN IP for two PCs.
/// </summary>
public sealed class TcpJsonlHostServer : IHostPeerTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly IPAddress _bindAddress;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly object _writeLock = new();
    private volatile TcpClient? _client;
    private StreamWriter? _writer;
    private Task? _acceptLoop;
    private bool _disposed;

    internal string? LobbyCode { get; set; }
    internal void DropGuest() { lock (_writeLock) _client?.Dispose(); }

    public int BoundPort => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public bool IsGuestConnected => _client is { Connected: true };
    public string TransportDescription => $"TCP {_bindAddress}:{BoundPort}";

    public event Action<string>? OnLineReceived;
    public event Action? OnGuestConnected;
    public event Action? OnGuestDisconnected;

    public TcpJsonlHostServer(IPAddress bindAddress, int port)
    {
        _bindAddress = bindAddress;
        _listener = new TcpListener(bindAddress, port);
    }

    public void Start()
    {
        _listener.Start(backlog: 1);
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_cts.Token));
    }

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        lock (_writeLock)
        {
            if (_writer is null || _client is not { Connected: true })
                return false;

            try
            {
                _writer.WriteLine(jsonLine);
                _writer.Flush();
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var accepted = await _listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                if (_client != null)
                {
                    using (accepted)
                    {
                        if (LobbyCode != null)
                        {
                            var rejection = RoomLobby.Rejection(LobbyCode, "room_full");
                            await accepted.GetStream().WriteAsync(Utf8NoBom.GetBytes(rejection + "\n"), ct);
                            await accepted.GetStream().FlushAsync(ct);
                            try { accepted.Client.Shutdown(SocketShutdown.Send); } catch { /* ignore */ }
                            await Task.Delay(20, ct);
                        }
                    }
                    continue;
                }
                _ = ReadGuestAsync(accepted, ct);
            }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (IOException) { }
            catch (SocketException) when (ct.IsCancellationRequested) { break; }
        }
    }

    private async Task ReadGuestAsync(TcpClient accepted, CancellationToken ct)
    {
        try
        {
            accepted.NoDelay = true;
            lock (_writeLock)
            {
                _client = accepted;
                _writer = new StreamWriter(accepted.GetStream(), Utf8NoBom, bufferSize: 4096, leaveOpen: true)
                {
                    NewLine = "\n",
                    AutoFlush = true,
                };
            }

            OnGuestConnected?.Invoke();

            using var reader = new StreamReader(accepted.GetStream(), Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (SocketException) { }
        catch (IOException) { }
        finally
        {
            lock (_writeLock)
            {
                accepted.Dispose();
                _writer = null;
                if (LobbyCode != null) _inboundLines.Clear();
            }
            OnGuestDisconnected?.Invoke();
            _client = null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;

        _cts.Cancel();
        try { _listener.Stop(); } catch { /* ignore */ }
        lock (_writeLock)
        {
            try { _writer?.Dispose(); } catch { /* ignore */ }
            try { _client?.Dispose(); } catch { /* ignore */ }
            _writer = null;
            _client = null;
        }
        try { _acceptLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}

/// <summary>
/// Simple TCP JSONL (UTF-8, LF-delimited, v: 0) client for Sidecar Guest (B).
/// </summary>
public sealed class TcpJsonlGuestClient : IGuestPeerTransport
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly TcpClient _client = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly ConcurrentQueue<string> _inboundLines = new();
    private readonly object _writeLock = new();
    private StreamWriter? _writer;
    private Task? _readLoop;
    private string _endpointDescription = "TCP (disconnected)";
    private bool _disposed;

    public bool IsConnected => _client.Connected;
    public string TransportDescription => _endpointDescription;

    public event Action<string>? OnLineReceived;
    public event Action? OnDisconnected;

    public void Connect(string host, int port)
    {
        _client.NoDelay = true;
        _client.Connect(host, port);
        _endpointDescription = $"TCP {host}:{port}";
        _writer = new StreamWriter(_client.GetStream(), Utf8NoBom, bufferSize: 4096, leaveOpen: true)
        {
            NewLine = "\n",
            AutoFlush = true,
        };
        _readLoop = Task.Run(() => ReadLoopAsync(_cts.Token));
    }

    public bool TryDequeueLine(out string line) => _inboundLines.TryDequeue(out line!);

    public bool SendLine(string jsonLine)
    {
        lock (_writeLock)
        {
            if (_writer is null || !_client.Connected)
                return false;

            try
            {
                _writer.WriteLine(jsonLine);
                _writer.Flush();
                return true;
            }
            catch (IOException)
            {
                return false;
            }
            catch (ObjectDisposedException)
            {
                return false;
            }
        }
    }

    private async Task ReadLoopAsync(CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(_client.GetStream(), Utf8NoBom, detectEncodingFromByteOrderMarks: false, bufferSize: 4096, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                    break;

                string trimmed = line.Trim();
                if (trimmed.Length == 0)
                    continue;

                _inboundLines.Enqueue(trimmed);
                OnLineReceived?.Invoke(trimmed);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown.
        }
        catch (IOException)
        {
            // Host disconnected.
        }
        finally
        {
            OnDisconnected?.Invoke();
        }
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
            try { _client.Dispose(); } catch { /* ignore */ }
            _writer = null;
        }
        try { _readLoop?.Wait(TimeSpan.FromMilliseconds(500)); } catch { /* ignore */ }
        _cts.Dispose();
    }
}
