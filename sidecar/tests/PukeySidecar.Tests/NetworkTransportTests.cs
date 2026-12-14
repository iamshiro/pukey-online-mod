using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using PukeyRelay;
using PukeySidecar.Core;

namespace PukeySidecar.Tests;

public sealed class NetworkTransportTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    [Fact]
    public async Task Relay_ChoiceRequested_ChooseGlass_GlassSelected_MatchesFixtureAndPreservesSeq()
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        await relay.StartAsync();

        using var hostTransport = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "iam14-turn");
        using var guestTransport = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, "iam14-turn");

        hostTransport.Start();
        guestTransport.Connect();

        Assert.True(WaitUntil(() => hostTransport.IsGuestConnected && guestTransport.IsHostConnected));

        var state = new MatchState(matchId: "m1", turn: 7, initialSeq: 11);
        var bridge = new SimulatedBridge();
        var engine = new HostEngine(state, bridge);

        // 1. Host opens c7 and sends ChoiceRequested over WebSocket relay.
        var opened = engine.OpenChoice("c7", PlayerId.B, [0, 1, 2]);
        string reqJson = ProtocolJson.Serialize(opened);
        Assert.True(hostTransport.SendLine(reqJson));

        string? receivedReq = WaitDequeue(guestTransport);
        Assert.Equal(reqJson, receivedReq);

        // 2. Guest sends ChooseGlass(slot=1) back over WebSocket relay.
        string chooseJson = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(guestTransport.SendLine(chooseJson));

        string? receivedChoose = WaitDequeue(hostTransport);
        Assert.Equal(chooseJson, receivedChoose);

        // 3. Host validates, executes once via bridge, confirms, and sends GlassSelected(seq=12).
        var cmdRes = engine.HandleChooseGlass(PlayerId.B, receivedChoose!);
        Assert.True(cmdRes.Accepted);
        Assert.Empty(engine.EmittedGlassSelected);
        Assert.Equal(11, engine.State.Seq);

        var pending = bridge.ConfirmPending();
        var confirmRes = engine.HandleBridgeConfirmation(pending.Key, pending.Slot);
        Assert.True(confirmRes.Accepted);
        Assert.Single(engine.EmittedGlassSelected);
        Assert.Equal(12, engine.State.Seq);

        string selectedJson = ProtocolJson.Serialize(engine.EmittedGlassSelected[0]);
        Assert.Equal("""{"v":0,"type":"GlassSelected","match":"m1","turn":7,"choice":"c7","actor":"B","slot":1,"seq":12}""", selectedJson);
        Assert.True(hostTransport.SendLine(selectedJson));

        string? receivedSelected = WaitDequeue(guestTransport);
        Assert.Equal(selectedJson, receivedSelected);
        Assert.True(relay.ForwardedFrameCount >= 3);
    }

    [Fact]
    public async Task Relay_TwoCopySession_EndToEndTurn_BThenA_AndPreservesT07Secrets()
    {
        var relayLogs = new ConcurrentQueue<string>();
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0, msg => relayLogs.Enqueue(msg));
        await relay.StartAsync();

        string dirA = CreateTempDir("iam14_relay_a");
        string dirB = CreateTempDir("iam14_relay_b");
        try
        {
            const string secretHandA = "SECRET_HAND_A_RELAY_771";
            const string secretHandB = "SECRET_HAND_B_RELAY_882";
            string[] glassSecrets =
            [
                "SECRET_GLASS_0_RELAY_101",
                "SECRET_GLASS_1_RELAY_202",
                "SECRET_GLASS_2_RELAY_303",
            ];

            var hostWs = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "iam14-t08");
            var guestWs = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, "iam14-t08");

            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 7,
                initialSeq: 11,
                ipcDir: dirA,
                serverTransport: hostWs,
                glassSecrets: glassSecrets,
                clearSpool: true);
            host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
            host.Engine.State.Players[PlayerId.B].Hand.Add(secretHandB);

            using var guest = new TwoCopyGuestSession(
                ipcDir: dirB,
                clientTransport: guestWs,
                clearSpool: true);

            host.Start();
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            guest.ConnectRelay();

            Assert.True(PumpUntil(host, guest, () => host.Server.IsGuestConnected && guest.Client.IsConnected));
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB?.Choice == "c7"));

            // 1. Copy A sends BridgeBoardState -> Host forwards BridgeSyncBoard to Guest over relay.
            WriteToSidecar(dirA, "0001_board.json", """{"v":0,"type":"BridgeBoardState","match":"m1","turn":7,"choice":"c7","boardHash":"hash_r1","slots":[{"slot":0,"drinkId":101,"alcohol":20,"multiplier":1.0,"asset":"D0"},{"slot":1,"drinkId":102,"alcohol":40,"multiplier":1.0,"asset":"D1"},{"slot":2,"drinkId":103,"alcohol":10,"multiplier":1.0,"asset":"D2"}]}""");
            Assert.True(PumpUntil(host, guest, () => guest.LastSyncBoard is not null));
            Assert.Equal("hash_r1", guest.LastSyncBoard!.BoardHash);

            // 2. Copy A reports BridgeReady for Bartender (B), Guest B picks slot 1.
            WriteToSidecar(dirA, "0002_ready_a.json", """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c7","slots":[0,1,2],"busy":0,"boardHash":"hash_r1"}""");
            Assert.True(PumpUntil(host, guest, () => host.Bridge.LastReady?.Choice == "c7"));

            WriteToSidecar(dirB, "0001_player_b.json", """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","boardHash":"hash_r1"}""");
            Assert.True(PumpUntil(host, guest, () => host.RemoteBridgeCallCount == 1));

            // Copy A confirms B's selection -> Host emits GlassSelected(B, slot=1, seq=12) and opens c8 for A.
            WriteToSidecar(dirA, "0003_confirm_a.json", """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","ended":true}""");
            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 1 &&
                host.Engine.State.ActiveChoice is { Actor: PlayerId.A, State: ChoiceState.Open }));

            Assert.Equal(12, host.Engine.State.Seq);
            Assert.Equal(12, guest.LastSeq);
            Assert.Equal("B", guest.ReceivedGlassSelected[0].Actor);
            Assert.Equal(1, guest.ReceivedGlassSelected[0].Slot);

            // 3. Host A picks slot 0 -> Guest replays A's selection via Copy B bridge.
            WriteToSidecar(dirB, "0002_ready_b.json", """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c8","slots":[0,2],"busy":1,"boardHash":"hash_r1"}""");
            Assert.True(PumpUntil(host, guest, () => guest.PendingBridgeReady?.Choice == "c8"));

            WriteToSidecar(dirA, "0004_player_a.json", """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":7,"choice":"c8","slot":0,"glass":"BP_Glass_0","boardHash":"hash_r1"}""");
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedGlassSelected.Count == 2));

            Assert.Equal(13, host.Engine.State.Seq);
            Assert.Equal(13, guest.LastSeq);
            Assert.Equal("A", guest.ReceivedGlassSelected[1].Actor);
            Assert.Equal(0, guest.ReceivedGlassSelected[1].Slot);

            WriteToSidecar(dirB, "0003_confirm_b.json", """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c8","slot":0,"glass":"BP_Glass_0","ended":true}""");
            Assert.True(PumpUntil(host, guest, () => guest.LocalConfirmedCount == 1));

            // 4. Both copies resolve turn -> Host sends T07-filtered snapshot and compares.
            WriteToSidecar(dirA, "0005_resolved_a.json", """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":7,"choice":"c8","phase":"TurnResolved","playerAlcohol":20,"playerAlcoholMax":100,"bartenderAlcohol":40,"bartenderAlcoholMax":100,"playerBusted":false,"bartenderBusted":false}""");
            WriteToSidecar(dirB, "0004_resolved_b.json", """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":7,"choice":"c8","phase":"TurnResolved","playerAlcohol":40,"playerAlcoholMax":100,"bartenderAlcohol":20,"bartenderAlcoholMax":100,"playerBusted":false,"bartenderBusted":false}""");

            Assert.True(PumpUntil(host, guest, () => host.LastComparison is not null && guest.ReceivedSnapshots.Count >= 1));
            Assert.NotNull(host.LastComparison);
            Assert.True(host.LastComparison!.IsMatch, host.LastComparison.Summary);

            // 5. T07 check: Guest wire lines & snapshots never contain Host A's hand or closed glass secrets.
            foreach (string wireLine in guest.ReceivedWireLines)
            {
                Assert.DoesNotContain(secretHandA, wireLine, StringComparison.Ordinal);
                Assert.DoesNotContain(glassSecrets[0], wireLine, StringComparison.Ordinal);
                Assert.DoesNotContain(glassSecrets[1], wireLine, StringComparison.Ordinal);
                Assert.DoesNotContain(glassSecrets[2], wireLine, StringComparison.Ordinal);
            }

            // 6. Blind relay check: relay logs never contain any game secrets or protocol payload content.
            string allRelayLogs = string.Join("\n", relayLogs);
            Assert.DoesNotContain(secretHandA, allRelayLogs, StringComparison.Ordinal);
            Assert.DoesNotContain(secretHandB, allRelayLogs, StringComparison.Ordinal);
            Assert.DoesNotContain(glassSecrets[0], allRelayLogs, StringComparison.Ordinal);
            Assert.DoesNotContain("ChooseGlass", allRelayLogs, StringComparison.Ordinal);
            Assert.DoesNotContain("StateSnapshot", allRelayLogs, StringComparison.Ordinal);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public async Task Relay_DisconnectNotification_UpdatesHostStateAndCleansUpRoom()
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        await relay.StartAsync();

        var disconnectedSignal = new ManualResetEventSlim(false);
        using (var hostTransport = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "iam14-disc"))
        {
            hostTransport.OnGuestDisconnected += () => disconnectedSignal.Set();
            hostTransport.Start();

            using (var guestTransport = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, "iam14-disc"))
            {
                guestTransport.Connect();
                Assert.True(WaitUntil(() => hostTransport.IsGuestConnected && guestTransport.IsHostConnected));
                Assert.Equal(1, relay.ActiveRoomCount);
            }

            // Guest disposed -> Host must be notified via RelayPeerDisconnected.
            Assert.True(disconnectedSignal.Wait(TimeSpan.FromSeconds(5)));
            Assert.False(hostTransport.IsGuestConnected);
            Assert.False(hostTransport.SendLine("""{"v":0,"type":"Ping"}"""));
        }

        // Both peers left -> relay removes empty room.
        Assert.True(WaitUntil(() => relay.ActiveRoomCount == 0));
    }

    [Fact]
    public async Task Relay_DuplicateRoleInSameRoom_IsRejectedWithConflict()
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        await relay.StartAsync();

        using var host1 = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "iam14-dup");
        host1.Start();
        Assert.True(WaitUntil(() => host1.IsRelayConnected));

        using var host2 = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "iam14-dup");
        Assert.ThrowsAny<WebSocketException>(() => host2.Start());
        Assert.True(host1.IsRelayConnected);
    }

    [Fact]
    public async Task Relay_RoomIsolation_MessagesDoNotCrossRooms()
    {
        await using var relay = new PukeyRelayServer(IPAddress.Loopback, 0);
        await relay.StartAsync();

        using var hostA = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "room-alpha");
        using var guestA = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, "room-alpha");
        using var hostB = new WebSocketJsonlHostTransport(relay.BoundWsBaseUrl, "room-beta");
        using var guestB = new WebSocketJsonlGuestTransport(relay.BoundWsBaseUrl, "room-beta");

        hostA.Start();
        guestA.Connect();
        hostB.Start();
        guestB.Connect();

        Assert.True(WaitUntil(() => hostA.IsGuestConnected && hostB.IsGuestConnected));
        Assert.Equal(2, relay.ActiveRoomCount);

        string msgAlpha = """{"v":0,"type":"ChoiceRequested","match":"mA","turn":1,"choice":"c1","actor":"B","slots":[0,1,2]}""";
        Assert.True(hostA.SendLine(msgAlpha));

        Assert.Equal(msgAlpha, WaitDequeue(guestA));
        Thread.Sleep(100);
        Assert.False(guestB.TryDequeueLine(out _));
    }

    private static string? WaitDequeue(IHostPeerTransport transport, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (transport.TryDequeueLine(out var line))
                return line;
            Thread.Sleep(10);
        }
        return null;
    }

    private static string? WaitDequeue(IGuestPeerTransport transport, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            if (transport.TryDequeueLine(out var line))
                return line;
            Thread.Sleep(10);
        }
        return null;
    }

    private static bool WaitUntil(Func<bool> predicate, int timeoutMs = 4000)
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

    private static bool PumpUntil(TwoCopyHostSession host, TwoCopyGuestSession guest, Func<bool> predicate, int timeoutMs = 5000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            host.Tick();
            guest.Tick();
            if (predicate())
                return true;
            Thread.Sleep(15);
        }
        host.Tick();
        guest.Tick();
        return predicate();
    }

    private static void WriteToSidecar(string ipcDir, string fileName, string json)
    {
        string toSidecar = Path.Combine(ipcDir, "to_sidecar");
        Directory.CreateDirectory(toSidecar);
        string tmp = Path.Combine(toSidecar, fileName + ".tmp");
        string dst = Path.Combine(toSidecar, fileName);
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, dst, overwrite: true);
    }

    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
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
            // Ignore cleanup errors on temp dirs.
        }
    }
}
