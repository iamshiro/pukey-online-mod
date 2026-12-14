using System.Net;
using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class TwoHandsTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static (HostEngine Host, SimulatedBridge Bridge) CreateMatch(
        string[]? glassSecrets = null,
        int twoHandsA = 1,
        int twoHandsB = 1,
        int[]? initialSlots = null,
        PlayerId initialActor = PlayerId.B)
    {
        var state = new MatchState("m1", turn: 7, initialSeq: 11, glassSecrets: glassSecrets);
        state.Players[PlayerId.A].TwoHandsCharges = twoHandsA;
        state.Players[PlayerId.B].TwoHandsCharges = twoHandsB;
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoice("c7", initialActor, initialSlots ?? [0, 1, 2]);
        return (host, bridge);
    }

    // IAM-11: >= 2 targets -> two distinct choices in the same turn with c7 and c8; stale c7 and taken slot rejected
    [Fact]
    public void IAM11_TwoHands_WithTwoOrMoreTargets_AllowsTwoDistinctChoicesInSameTurn_AndRejectsStaleAndTakenSlots()
    {
        var (host, bridge) = CreateMatch(twoHandsA: 1, twoHandsB: 1);

        // B activates Two Hands (seq: 11 -> 12).
        var actRes = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.True(actRes.Accepted);
        Assert.Equal("activated", actRes.Status);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(0, host.State.Players[PlayerId.B].TwoHandsCharges);
        Assert.True(host.State.Players[PlayerId.B].IsTwoHandsActive);
        Assert.Equal(1, host.State.Players[PlayerId.A].TwoHandsCharges);
        Assert.False(host.State.Players[PlayerId.A].IsTwoHandsActive);

        // First selection: B chooses slot 1 on c7.
        var sel1 = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""");
        Assert.True(sel1.Accepted);
        Assert.Equal("reserved", sel1.Status);
        Assert.Equal(1, bridge.CallCount);

        var pending1 = bridge.ConfirmPending();
        var conf1 = host.HandleBridgeConfirmation(pending1.Key, pending1.Slot);
        Assert.True(conf1.Accepted);
        Assert.Equal("confirmed", conf1.Status);
        Assert.Equal(13, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal("c7", host.EmittedGlassSelected[0].Choice);
        Assert.Equal(1, host.EmittedGlassSelected[0].Slot);

        // Two Hands extra choice is consumed and a new ChoiceRequested (c8) is opened for B in turn 7 with [0, 2].
        Assert.False(host.State.Players[PlayerId.B].IsTwoHandsActive);
        Assert.Equal(ChoiceState.Closed, host.State.ChoiceHistory[new ChoiceKey("m1", 7, "c7")].State);
        Assert.NotNull(host.State.ActiveChoice);
        Assert.Equal(new ChoiceKey("m1", 7, "c8"), host.State.ActiveChoice!.Key);
        Assert.Equal(PlayerId.B, host.State.ActiveChoice.Actor);
        Assert.Equal(ChoiceState.Open, host.State.ActiveChoice.State);
        Assert.Equal([0, 2], host.State.ActiveChoice.AllowedSlots);

        // Repeating old c7 (with same slot 1 AND with another slot 0) must be rejected/ignored without invoking bridge.
        var repeatOldSame = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""");
        Assert.False(repeatOldSame.Accepted);
        Assert.Equal(1, bridge.CallCount);

        var repeatOldOther = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":0}""");
        Assert.False(repeatOldOther.Accepted);
        Assert.Equal(1, bridge.CallCount);

        // Attempting to pick already-taken slot 1 in new choice c8 is rejected with invalid_slot.
        var takenSlotInC8 = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c8","slot":1}""");
        Assert.False(takenSlotInC8.Accepted);
        Assert.Equal("invalid_slot", takenSlotInC8.Reason);
        Assert.Equal(1, bridge.CallCount);
        Assert.Equal(ChoiceState.Open, host.State.ActiveChoice.State);

        // Second selection: B chooses slot 2 on c8 in the same turn 7.
        var sel2 = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c8","slot":2}""");
        Assert.True(sel2.Accepted);
        Assert.Equal("reserved", sel2.Status);
        Assert.Equal(2, bridge.CallCount);

        var pending2 = bridge.ConfirmPending();
        var conf2 = host.HandleBridgeConfirmation(pending2.Key, pending2.Slot);
        Assert.True(conf2.Accepted);
        Assert.Equal("confirmed", conf2.Status);

        // seq increased twice for the two selections (12 -> 13 -> 14), both selections recorded for B.
        Assert.Equal(14, host.State.Seq);
        Assert.Equal(2, host.EmittedGlassSelected.Count);
        Assert.Equal("c8", host.EmittedGlassSelected[1].Choice);
        Assert.Equal(2, host.EmittedGlassSelected[1].Slot);
        Assert.Equal(7, host.EmittedGlassSelected[1].Turn);
        Assert.Equal(PlayerId.B, host.State.Board[1].SelectedBy);
        Assert.Equal(PlayerId.B, host.State.Board[2].SelectedBy);
        Assert.Null(host.State.Board[0].SelectedBy);

        // No third ChoiceRequested opened; c8 is closed.
        Assert.Equal(ChoiceState.Closed, host.State.ActiveChoice.State);
        int choiceRequestedCount = host.GetMessagesFor(PlayerId.B)
            .Count(m => ProtocolJson.PeekMessageType(m) == ProtocolConstants.TypeChoiceRequested);
        Assert.Equal(2, choiceRequestedCount); // c7 and c8 only
    }

    // IAM-11: 1 target (last free glass) -> 1 selection completes, NO empty ChoiceRequested (slots: []), old choice closed
    [Fact]
    public void IAM11_TwoHands_OnLastFreeGlass_CompletesSingleSelection_WithoutOpeningEmptyChoiceRequested()
    {
        var state = new MatchState("m1", turn: 7, initialSeq: 11);
        state.Board[0].SelectedBy = PlayerId.A;
        state.Board[1].SelectedBy = PlayerId.A;
        state.Players[PlayerId.B].TwoHandsCharges = 1;

        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoice("c7", PlayerId.B, [2]);

        var actRes = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.True(actRes.Accepted);
        Assert.Equal(12, host.State.Seq);
        Assert.True(host.State.Players[PlayerId.B].IsTwoHandsActive);

        var sel = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":2}""");
        Assert.True(sel.Accepted);
        Assert.Equal(1, bridge.CallCount);

        var pending = bridge.ConfirmPending();
        var conf = host.HandleBridgeConfirmation(pending.Key, pending.Slot);
        Assert.True(conf.Accepted);
        Assert.Equal(13, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(PlayerId.B, host.State.Board[2].SelectedBy);

        // Active status cleared, old choice c7 closed, NO empty ChoiceRequested emitted.
        Assert.False(host.State.Players[PlayerId.B].IsTwoHandsActive);
        Assert.Equal(ChoiceState.Closed, host.State.ActiveChoice!.State);
        Assert.Equal("c7", host.State.ActiveChoice.Key.Choice);

        var choiceRequestedMsgs = host.GetMessagesFor(PlayerId.B)
            .Where(m => ProtocolJson.PeekMessageType(m) == ProtocolConstants.TypeChoiceRequested)
            .Select(m => ProtocolJson.ParseChoiceRequested(m).Value!)
            .ToList();
        Assert.Single(choiceRequestedMsgs);
        Assert.DoesNotContain(choiceRequestedMsgs, m => m.Slots.Length == 0);

        // Repeating closed c7 (same or different slot) is rejected/ignored without bridge call.
        Assert.False(host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":2}""").Accepted);
        Assert.False(host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":0}""").Accepted);
        Assert.Equal(1, bridge.CallCount);
    }

    // IAM-11: Rejects missing resource, wrong connection, invalid payloads/states, and preserves T07 isolation
    [Fact]
    public void IAM11_TwoHands_RejectsNoResourceWrongConnectionInvalidStates_AndPreservesT07Isolation()
    {
        const string handSecretA = "CANARY_HAND_A_IAM11";
        const string handSecretB = "CANARY_HAND_B_IAM11";
        const string glassSecret0 = "CANARY_GLASS_0_IAM11";
        const string glassSecret1 = "CANARY_GLASS_1_IAM11";
        const string glassSecret2 = "CANARY_GLASS_2_IAM11";

        var (host, bridge) = CreateMatch(
            glassSecrets: [glassSecret0, glassSecret1, glassSecret2],
            twoHandsA: 1,
            twoHandsB: 0);
        host.State.Players[PlayerId.A].Hand.Add(handSecretA);
        host.State.Players[PlayerId.B].Hand.Add(handSecretB);

        // 1. B has 0 charges and no TwoHands card -> rejected without mutating state/seq.
        var noResB = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(noResB.Accepted);
        Assert.Equal("no_two_hands_resource", noResB.Reason);
        Assert.Equal(11, host.State.Seq);
        Assert.False(host.State.Players[PlayerId.B].IsTwoHandsActive);

        // 2. Spoofed actor="B" sent over connection A -> rejected as wrong_connection_actor.
        var spoofed = host.HandleUseTwoHands(
            PlayerId.A,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7,"actor":"B"}""");
        Assert.False(spoofed.Accepted);
        Assert.Equal("wrong_connection_actor", spoofed.Reason);
        Assert.Equal(11, host.State.Seq);
        Assert.Equal(1, host.State.Players[PlayerId.A].TwoHandsCharges);

        // 3. Invalid payloads (wrong version, match, turn, type) -> rejected without mutating state.
        string[] invalidPayloads =
        [
            """{"v":1,"type":"UseTwoHands","match":"m1","turn":7}""",
            """{"v":0,"type":"UseTwoHands","match":"m0","turn":7}""",
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":6}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7}""",
        ];
        foreach (var payload in invalidPayloads)
        {
            var r = host.HandleUseTwoHands(PlayerId.A, payload);
            Assert.False(r.Accepted);
        }
        Assert.Equal(11, host.State.Seq);
        Assert.Equal(1, host.State.Players[PlayerId.A].TwoHandsCharges);

        // 4. Give B a TwoHands card in hand -> activation consumes card from hand.
        host.State.Players[PlayerId.B].Hand.Add(PlayerState.TwoHandsCardId);
        var okB = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.True(okB.Accepted);
        Assert.Equal(12, host.State.Seq);
        Assert.DoesNotContain(PlayerState.TwoHandsCardId, host.State.Players[PlayerId.B].Hand);
        Assert.True(host.State.Players[PlayerId.B].IsTwoHandsActive);

        // 5. Activating a second time while already active -> rejected (already_active).
        host.State.Players[PlayerId.B].TwoHandsCharges = 1;
        var dupActive = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(dupActive.Accepted);
        Assert.Equal("already_active", dupActive.Reason);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(1, host.State.Players[PlayerId.B].TwoHandsCharges);

        // 6. Verify T07 isolation in snapshots and TwoHandsActivated events for both A and B.
        string snapA = host.GetSnapshotJson(PlayerId.A);
        string snapB = host.GetSnapshotJson(PlayerId.B);

        Assert.Contains(handSecretA, snapA);
        Assert.DoesNotContain(handSecretB, snapA);
        Assert.DoesNotContain(glassSecret0, snapA);
        Assert.DoesNotContain(glassSecret1, snapA);
        Assert.DoesNotContain(glassSecret2, snapA);

        Assert.Contains(handSecretB, snapB);
        Assert.DoesNotContain(handSecretA, snapB);
        Assert.DoesNotContain(glassSecret0, snapB);
        Assert.DoesNotContain(glassSecret1, snapB);
        Assert.DoesNotContain(glassSecret2, snapB);

        var parsedSnapA = ViewProjector.CreateSnapshot(host.State, PlayerId.A);
        var parsedSnapB = ViewProjector.CreateSnapshot(host.State, PlayerId.B);
        Assert.Equal(1, parsedSnapA.OwnTwoHandsCharges);
        Assert.False(parsedSnapA.OwnTwoHandsActive);
        Assert.Equal(1, parsedSnapB.OwnTwoHandsCharges);
        Assert.True(parsedSnapB.OwnTwoHandsActive);

        string allEventsForA = string.Join("\n", host.GetMessagesFor(PlayerId.A));
        string allEventsForB = string.Join("\n", host.GetMessagesFor(PlayerId.B));
        Assert.DoesNotContain(handSecretB, allEventsForA);
        Assert.DoesNotContain(handSecretA, allEventsForB);
        foreach (var secret in new[] { glassSecret0, glassSecret1, glassSecret2 })
        {
            Assert.DoesNotContain(secret, allEventsForA);
            Assert.DoesNotContain(secret, allEventsForB);
        }

        // 7. Activating while choice is Reserved is rejected (invalid_choice_state).
        Assert.True(host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""").Accepted);
        Assert.Equal(1, bridge.CallCount);

        var whileReserved = host.HandleUseTwoHands(
            PlayerId.A,
            """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(whileReserved.Accepted);
        Assert.Equal("invalid_choice_state", whileReserved.Reason);
        Assert.Equal(1, host.State.Players[PlayerId.A].TwoHandsCharges);
        Assert.False(host.State.Players[PlayerId.A].IsTwoHandsActive);
    }

    // IAM-11: End-to-end TwoCopySession (B uses Two Hands -> 2 choices -> switches to A -> A uses Two Hands on last slot -> no empty choice -> next turn resets)
    [Fact]
    public void IAM11_TwoCopySession_TwoHands_TwoConsecutiveChoicesThenOpponentSwitch_AndLastSlotNoEmptyChoice()
    {
        const string handSecretA = "CANARY_TC11_HAND_A";
        const string handSecretB = "CANARY_TC11_HAND_B";
        const string glass0 = "CANARY_TC11_G0";
        const string glass1 = "CANARY_TC11_G1";
        const string glass2 = "CANARY_TC11_G2";

        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam11_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam11_b_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m1",
                turn: 7,
                initialSeq: 11,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                glassSecrets: [glass0, glass1, glass2],
                clearSpool: true);

            host.Engine.State.Players[PlayerId.A].Hand.Add(handSecretA);
            host.Engine.State.Players[PlayerId.B].Hand.Add(handSecretB);
            host.Start();
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c7" }));

            // 1. Guest B activates Two Hands over TCP.
            Assert.True(guest.SendUseTwoHands());
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedTwoHandsActivated.Count == 1));
            Assert.Equal("B", guest.ReceivedTwoHandsActivated[0].Actor);
            Assert.Equal(12, guest.ReceivedTwoHandsActivated[0].Seq);
            Assert.True(host.Engine.State.Players[PlayerId.B].IsTwoHandsActive);

            // 2. Guest B makes FIRST selection (slot 1 on c7).
            Assert.True(guest.SendChooseGlass(1));
            WriteAtomicToSidecar(dirA, "0001_ready_1", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "a_fam_1", [0, 1, 2], 0, "h7")));

            string? execB1 = null;
            Assert.True(PumpUntil(host, guest, () => (execB1 ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(execB1!))
            {
                Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());
                Assert.Equal("a_fam_1", doc.RootElement.GetProperty("choice").GetString());
            }

            WriteAtomicToSidecar(dirA, "0002_conf_1", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "a_fam_1", 1, "G1", true)));

            // After B's first choice: B gets a NEW ChoiceRequested c8 in turn 7 with [0, 2] (still B's turn!).
            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 1 &&
                guest.LastChoiceRequestedForB is { Choice: "c8", Turn: 7 }));
            Assert.Equal([0, 2], guest.LastChoiceRequestedForB!.Slots);
            Assert.Equal(PlayerId.B, host.Engine.State.ActiveChoice!.Actor);
            Assert.Equal(13, host.Engine.State.Seq);

            // 3. Guest B makes SECOND selection (slot 0 on c8).
            Assert.True(guest.SendChooseGlass(0));
            WriteAtomicToSidecar(dirA, "0003_ready_2", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "a_fam_2", [0, 2], 1, "h7")));

            string? execB2 = null;
            Assert.True(PumpUntil(host, guest, () => (execB2 ??= PopNextToBridge(dirA)) is not null));
            using (var doc = JsonDocument.Parse(execB2!))
            {
                Assert.Equal(0, doc.RootElement.GetProperty("slot").GetInt32());
                Assert.Equal("a_fam_2", doc.RootElement.GetProperty("choice").GetString());
            }

            WriteAtomicToSidecar(dirA, "0004_conf_2", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "a_fam_2", 0, "G0", true)));

            // After B's second choice: active player switches to A with c9 and remaining slot [2]!
            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 2 &&
                guest.LastChoiceRequested is { Choice: "c9", Actor: "A" }));
            Assert.Equal([2], guest.LastChoiceRequested!.Slots);
            Assert.Equal(PlayerId.A, host.Engine.State.ActiveChoice!.Actor);
            Assert.Equal(14, host.Engine.State.Seq);
            Assert.Equal(2, host.RemoteBridgeCallCount);

            // 4. Host A activates Two Hands on the LAST free slot [2], then selects slot 2.
            var actA = host.SubmitLocalPlayerAUseTwoHands();
            Assert.True(actA.Accepted);
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedTwoHandsActivated.Count == 2));
            Assert.Equal(15, host.Engine.State.Seq);

            WriteAtomicToSidecar(dirB, "0001_ready_a", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "b_fam_1", [2], 2, "h7")));
            Assert.True(PumpUntil(host, guest, () => guest.PendingBridgeReady is { Choice: "b_fam_1" }));

            var selA = host.SubmitLocalPlayerASelection(2);
            Assert.True(selA.Accepted);
            Assert.Equal(16, host.Engine.State.Seq);
            Assert.Equal("BothSelected", host.Engine.State.Phase);
            Assert.False(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);

            // Guest Copy B receives BridgeExecute for A's slot 2 and confirms.
            string? execA = null;
            Assert.True(PumpUntil(host, guest, () => (execA ??= PopNextToBridge(dirB)) is not null));
            using (var doc = JsonDocument.Parse(execA!))
            {
                Assert.Equal(2, doc.RootElement.GetProperty("slot").GetInt32());
                Assert.Equal("b_fam_1", doc.RootElement.GetProperty("choice").GetString());
            }

            WriteAtomicToSidecar(dirB, "0002_conf_a", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "b_fam_1", 2, "G2", true)));

            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 3 &&
                guest.LocalConfirmedCount == 1));

            // Verify NO empty ChoiceRequested was ever sent to Guest B.
            Assert.DoesNotContain(guest.ReceivedChoiceRequested, c => c.Slots.Length == 0);
            Assert.Equal(["c7", "c8", "c9"], guest.ReceivedChoiceRequested.Select(c => c.Choice).ToArray());

            // Verify T07 isolation across all wire lines sent to Guest B.
            string allWireToB = string.Join("\n", host.SentToGuestWireLines);
            Assert.DoesNotContain(handSecretA, allWireToB);
            Assert.DoesNotContain(glass0, allWireToB);
            Assert.DoesNotContain(glass1, allWireToB);
            Assert.DoesNotContain(glass2, allWireToB);

            // 5. Next turn (turn 8) resets board and active TwoHands flags cleanly.
            WriteAtomicToSidecar(dirA, "0005_board_t8", BridgeProtocolJson.Serialize(new BridgeBoardStateMessage(
                0, BridgeProtocolConstants.TypeBridgeBoardState, "m1", 8, "c10", "h8",
                [
                    new BridgeGlassSpec(0, 10, 1, 1.0, "a0"),
                    new BridgeGlassSpec(1, 20, 2, 1.0, "a1"),
                    new BridgeGlassSpec(2, 30, 3, 1.0, "a2"),
                ])));

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Turn: 8 }));
            Assert.Equal([0, 1, 2], guest.LastChoiceRequestedForB!.Slots);
            Assert.False(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);
            Assert.False(host.Engine.State.Players[PlayerId.B].IsTwoHandsActive);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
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
