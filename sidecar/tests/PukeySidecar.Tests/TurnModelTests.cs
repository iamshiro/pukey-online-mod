using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class TurnModelTests
{
    private const string FixtureChoiceRequested =
        """{"v":0,"type":"ChoiceRequested","match":"m1","turn":7,"choice":"c7","actor":"B","slots":[0,1,2]}""";

    private const string FixtureChooseGlass =
        """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";

    private const string FixtureGlassSelected =
        """{"v":0,"type":"GlassSelected","match":"m1","turn":7,"choice":"c7","actor":"B","slot":1,"seq":12}""";

    private static (HostEngine Host, SimulatedBridge Bridge) CreateFreshFixtureMatch(string[]? glassSecrets = null)
    {
        var state = new MatchState("m1", turn: 7, initialSeq: 11, glassSecrets: glassSecrets);
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoiceFromJson(FixtureChoiceRequested);
        return (host, bridge);
    }

    private static string[] LoadFixtureLines()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures", "turn.jsonl");
            if (File.Exists(candidate))
            {
                return File.ReadAllLines(candidate)
                    .Select(l => l.Trim())
                    .Where(l => !string.IsNullOrEmpty(l))
                    .ToArray();
            }

            dir = dir.Parent;
        }

        throw new FileNotFoundException("Could not locate fixtures/turn.jsonl from test output directory.");
    }

    // IAM-3 / T01
    [Fact]
    public void T01_ValidChoice_EmitsNothingBeforeConfirmation_AndSingleSeq12EventAfter()
    {
        var lines = LoadFixtureLines();
        Assert.Equal(3, lines.Length);

        var state = new MatchState("m1", turn: 7, initialSeq: 11);
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoiceFromJson(lines[0]);

        var res = host.HandleChooseGlass(PlayerId.B, lines[1]);
        Assert.True(res.Accepted);
        Assert.Equal("reserved", res.Status);

        // Before bridge confirmation: 0 GlassSelected events, seq unchanged, 1 bridge call.
        Assert.Equal(1, bridge.CallCount);
        Assert.Empty(host.EmittedGlassSelected);
        Assert.Equal(11, host.State.Seq);
        Assert.Null(host.State.Board[1].SelectedBy);

        var confirmed = bridge.ConfirmPending();
        var confirmRes = host.HandleBridgeConfirmation(confirmed.Key, confirmed.Slot);
        Assert.True(confirmRes.Accepted);
        Assert.Equal("confirmed", confirmRes.Status);

        // After confirmation: still 1 bridge call, 1 GlassSelected with seq=12, exact fixture match.
        Assert.Equal(1, bridge.CallCount);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(lines[2], ProtocolJson.Serialize(host.EmittedGlassSelected[0]));

        // Middle glass (slot 1) is selected for both A (Bartender) and B (Player).
        var viewA = ViewProjector.CreateSnapshot(host.State, PlayerId.A);
        var viewB = ViewProjector.CreateSnapshot(host.State, PlayerId.B);
        Assert.Equal("Bartender", viewA.Board[1].SelectedBy);
        Assert.Equal("Player", viewB.Board[1].SelectedBy);
    }

    // IAM-5 / T02
    [Fact]
    public void T02_DuplicateCommandsAndDuplicateConfirmation_NeverReinvokeBridgeOrIncrementSeq()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        var first = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.True(first.Accepted);
        Assert.Equal(1, bridge.CallCount);

        // Repeat same slot before confirmation.
        var dupBeforeSame = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.False(dupBeforeSame.Accepted);
        Assert.Equal("ignored_duplicate", dupBeforeSame.Status);
        Assert.Equal(1, bridge.CallCount);

        // Repeat different slot with same key before confirmation.
        const string differentSlotSameKey =
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":0}""";
        var dupBeforeOther = host.HandleChooseGlass(PlayerId.B, differentSlotSameKey);
        Assert.False(dupBeforeOther.Accepted);
        Assert.Equal("ignored_duplicate", dupBeforeOther.Status);
        Assert.Equal(1, bridge.CallCount);

        // Confirm once.
        var pending = bridge.ConfirmPending();
        var confirm1 = host.HandleBridgeConfirmation(pending.Key, pending.Slot);
        Assert.True(confirm1.Accepted);
        Assert.Equal(12, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);

        // Repeat command after confirmation.
        var dupAfter = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.False(dupAfter.Accepted);
        Assert.Equal(1, bridge.CallCount);
        Assert.Equal(12, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);

        // Repeat confirmation itself.
        var confirm2 = host.HandleBridgeConfirmation(pending.Key, pending.Slot);
        Assert.False(confirm2.Accepted);
        Assert.Equal("ignored_duplicate_confirmation", confirm2.Status);
        Assert.Equal(1, bridge.CallCount);
        Assert.Equal(12, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(1, host.State.Board.Count(g => g.SelectedBy is not null));
    }

    // IAM-5 / T03
    [Fact]
    public void T03_CommandFromWrongConnectionIncludingSpoofedActor_IsRejectedWithoutClosingChoice()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        var fromA = host.HandleChooseGlass(PlayerId.A, FixtureChooseGlass);
        Assert.False(fromA.Accepted);
        Assert.Equal("wrong_connection_actor", fromA.Reason);

        // Spoofed actor="B" in payload sent over connection A must still be bound to A and rejected.
        const string spoofedPayload =
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","actor":"B","slot":1}""";
        var spoofedFromA = host.HandleChooseGlass(PlayerId.A, spoofedPayload);
        Assert.False(spoofedFromA.Accepted);
        Assert.Equal("wrong_connection_actor", spoofedFromA.Reason);

        Assert.Equal(0, bridge.CallCount);
        Assert.Equal(11, host.State.Seq);
        Assert.Equal(ChoiceState.Open, host.State.ActiveChoice!.State);
        Assert.All(host.State.Board, g => Assert.Null(g.SelectedBy));

        // B's choice is still open and succeeds when B sends it.
        var validFromB = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.True(validFromB.Accepted);
        Assert.Equal(1, bridge.CallCount);
    }

    // IAM-5 / T04
    [Fact]
    public void T04_StaleMatchTurnChoice_AndBoardChangeInvalidation_RejectOldChoice()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        string[] stalePayloads =
        [
            """{"v":0,"type":"ChooseGlass","match":"m0","turn":7,"choice":"c7","slot":1}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":6,"choice":"c7","slot":1}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c6","slot":1}""",
            """{"v":1,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""",
            FixtureGlassSelected, // Third fixture line must not be accepted as a command.
        ];

        foreach (var payload in stalePayloads)
        {
            var r = host.HandleChooseGlass(PlayerId.B, payload);
            Assert.False(r.Accepted);
        }

        Assert.Equal(0, bridge.CallCount);
        Assert.Equal(11, host.State.Seq);

        // Board changes: old c7 closes and a new choice (c8) opens.
        var reopened = host.NotifyBoardChanged([0, 2]);
        Assert.Equal("c8", reopened.Choice);

        // Old c7 is rejected.
        var oldAfterBoardChange = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.False(oldAfterBoardChange.Accepted);
        Assert.Equal(0, bridge.CallCount);

        // Slot 1 is no longer allowed in new choice c8; slot 2 is allowed.
        var disallowedSlot = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c8","slot":1}""");
        Assert.False(disallowedSlot.Accepted);
        Assert.Equal(0, bridge.CallCount);

        var validNewChoice = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c8","slot":2}""");
        Assert.True(validNewChoice.Accepted);
        Assert.Equal(1, bridge.CallCount);
    }

    // IAM-5 / T05
    [Fact]
    public void T05_InvalidSlotTypesAndBounds_AreRejectedAndFollowingValidCommandSucceeds()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        string[] invalidSlotPayloads =
        [
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":-1}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":3}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1.5}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":null}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":"1"}""",
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7"}""",
        ];

        foreach (var payload in invalidSlotPayloads)
        {
            var r = host.HandleChooseGlass(PlayerId.B, payload);
            Assert.False(r.Accepted);
            Assert.Equal(0, bridge.CallCount);
            Assert.Equal(11, host.State.Seq);
            Assert.All(host.State.Board, g => Assert.Null(g.SelectedBy));
        }

        // Next valid command succeeds cleanly.
        var valid = host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass);
        Assert.True(valid.Accepted);
        var confirmed = bridge.ConfirmPending();
        var done = host.HandleBridgeConfirmation(confirmed.Key, confirmed.Slot);
        Assert.True(done.Accepted);
        Assert.Equal(1, bridge.CallCount);
        Assert.Equal(12, host.State.Seq);
    }

    // IAM-5 / T06 (Branch A: proven execution)
    [Fact]
    public void T06_LostBridgeResponse_NeverBlindRetries_AndCompletesOnceWhenProvenExecuted()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        Assert.True(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        var dropped = bridge.DropPendingResponse();
        host.NotifyBridgeResponseLost(dropped.Key);

        Assert.Equal(ChoiceState.Reconciling, host.State.ActiveChoice!.State);

        // Repeating command (same or different slot) must NOT call bridge again.
        Assert.False(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        Assert.False(host.HandleChooseGlass(PlayerId.B, """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":0}""").Accepted);
        Assert.Equal(1, bridge.CallCount);
        Assert.Empty(host.EmittedGlassSelected);

        // Reconcile with proof that slot 1 was executed.
        var rec = host.ReconcileWithExecutionProof(dropped.Key, 1);
        Assert.True(rec.Accepted);
        Assert.Equal(1, bridge.CallCount);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(12, host.State.Seq);
    }

    // IAM-5 / T06 (Branch B: indeterminate -> paused)
    [Fact]
    public void T06_LostBridgeResponse_WithUnknownOutcome_StaysPausedWithoutEventOrRetry()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        Assert.True(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        var dropped = bridge.DropPendingResponse();
        host.NotifyBridgeResponseLost(dropped.Key);
        host.ReconcileIndeterminate(dropped.Key);

        Assert.Equal(ChoiceState.Paused, host.State.ActiveChoice!.State);
        Assert.Equal("PausedAwaitingExit", host.State.Phase);
        Assert.False(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        Assert.Equal(1, bridge.CallCount);
        Assert.Empty(host.EmittedGlassSelected);
        Assert.Equal(11, host.State.Seq);
    }

    // IAM-5 / T06 (Branch C: proven not executed -> closes old, opens new choice)
    [Fact]
    public void T06_LostBridgeResponse_WhenProvenNotExecuted_OpensNewChoice()
    {
        var (host, bridge) = CreateFreshFixtureMatch();

        Assert.True(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        var dropped = bridge.DropPendingResponse();
        host.NotifyBridgeResponseLost(dropped.Key);

        var reopened = host.ReconcileNotExecuted(dropped.Key, [0, 1, 2]);
        Assert.Equal("c8", reopened.Choice);
        Assert.Equal(ChoiceState.Closed, host.State.ChoiceHistory[dropped.Key].State);
        Assert.Equal(11, host.State.Seq);
        Assert.Empty(host.EmittedGlassSelected);

        // Old c7 cannot be replayed.
        Assert.False(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        Assert.Equal(1, bridge.CallCount);
    }

    // IAM-6 / T07
    [Fact]
    public void T07_PersonalViewsAndEvents_IsolateSecretsInBothDirections_AndKeepSlot0Leftmost()
    {
        const string secretHandA = "CANARY_HAND_A_9911";
        const string secretHandB = "CANARY_HAND_B_7733";
        const string secretGlass0 = "CANARY_GLASS_0_WATER";
        const string secretGlass1 = "CANARY_GLASS_1_VODKA";
        const string secretGlass2 = "CANARY_GLASS_2_ABSINTHE";

        var (host, bridge) = CreateFreshFixtureMatch([secretGlass0, secretGlass1, secretGlass2]);
        host.State.Players[PlayerId.A].Hand.Add(secretHandA);
        host.State.Players[PlayerId.B].Hand.Add(secretHandB);

        // Before any personal check: neither A nor B sees opponent hand or any glass secret.
        string snapABefore = host.GetSnapshotJson(PlayerId.A);
        string snapBBefore = host.GetSnapshotJson(PlayerId.B);

        Assert.Contains(secretHandA, snapABefore);
        Assert.DoesNotContain(secretHandB, snapABefore);
        Assert.DoesNotContain(secretGlass0, snapABefore);
        Assert.DoesNotContain(secretGlass1, snapABefore);
        Assert.DoesNotContain(secretGlass2, snapABefore);

        Assert.Contains(secretHandB, snapBBefore);
        Assert.DoesNotContain(secretHandA, snapBBefore);
        Assert.DoesNotContain(secretGlass0, snapBBefore);
        Assert.DoesNotContain(secretGlass1, snapBBefore);
        Assert.DoesNotContain(secretGlass2, snapBBefore);

        // Slot 0 is leftmost for both A and B.
        var parsedA = JsonDocument.Parse(snapABefore).RootElement.GetProperty("board");
        var parsedB = JsonDocument.Parse(snapBBefore).RootElement.GetProperty("board");
        Assert.Equal(new[] { 0, 1, 2 }, parsedA.EnumerateArray().Select(e => e.GetProperty("slot").GetInt32()).ToArray());
        Assert.Equal(new[] { 0, 1, 2 }, parsedB.EnumerateArray().Select(e => e.GetProperty("slot").GetInt32()).ToArray());

        // Personal Check by A on slot 0, and by B on slot 2.
        host.ApplyPersonalCheck(PlayerId.A, 0);
        host.ApplyPersonalCheck(PlayerId.B, 2);

        // Complete a normal glass selection (c7, slot 1) as well.
        Assert.True(host.HandleChooseGlass(PlayerId.B, FixtureChooseGlass).Accepted);
        var confirmed = bridge.ConfirmPending();
        Assert.True(host.HandleBridgeConfirmation(confirmed.Key, confirmed.Slot).Accepted);

        // Verify ALL serialized outbound events for A and B.
        string allEventsForA = string.Join("\n", host.GetMessagesFor(PlayerId.A));
        string allEventsForB = string.Join("\n", host.GetMessagesFor(PlayerId.B));

        Assert.Contains(secretGlass0, allEventsForA);
        Assert.DoesNotContain(secretHandB, allEventsForA);
        Assert.DoesNotContain(secretGlass1, allEventsForA);
        Assert.DoesNotContain(secretGlass2, allEventsForA);

        Assert.Contains(secretGlass2, allEventsForB);
        Assert.DoesNotContain(secretHandA, allEventsForB);
        Assert.DoesNotContain(secretGlass0, allEventsForB);
        Assert.DoesNotContain(secretGlass1, allEventsForB);

        // Verify reconnection snapshots preserve ONLY owner's personal check knowledge.
        string snapAAfter = host.GetSnapshotJson(PlayerId.A);
        string snapBAfter = host.GetSnapshotJson(PlayerId.B);

        Assert.Contains(secretHandA, snapAAfter);
        Assert.Contains(secretGlass0, snapAAfter);
        Assert.DoesNotContain(secretHandB, snapAAfter);
        Assert.DoesNotContain(secretGlass1, snapAAfter);
        Assert.DoesNotContain(secretGlass2, snapAAfter);

        Assert.Contains(secretHandB, snapBAfter);
        Assert.Contains(secretGlass2, snapBAfter);
        Assert.DoesNotContain(secretHandA, snapBAfter);
        Assert.DoesNotContain(secretGlass0, snapBAfter);
        Assert.DoesNotContain(secretGlass1, snapBAfter);
    }
}
