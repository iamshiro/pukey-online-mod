using System.Net;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class Wave1AuditFixesTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"pukey_w1_{prefix}_{Guid.NewGuid():N}");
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
    public void C5_FileSpool_WritesSessionNonce_DetectsMaxFromLatestSeq_AndIsThreadSafe()
    {
        string dir = CreateTempDir("c5");
        try
        {
            var adapter1 = new FileSpoolBridgeAdapter(dir);
            adapter1.ClearSpool();

            // Parallel writes must not throw sharing violations on latest.seq.
            Parallel.For(0, 10, i =>
            {
                adapter1.SendLockSlot(new BridgeLockSlotCommand(0, BridgeProtocolConstants.TypeBridgeLockSlot, "m1", 1, i % 3));
            });

            string latestPath = Path.Combine(dir, "to_bridge", "latest.seq");
            Assert.True(File.Exists(latestPath));
            string raw1 = File.ReadAllText(latestPath).Trim();
            string[] parts1 = raw1.Split(':');
            Assert.Equal(2, parts1.Length);
            Assert.Equal("10", parts1[0]);
            Assert.False(string.IsNullOrWhiteSpace(parts1[1]));

            // Simulate Lua consuming all *.json files while latest.seq remains.
            foreach (var f in Directory.GetFiles(Path.Combine(dir, "to_bridge"), "*.json"))
                File.Delete(f);

            // A new adapter without ClearSpool must resume at seq 11 (reading latest.seq).
            var adapter2 = new FileSpoolBridgeAdapter(dir);
            adapter2.SendEnable("host");
            Assert.True(File.Exists(Path.Combine(dir, "to_bridge", "000011.json")));

            // ClearSpool must rotate the session nonce so Lua detects restart even for N=1.
            adapter2.ClearSpool();
            adapter2.SendEnable("host");
            string raw2 = File.ReadAllText(latestPath).Trim();
            string[] parts2 = raw2.Split(':');
            Assert.Equal(2, parts2.Length);
            Assert.Equal("1", parts2[0]);
            Assert.NotEqual(parts1[1], parts2[1]);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void C7_PlacedToShuffleInitial_DoesNotCloseOpenChoice_AndMatchEndedDoesNotThrow()
    {
        string dirA = CreateTempDir("c7_psA");
        string dirB = CreateTempDir("c7_psB");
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

            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest.Tick(); });
            int boardVerBefore = host.Engine.State.BoardVersion;

            // Host Copy A emits placed, then initial shuffle on turn 1 before anyone picked or checked.
            WriteBridgeInbound(dirA, "001_placed.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":1,"choice":"c1","boardHash":"hash_placed","reason":"placed","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":30,"alcohol":9,"multiplier":1.0,"asset":"C"}]}""");
            WriteBridgeInbound(dirA, "002_shuffle.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":1,"choice":"c1","boardHash":"hash_shuffled","reason":"shuffle","slots":[{"slot":0,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":1,"drinkId":30,"alcohol":9,"multiplier":1.0,"asset":"C"},{"slot":2,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"A"}]}""");
            host.Tick();
            guest.Tick();

            // Choice c1 must remain open and BoardVersion unchanged (no false mid-turn shuffle!).
            Assert.Equal("c1", host.Engine.State.ActiveChoice?.Key.Choice);
            Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice?.State);
            Assert.Equal(boardVerBefore, host.Engine.State.BoardVersion);

            // End match and send a board state with changed hash -> must NOT throw InvalidOperationException.
            host.AutoStartRematchOnTurnZero = false;
            WriteBridgeInbound(dirA, "003_end.json",
                """{"v":0,"type":"BridgeTurnResolved","match":"m1","turn":1,"choice":"c1","phase":"TurnResolved","playerAlcohol":20,"playerAlcoholMax":18,"bartenderAlcohol":5,"bartenderAlcoholMax":18,"playerBusted":true,"bartenderBusted":false}""");
            host.Tick();
            Assert.True(host.Engine.State.IsMatchEnded);

            WriteBridgeInbound(dirA, "004_post_end_shuffle.json",
                """{"v":0,"type":"BridgeBoardState","match":"m1","turn":1,"choice":"c1","boardHash":"hash_after_end","reason":"shuffle","slots":[{"slot":0,"drinkId":10,"alcohol":1,"multiplier":1.0,"asset":"A"},{"slot":1,"drinkId":20,"alcohol":5,"multiplier":1.0,"asset":"B"},{"slot":2,"drinkId":30,"alcohol":9,"multiplier":1.0,"asset":"C"}]}""");
            var ex = Record.Exception(() => host.Tick());
            Assert.Null(ex);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void C7_SlotTakenByHost_ReopensFreshChoiceForGuestB_PreventingDeadlock()
    {
        string dirA = CreateTempDir("c7_colA");
        string dirB = CreateTempDir("c7_colB");
        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1", turn: 2, initialSeq: 0,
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

            WriteBridgeInbound(dirA, "001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":2,"choice":"c1","slots":[0,2],"busy":1,"boardHash":"h2"}""");
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest.Tick(); });

            // Host A already selected slot 1 (queued before A's choice opens).
            WriteBridgeInbound(dirA, "002_host_sel.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":2,"choice":"c1","slot":1,"glass":"BP_Glass_C_1","boardHash":"h2"}""");
            host.Tick();

            // Guest B simultaneously clicked slot 1 on c1.
            WriteBridgeInbound(dirB, "001_guest_sel_collide.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":2,"choice":"c1","slot":1,"glass":"BP_Glass_C_1","boardHash":"h2"}""");

            // Host must reject slot_taken_by_host AND reopen a fresh choice (c2) excluding slot 1!
            PumpUntil(() => guest.LastChoiceRequestedForB is { Choice: not "c1" } c && !c.Slots.Contains(1),
                () => { host.Tick(); guest.Tick(); });

            Assert.NotNull(guest.LastChoiceRequestedForB);
            Assert.NotEqual("c1", guest.LastChoiceRequestedForB!.Choice);
            Assert.DoesNotContain(1, guest.LastChoiceRequestedForB.Slots);

            // Guest B can now pick slot 0 on the reopened choice without deadlocking!
            WriteBridgeInbound(dirB, "002_guest_sel_free.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":2,"choice":"c2","slot":0,"glass":"BP_Glass_C_0","boardHash":"h2"}""");
            PumpUntil(() => ReadBridgeOutbound(dirA).Count > 0, () => { host.Tick(); guest.Tick(); });

            Assert.Equal(ChoiceState.Reserved, host.Engine.State.ActiveChoice?.State);
            Assert.Equal(0, host.Engine.State.ActiveChoice?.ReservedSlot);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void C7_QueuedLocalPlayerBSlots_DiscardsStaleTurnSlotsOnNewTurn()
    {
        string dirA = CreateTempDir("c7_qbA");
        string dirB = CreateTempDir("c7_qbB");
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

            // Guest queues a local selection from turn 1 before any ChoiceRequested arrives.
            WriteBridgeInbound(dirB, "001_stale_b.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":1,"choice":"c1","slot":2,"glass":"BP_Glass_C_2","boardHash":"h1"}""");
            guest.Tick();

            // Turn advances to 2 and Host opens ChoiceRequested for B on turn 2.
            host.Engine.State.Turn = 2;
            host.OpenInitialChoice("c2", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Turn == 2, () => { host.Tick(); guest.Tick(); });

            // Pump a bit more — stale slot 2 from turn 1 must NOT be auto-submitted for turn 2!
            for (int i = 0; i < 5; i++) { host.Tick(); guest.Tick(); Thread.Sleep(10); }

            Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice?.State);
            Assert.Null(host.Engine.State.ActiveChoice?.ReservedSlot);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }

    [Fact]
    public void C7_ReconnectWithOlderSeq_ReplaysMissedGlassSelectedA_AndFlushesQueuedHostSelection()
    {
        string dirA = CreateTempDir("c7_recA");
        string dirB = CreateTempDir("c7_recB");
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

            WriteBridgeInbound(dirA, "001_ready.json",
                """{"v":0,"type":"BridgeReady","match":"m1","turn":1,"choice":"c1","slots":[0,1,2],"busy":-1,"boardHash":"h1"}""");
            host.Tick();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);
            PumpUntil(() => guest.LastChoiceRequestedForB?.Choice == "c1", () => { host.Tick(); guest.Tick(); });

            // Host queues Player A slot 2 before Guest's choice is confirmed.
            WriteBridgeInbound(dirA, "002_host_sel.json",
                """{"v":0,"type":"BridgePlayerSelected","match":"m1","turn":1,"choice":"c1","slot":2,"glass":"BP_Glass_C_2","boardHash":"h1"}""");
            host.Tick();

            // Guest picks slot 0 -> Host dispatches to Copy A bridge.
            Assert.True(guest.SendChooseGlass(0));
            PumpUntil(() => ReadBridgeOutbound(dirA).Count > 0, () => { host.Tick(); guest.Tick(); });

            // Guest disconnects BEFORE Copy A confirms slot 0 (guest.LastSeq == 0).
            ((TcpJsonlHostServer)host.Server).DropGuest();
            PumpUntil(() => host.IsPaused && guest.IsPaused, () => { host.Tick(); guest.Tick(); });

            // Copy A confirms Guest's slot 0 while Host is paused -> Host must NOT lose queued Player A slot 2 into paused engine!
            WriteBridgeInbound(dirA, "003_conf.json",
                """{"v":0,"type":"BridgeConfirmed","match":"m1","turn":1,"choice":"c1","slot":0,"glass":"BP_Glass_C_0","ended":true}""");
            host.Tick();
            Assert.Equal(1, host.Engine.State.Seq);
            Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice?.State);
            Assert.Equal(PlayerId.A, host.Engine.State.ActiveChoice?.Actor);

            // Guest reconnects with lastSeq=0 -> Host resumes, flushes queued Player A slot 2 (seq=2), and Guest receives GlassSelected(A, slot=2)!
            guest.ConnectForReconnect("127.0.0.1", host.BoundPort, "m1", lastSeq: 0);
            PumpUntil(() =>
                !host.IsPaused &&
                !guest.IsPaused &&
                guest.ReceivedGlassSelected.Any(e => e.Actor == "A" && e.Slot == 2),
                () => { host.Tick(); guest.Tick(); });

            Assert.Contains(guest.ReceivedGlassSelected, e => e.Actor == "A" && e.Slot == 2);
            var guestBridgeCmds = ReadBridgeOutbound(dirB);
            Assert.Contains(guestBridgeCmds, d =>
                d.RootElement.GetProperty("type").GetString() == BridgeProtocolConstants.TypeBridgeExecute &&
                d.RootElement.GetProperty("slot").GetInt32() == 2);
        }
        finally
        {
            try { Directory.Delete(dirA, true); } catch { }
            try { Directory.Delete(dirB, true); } catch { }
        }
    }
}
