using System.Net;
using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class TwoCopyT08Tests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static string CreateTempDir(string suffix)
    {
        var dir = Path.Combine(Path.GetTempPath(), "pukey_t08_" + suffix + "_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void WriteAtomicToSidecar(string ipcDir, string fileName, string json)
    {
        var toSidecar = Path.Combine(ipcDir, "to_sidecar");
        Directory.CreateDirectory(toSidecar);
        var tmp = Path.Combine(toSidecar, fileName + ".tmp");
        var final = Path.Combine(toSidecar, fileName + ".json");
        File.WriteAllText(tmp, json, Utf8NoBom);
        File.Move(tmp, final, overwrite: true);
    }

    private static string? PopNextToBridge(string ipcDir)
    {
        var toBridge = Path.Combine(ipcDir, "to_bridge");
        if (!Directory.Exists(toBridge))
            return null;

        var first = Directory.GetFiles(toBridge, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .FirstOrDefault();

        if (first is null)
            return null;

        var content = File.ReadAllText(first, Utf8NoBom).Trim();
        File.Delete(first);
        return content;
    }

    private static bool PumpUntil(
        TwoCopyHostSession host,
        TwoCopyGuestSession guest,
        Func<bool> condition,
        int timeoutMs = 4000)
    {
        var deadline = DateTimeOffset.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTimeOffset.UtcNow < deadline)
        {
            host.Tick();
            guest.Tick();
            if (condition())
                return true;
            Thread.Sleep(15);
        }

        host.Tick();
        guest.Tick();
        return condition();
    }

    // IAM-9 / T08 + T07 isolation across two spools + TCP JSONL transport
    [Fact]
    public void T08_TwoCopies_AlternatingTurn_SyncBoard_MatchedBoardSeqPhaseAlcohol_AndT07Isolation()
    {
        const string handSecretA = "CANARY_HAND_A_T08_1111";
        const string handSecretB = "CANARY_HAND_B_T08_2222";
        const string glassSecret0 = "CANARY_CLOSED_GLASS_0";
        const string glassSecret1 = "CANARY_CLOSED_GLASS_1";
        const string glassSecret2 = "CANARY_CLOSED_GLASS_2";

        string dirA = CreateTempDir("hostA");
        string dirB = CreateTempDir("guestB");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 7,
                initialSeq: 11,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                glassSecrets: [glassSecret0, glassSecret1, glassSecret2],
                clearSpool: true);

            host.Engine.State.Players[PlayerId.A].Hand.Add(handSecretA);
            host.Engine.State.Players[PlayerId.B].Hand.Add(handSecretB);
            host.Start();

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => host.Server.IsGuestConnected && guest.Client.IsConnected));

            // 1. Host Copy A publishes starting board layout (slots 0/1/2 left-to-right).
            var boardStateJson = BridgeProtocolJson.Serialize(new BridgeBoardStateMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeBoardState,
                Match: "m1",
                Turn: 7,
                Choice: "c7",
                BoardHash: "h_turn7",
                Slots:
                [
                    new BridgeGlassSpec(0, 101, 20, 1.0, "/Game/Drinks/DA_Beer"),
                    new BridgeGlassSpec(1, 102, 40, 1.0, "/Game/Drinks/DA_Vodka"),
                    new BridgeGlassSpec(2, 103, 10, 1.0, "/Game/Drinks/DA_Water"),
                ]));
            WriteAtomicToSidecar(dirA, "0001_board", boardStateJson);

            string? guestSyncJson = null;
            Assert.True(PumpUntil(host, guest, () =>
            {
                guestSyncJson ??= PopNextToBridge(dirB);
                return guestSyncJson is not null;
            }));

            var parsedSync = BridgeProtocolJson.ParseSyncBoard(guestSyncJson!);
            Assert.True(parsedSync.IsValid);
            Assert.Equal("h_turn7", parsedSync.Value!.BoardHash);
            Assert.Equal([101, 102, 103], parsedSync.Value.Slots.Select(s => s.DrinkId).ToArray());

            // 2. Host opens c7 for Guest B with all 3 slots [0, 1, 2].
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c7" }));
            Assert.Equal([0, 1, 2], guest.LastChoiceRequestedForB!.Slots);

            // 3. Guest B selects slot 1 as local Player on Copy B, then Copy B holds Bartender (BridgeReady).
            WriteAtomicToSidecar(dirB, "0001_player_sel", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgePlayerSelected,
                Match: "m1",
                Turn: 7,
                Choice: "b_local",
                Slot: 1,
                Glass: "BP_Glass_C_B1",
                BoardHash: "h_turn7")));

            WriteAtomicToSidecar(dirB, "0002_ready", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeReady,
                Match: "m1",
                Turn: 7,
                Choice: "b_fam_1",
                Slots: [0, 2],
                Busy: 1,
                BoardHash: "h_turn7")));

            // Host Copy A enters SelectGlassBartender (BridgeReady) to execute B's choice.
            WriteAtomicToSidecar(dirA, "0002_ready", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeReady,
                Match: "m1",
                Turn: 7,
                Choice: "a_fam_1",
                Slots: [1, 2],
                Busy: 0,
                BoardHash: "h_turn7")));

            string? hostExecBJson = null;
            Assert.True(PumpUntil(host, guest, () =>
            {
                hostExecBJson ??= PopNextToBridge(dirA);
                return hostExecBJson is not null;
            }));

            using (var execDoc = JsonDocument.Parse(hostExecBJson!))
            {
                Assert.Equal("BridgeExecute", execDoc.RootElement.GetProperty("type").GetString());
                Assert.Equal("a_fam_1", execDoc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(1, execDoc.RootElement.GetProperty("slot").GetInt32());
            }

            // Copy A confirms execution of B's choice (slot 1).
            WriteAtomicToSidecar(dirA, "0003_confirmed", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeConfirmed,
                Match: "m1",
                Turn: 7,
                Choice: "a_fam_1",
                Slot: 1,
                Glass: "BP_Glass_C_A1",
                Ended: true)));

            // Verify B's GlassSelected (seq=12) AND automatic opening of new choice c8 for A with slots [0, 2].
            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 1 &&
                guest.LastChoiceRequested is { Choice: "c8", Actor: "A" }));

            Assert.Equal(12, host.Engine.State.Seq);
            Assert.Equal(12, guest.LastSeq);
            Assert.Equal("B", guest.ReceivedGlassSelected[0].Actor);
            Assert.Equal(1, guest.ReceivedGlassSelected[0].Slot);
            Assert.Equal([0, 2], host.Engine.State.ActiveChoice!.AllowedSlots);
            Assert.Equal(PlayerId.A, host.Engine.State.ActiveChoice.Actor);

            // Slot 1 (already chosen by B) must be rejected for A.
            var rejectedSlot1 = host.SubmitLocalPlayerASelection(1);
            Assert.False(rejectedSlot1.Accepted);
            Assert.Equal(12, host.Engine.State.Seq);

            // 4. Host A selects outer available slot 0 as local Player on Copy A.
            WriteAtomicToSidecar(dirA, "0004_player_sel", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgePlayerSelected,
                Match: "m1",
                Turn: 7,
                Choice: "a_local",
                Slot: 0,
                Glass: "BP_Glass_C_A0",
                BoardHash: "h_turn7")));

            // Guest Copy B must receive BridgeExecute for A's slot 0 mapped to b_fam_1.
            string? guestExecAJson = null;
            Assert.True(PumpUntil(host, guest, () =>
            {
                guestExecAJson ??= PopNextToBridge(dirB);
                return guestExecAJson is not null;
            }));

            using (var guestExecDoc = JsonDocument.Parse(guestExecAJson!))
            {
                Assert.Equal("BridgeExecute", guestExecDoc.RootElement.GetProperty("type").GetString());
                Assert.Equal("b_fam_1", guestExecDoc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(0, guestExecDoc.RootElement.GetProperty("slot").GetInt32());
            }

            // Copy B confirms Bartender execution of A's slot 0.
            WriteAtomicToSidecar(dirB, "0003_confirmed", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeConfirmed,
                Match: "m1",
                Turn: 7,
                Choice: "b_fam_1",
                Slot: 0,
                Glass: "BP_Glass_C_B0",
                Ended: true)));

            Assert.True(PumpUntil(host, guest, () =>
                guest.LocalConfirmedCount == 1 &&
                guest.ReceivedGlassSelected.Count == 2));

            // Exactly 1 own and 1 remote choice on each screen.
            Assert.Equal(1, host.LocalPlayerCallCount);
            Assert.Equal(1, host.RemoteBridgeCallCount);
            Assert.Equal(1, guest.LocalConfirmedCount);
            Assert.Equal(13, host.Engine.State.Seq);
            Assert.Equal(13, guest.LastSeq);

            // 5. Both copies finish Drink using the synced board:
            // Slot 0 (A) = 20 alcohol, Slot 1 (B) = 40 alcohol. No double effect!
            WriteAtomicToSidecar(dirA, "0005_resolved", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: "m1",
                Turn: 7,
                Choice: "c8",
                Phase: "TurnResolved",
                PlayerAlcohol: 20,
                PlayerAlcoholMax: 100,
                BartenderAlcohol: 40,
                BartenderAlcoholMax: 100,
                PlayerBusted: false,
                BartenderBusted: false)));

            WriteAtomicToSidecar(dirB, "0004_resolved", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: "m1",
                Turn: 7,
                Choice: "c8",
                Phase: "TurnResolved",
                PlayerAlcohol: 40,
                PlayerAlcoholMax: 100,
                BartenderAlcohol: 20,
                BartenderAlcoholMax: 100,
                PlayerBusted: false,
                BartenderBusted: false)));

            Assert.True(PumpUntil(host, guest, () =>
                host.LastComparison is not null &&
                guest.ReceivedSnapshots.Count >= 1 &&
                guest.Bridge.SyncDrinkerStatusCount >= 1));

            // Verify mirrored BridgeSyncDrinkerStatus delivered to Copy B spool (Player=B=40, Bartender=A=20).
            string? guestSyncStatusJson = PopNextToBridge(dirB);
            Assert.NotNull(guestSyncStatusJson);
            var parsedStatus = BridgeProtocolJson.ParseSyncDrinkerStatus(guestSyncStatusJson!);
            Assert.True(parsedStatus.IsValid);
            Assert.Equal(40, parsedStatus.Value!.PlayerAlcohol);
            Assert.Equal(100, parsedStatus.Value.PlayerAlcoholMax);
            Assert.Equal(20, parsedStatus.Value.BartenderAlcohol);
            Assert.Equal(100, parsedStatus.Value.BartenderAlcoholMax);

            // Verify matched drunkenness, phase, seq, and mirrored open board.
            Assert.True(host.LastComparison!.IsMatch, host.LastComparison.Summary);
            Assert.Equal("TurnResolved", host.Engine.State.Phase);
            Assert.Equal("TurnResolved", guest.LastPhase);
            Assert.Equal(13, host.Engine.State.Seq);
            Assert.Equal(13, guest.LastSeq);

            var snapA = ViewProjector.CreateSnapshot(host.Engine.State, PlayerId.A);
            var snapBJson = guest.ReceivedSnapshots[^1];
            using var snapBDoc = JsonDocument.Parse(snapBJson);
            var snapBRoot = snapBDoc.RootElement;

            Assert.Equal(20, snapA.OwnAlcohol);
            Assert.Equal(40, snapA.OpponentAlcohol);
            Assert.Equal(40, snapBRoot.GetProperty("ownAlcohol").GetInt32());
            Assert.Equal(20, snapBRoot.GetProperty("opponentAlcohol").GetInt32());

            Assert.Equal("Player", snapA.Board[0].SelectedBy);
            Assert.Equal("Bartender", snapA.Board[1].SelectedBy);
            Assert.Null(snapA.Board[2].SelectedBy);

            var boardB = snapBRoot.GetProperty("board");
            Assert.Equal("Bartender", boardB[0].GetProperty("selectedBy").GetString());
            Assert.Equal("Player", boardB[1].GetProperty("selectedBy").GetString());
            Assert.Equal(JsonValueKind.Null, boardB[2].GetProperty("selectedBy").ValueKind);

            // 6. Verify T07 secret isolation on both snapshots and all client-facing messages.
            string snapAJson = host.Engine.GetSnapshotJson(PlayerId.A);
            Assert.Contains(handSecretA, snapAJson);
            Assert.DoesNotContain(handSecretB, snapAJson);
            Assert.DoesNotContain(glassSecret0, snapAJson);
            Assert.DoesNotContain(glassSecret1, snapAJson);
            Assert.DoesNotContain(glassSecret2, snapAJson);

            Assert.Contains(handSecretB, snapBJson);
            Assert.DoesNotContain(handSecretA, snapBJson);
            Assert.DoesNotContain(glassSecret0, snapBJson);
            Assert.DoesNotContain(glassSecret1, snapBJson);
            Assert.DoesNotContain(glassSecret2, snapBJson);

            string clientEventsForB = string.Join("\n", host.Engine.GetMessagesFor(PlayerId.B));
            Assert.DoesNotContain(handSecretA, clientEventsForB);
            Assert.DoesNotContain(glassSecret0, clientEventsForB);
            Assert.DoesNotContain(glassSecret1, clientEventsForB);
            Assert.DoesNotContain(glassSecret2, clientEventsForB);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void T08_GuestResolutionMismatch_IsDetectedByHostComparison()
    {
        var state = new MatchState("m1", turn: 7, initialSeq: 13);
        var host = new HostEngine(state, new SimulatedBridge());
        host.ApplyTurnResolved(
            alcoholA: 20, alcoholMaxA: 100, bustedA: false,
            alcoholB: 40, alcoholMaxB: 100, bustedB: false);

        // Simulate a double effect on Guest B (Player B got 80 instead of 40).
        var badGuest = new BridgeTurnResolvedMessage(
            V: 0,
            Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
            Match: "m1",
            Turn: 7,
            Choice: "c8",
            Phase: "TurnResolved",
            PlayerAlcohol: 80,
            PlayerAlcoholMax: 100,
            BartenderAlcohol: 20,
            BartenderAlcoholMax: 100,
            PlayerBusted: false,
            BartenderBusted: false);

        var cmp = host.CompareGuestResolution(badGuest);
        Assert.False(cmp.IsMatch);
        Assert.Contains("B.Alcohol(host=40,guest=80)", cmp.Summary);
    }

    [Fact]
    public void T08_SecondTurn_GuestChoosesFirstBeforeHostReady_CompletesCleanly()
    {
        string dirA = CreateTempDir("hostA_t2");
        string dirB = CreateTempDir("guestB_t2");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 0,
                initialSeq: 0,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true);
            host.Start();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 0, Choice: "c1" }));

            // Turn 0 quick completion: Host A selects 0, Guest B selects 2.
            WriteAtomicToSidecar(dirA, "0001_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 0, "c1", 0, "G0", "h0")));
            WriteAtomicToSidecar(dirA, "0002_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 0, "a0", [1, 2], 0, "h0")));
            WriteAtomicToSidecar(dirB, "0001_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 0, "b0", 2, "G2", "h0")));
            WriteAtomicToSidecar(dirB, "0002_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 0, "b0", [0, 1], 2, "h0")));

            string? execA0 = null;
            Assert.True(PumpUntil(host, guest, () => (execA0 ??= PopNextToBridge(dirA)) is not null));
            WriteAtomicToSidecar(dirA, "0003_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 0, "a0", 2, "G2", true)));

            string? execB0 = null;
            Assert.True(PumpUntil(host, guest, () => (execB0 ??= PopNextToBridge(dirB)) is not null));
            WriteAtomicToSidecar(dirB, "0003_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 0, "b0", 0, "G0", true)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Seq == 2 && guest.LocalConfirmedCount == 1));

            // Turn 1 starts: Host publishes BridgeBoardState for turn=1 -> Host auto-advances to turn=1 and opens new choice for B.
            WriteAtomicToSidecar(dirA, "0004_bs", BridgeProtocolJson.Serialize(new BridgeBoardStateMessage(
                0, "BridgeBoardState", "m1", 1, "c2", "h1",
                [new BridgeGlassSpec(0, 10, 1, 1.0, "a0"), new BridgeGlassSpec(1, 20, 5, 1.0, "a1"), new BridgeGlassSpec(2, 10, 1, 1.0, "a2")])));

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 1 }));
            // Consume BridgeSyncBoard on Guest B.
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirB) is not null));

            // Guest B chooses FIRST (slot 1) BEFORE Host A has clicked or sent BridgeReady!
            WriteAtomicToSidecar(dirB, "0004_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 1, "b1", 1, "G1", "h1")));
            WriteAtomicToSidecar(dirB, "0005_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 1, "b1", [0, 2], 1, "h1")));

            Assert.True(PumpUntil(host, guest, () => host.Engine.State.ActiveChoice is { Key.Turn: 1, State: ChoiceState.Reserved, ReservedSlot: 1 }));
            // Must NOT have dispatched stale turn 0 BridgeExecute to Copy A!
            Assert.Null(PopNextToBridge(dirA));

            // Now Host A chooses slot 0 and sends BridgeReady(turn=1, choice=a1).
            WriteAtomicToSidecar(dirA, "0005_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 1, "a1", 0, "G0", "h1")));
            WriteAtomicToSidecar(dirA, "0006_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 1, "a1", [1, 2], 0, "h1")));

            string? execA1 = null;
            Assert.True(PumpUntil(host, guest, () => (execA1 ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(execA1!))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("turn").GetInt32());
                Assert.Equal("a1", doc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());
            }

            WriteAtomicToSidecar(dirA, "0007_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 1, "a1", 1, "G1", true)));

            string? execB1 = null;
            Assert.True(PumpUntil(host, guest, () => (execB1 ??= PopNextToBridge(dirB)) is not null));
            using (var doc = JsonDocument.Parse(execB1!))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("turn").GetInt32());
                Assert.Equal("b1", doc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(0, doc.RootElement.GetProperty("slot").GetInt32());
            }

            WriteAtomicToSidecar(dirB, "0006_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 1, "b1", 0, "G0", true)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Seq == 4 && guest.LocalConfirmedCount == 2));
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void T08_RestartedFightWithSameTurnZeroAndNewBoardHash_ResetsBoardAndOpensFreshChoice()
    {
        string dirA = CreateTempDir("hostA_restart");
        string dirB = CreateTempDir("guestB_restart");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 0,
                initialSeq: 0,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true);
            host.Start();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 0, Choice: "c1" }));

            // Fight 1, turn 0: initial board + selections + TurnResolved.
            WriteAtomicToSidecar(dirA, "0001_bs", BridgeProtocolJson.Serialize(new BridgeBoardStateMessage(
                0, "BridgeBoardState", "m1", 0, "c1", "hash_fight1",
                [new BridgeGlassSpec(0, 10, 5, 1.0, "a0"), new BridgeGlassSpec(1, 20, 3, 1.0, "a1"), new BridgeGlassSpec(2, 30, 1, 1.0, "a2")])));
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirB) is not null));

            WriteAtomicToSidecar(dirA, "0002_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 0, "c1", 2, "G2", "hash_fight1")));
            WriteAtomicToSidecar(dirA, "0003_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 0, "a0", [0, 1], 2, "hash_fight1")));
            WriteAtomicToSidecar(dirB, "0001_ps", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(0, "BridgePlayerSelected", "m1", 0, "b0", 0, "G0", "hash_fight1")));
            WriteAtomicToSidecar(dirB, "0002_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(0, "BridgeReady", "m1", 0, "b0", [1, 2], 0, "hash_fight1")));

            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirA) is not null));
            WriteAtomicToSidecar(dirA, "0004_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 0, "a0", 0, "G0", true)));
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirB) is not null));
            WriteAtomicToSidecar(dirB, "0003_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(0, "BridgeConfirmed", "m1", 0, "b0", 2, "G2", true)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Seq == 2 && host.Engine.State.Phase == "BothSelected"));

            WriteAtomicToSidecar(dirA, "0005_res", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                0, "BridgeTurnResolved", "m1", 0, "c2", "TurnResolved", 1, 16, 5, 16, false, false)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Phase == "TurnResolved"));

            // Fight 2 starts with turn=0 again, but a new BoardHash (hash_fight2), WITHOUT restarting Sidecar!
            WriteAtomicToSidecar(dirA, "0006_bs2", BridgeProtocolJson.Serialize(new BridgeBoardStateMessage(
                0, "BridgeBoardState", "m1", 0, "c2", "hash_fight2",
                [new BridgeGlassSpec(0, 11, 2, 1.0, "b0"), new BridgeGlassSpec(1, 21, 4, 1.0, "b1"), new BridgeGlassSpec(2, 31, 6, 1.0, "b2")])));

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 0, Choice: "c3" }));
            Assert.Equal([0, 1, 2], guest.LastChoiceRequestedForB!.Slots);
            Assert.All(host.Engine.State.Board, g => Assert.Null(g.SelectedBy));
            Assert.Equal("SelectGlass", host.Engine.State.Phase);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void T08_SlotLockBroadcast_LocksOpponentSlotInBothDirections()
    {
        string dirA = CreateTempDir("hostA_lock");
        string dirB = CreateTempDir("guestB_lock");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 0,
                initialSeq: 0,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true)
            {
                EnableSlotLockBroadcast = true,
            };
            host.Start();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 0, Choice: "c1" }));

            // 1. Host A selects slot 1 early -> Guest Copy B must immediately receive BridgeLockSlot(slot=1).
            WriteAtomicToSidecar(dirA, "0001_ps_a", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(
                0, "BridgePlayerSelected", "m1", 0, "c1", 1, "G1", "h0")));

            string? lockOnB = null;
            Assert.True(PumpUntil(host, guest, () => (lockOnB ??= PopNextToBridge(dirB)) is not null));
            var parsedLockB = BridgeProtocolJson.ParseLockSlot(lockOnB!);
            Assert.True(parsedLockB.IsValid);
            Assert.Equal(1, parsedLockB.Value!.Slot);

            // 2. Guest B selects free slot 2 -> Host Copy A must immediately receive BridgeLockSlot(slot=2).
            WriteAtomicToSidecar(dirB, "0001_ps_b", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(
                0, "BridgePlayerSelected", "m1", 0, "b0", 2, "G2", "h0")));

            string? lockOnA = null;
            Assert.True(PumpUntil(host, guest, () => (lockOnA ??= PopNextToBridge(dirA)) is not null));
            var parsedLockA = BridgeProtocolJson.ParseLockSlot(lockOnA!);
            Assert.True(parsedLockA.IsValid);
            Assert.Equal(2, parsedLockA.Value!.Slot);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void T08_SlotCollisionWithHostLocalSelection_IsRejectedWithoutPausingAndAllowsFallbackSlot()
    {
        string dirA = CreateTempDir("hostA_collision");
        string dirB = CreateTempDir("guestB_collision");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 4,
                initialSeq: 10,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true)
            {
                EnableSlotLockBroadcast = true,
            };
            host.Start();
            host.OpenInitialChoice("c9", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 4, Choice: "c9" }));

            // Host A selects slot 2 locally and sends BridgeReady(choice=c5, busy=2, slots=[0,1]).
            WriteAtomicToSidecar(dirA, "0001_ps_a", BridgeProtocolJson.Serialize(new BridgePlayerSelectedMessage(
                0, "BridgePlayerSelected", "m1", 4, "c5", 2, "G2", "h4")));
            WriteAtomicToSidecar(dirA, "0002_rd_a", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, "BridgeReady", "m1", 4, "c5", [0, 1], 2, "h4")));

            // Drain initial BridgeLockSlot(2) on Guest B.
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirB) is not null));

            // Guest B sends colliding ChooseGlass(slot=2) anyway (race / unlocked glass).
            Assert.True(guest.SendChooseGlass(2));

            // Host must re-send BridgeLockSlot(2), NOT dispatch BridgeExecute(slot=2) to Copy A, and NOT pause!
            string? relockJson = null;
            Assert.True(PumpUntil(host, guest, () => (relockJson ??= PopNextToBridge(dirB)) is not null));
            var parsedRelock = BridgeProtocolJson.ParseLockSlot(relockJson!);
            Assert.True(parsedRelock.IsValid);
            Assert.Equal(2, parsedRelock.Value!.Slot);
            Assert.Null(PopNextToBridge(dirA));
            Assert.False(host.IsPaused);
            Assert.Equal(ChoiceState.Open, host.Engine.State.ActiveChoice!.State);
            Assert.Equal(10, host.Engine.State.Seq);

            // Guest B then selects valid slot 1 -> Host executes cleanly on c5 and confirms both B and A!
            Assert.True(guest.SendChooseGlass(1));
            string? execJson = null;
            Assert.True(PumpUntil(host, guest, () => (execJson ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(execJson!))
            {
                // Pop BridgeLockSlot(1) if it preceded BridgeExecute.
                if (doc.RootElement.GetProperty("type").GetString() == "BridgeLockSlot")
                {
                    execJson = null;
                    Assert.True(PumpUntil(host, guest, () => (execJson ??= PopNextToBridge(dirA)) is not null));
                }
            }
            using (var execDoc = JsonDocument.Parse(execJson!))
            {
                Assert.Equal("BridgeExecute", execDoc.RootElement.GetProperty("type").GetString());
                Assert.Equal("c5", execDoc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(1, execDoc.RootElement.GetProperty("slot").GetInt32());
            }

            WriteAtomicToSidecar(dirA, "0003_cf_a", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, "BridgeConfirmed", "m1", 4, "c5", 1, "G1", true)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Seq == 12 && !host.IsPaused));
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    [Fact]
    public void T08_BridgeRejectedWithRemappedChoiceId_ReconcilesUsingBridgeKeyAndReopensCleanly()
    {
        string dirA = CreateTempDir("hostA_reconcile_map");
        string dirB = CreateTempDir("guestB_reconcile_map");

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 4,
                initialSeq: 10,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true);
            host.Start();
            host.OpenInitialChoice("c9", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 4, Choice: "c9" }));

            // Copy A holds choice c5 (different ID from host's c9!).
            WriteAtomicToSidecar(dirA, "0001_rd", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, "BridgeReady", "m1", 4, "c5", [0, 1], 2, "h4")));
            Assert.True(PumpUntil(host, guest, () => host.Bridge.LastReady is { Choice: "c5" }));

            // Guest chooses slot 0 -> Host dispatches BridgeExecute(choice=c5, slot=0).
            Assert.True(guest.SendChooseGlass(0));
            string? exec1 = null;
            Assert.True(PumpUntil(host, guest, () => (exec1 ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(exec1!))
            {
                Assert.Equal("BridgeExecute", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal("c5", doc.RootElement.GetProperty("choice").GetString());
            }

            // Copy A rejects c5 -> Host must send BridgeReconcile with bridge key "c5" (NOT host key "c9"!).
            WriteAtomicToSidecar(dirA, "0002_rej", BridgeProtocolJson.Serialize(new BridgeRejectedMessage(
                0, "BridgeRejected", "m1", 4, "c5", 0, "unavailable")));
            string? recJson = null;
            Assert.True(PumpUntil(host, guest, () => (recJson ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(recJson!))
            {
                Assert.Equal("BridgeReconcile", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal("c5", doc.RootElement.GetProperty("choice").GetString());
            }

            // Copy A replies not_executed for c5 -> Host reopens c10 for B with [0,1] without pausing and restores c5 ready.
            WriteAtomicToSidecar(dirA, "0003_recres", BridgeProtocolJson.Serialize(new BridgeReconcileResultMessage(
                0, "BridgeReconcileResult", "m1", 4, "c5", "not_executed", null)));
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 4, Choice: "c10" }));
            Assert.False(host.IsPaused);
            Assert.Equal([0, 1], guest.LastChoiceRequestedForB!.Slots);

            // Guest selects slot 1 on c10 -> Host executes on restored c5 immediately without needing another BridgeReady!
            Assert.True(guest.SendChooseGlass(1));
            string? exec2 = null;
            Assert.True(PumpUntil(host, guest, () => (exec2 ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(exec2!))
            {
                Assert.Equal("BridgeExecute", doc.RootElement.GetProperty("type").GetString());
                Assert.Equal("c5", doc.RootElement.GetProperty("choice").GetString());
                Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());
            }

            WriteAtomicToSidecar(dirA, "0004_cf", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, "BridgeConfirmed", "m1", 4, "c5", 1, "G1", true)));
            Assert.True(PumpUntil(host, guest, () => host.Engine.State.Seq == 11 && !host.IsPaused));
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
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
            // Ignore temp cleanup errors.
        }
    }
}
