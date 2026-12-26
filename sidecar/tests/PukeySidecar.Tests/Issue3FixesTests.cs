using System.Net;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class Issue3FixesTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pukey_i3_{prefix}_{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void WriteBridgeInbound(string ipcDir, string fileName, string json)
    {
        string dir = Path.Combine(ipcDir, "to_sidecar");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, fileName), json);
    }

    private static List<JsonDocument> ReadBridgeOutbound(string ipcDir)
    {
        string dir = Path.Combine(ipcDir, "to_bridge");
        if (!Directory.Exists(dir)) return new();
        var docs = new List<JsonDocument>();
        foreach (string file in Directory.GetFiles(dir, "*.json").OrderBy(f => f, StringComparer.Ordinal))
        {
            docs.Add(JsonDocument.Parse(File.ReadAllText(file)));
            File.Delete(file);
        }
        return docs;
    }

    private static void PumpUntil(Func<bool> condition, Action pump, int timeoutMs = 4000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < deadline)
        {
            pump();
            if (condition()) return;
            Thread.Sleep(15);
        }
    }

    [Fact]
    public void InteractiveReconnect_OnExistingGuestSession_ReopensTcpSocketAndResumesMatch()
    {
        string dirA = CreateTempDir("recA");
        string dirB = CreateTempDir("recB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 1, initialSeq: 0,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true);
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);

            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            WriteBridgeInbound(dirA, "000_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":1,"choice":"c1","slots":[0,1,2],"busy":-1,"boardHash":"h1"}""");
            host.Tick();

            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest.Tick(); });
            Assert.True(guest.SendChooseGlass(1));

            PumpUntil(() => ReadBridgeOutbound(dirA).Count > 0, () => { host.Tick(); guest.Tick(); });
            WriteBridgeInbound(dirA, "001_conf.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":1,"choice":"c1","slot":1,"glass":"BP_Glass_C_1","ended":true}""");

            PumpUntil(() => guest.LastSeq == 1 && host.Engine.State.Seq == 1, () => { host.Tick(); guest.Tick(); });

            // Force TCP drop while keeping the same TwoCopyGuestSession instance alive (interactive CLI scenario).
            ((TcpJsonlHostServer)host.Server).DropGuest();
            PumpUntil(() => host.IsPaused && guest.IsPaused && !guest.Client.IsConnected,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(host.IsPaused);
            Assert.True(guest.IsPaused);
            Assert.False(guest.Client.IsConnected);

            // Reconnect on the SAME guest session (recreates TcpClient inside TcpJsonlGuestClient.Connect).
            guest.ConnectForReconnect("127.0.0.1", host.BoundPort, guest.LastMatchId!, guest.LastSeq);

            PumpUntil(() => !host.IsPaused && !guest.IsPaused && guest.LastReconnectAccepted is not null,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(guest.Client.IsConnected);
            Assert.False(host.IsPaused);
            Assert.False(guest.IsPaused);
            Assert.Equal("m1", guest.LastReconnectAccepted!.Match);
            Assert.Equal(1, guest.LastReconnectAccepted.Seq);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void TwoHands_GuestAndHost_KeyCollision_DoesNotDuplicateBridgeExecuteKey()
    {
        string dirA = CreateTempDir("thA");
        string dirB = CreateTempDir("thB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 3, initialSeq: 6,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true)
            {
                AllowDirectExtraTwoHandsExecute = true,
            };
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = true,
                AllowDirectExtraTwoHandsExecute = true,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // Local BridgeReady on Host Copy A has choice="c8", while network ChoiceRequested for B has choice="c7".
            WriteBridgeInbound(dirA, "001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":3,"choice":"c8","slots":[0,1,2],"busy":-1,"boardHash":"h3"}""");
            host.Tick();

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest.Tick(); });

            // Guest activates Two Hands and picks slot 2 for c7.
            Assert.True(guest.SendUseTwoHands("m1", 3));
            PumpUntil(() => host.Engine.State.Players[PlayerId.B].IsTwoHandsActive, () => { host.Tick(); guest.Tick(); });

            Assert.True(guest.SendChooseGlass(2));

            List<JsonDocument> firstExec = new();
            PumpUntil(() =>
            {
                firstExec = ReadBridgeOutbound(dirA);
                return firstExec.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });

            string firstBridgeChoice = firstExec[0].RootElement.GetProperty("choice").GetString()!;
            Assert.Equal("c8", firstBridgeChoice);
            Assert.Equal(2, firstExec[0].RootElement.GetProperty("slot").GetInt32());

            // Confirm first glass with bridge key c8 -> Host opens second choice c8 for B.
            WriteBridgeInbound(dirA, "002_conf.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":3,"choice":"c8","slot":2,"glass":"BP_Glass_C_2","ended":true}""");

            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c8", () => { host.Tick(); guest.Tick(); });

            // Guest picks second glass (slot 1) for network choice c8.
            Assert.True(guest.SendChooseGlass(1));

            List<JsonDocument> secondExec = new();
            PumpUntil(() =>
            {
                secondExec = ReadBridgeOutbound(dirA);
                return secondExec.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });

            string secondBridgeChoice = secondExec[0].RootElement.GetProperty("choice").GetString()!;
            Assert.NotEqual(firstBridgeChoice, secondBridgeChoice);
            Assert.StartsWith("c8_extra", secondBridgeChoice);
            Assert.Equal(1, secondExec[0].RootElement.GetProperty("slot").GetInt32());

            // Bridge confirms using unique choice key -> Host resolves back to network choice c8!
            WriteBridgeInbound(dirA, "003_conf.json",
                $$"""{"v":0,"type":"BridgeConfirmed","match":"m1","turn":3,"choice":"{{secondBridgeChoice}}","slot":1,"glass":"BP_Glass_C_1","ended":true}""");

            PumpUntil(() => host.Engine.EmittedGlassSelected.Count == 2 && guest.ReceivedGlassSelected.Count == 2,
                () => { host.Tick(); guest.Tick(); });

            Assert.Equal(2, host.Engine.EmittedGlassSelected[0].Slot);
            Assert.Equal(1, host.Engine.EmittedGlassSelected[1].Slot);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void RematchAfterMatchEnded_SuppressesStaleSlotLocks_AndStartsCleanNewMatch()
    {
        string dirA = CreateTempDir("remA");
        string dirB = CreateTempDir("remB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 3, initialSeq: 10,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true)
            {
                EnableSlotLockBroadcast = true,
            };
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // End match m1 with WinnerA (BustB).
            WriteBridgeInbound(dirA, "001_end.json",
                """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":3,"choice":"c5","phase":"TurnResolved","playerAlcohol":10,"playerAlcoholMax":18,"bartenderAlcohol":20,"bartenderAlcoholMax":18,"playerBusted":false,"bartenderBusted":true}""");

            PumpUntil(() => host.MatchEnded is not null && guest.ReceivedMatchEnded is not null,
                () => { host.Tick(); guest.Tick(); });

            Assert.True(host.Engine.State.IsMatchEnded);
            int wireCountBeforeStaleSelect = host.SentToGuestWireLines.Count;

            // Player A selects a glass while match is still ended -> must NOT send BridgeLockSlot!
            WriteBridgeInbound(dirA, "002_stale_select.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":3,"choice":"c5","slot":1,"glass":"BP_Glass_C_1","boardHash":"h3"}""");
            host.Tick();
            guest.Tick();

            Assert.Equal(wireCountBeforeStaleSelect, host.SentToGuestWireLines.Count);

            // New table starts on Host Copy A (BridgeBoardState turn=0) -> auto-starts rematch m2!
            WriteBridgeInbound(dirA, "003_new_board.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":0,"choice":"c1","boardHash":"new_table_0","slots":[{"slot":0,"drinkId":101,"alcohol":5,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":102,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":103,"alcohol":5,"multiplier":1.0,"asset":"C"}]}""");

            PumpUntil(() =>
                host.Engine.State.MatchId == "m2" &&
                !host.Engine.State.IsMatchEnded &&
                guest.LastMatchId == "m2" &&
                guest.ReceivedMatchEnded is null &&
                guest.LastChoiceRequestedForB?.Match == "m2",
                () => { host.Tick(); guest.Tick(); });

            Assert.Equal("m2", host.Engine.State.MatchId);
            Assert.Equal(0, host.Engine.State.Turn);
            Assert.Equal(0, host.Engine.State.Seq);
            Assert.Null(guest.ReceivedMatchEnded);

            // Late command from old match m1 must be rejected without changing m2 seq!
            var lateRes = host.Engine.HandleChooseGlass(PlayerId.B,
                """{"v":0,"type":"ChooseGlass","match":"m1","turn":3,"choice":"c1","slot":0}""");
            Assert.False(lateRes.Accepted);
            Assert.Equal(0, host.Engine.State.Seq);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void IAM86_CoolingMidTurnStatusChange_SyncsBidirectionallyBeforeDrink_WithoutT07Leak()
    {
        string dirA = CreateTempDir("coolA");
        string dirB = CreateTempDir("coolB");
        try
        {
            const string secretHandA = "SECRET_HAND_A_COOLING_901";
            const string secretHandB = "SECRET_HAND_B_COOLING_902";

            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 6, initialSeq: 25,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true);
            host.Engine.State.Players[PlayerId.A].Hand.Add(secretHandA);
            host.Engine.State.Players[PlayerId.B].Hand.Add(secretHandB);
            host.Engine.State.Players[PlayerId.A].AlcoholCurrent = 14;
            host.Engine.State.Players[PlayerId.A].AlcoholMax = 18;
            host.Engine.State.Players[PlayerId.B].AlcoholCurrent = 14;
            host.Engine.State.Players[PlayerId.B].AlcoholMax = 18;

            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // Episode 02: Host A plays Cooling lv2 (14/18 -> 6/16) BEFORE Drink.
            WriteBridgeInbound(dirA, "001_cool_alc.json",
                """{"v":0,"type":"BridgePlayerStatusChanged","match":"m1","turn":6,"choice":"c1","alcoholCurrent":6,"alcoholMax":18,"alcoholDelta":-8,"alcoholMaxDelta":0}""");
            WriteBridgeInbound(dirA, "002_cool_max.json",
                """{"v":0,"type":"BridgePlayerStatusChanged","match":"m1","turn":6,"choice":"c1","alcoholCurrent":6,"alcoholMax":16,"alcoholDelta":0,"alcoholMaxDelta":-2}""");

            List<JsonDocument> guestOutbound = new();
            PumpUntil(() =>
            {
                guestOutbound.AddRange(ReadBridgeOutbound(dirB));
                return guestOutbound.Count >= 2;
            }, () => { host.Tick(); guest.Tick(); });

            var lastGuestSync = guestOutbound[^1].RootElement;
            Assert.Equal("BridgeSyncDrinkerStatus", lastGuestSync.GetProperty("type").GetString());
            Assert.Equal("OpponentStatusUpdated", lastGuestSync.GetProperty("phase").GetString());
            Assert.Equal(6, lastGuestSync.GetProperty("bartenderAlcohol").GetInt32());
            Assert.Equal(16, lastGuestSync.GetProperty("bartenderAlcoholMax").GetInt32());
            Assert.Equal(14, lastGuestSync.GetProperty("playerAlcohol").GetInt32());
            Assert.Equal(18, lastGuestSync.GetProperty("playerAlcoholMax").GetInt32());
            Assert.Equal(6, host.Engine.State.Players[PlayerId.A].AlcoholCurrent);
            Assert.Equal(16, host.Engine.State.Players[PlayerId.A].AlcoholMax);
            Assert.Equal(25, host.Engine.State.Seq);

            // Episode 10: Guest B plays Cooling (14/18 -> 6/16 -> let's use 3/15) BEFORE Drink.
            WriteBridgeInbound(dirB, "001_guest_cool.json",
                """{"v":0,"type":"BridgePlayerStatusChanged","match":"m1","turn":6,"choice":"c1","alcoholCurrent":3,"alcoholMax":15,"alcoholDelta":-11,"alcoholMaxDelta":-3}""");

            List<JsonDocument> hostOutbound = new();
            PumpUntil(() =>
            {
                hostOutbound.AddRange(ReadBridgeOutbound(dirA));
                return hostOutbound.Count >= 1;
            }, () => { host.Tick(); guest.Tick(); });

            var hostSync = hostOutbound[^1].RootElement;
            Assert.Equal("BridgeSyncDrinkerStatus", hostSync.GetProperty("type").GetString());
            Assert.Equal("OpponentStatusUpdated", hostSync.GetProperty("phase").GetString());
            Assert.Equal(3, hostSync.GetProperty("bartenderAlcohol").GetInt32());
            Assert.Equal(15, hostSync.GetProperty("bartenderAlcoholMax").GetInt32());
            Assert.Equal(6, hostSync.GetProperty("playerAlcohol").GetInt32());
            Assert.Equal(16, hostSync.GetProperty("playerAlcoholMax").GetInt32());
            Assert.Equal(3, host.Engine.State.Players[PlayerId.B].AlcoholCurrent);
            Assert.Equal(15, host.Engine.State.Players[PlayerId.B].AlcoholMax);

            // T07 check: zero secret hand leaks across wire lines.
            Assert.DoesNotContain(host.SentToGuestWireLines, l => l.Contains(secretHandA, StringComparison.Ordinal));
            Assert.DoesNotContain(guest.ReceivedWireLines, l => l.Contains(secretHandA, StringComparison.Ordinal));
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void IAM89_MultiplyAlcohol_GuestAndHostSkillMutation_SyncsBoardWithoutWipingChoiceOrKnowledge()
    {
        string dirA = CreateTempDir("mulA");
        string dirB = CreateTempDir("mulB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 5, initialSeq: 20,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true);
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            // Initial board state on turn 5: [5x1, 5x1, 1x1].
            WriteBridgeInbound(dirA, "001_board.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":5,"choice":"c1","boardHash":"h5_init","reason":"shuffle","slots":[{"slot":0,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"C"}]}""");
            PumpUntil(() => guest.LastSyncBoard?.BoardHash == "h5_init", () => { host.Tick(); guest.Tick(); });
            ReadBridgeOutbound(dirB); // Drain initial BridgeSyncBoard.

            // Open choice c10 for B, and Host A checks slot 0 (personal knowledge must survive skill_mutation).
            host.OpenInitialChoice("c10", PlayerId.B, [0, 1, 2]);
            host.Engine.State.Players[PlayerId.A].PersonalCheckCharges = 2;
            var chk0 = host.SubmitLocalPlayerACheck(0);
            Assert.True(chk0.Accepted);
            Assert.Equal("drink:20:alc:5:x1", host.Engine.State.Players[PlayerId.A].PersonalKnownGlasses[0]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c10", () => { host.Tick(); guest.Tick(); });

            // Episode 09: Guest B plays MultiplyAlcohol on slot 1 (5x1 -> 5x2) and emits skill_mutation BridgeBoardState.
            WriteBridgeInbound(dirB, "001_guest_mul.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":5,"choice":"c10","boardHash":"h5_mul2","reason":"skill_mutation","slots":[{"slot":0,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":2.0,"asset":"B"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"C"}]}""");

            List<JsonDocument> hostBridgeCmds = new();
            PumpUntil(() =>
            {
                hostBridgeCmds.AddRange(ReadBridgeOutbound(dirA));
                return hostBridgeCmds.Count >= 1;
            }, () => { host.Tick(); guest.Tick(); });

            var syncOnHost = hostBridgeCmds[^1].RootElement;
            Assert.Equal("BridgeSyncBoard", syncOnHost.GetProperty("type").GetString());
            Assert.Equal("h5_mul2", syncOnHost.GetProperty("boardHash").GetString());
            Assert.Equal(2.0, syncOnHost.GetProperty("slots")[1].GetProperty("multiplier").GetDouble(), precision: 3);

            // Active choice c10 and Host's PersonalKnownGlasses MUST NOT be wiped (not a Shuffle!).
            Assert.Equal("c10", host.Engine.State.ActiveChoice?.Key.Choice);
            Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice?.State);
            Assert.Equal("drink:20:alc:5:x1", host.Engine.State.Players[PlayerId.A].PersonalKnownGlasses[0]);

            // Host checks slot 1 now -> sees updated multiplier x2!
            var chk1 = host.SubmitLocalPlayerACheck(1);
            Assert.True(chk1.Accepted);
            Assert.Equal("drink:20:alc:5:x2", host.Engine.State.Players[PlayerId.A].PersonalKnownGlasses[1]);

            // Host plays skill_mutation on slot 0 (5x1 -> 5x2) -> syncs to Guest WITHOUT closing c10 or wiping knowledge!
            WriteBridgeInbound(dirA, "002_host_mul.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":5,"choice":"c10","boardHash":"h5_mul3","reason":"skill_mutation","slots":[{"slot":0,"drinkId":20,"alcohol":5,"multiplier":2.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":2.0,"asset":"B"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"C"}]}""");

            List<JsonDocument> guestBridgeCmds = new();
            PumpUntil(() =>
            {
                guestBridgeCmds.AddRange(ReadBridgeOutbound(dirB));
                return guestBridgeCmds.Count >= 1;
            }, () => { host.Tick(); guest.Tick(); });

            var syncOnGuest = guestBridgeCmds[^1].RootElement;
            Assert.Equal("BridgeSyncBoard", syncOnGuest.GetProperty("type").GetString());
            Assert.Equal(2.0, syncOnGuest.GetProperty("slots")[0].GetProperty("multiplier").GetDouble(), precision: 3);
            Assert.Equal("c10", host.Engine.State.ActiveChoice?.Key.Choice);
            // Host's already-known slot 0 knowledge refreshes to x2!
            Assert.Equal("drink:20:alc:5:x2", host.Engine.State.Players[PlayerId.A].PersonalKnownGlasses[0]);
            // Guest B still has NO personal knowledge of slot 0 (T07 preserved).
            Assert.Empty(host.Engine.State.Players[PlayerId.B].PersonalKnownGlasses);

            // Guest CANNOT forge non-skill_mutation BridgeBoardState (e.g. reason="shuffle" or null) to hijack Host's board.
            WriteBridgeInbound(dirB, "002_guest_forge.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":5,"choice":"c10","boardHash":"h5_forged","reason":"shuffle","slots":[{"slot":0,"drinkId":99,"alcohol":99,"multiplier":9.0,"asset":"X"},{"slot":1,"drinkId":99,"alcohol":99,"multiplier":9.0,"asset":"Y"},{"slot":2,"drinkId":99,"alcohol":99,"multiplier":9.0,"asset":"Z"}]}""");
            host.Tick();
            guest.Tick();
            host.Tick();
            Assert.Equal("h5_mul3", host.LastHostBoardState?.BoardHash);
            Assert.Empty(ReadBridgeOutbound(dirA));
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void TwoHands_HostTakesTwoSlotsFirst_GuestAlsoUsesTwoHandsOnLastSlot_FlushesHostAndAvoidsDeadlock()
    {
        // Reproduces exact Turn 2 live log deadlock:
        // 1) Host A activates TwoHands and selects slot=0 and slot=1 (queued on Host, locked on Guest B).
        // 2) Guest B activates TwoHands and selects the only remaining slot=2.
        // 3) HostEngine MUST NOT open an impossible 2nd choice for B on [0,1]; it must flush Host A's [0,1]
        //    and Guest B must dispatch slot=0 first, then slot=1 ONLY after BridgeConfirmed(ended=true).
        string dirA = CreateTempDir("thBothA");
        string dirB = CreateTempDir("thBothB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 2, initialSeq: 5,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true)
            {
                EnableSlotLockBroadcast = true,
                AllowDirectExtraTwoHandsExecute = true,
            };
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = true,
                AllowDirectExtraTwoHandsExecute = true,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });

            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c7", () => { host.Tick(); guest.Tick(); });

            // Host A activates TwoHands and picks slot 0 and slot 1 BEFORE Guest B picks!
            WriteBridgeInbound(dirA, "001_th_a.json",
                """{"v":0,"type":"BridgePlayerUsedTwoHands","match":"m1","turn":2,"choice":"c7"}""");
            WriteBridgeInbound(dirA, "002_sel_a0.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":2,"choice":"c7","slot":0,"glass":"G0","boardHash":"h2"}""");
            WriteBridgeInbound(dirA, "003_sel_a1.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":2,"choice":"c7","slot":1,"glass":"G1","boardHash":"h2"}""");
            WriteBridgeInbound(dirA, "004_ready_a.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":2,"choice":"a_fam_1","slots":[2],"busy":0,"boardHash":"h2"}""");

            PumpUntil(() => host.Engine.State.Players[PlayerId.A].IsTwoHandsActive, () => { host.Tick(); guest.Tick(); });
            // Drain the 2 BridgeLockSlot commands forwarded to Guest B.
            PumpUntil(() => ReadBridgeOutbound(dirB).Count >= 2, () => { host.Tick(); guest.Tick(); });

            // Guest B ALSO activates TwoHands, then picks the ONLY free glass (slot 2)!
            Assert.True(guest.SendUseTwoHands("m1", 2));
            PumpUntil(() => host.Engine.State.Players[PlayerId.B].IsTwoHandsActive, () => { host.Tick(); guest.Tick(); });
            Assert.True(guest.SendChooseGlass(2));

            // Host Copy A receives BridgeExecute(slot=2) and confirms it.
            List<JsonDocument> hostExec = new();
            PumpUntil(() =>
            {
                hostExec = ReadBridgeOutbound(dirA)
                    .Where(d => d.RootElement.GetProperty("type").GetString() == "BridgeExecute")
                    .ToList();
                return hostExec.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });
            Assert.Equal(2, hostExec[0].RootElement.GetProperty("slot").GetInt32());

            WriteBridgeInbound(dirA, "005_conf_b2.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":2,"choice":"a_fam_1","slot":2,"glass":"G2","ended":true}""");

            // Host MUST clear B's impossible 2nd pick, flush Host A's [0,1], and send all 3 GlassSelected events to Guest B!
            PumpUntil(() =>
                host.Engine.State.Phase == "BothSelected" &&
                host.Engine.EmittedGlassSelected.Count == 3 &&
                guest.ReceivedGlassSelected.Count == 3,
                () => { host.Tick(); guest.Tick(); });

            Assert.Equal(PlayerId.B, host.Engine.State.Board[2].SelectedBy);
            Assert.Equal(PlayerId.A, host.Engine.State.Board[0].SelectedBy);
            Assert.Equal(PlayerId.A, host.Engine.State.Board[1].SelectedBy);
            Assert.False(host.Engine.State.Players[PlayerId.B].IsTwoHandsActive);
            Assert.False(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);

            // Guest Copy B becomes ready -> MUST dispatch ONLY slot=0 first (waiting for confirm before slot=1!).
            WriteBridgeInbound(dirB, "001_ready_b.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":2,"choice":"b_fam_1","slots":[0,1],"busy":2,"boardHash":"h2"}""");

            List<JsonDocument> guestExec1 = new();
            PumpUntil(() =>
            {
                guestExec1 = ReadBridgeOutbound(dirB)
                    .Where(d => d.RootElement.GetProperty("type").GetString() == "BridgeExecute")
                    .ToList();
                return guestExec1.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });
            Assert.Single(guestExec1);
            Assert.Equal(0, guestExec1[0].RootElement.GetProperty("slot").GetInt32());

            // Confirm slot=0 on Copy B -> Guest sidecar immediately dispatches slot=1 as direct TwoHands extra execute!
            WriteBridgeInbound(dirB, "002_conf_a0.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":2,"choice":"b_fam_1","slot":0,"glass":"G0","ended":true}""");

            List<JsonDocument> guestExec2 = new();
            PumpUntil(() =>
            {
                guestExec2 = ReadBridgeOutbound(dirB)
                    .Where(d => d.RootElement.GetProperty("type").GetString() == "BridgeExecute")
                    .ToList();
                return guestExec2.Count > 0;
            }, () => { host.Tick(); guest.Tick(); });
            Assert.Single(guestExec2);
            Assert.Equal(1, guestExec2[0].RootElement.GetProperty("slot").GetInt32());
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void DeckPreview_BridgeBoardState_SyncsBottlesEarlyWithoutTriggeringMidTurnShuffle()
    {
        string dirA = CreateTempDir("deckA");
        string dirB = CreateTempDir("deckB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 1, initialSeq: 3,
                ipcDir: dirA, bindAddress: IPAddress.Loopback, port: 0, clearSpool: true);
            using var guest = new TwoCopyGuestSession(dirB, clearSpool: true)
            {
                RequireBridgeReadyForRemoteExecute = false,
            };

            host.Start();
            guest.Connect("127.0.0.1", host.BoundPort);
            PumpUntil(() => host.Server.IsGuestConnected, () => { host.Tick(); guest.Tick(); });
            host.OpenInitialChoice("c4", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c4", () => { host.Tick(); guest.Tick(); });

            int bvBefore = host.Engine.State.BoardVersion;

            // Host emits reason="deck" during PlayDrinkToBoard -> forwarded to Guest WITHOUT bumping BoardVersion!
            WriteBridgeInbound(dirA, "001_deck.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":1,"choice":"c4","boardHash":"deck_155","reason":"deck","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"C"}]}""");

            PumpUntil(() => guest.LastSyncBoard?.BoardHash == "deck_155", () => { host.Tick(); guest.Tick(); });
            Assert.Equal(bvBefore, host.Engine.State.BoardVersion);
            Assert.Equal("c4", host.Engine.State.ActiveChoice?.Key.Choice);

            // Followed by reason="placed" on the same turn -> still NOT a mid-turn Shuffle!
            WriteBridgeInbound(dirA, "002_placed.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":1,"choice":"c4","boardHash":"placed_155","reason":"placed","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"C"}]}""");

            PumpUntil(() => guest.LastSyncBoard?.BoardHash == "placed_155", () => { host.Tick(); guest.Tick(); });
            Assert.Equal(bvBefore, host.Engine.State.BoardVersion);
            Assert.Equal("c4", host.Engine.State.ActiveChoice?.Key.Choice);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }
}
