using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using PukeyRelay;
using PukeySidecar.Core;

namespace PukeySidecar.Tests;

public sealed class ReconnectT09Tests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _root = Directory.CreateTempSubdirectory("pukey_t09_").FullName;

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch
        {
            // Best effort cleanup.
        }
    }

    // -------------------------------------------------------------------------
    // 1A. Disconnect BEFORE confirmation (Open choice) + T07 secret isolation
    // -------------------------------------------------------------------------
    [Fact]
    public void T09_DisconnectBeforeConfirmation_OpenChoice_RestoresSnapshotAndChoiceWithoutT07Leak()
    {
        const string secretHandA = "SECRET_HAND_A_T09_OPEN";
        const string secretHandB = "SECRET_HAND_B_T09_OPEN";
        string[] secrets = ["SECRET_GLASS_0_KNOWN_BY_B", "SECRET_GLASS_1_CLOSED", "SECRET_GLASS_2_KNOWN_BY_A"];

        string dirA = CreateSubDir("open_a");
        string dirB1 = CreateSubDir("open_b1");
        string dirB2 = CreateSubDir("open_b2");

        using var host = new TwoCopyHostSession("m1", 7, 11, dirA, IPAddress.Loopback, 0, glassSecrets: secrets, clearSpool: true);
        host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
        host.Engine.State.Players[PlayerId.B].Hand.Add(secretHandB);
        var hostLobby = host.EnableLobby("T09OPN");
        host.Start();

        using (var guest1 = new TwoCopyGuestSession(dirB1, clearSpool: true))
        {
            var g1Lobby = guest1.EnableLobby("T09OPN");
            guest1.Connect("127.0.0.1", host.BoundPort);
            Assert.True(WaitUntil(() => g1Lobby.GuestConnected, () => { host.Tick(); guest1.Tick(); }));

            Assert.True(g1Lobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() => hostLobby.MatchStarted && g1Lobby.MatchStarted, () => { host.Tick(); guest1.Tick(); }));

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            Assert.True(WaitUntil(() => guest1.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest1.Tick(); }));

            // Both players use personal Check: B checks slot 0, A checks slot 2.
            Assert.True(guest1.SendCheckGlass(0, "m1", 7));
            Assert.True(WaitUntil(() => guest1.ReceivedGlassChecked.Count == 1, () => { host.Tick(); guest1.Tick(); }));
            Assert.True(host.SubmitLocalPlayerACheck(2).Accepted);
            Assert.True(WaitUntil(() => guest1.ReceivedGlassChecked.Count == 2, () => { host.Tick(); guest1.Tick(); }));

            Assert.Equal(13, host.Engine.State.Seq);
            Assert.Equal(13, guest1.LastSeq);
            Assert.NotEmpty(host.Engine.TurnBoundarySnapshots);
        }

        // Guest 1 disconnected while c7 is still Open -> Host pauses match without resetting.
        Assert.True(WaitUntil(() => host.IsPaused && host.PauseReason == ProtocolConstants.PauseReasonGuestDisconnected, host.Tick));
        Assert.True(host.CanExitFromPause);
        Assert.True(hostLobby.MatchStarted);
        Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice?.State);
        Assert.Equal(0, host.RemoteBridgeCallCount);

        // Guest reconnects with lastSeq=13.
        using var guest2 = new TwoCopyGuestSession(dirB2, clearSpool: true);
        guest2.EnableLobby("T09OPN");
        guest2.ConnectForReconnect("127.0.0.1", host.BoundPort, "m1", lastSeq: 13);

        Assert.True(WaitUntil(() => guest2.LastReconnectAccepted is not null && !host.IsPaused, () => { host.Tick(); guest2.Tick(); }));

        var accepted = guest2.LastReconnectAccepted!;
        Assert.Equal(13, accepted.Seq);
        Assert.NotNull(accepted.OpenChoice);
        Assert.Equal("c7", accepted.OpenChoice!.Choice);
        Assert.Equal("B", accepted.OpenChoice.Actor);

        // T07: Snapshot has B's own hand and B's own checked glass (slot 0), NEVER A's hand, slot 1, or A's checked glass (slot 2).
        string wireJoined = string.Join("\n", guest2.ReceivedWireLines);
        Assert.Contains(secretHandB, wireJoined, StringComparison.Ordinal);
        Assert.Contains(secrets[0], wireJoined, StringComparison.Ordinal);
        Assert.DoesNotContain(secretHandA, wireJoined, StringComparison.Ordinal);
        Assert.DoesNotContain(secrets[1], wireJoined, StringComparison.Ordinal);
        Assert.DoesNotContain(secrets[2], wireJoined, StringComparison.Ordinal);

        // Complete selection once after reconnect -> 1 bridge call, 1 GlassSelected (seq=14).
        WriteSpoolMessage(dirA, "to_sidecar", "000001_ready.json",
            """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c7","slots":[0,1,2],"busy":0,"boardHash":"h_open"}""");
        host.Tick();

        Assert.True(guest2.SendChooseGlass(1));
        Assert.True(WaitUntil(() => host.RemoteBridgeCallCount == 1, () => { host.Tick(); guest2.Tick(); }));

        WriteSpoolMessage(dirA, "to_sidecar", "000002_confirmed.json",
            """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","ended":true}""");
        Assert.True(WaitUntil(() => guest2.ReceivedGlassSelected.Count == 1, () => { host.Tick(); guest2.Tick(); }));

        Assert.Equal(1, host.RemoteBridgeCallCount);
        Assert.Equal(14, host.Engine.State.Seq);
        Assert.Equal(14, guest2.LastSeq);
        Assert.Single(host.Engine.EmittedGlassSelected);
    }

    // -------------------------------------------------------------------------
    // 1B. Disconnect BEFORE confirmation (Reserved choice) -> no blind retry!
    // -------------------------------------------------------------------------
    [Fact]
    public void T09_DisconnectBeforeConfirmation_ReservedChoice_NoDuplicateBridgeCallOrEffect()
    {
        const string secretHandA = "SECRET_HAND_A_T09_RES";
        string[] secrets = ["SECRET_RES_0", "SECRET_RES_1", "SECRET_RES_2"];

        string dirA = CreateSubDir("res_a");
        string dirB1 = CreateSubDir("res_b1");
        string dirB2 = CreateSubDir("res_b2");

        using var host = new TwoCopyHostSession("m1", 7, 11, dirA, IPAddress.Loopback, 0, glassSecrets: secrets, clearSpool: true);
        host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
        var hostLobby = host.EnableLobby("T09RES");
        host.Start();

        using (var guest1 = new TwoCopyGuestSession(dirB1, clearSpool: true))
        {
            var g1Lobby = guest1.EnableLobby("T09RES");
            guest1.Connect("127.0.0.1", host.BoundPort);
            Assert.True(WaitUntil(() => g1Lobby.GuestConnected, () => { host.Tick(); guest1.Tick(); }));
            Assert.True(g1Lobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() => hostLobby.MatchStarted && g1Lobby.MatchStarted, () => { host.Tick(); guest1.Tick(); }));

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            WriteSpoolMessage(dirA, "to_sidecar", "000001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c7","slots":[0,1,2],"busy":0,"boardHash":"h_res"}""");
            Assert.True(WaitUntil(() => guest1.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest1.Tick(); }));

            // B sends ChooseGlass(1) -> Host reserves c7 and dispatches BridgeExecute once.
            Assert.True(guest1.SendChooseGlass(1));
            Assert.True(WaitUntil(() => host.Engine.State.ActiveChoice?.State == ChoiceState.Reserved && host.RemoteBridgeCallCount == 1,
                () => { host.Tick(); guest1.Tick(); }));
        }

        // Guest disconnects BEFORE BridgeConfirmed arrives!
        Assert.True(WaitUntil(() => host.IsPaused && host.PauseReason == ProtocolConstants.PauseReasonGuestDisconnected, host.Tick));
        Assert.Equal(ChoiceState.Reserved, host.Engine.State.ActiveChoice?.State);
        Assert.Equal(1, host.RemoteBridgeCallCount);
        Assert.Equal(11, host.Engine.State.Seq);

        // Guest reconnects with lastSeq=11 while choice is Reserved.
        using var guest2 = new TwoCopyGuestSession(dirB2, clearSpool: true);
        guest2.EnableLobby("T09RES");
        guest2.ConnectForReconnect("127.0.0.1", host.BoundPort, "m1", lastSeq: 11);

        Assert.True(WaitUntil(() => guest2.LastReconnectAccepted is not null && !host.IsPaused, () => { host.Tick(); guest2.Tick(); }));
        Assert.Null(guest2.LastReconnectAccepted!.OpenChoice); // Reserved, NOT Open
        Assert.Equal(11, guest2.LastReconnectAccepted.Seq);
        Assert.Equal(1, host.RemoteBridgeCallCount); // Still 1: no blind retry!

        // Now BridgeConfirmed finally arrives on Host Copy A -> completes ONCE (seq=12).
        WriteSpoolMessage(dirA, "to_sidecar", "000002_confirmed.json",
            """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","ended":true}""");
        Assert.True(WaitUntil(() => guest2.ReceivedGlassSelected.Count == 1, () => { host.Tick(); guest2.Tick(); }));

        Assert.Equal(1, host.RemoteBridgeCallCount);
        Assert.Equal(12, host.Engine.State.Seq);
        Assert.Equal(12, guest2.LastSeq);
        Assert.Single(host.Engine.EmittedGlassSelected);

        // T07 check on reconnected wire traffic.
        string wireJoined = string.Join("\n", guest2.ReceivedWireLines);
        Assert.DoesNotContain(secretHandA, wireJoined, StringComparison.Ordinal);
        foreach (string s in secrets)
            Assert.DoesNotContain(s, wireJoined, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // 2. Disconnect AFTER confirmation (lastSeq < host.Seq) -> catch-up with 0 duplicate bridge calls
    // -------------------------------------------------------------------------
    [Fact]
    public void T09_DisconnectAfterConfirmation_CatchUpToHostSeqWithZeroDuplicateBridgeCallsAndNoT07Leak()
    {
        const string secretHandA = "SECRET_HAND_A_T09_AFTER";
        const string secretHandB = "SECRET_HAND_B_T09_AFTER";
        string[] secrets = ["SECRET_AFTER_0", "SECRET_AFTER_1", "SECRET_AFTER_2"];

        string dirA = CreateSubDir("after_a");
        string dirB1 = CreateSubDir("after_b1");
        string dirB2 = CreateSubDir("after_b2");

        using var host = new TwoCopyHostSession("m1", 7, 11, dirA, IPAddress.Loopback, 0, glassSecrets: secrets, clearSpool: true);
        host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
        host.Engine.State.Players[PlayerId.B].Hand.Add(secretHandB);
        var hostLobby = host.EnableLobby("T09AFT");
        host.Start();

        using (var guest1 = new TwoCopyGuestSession(dirB1, clearSpool: true))
        {
            var g1Lobby = guest1.EnableLobby("T09AFT");
            guest1.Connect("127.0.0.1", host.BoundPort);
            Assert.True(WaitUntil(() => g1Lobby.GuestConnected, () => { host.Tick(); guest1.Tick(); }));
            Assert.True(g1Lobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() => hostLobby.MatchStarted && g1Lobby.MatchStarted, () => { host.Tick(); guest1.Tick(); }));

            // Publish Host board state so BridgeSyncBoard is cached.
            WriteSpoolMessage(dirA, "to_sidecar", "000001_board.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":7,"choice":"c7","boardHash":"hb_after","slots":[{"slot":0,"drinkId":101,"alcohol":2,"multiplier":1.0,"asset":"DA_0"},{"slot":1,"drinkId":102,"alcohol":4,"multiplier":1.0,"asset":"DA_1"},{"slot":2,"drinkId":103,"alcohol":1,"multiplier":1.0,"asset":"DA_2"}]}""");
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            WriteSpoolMessage(dirA, "to_sidecar", "000002_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":7,"choice":"c7","slots":[0,1,2],"busy":0,"boardHash":"hb_after"}""");
            Assert.True(WaitUntil(() => guest1.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest1.Tick(); }));

            Assert.True(guest1.SendChooseGlass(1));
            Assert.True(WaitUntil(() => host.RemoteBridgeCallCount == 1, () => { host.Tick(); guest1.Tick(); }));

            WriteSpoolMessage(dirA, "to_sidecar", "000003_confirmed.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":7,"choice":"c7","slot":1,"glass":"BP_Glass_1","ended":true}""");
            Assert.True(WaitUntil(() => host.Engine.State.Seq == 12, host.Tick));

            // Host A also completes selection (seq=13) before guest disconnects!
            Assert.True(host.SubmitLocalPlayerASelection(0).Accepted);
            Assert.Equal(13, host.Engine.State.Seq);
            host.Engine.ApplyTurnResolved(alcoholA: 2, alcoholMaxA: 16, bustedA: false, alcoholB: 4, alcoholMaxB: 16, bustedB: false, phase: "TurnResolved");
        }

        Assert.True(WaitUntil(() => host.IsPaused, host.Tick));
        int hostBridgeCallsBeforeReconnect = host.RemoteBridgeCallCount;
        Assert.Equal(1, hostBridgeCallsBeforeReconnect);

        // Guest reconnects with stale lastSeq=11 (< host.Seq=13).
        using var guest2 = new TwoCopyGuestSession(dirB2, clearSpool: true);
        guest2.EnableLobby("T09AFT");
        guest2.ConnectForReconnect("127.0.0.1", host.BoundPort, "m1", lastSeq: 11);

        Assert.True(WaitUntil(() =>
            guest2.LastReconnectAccepted is not null &&
            guest2.LastSyncDrinkerStatus is not null &&
            guest2.LastSyncBoard is not null &&
            !host.IsPaused,
            () => { host.Tick(); guest2.Tick(); }));

        // Caught up to seq=13 with 0 duplicate bridge calls on Host and 0 BridgeExecute on Guest!
        Assert.Equal(13, guest2.LastSeq);
        Assert.Equal(hostBridgeCallsBeforeReconnect, host.RemoteBridgeCallCount);
        Assert.Equal(0, guest2.Bridge.CallCount);
        Assert.Equal("ReconnectSync", guest2.LastSyncDrinkerStatus!.Phase);
        Assert.Equal(4, guest2.LastSyncDrinkerStatus.PlayerAlcohol);     // B = Player on Copy B
        Assert.Equal(2, guest2.LastSyncDrinkerStatus.BartenderAlcohol);  // A = Bartender on Copy B

        // Strict T07: no secretHandA or closed glass secrets in snapshot/ReconnectAccepted.
        string snapshotJson = ProtocolJson.Serialize(guest2.LastReconnectAccepted!.Snapshot);
        Assert.Contains(secretHandB, snapshotJson, StringComparison.Ordinal);
        Assert.DoesNotContain(secretHandA, snapshotJson, StringComparison.Ordinal);
        foreach (string s in secrets)
            Assert.DoesNotContain(s, snapshotJson, StringComparison.Ordinal);
    }

    // -------------------------------------------------------------------------
    // 3. Unreconcilable reconnect (lastSeq > host.Seq and wrong match) -> MatchPaused + safe exit
    // -------------------------------------------------------------------------
    [Theory]
    [InlineData("m1", 99)]
    [InlineData("m_other", 11)]
    public void T09_UnreconcilableSeqOrWrongMatch_StaysPausedRejectsCommandsAndAllowsSafeExit(string reqMatch, int reqLastSeq)
    {
        string dirA = CreateSubDir($"mis_a_{reqMatch}_{reqLastSeq}");
        string dirB1 = CreateSubDir($"mis_b1_{reqMatch}_{reqLastSeq}");
        string dirB2 = CreateSubDir($"mis_b2_{reqMatch}_{reqLastSeq}");

        using var host = new TwoCopyHostSession("m1", 7, 11, dirA, IPAddress.Loopback, 0, clearSpool: true);
        var hostLobby = host.EnableLobby("T09MIS");
        host.Start();

        using (var guest1 = new TwoCopyGuestSession(dirB1, clearSpool: true))
        {
            var g1Lobby = guest1.EnableLobby("T09MIS");
            guest1.Connect("127.0.0.1", host.BoundPort);
            Assert.True(WaitUntil(() => g1Lobby.GuestConnected, () => { host.Tick(); guest1.Tick(); }));
            Assert.True(g1Lobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() => hostLobby.MatchStarted && g1Lobby.MatchStarted, () => { host.Tick(); guest1.Tick(); }));

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            Assert.True(WaitUntil(() => guest1.LastChoiceRequestedForB is not null, () => { host.Tick(); guest1.Tick(); }));
        }

        Assert.True(WaitUntil(() => host.IsPaused, host.Tick));

        using var guest2 = new TwoCopyGuestSession(dirB2, clearSpool: true);
        var g2Lobby = guest2.EnableLobby("T09MIS");
        guest2.ConnectForReconnect("127.0.0.1", host.BoundPort, reqMatch, lastSeq: reqLastSeq);

        Assert.True(WaitUntil(() => guest2.LastMatchPaused is not null, () => { host.Tick(); guest2.Tick(); }));

        Assert.True(host.IsPaused);
        Assert.Equal(ProtocolConstants.PauseReasonSeqMismatch, host.PauseReason);
        Assert.True(host.CanExitFromPause);
        Assert.True(guest2.IsPaused);
        Assert.Equal(ProtocolConstants.PauseReasonSeqMismatch, guest2.LastMatchPaused!.Reason);
        Assert.True(guest2.LastMatchPaused.CanExit);
        Assert.Null(guest2.LastReconnectAccepted);

        // Gameplay commands are rejected on both sides while paused.
        Assert.False(guest2.SendChooseGlass(1, new ChoiceKey("m1", 7, "c7")));
        Assert.False(host.SubmitLocalPlayerASelection(0).Accepted);
        Assert.Equal("match_paused", host.Engine.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""").Reason);
        Assert.Equal("match_paused", host.Engine.HandleCheckGlass(
            PlayerId.B,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""").Reason);
        Assert.Equal(0, host.RemoteBridgeCallCount);
        Assert.Equal(11, host.Engine.State.Seq);

        // Safe exit via RoomLeave resets lobby and disconnects cleanly.
        guest2.LeaveFromPause();
        Assert.True(WaitUntil(() => !hostLobby.GuestConnected && !hostLobby.MatchStarted, () => { host.Tick(); guest2.Tick(); }));
        Assert.False(guest2.IsPaused);
    }

    // -------------------------------------------------------------------------
    // 4. End-to-end reconnect across ALL 3 transports: TCP, WebSocket Relay, Steam SDR
    // -------------------------------------------------------------------------
    [Theory]
    [InlineData("tcp")]
    [InlineData("relay")]
    [InlineData("steam")]
    public async Task T09_EndToEnd_AllTransports_DisconnectPauseReconnectAndFinishMatch(string transportKind)
    {
        string dirA = CreateSubDir($"e2e_{transportKind}_a");
        string dirB1 = CreateSubDir($"e2e_{transportKind}_b1");
        string dirB2 = CreateSubDir($"e2e_{transportKind}_b2");
        const string roomCode = "T09E2E";

        await using var relay = transportKind == "relay" ? new PukeyRelayServer(IPAddress.Loopback, 0) : null;
        if (relay is not null)
            await relay.StartAsync();

        using var mockSteam = transportKind == "steam" ? new ReconnectableMockSteamGatewayPair() : null;
        mockSteam?.Start();

        IHostPeerTransport hostTransport = transportKind switch
        {
            "tcp" => new TcpJsonlHostServer(IPAddress.Loopback, 0),
            "relay" => new WebSocketJsonlHostTransport(relay!.BoundWsBaseUrl, roomCode),
            "steam" => new SteamGatewayHostTransport("127.0.0.1", mockSteam!.HostPort, autoCreateLobby: true),
            _ => throw new ArgumentOutOfRangeException(nameof(transportKind)),
        };

        using var host = new TwoCopyHostSession("m1", 1, 0, dirA, hostTransport, clearSpool: true);
        var hostLobby = host.EnableLobby(roomCode);
        host.Start();

        // First guest connects, readies up, plays B's choice (slot 1 -> seq=1), then disconnects!
        int guestLastSeq;
        {
            IGuestPeerTransport g1Transport = transportKind switch
            {
                "tcp" => new TcpJsonlGuestClient(),
                "relay" => new WebSocketJsonlGuestTransport(relay!.BoundWsBaseUrl, roomCode),
                "steam" => new SteamGatewayGuestTransport("127.0.0.1", mockSteam!.GuestPort),
                _ => throw new ArgumentOutOfRangeException(nameof(transportKind)),
            };

            using var guest1 = new TwoCopyGuestSession(dirB1, g1Transport, clearSpool: true);
            var g1Lobby = guest1.EnableLobby(roomCode);
            if (transportKind == "tcp")
                guest1.Connect("127.0.0.1", host.BoundPort);
            else if (transportKind == "relay")
                guest1.ConnectRelay();
            else
            {
                guest1.ConnectSteam();
                Assert.True(mockSteam!.WaitBothConnected());
                mockSteam.SimulateFriendJoined("76561198000000001", "HostA", "76561198000000002", "GuestB");
            }

            Assert.True(WaitUntil(() => hostLobby.GuestConnected && g1Lobby.GuestConnected, () => { host.Tick(); guest1.Tick(); }));
            Assert.True(g1Lobby.Ready(true));
            Assert.True(hostLobby.Ready(true));
            Assert.True(WaitUntil(() => hostLobby.MatchStarted && g1Lobby.MatchStarted, () => { host.Tick(); guest1.Tick(); }));

            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
            WriteSpoolMessage(dirA, "to_sidecar", "000001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":1,"choice":"c1","slots":[0,1,2],"busy":0,"boardHash":"h_e2e"}""");
            Assert.True(WaitUntil(() => guest1.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest1.Tick(); }));

            Assert.True(guest1.SendChooseGlass(1));
            Assert.True(WaitUntil(() => host.RemoteBridgeCallCount == 1, () => { host.Tick(); guest1.Tick(); }));

            WriteSpoolMessage(dirA, "to_sidecar", "000002_confirmed.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":1,"choice":"c1","slot":1,"glass":"BP_Glass_1","ended":true}""");
            Assert.True(WaitUntil(() => guest1.ReceivedGlassSelected.Count == 1, () => { host.Tick(); guest1.Tick(); }));
            guestLastSeq = guest1.LastSeq;
            Assert.Equal(1, guestLastSeq);

            if (transportKind == "steam")
            {
                mockSteam!.SimulateFriendLeft("76561198000000002", "connection_dropped");
            }
        }

        // Host must enter MatchPaused(guest_disconnected) without losing match state.
        Assert.True(WaitUntil(() => host.IsPaused && host.PauseReason == ProtocolConstants.PauseReasonGuestDisconnected, host.Tick));
        Assert.Equal(1, host.Engine.State.Seq);

        // Guest reconnects over the same transport kind with lastSeq=1.
        IGuestPeerTransport g2Transport = transportKind switch
        {
            "tcp" => new TcpJsonlGuestClient(),
            "relay" => new WebSocketJsonlGuestTransport(relay!.BoundWsBaseUrl, roomCode),
            "steam" => new SteamGatewayGuestTransport("127.0.0.1", mockSteam!.GuestPort),
            _ => throw new ArgumentOutOfRangeException(nameof(transportKind)),
        };

        using var guest2 = new TwoCopyGuestSession(dirB2, g2Transport, clearSpool: true);
        guest2.EnableLobby(roomCode);
        if (transportKind == "tcp")
            guest2.ConnectForReconnect("127.0.0.1", host.BoundPort, "m1", guestLastSeq);
        else if (transportKind == "relay")
            guest2.ConnectRelayForReconnect("m1", guestLastSeq);
        else
        {
            guest2.ConnectSteamForReconnect("m1", guestLastSeq);
            Assert.True(mockSteam!.WaitGuestConnected());
            mockSteam.SimulateFriendJoined("76561198000000001", "HostA", "76561198000000002", "GuestB");
        }

        Assert.True(WaitUntil(() => guest2.LastReconnectAccepted is not null && !host.IsPaused, () => { host.Tick(); guest2.Tick(); }));
        Assert.Equal(1, guest2.LastSeq);
        Assert.Equal(1, host.RemoteBridgeCallCount);

        // Continue match to MatchEnded: Host A selects slot 0 -> seq=2, then TurnResolved busts B -> MatchEnded (seq=3).
        Assert.True(host.SubmitLocalPlayerASelection(0).Accepted);
        Assert.True(WaitUntil(() => guest2.LastSeq == 2, () => { host.Tick(); guest2.Tick(); }));

        WriteSpoolMessage(dirA, "to_sidecar", "000003_resolved.json",
            """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":1,"choice":"c2","phase":"BustBartender","playerAlcohol":6,"playerAlcoholMax":16,"bartenderAlcohol":18,"bartenderAlcoholMax":16,"playerBusted":false,"bartenderBusted":true}""");
        Assert.True(WaitUntil(() => host.MatchEnded is not null && guest2.ReceivedMatchEnded is not null, () => { host.Tick(); guest2.Tick(); }));

        var agreement = MatchOutcomeFormatter.VerifyAgreement(host, guest2);
        Assert.True(agreement.IsAgreed, agreement.Summary);
        Assert.Equal(ProtocolConstants.OutcomeWinnerA, host.MatchEnded!.Outcome);
        Assert.Equal(3, host.Engine.State.Seq);
        Assert.Equal(3, guest2.LastSeq);
    }

    // -------------------------------------------------------------------------
    // 5. FileSpoolBridgeAdapter latest.seq pointer for restarted Lua bridge
    // -------------------------------------------------------------------------
    [Fact]
    public void SpoolAdapter_WritesLatestSeqPointerAndClearsOnClearSpool()
    {
        string dir = CreateSubDir("spool_seq");
        var adapter = new FileSpoolBridgeAdapter(dir);
        adapter.ClearSpool();

        string latestPath = Path.Combine(adapter.ToBridgeDirectory, "latest.seq");
        Assert.False(File.Exists(latestPath));

        for (int i = 1; i <= 5; i++)
        {
            adapter.SendEnable("host");
        }

        Assert.True(File.Exists(latestPath));
        string latestRaw = File.ReadAllText(latestPath, Utf8NoBom).Trim();
        Assert.StartsWith("5:", latestRaw, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(adapter.ToBridgeDirectory, "000005.json")));

        adapter.ClearSpool();
        Assert.False(File.Exists(latestPath));
        Assert.Empty(Directory.GetFiles(adapter.ToBridgeDirectory, "*.json"));
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------
    private string CreateSubDir(string name)
    {
        string path = Path.Combine(_root, name);
        Directory.CreateDirectory(path);
        return path;
    }

    private static bool WaitUntil(Func<bool> predicate, Action? tick = null, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            tick?.Invoke();
            if (predicate())
                return true;
            Thread.Sleep(15);
        }
        tick?.Invoke();
        return predicate();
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

    /// <summary>
    /// Mock Steam loopback gateway pair that allows Guest to disconnect and reconnect cleanly.
    /// </summary>
    private sealed class ReconnectableMockSteamGatewayPair : IDisposable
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

        public bool WaitBothConnected(int timeoutMs = 3000) => _hostAccepted.Wait(timeoutMs) && _guestAccepted.Wait(timeoutMs);
        public bool WaitGuestConnected(int timeoutMs = 3000) => _guestAccepted.Wait(timeoutMs);

        public void Start()
        {
            _hostListener.Start();
            _guestListener.Start();
            _hostAcceptTask = Task.Run(() => AcceptLoopAsync(_hostListener, isHost: true, _cts.Token));
            _guestAcceptTask = Task.Run(() => AcceptLoopAsync(_guestListener, isHost: false, _cts.Token));
        }

        public void SimulateFriendJoined(string hostId, string hostName, string guestId, string guestName)
        {
            _friendJoined = true;
            const string lobbyId = "109775241000000099";
            WriteLine(true, $$"""{"v":0,"type":"SteamPeerJoined","lobbyId":"{{lobbyId}}","peerSteamId":"{{guestId}}","peerName":"{{guestName}}","isHost":true}""");
            WriteLine(false, $$"""{"v":0,"type":"SteamLobbyJoined","lobbyId":"{{lobbyId}}","hostSteamId":"{{hostId}}","hostName":"{{hostName}}"}""");
        }

        public void SimulateFriendLeft(string peerId, string reason)
        {
            _friendJoined = false;
            _guestAccepted.Reset();
            const string lobbyId = "109775241000000099";
            WriteLine(true, $$"""{"v":0,"type":"SteamPeerLeft","lobbyId":"{{lobbyId}}","peerSteamId":"{{peerId}}","reason":"{{reason}}"}""");
            WriteLine(false, $$"""{"v":0,"type":"SteamPeerLeft","lobbyId":"{{lobbyId}}","peerSteamId":"76561198000000001","reason":"{{reason}}"}""");
        }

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
            while (!ct.IsCancellationRequested)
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
                            _hostClient?.Dispose();
                            _hostClient = client;
                            _hostWriter = writer;
                        }
                        _hostAccepted.Set();
                    }
                    else
                    {
                        lock (_guestWriteLock)
                        {
                            _guestClient?.Dispose();
                            _guestClient = client;
                            _guestWriter = writer;
                        }
                        _guestAccepted.Set();
                    }

                    _ = Task.Run(() => ReadClientLoopAsync(client, stream, isHost, ct), ct);
                }
                catch
                {
                    break;
                }
            }
        }

        private async Task ReadClientLoopAsync(TcpClient client, NetworkStream stream, bool isHost, CancellationToken ct)
        {
            try
            {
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
                        WriteLine(isHost, """{"v":0,"type":"SteamLobbyCreated","lobbyId":"109775241000000099","overlayOpened":true}""");
                        continue;
                    }
                    if (type == SteamGatewayProtocol.CmdStatus)
                    {
                        string peerConn = _friendJoined ? "true" : "false";
                        string lobby = _friendJoined ? "109775241000000099" : "0";
                        string peerId = _friendJoined ? (isHost ? "76561198000000002" : "76561198000000001") : "0";
                        string peerName = _friendJoined ? (isHost ? "GuestB" : "HostA") : "";
                        WriteLine(isHost, $$"""{"v":0,"type":"SteamStatus","steamReady":true,"overlayEnabled":true,"appId":4150720,"localSteamId":"76561198000000001","localName":"HostA","lobbyId":"{{lobby}}","isHost":{{(isHost ? "true" : "false")}},"peerSteamId":"{{peerId}}","peerName":"{{peerName}}","peerConnected":{{peerConn}}}""");
                        continue;
                    }
                    if (type is SteamGatewayProtocol.CmdInviteAgain or SteamGatewayProtocol.CmdLeaveLobby)
                        continue;

                    WriteLine(isHost: !isHost, trimmed);
                }
            }
            catch
            {
                // Disconnect or shutdown.
            }
            finally
            {
                try { client.Dispose(); } catch { }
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
}
