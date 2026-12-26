using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using PukeySidecar.Core;

namespace PukeySidecar.Tests;

public sealed class SteamTransportTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public void SteamGateway_CreateLobby_PeerJoined_AndFixtureTurn_PreservesSeq()
    {
        using var mockSdr = new MockSteamGatewayPair();
        mockSdr.Start();

        var steamEvents = new ConcurrentQueue<string>();
        using var hostTransport = new SteamGatewayHostTransport("127.0.0.1", mockSdr.HostPort, autoCreateLobby: true);
        using var guestTransport = new SteamGatewayGuestTransport("127.0.0.1", mockSdr.GuestPort);
        hostTransport.OnSteamEvent += steamEvents.Enqueue;

        hostTransport.Start();
        guestTransport.Connect();
        Assert.True(mockSdr.WaitBothConnected());

        // 1. Host auto-sent SteamCreateAndInvite -> mock gateway replied SteamLobbyCreated (overlayOpened=true).
        Assert.True(WaitUntil(() => hostTransport.State.LobbyId == "109775241000000001" && hostTransport.State.OverlayEnabled));
        Assert.False(hostTransport.IsGuestConnected);

        // 2. Friend accepts Steam invite -> both gateways emit SteamPeerJoined / SteamLobbyJoined.
        mockSdr.SimulateFriendJoined("76561198000000001", "HostShiro", "76561198000000002", "FriendB");
        Assert.True(WaitUntil(() => hostTransport.IsGuestConnected && guestTransport.IsHostConnected));
        Assert.Equal("FriendB", hostTransport.State.PeerName);
        Assert.Equal("HostShiro", guestTransport.State.PeerName);

        // 3. Exchange ChoiceRequested -> ChooseGlass -> GlassSelected (seq=12) over mocked Valve SDR.
        var state = new MatchState(matchId: "m1", turn: 7, initialSeq: 11);
        var bridge = new SimulatedBridge();
        var engine = new HostEngine(state, bridge);

        var opened = engine.OpenChoice("c7", PlayerId.B, [0, 1, 2]);
        string reqJson = ProtocolJson.Serialize(opened);
        Assert.True(hostTransport.SendLine(reqJson));

        string? receivedReq = WaitDequeue(guestTransport);
        Assert.Equal(reqJson, receivedReq);

        string chooseJson = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(guestTransport.SendLine(chooseJson));

        string? receivedChoose = WaitDequeue(hostTransport);
        Assert.Equal(chooseJson, receivedChoose);

        var cmdRes = engine.HandleChooseGlass(PlayerId.B, receivedChoose!);
        Assert.True(cmdRes.Accepted);
        Assert.Empty(engine.EmittedGlassSelected);
        Assert.Equal(11, engine.State.Seq);

        var pending = bridge.ConfirmPending();
        var confirmRes = engine.HandleBridgeConfirmation(pending.Key, pending.Slot);
        Assert.True(confirmRes.Accepted);
        Assert.Equal(12, engine.State.Seq);

        string selectedJson = ProtocolJson.Serialize(engine.EmittedGlassSelected[0]);
        Assert.Equal("""{"v":0,"type":"GlassSelected","match":"m1","turn":7,"choice":"c7","actor":"B","slot":1,"seq":12}""", selectedJson);
        Assert.True(hostTransport.SendLine(selectedJson));

        string? receivedSelected = WaitDequeue(guestTransport);
        Assert.Equal(selectedJson, receivedSelected);
        Assert.Contains(steamEvents, e => e.Contains("Лобби создано", StringComparison.Ordinal));
    }

    [Fact]
    public void SteamGateway_RoomLobby_AndTwoCopyTurn_PreservesT07Secrets()
    {
        using var mockSdr = new MockSteamGatewayPair();
        mockSdr.Start();

        string dirA = CreateTempDir("iam21_steam_a");
        string dirB = CreateTempDir("iam21_steam_b");
        try
        {
            const string secretHandA = "SECRET_HAND_A_STEAM_511";
            const string secretHandB = "SECRET_HAND_B_STEAM_622";
            string[] glassSecrets =
            [
                "SECRET_GLASS_0_STEAM_101",
                "SECRET_GLASS_1_STEAM_202",
                "SECRET_GLASS_2_STEAM_303",
            ];

            var hostTransport = new SteamGatewayHostTransport("127.0.0.1", mockSdr.HostPort, autoCreateLobby: true);
            var guestTransport = new SteamGatewayGuestTransport("127.0.0.1", mockSdr.GuestPort);

            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 7,
                initialSeq: 11,
                ipcDir: dirA,
                serverTransport: hostTransport,
                glassSecrets: glassSecrets,
                clearSpool: true);
            host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
            host.Engine.State.Players[PlayerId.B].Hand.Add(secretHandB);

            using var guest = new TwoCopyGuestSession(
                ipcDir: dirB,
                clientTransport: guestTransport,
                clearSpool: true);

            var hostLobby = host.EnableLobby("STEAM");
            var guestLobby = guest.EnableLobby("STEAM");

            host.Start();
            guest.ConnectSteam();
            Assert.True(mockSdr.WaitBothConnected());

            // Simulate friend accepting invite -> triggers RoomJoin automatically.
            mockSdr.SimulateFriendJoined("76561198000000001", "HostA", "76561198000000002", "GuestB");
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                guest.Tick();
                return hostLobby.GuestConnected && guestLobby.GuestConnected;
            }));

            // Both players confirm Ready -> MatchStarted.
            Assert.True(guestLobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                guest.Tick();
                return hostLobby.MatchStarted && guestLobby.MatchStarted;
            }));

            // Open initial choice for B and run B -> A turn + snapshot.
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                guest.Tick();
                return guest.LastChoiceRequestedForB is not null;
            }));

            // Simulate Copy A BridgeReady so Host can execute B's choice.
            WriteSpoolMessage(dirA, "to_sidecar", "000001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c7","slots":[0,1,2],"busy":0,"boardHash":"h_steam"}""");
            host.Tick();

            Assert.True(guest.SendChooseGlass(1));
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                return Directory.GetFiles(Path.Combine(dirA, "to_bridge"), "*.json").Length == 1;
            }));

            WriteSpoolMessage(dirA, "to_sidecar", "000002_confirmed.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","ended":true}""");
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                guest.Tick();
                return guest.ReceivedGlassSelected.Count == 1;
            }));

            Assert.Equal(12, host.Engine.State.Seq);
            Assert.Equal(12, guest.LastSeq);
            Assert.True(host.SendSnapshotToGuest());
            Assert.True(WaitUntil(() =>
            {
                guest.Tick();
                return guest.ReceivedSnapshots.Count == 1;
            }));

            // T07: Guest wire traffic & snapshot must never contain Host A's hand or closed glass secrets.
            string guestWireJoined = string.Join("\n", guest.ReceivedWireLines);
            Assert.DoesNotContain(secretHandA, guestWireJoined, StringComparison.Ordinal);
            foreach (string gs in glassSecrets)
            {
                Assert.DoesNotContain(gs, guestWireJoined, StringComparison.Ordinal);
            }
            Assert.Contains(secretHandB, guest.ReceivedSnapshots[0], StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void SteamGateway_PeerLeft_DisconnectsHostAndResetsRoomLobby()
    {
        using var mockSdr = new MockSteamGatewayPair();
        mockSdr.Start();

        string dirA = CreateTempDir("iam21_disc_a");
        string dirB = CreateTempDir("iam21_disc_b");
        try
        {
            var hostTransport = new SteamGatewayHostTransport("127.0.0.1", mockSdr.HostPort);
            var guestTransport = new SteamGatewayGuestTransport("127.0.0.1", mockSdr.GuestPort);

            int hostDisconnectedCount = 0;
            hostTransport.OnGuestDisconnected += () => Interlocked.Increment(ref hostDisconnectedCount);

            using var host = new TwoCopyHostSession("m1", 7, 11, dirA, hostTransport, clearSpool: true);
            using var guest = new TwoCopyGuestSession(dirB, guestTransport, clearSpool: true);

            var hostLobby = host.EnableLobby("STEAM");
            var guestLobby = guest.EnableLobby("STEAM");

            host.Start();
            guest.ConnectSteam();
            Assert.True(mockSdr.WaitBothConnected());

            mockSdr.SimulateFriendJoined("76561198000000001", "HostA", "76561198000000002", "GuestB");
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                guest.Tick();
                return hostLobby.GuestConnected && guestLobby.GuestConnected;
            }));

            // Friend leaves Steam lobby -> Host transport disconnects & RoomLobby resets cleanly.
            mockSdr.SimulateFriendLeft("76561198000000002", "peer_left_lobby");
            Assert.True(WaitUntil(() =>
            {
                host.Tick();
                return !hostTransport.IsGuestConnected &&
                       Volatile.Read(ref hostDisconnectedCount) == 1 &&
                       !hostLobby.GuestConnected;
            }));

            // Sending game line while peer is gone returns false.
            Assert.False(hostTransport.SendLine("""{"v":0,"type":"ChoiceRequested"}"""));
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void SteamGateway_ErrorEvent_DoesNotPolluteGameQueue()
    {
        using var mockSdr = new MockSteamGatewayPair();
        mockSdr.Start();

        var events = new ConcurrentQueue<string>();
        using var hostTransport = new SteamGatewayHostTransport("127.0.0.1", mockSdr.HostPort);
        hostTransport.OnSteamEvent += events.Enqueue;
        hostTransport.Start();
        Assert.True(mockSdr.WaitHostConnected());

        mockSdr.SendToHostControl("""{"v":0,"type":"SteamError","code":"create_lobby_failed","message":"Steam offline"}""");

        Assert.True(WaitUntil(() => hostTransport.State.LastError == "create_lobby_failed: Steam offline"));
        Assert.False(hostTransport.TryDequeueLine(out _));
        Assert.Contains(events, e => e.Contains("create_lobby_failed", StringComparison.Ordinal));
    }

    [Fact]
    public async Task SteamGateway_AutoReconnects_AfterGameRestart()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        int acceptedCount = 0;
        var cts = new CancellationTokenSource();
        var secondWriterReady = new ManualResetEventSlim(false);
        StreamWriter? activeWriter = null;
        TcpClient? firstClient = null;
        TcpClient? secondClient = null;

        var serverTask = Task.Run(async () =>
        {
            try
            {
                // 1st game session: accept, send SteamStatus, then close (simulating game exit).
                firstClient = await listener.AcceptTcpClientAsync(cts.Token);
                Interlocked.Increment(ref acceptedCount);
                using (var s1 = firstClient.GetStream())
                using (var w1 = new StreamWriter(s1, Utf8NoBom) { AutoFlush = true, NewLine = "\n" })
                {
                    await w1.WriteLineAsync("""{"v":0,"type":"SteamStatus","steamReady":true,"overlayEnabled":true,"appId":4150720,"localSteamId":"1","localName":"Host","lobbyId":"100","isHost":true,"peerSteamId":"2","peerName":"Friend","peerConnected":true}""");
                    await Task.Delay(80, cts.Token);
                }
                firstClient.Dispose();

                // Brief downtime while the game restarts.
                await Task.Delay(120, cts.Token);

                // 2nd game session: accept reconnected Sidecar and send SteamStatus + game line.
                secondClient = await listener.AcceptTcpClientAsync(cts.Token);
                Interlocked.Increment(ref acceptedCount);
                var s2 = secondClient.GetStream();
                activeWriter = new StreamWriter(s2, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };
                secondWriterReady.Set();
                await activeWriter.WriteLineAsync("""{"v":0,"type":"SteamStatus","steamReady":true,"overlayEnabled":true,"appId":4150720,"localSteamId":"1","localName":"Host","lobbyId":"200","isHost":true,"peerSteamId":"2","peerName":"Friend","peerConnected":true}""");
                await activeWriter.WriteLineAsync("""{"v":0,"type":"RoomJoin","roomCode":"STEAM"}""");

                await Task.Delay(Timeout.Infinite, cts.Token);
            }
            catch
            {
                // Shutdown.
            }
        });

        try
        {
            var events = new ConcurrentQueue<string>();
            using var hostTransport = new SteamGatewayHostTransport(
                "127.0.0.1",
                port,
                autoCreateLobby: false,
                connectTimeout: TimeSpan.FromSeconds(3),
                reconnectInterval: TimeSpan.FromMilliseconds(50));
            hostTransport.OnSteamEvent += events.Enqueue;

            hostTransport.Start();
            Assert.True(WaitUntil(() => hostTransport.State.LobbyId == "100" && hostTransport.IsGuestConnected));

            // After 1st game closes, transport must automatically reconnect to 2nd game without calling Start() again.
            Assert.True(WaitUntil(() => Volatile.Read(ref acceptedCount) == 2 && hostTransport.State.LobbyId == "200" && hostTransport.IsGuestConnected, timeoutMs: 5000));
            Assert.True(secondWriterReady.Wait(1000));

            string? received = WaitDequeue(hostTransport, timeoutMs: 3000);
            Assert.Equal("""{"v":0,"type":"RoomJoin","roomCode":"STEAM"}""", received);
            Assert.Contains(events, e => e.Contains("переподключён", StringComparison.Ordinal));
        }
        finally
        {
            cts.Cancel();
            try { activeWriter?.Dispose(); } catch { }
            try { firstClient?.Dispose(); } catch { }
            try { secondClient?.Dispose(); } catch { }
            try { listener.Stop(); } catch { }
            try { await serverTask; } catch { }
            cts.Dispose();
        }
    }

    // -------------------------------------------------------------------------
    // In-process mock of two loopback Steam gateways linked via virtual SDR
    // -------------------------------------------------------------------------
    private sealed class MockSteamGatewayPair : IDisposable
    {
        private readonly TcpListener _hostListener = new(IPAddress.Loopback, 0);
        private readonly TcpListener _guestListener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _cts = new();

        private TcpClient? _hostClient;
        private StreamWriter? _hostWriter;
        private readonly object _hostWriteLock = new();

        private TcpClient? _guestClient;
        private StreamWriter? _guestWriter;
        private readonly object _guestWriteLock = new();

        private Task? _hostAcceptTask;
        private Task? _guestAcceptTask;
        private readonly ManualResetEventSlim _hostAccepted = new(false);
        private readonly ManualResetEventSlim _guestAccepted = new(false);
        private volatile bool _friendJoined;
        private bool _disposed;

        public int HostPort => ((IPEndPoint)_hostListener.LocalEndpoint).Port;
        public int GuestPort => ((IPEndPoint)_guestListener.LocalEndpoint).Port;

        public bool WaitHostConnected(int timeoutMs = 3000) => _hostAccepted.Wait(timeoutMs);
        public bool WaitBothConnected(int timeoutMs = 3000) => _hostAccepted.Wait(timeoutMs) && _guestAccepted.Wait(timeoutMs);

        public void Start()
        {
            _hostListener.Start();
            _guestListener.Start();
            _hostAcceptTask = Task.Run(() => AcceptLoopAsync(_hostListener, isHost: true, _cts.Token));
            _guestAcceptTask = Task.Run(() => AcceptLoopAsync(_guestListener, isHost: false, _cts.Token));
        }

        private string _hostPeerName = "GuestB";
        private string _guestPeerName = "HostA";

        public void SimulateFriendJoined(string hostId, string hostName, string guestId, string guestName)
        {
            _hostPeerName = guestName;
            _guestPeerName = hostName;
            _friendJoined = true;
            const string lobbyId = "109775241000000001";
            SendToHostControl(
                $$"""{"v":0,"type":"SteamPeerJoined","lobbyId":"{{lobbyId}}","peerSteamId":"{{guestId}}","peerName":"{{guestName}}","isHost":true}""");
            SendToGuestControl(
                $$"""{"v":0,"type":"SteamLobbyJoined","lobbyId":"{{lobbyId}}","hostSteamId":"{{hostId}}","hostName":"{{hostName}}"}""");
        }

        public void SimulateFriendLeft(string peerId, string reason)
        {
            _friendJoined = false;
            const string lobbyId = "109775241000000001";
            SendToHostControl(
                $$"""{"v":0,"type":"SteamPeerLeft","lobbyId":"{{lobbyId}}","peerSteamId":"{{peerId}}","reason":"{{reason}}"}""");
            SendToGuestControl(
                $$"""{"v":0,"type":"SteamPeerLeft","lobbyId":"{{lobbyId}}","peerSteamId":"76561198000000001","reason":"{{reason}}"}""");
        }

        public void SendToHostControl(string line) => WriteLine(isHost: true, line);
        public void SendToGuestControl(string line) => WriteLine(isHost: false, line);

        private void WriteLine(bool isHost, string line)
        {
            object gate = isHost ? _hostWriteLock : _guestWriteLock;
            lock (gate)
            {
                var writer = isHost ? _hostWriter : _guestWriter;
                try { writer?.WriteLine(line); } catch { /* ignore */ }
            }
        }

        private async Task AcceptLoopAsync(TcpListener listener, bool isHost, CancellationToken ct)
        {
            try
            {
                var client = await listener.AcceptTcpClientAsync(ct).ConfigureAwait(false);
                client.NoDelay = true;
                var stream = client.GetStream();
                var writer = new StreamWriter(stream, Utf8NoBom) { AutoFlush = true, NewLine = "\n" };

                if (isHost)
                {
                    lock (_hostWriteLock)
                    {
                        _hostClient = client;
                        _hostWriter = writer;
                    }
                    _hostAccepted.Set();
                }
                else
                {
                    lock (_guestWriteLock)
                    {
                        _guestClient = client;
                        _guestWriter = writer;
                    }
                    _guestAccepted.Set();
                }

                using var reader = new StreamReader(stream, Utf8NoBom, false, 8192, leaveOpen: true);
                while (!ct.IsCancellationRequested)
                {
                    string? line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                    if (line is null)
                        break;

                    string trimmed = line.Trim();
                    if (trimmed.Length == 0)
                        continue;

                    string? type = ProtocolJson.PeekMessageType(trimmed);
                    if (type == SteamGatewayProtocol.CmdCreateAndInvite)
                    {
                        WriteLine(isHost, """{"v":0,"type":"SteamLobbyCreated","lobbyId":"109775241000000001","overlayOpened":true}""");
                        continue;
                    }
                    if (type == SteamGatewayProtocol.CmdStatus)
                    {
                        string peerConn = _friendJoined ? "true" : "false";
                        string lobby = _friendJoined ? "109775241000000001" : "0";
                        string peerId = _friendJoined ? (isHost ? "76561198000000002" : "76561198000000001") : "0";
                        string peerName = _friendJoined ? (isHost ? _hostPeerName : _guestPeerName) : "";
                        WriteLine(isHost, $$"""{"v":0,"type":"SteamStatus","steamReady":true,"overlayEnabled":true,"appId":4150720,"localSteamId":"76561198000000001","localName":"HostShiro","lobbyId":"{{lobby}}","isHost":{{(isHost ? "true" : "false")}},"peerSteamId":"{{peerId}}","peerName":"{{peerName}}","peerConnected":{{peerConn}}}""");
                        continue;
                    }
                    if (type is SteamGatewayProtocol.CmdInviteAgain or SteamGatewayProtocol.CmdLeaveLobby)
                    {
                        continue;
                    }

                    // Blindly relay game/room JSONL line to the other side (virtual Valve SDR).
                    WriteLine(isHost: !isHost, trimmed);
                }
            }
            catch
            {
                // Shutdown.
            }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _cts.Cancel();
            try { _hostListener.Stop(); } catch { }
            try { _guestListener.Stop(); } catch { }
            try { _hostClient?.Dispose(); } catch { }
            try { _guestClient?.Dispose(); } catch { }
            try { _hostAcceptTask?.Wait(300); } catch { }
            try { _guestAcceptTask?.Wait(300); } catch { }
            _cts.Dispose();
        }
    }

    private static string? WaitDequeue(IHostPeerTransport transport, int timeoutMs = 3000)
    {
        string? result = null;
        WaitUntil(() => transport.TryDequeueLine(out result!), timeoutMs);
        return result;
    }

    private static string? WaitDequeue(IGuestPeerTransport transport, int timeoutMs = 3000)
    {
        string? result = null;
        WaitUntil(() => transport.TryDequeueLine(out result!), timeoutMs);
        return result;
    }

    private static bool WaitUntil(Func<bool> predicate, int timeoutMs = 3000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (predicate())
                return true;
            Thread.Sleep(15);
        }
        return predicate();
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteSpoolMessage(string ipcRoot, string subDir, string fileName, string json)
    {
        string dir = Path.Combine(ipcRoot, subDir);
        Directory.CreateDirectory(dir);
        string finalPath = Path.Combine(dir, fileName);
        string tmpPath = finalPath + ".tmp";
        File.WriteAllText(tmpPath, json, Utf8NoBom);
        File.Move(tmpPath, finalPath, overwrite: true);
    }

    private static void TryDeleteDir(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
            // Best effort.
        }
    }
}
