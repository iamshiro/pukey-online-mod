using System.Net;
using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class PersonalCheckTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static (HostEngine Host, SimulatedBridge Bridge) CreateMatch(
        string[]? glassSecrets = null,
        int chargesA = 1,
        int chargesB = 1)
    {
        var state = new MatchState("m1", turn: 7, initialSeq: 11, glassSecrets: glassSecrets);
        state.Players[PlayerId.A].PersonalCheckCharges = chargesA;
        state.Players[PlayerId.B].PersonalCheckCharges = chargesB;
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoice("c7", PlayerId.B, [0, 1, 2]);
        return (host, bridge);
    }

    // IAM-10: Cost consumption and rejection when no resource/card remains
    [Fact]
    public void IAM10_CheckGlass_ConsumesResourceOnce_AndRejectsWhenOutOfResource()
    {
        var (host, _) = CreateMatch(
            glassSecrets: ["SECRET_G0", "SECRET_G1", "SECRET_G2"],
            chargesA: 1,
            chargesB: 0);

        // B has 0 charges and no Check card in hand -> rejected without changing state/seq.
        var rejectedB = host.HandleCheckGlass(
            PlayerId.B,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":1}""");
        Assert.False(rejectedB.Accepted);
        Assert.Equal("no_check_resource", rejectedB.Reason);
        Assert.Equal(11, host.State.Seq);
        Assert.Empty(host.State.Players[PlayerId.B].PersonalKnownGlasses);

        // Give B a Check card in Hand -> succeeds and consumes the card from Hand.
        host.State.Players[PlayerId.B].Hand.Add(PlayerState.PersonalCheckCardId);
        var okB = host.HandleCheckGlass(
            PlayerId.B,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":1}""");
        Assert.True(okB.Accepted);
        Assert.Equal("checked", okB.Status);
        Assert.Equal(12, host.State.Seq);
        Assert.DoesNotContain(PlayerState.PersonalCheckCardId, host.State.Players[PlayerId.B].Hand);
        Assert.Equal("SECRET_G1", host.State.Players[PlayerId.B].PersonalKnownGlasses[1]);

        // Second check by B with no remaining card/charge -> rejected.
        var rejectedB2 = host.HandleCheckGlass(
            PlayerId.B,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":2}""");
        Assert.False(rejectedB2.Accepted);
        Assert.Equal("no_check_resource", rejectedB2.Reason);
        Assert.Equal(12, host.State.Seq);
        Assert.False(host.State.Players[PlayerId.B].PersonalKnownGlasses.ContainsKey(2));

        // A uses its 1 charge -> succeeds, decrements charge to 0, increments seq to 13.
        var okA = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""");
        Assert.True(okA.Accepted);
        Assert.Equal(0, host.State.Players[PlayerId.A].PersonalCheckCharges);
        Assert.Equal(13, host.State.Seq);
        Assert.Equal("SECRET_G0", host.State.Players[PlayerId.A].PersonalKnownGlasses[0]);

        // Second check by A -> rejected without mutating state.
        var rejectedA2 = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":2}""");
        Assert.False(rejectedA2.Accepted);
        Assert.Equal("no_check_resource", rejectedA2.Reason);
        Assert.Equal(13, host.State.Seq);
    }

    // IAM-10: Reject invalid/busy/revealed slots, wrong match/turn, and spoofed actor on wrong connection
    [Fact]
    public void IAM10_CheckGlass_RejectsInvalidBusyRevealedSlotsAndWrongConnection_WithoutMutatingState()
    {
        var (host, _) = CreateMatch(
            glassSecrets: ["SECRET_G0", "SECRET_G1", "SECRET_G2"],
            chargesA: 1,
            chargesB: 1);

        host.State.Board[1].SelectedBy = PlayerId.B;
        host.State.Board[2].IsPubliclyRevealed = true;

        string[] invalidPayloads =
        [
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":-1}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":3}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":1.5}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":null}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":"0"}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7}""",
            """{"v":1,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""",
            """{"v":0,"type":"CheckGlass","match":"m0","turn":7,"slot":0}""",
            """{"v":0,"type":"CheckGlass","match":"m1","turn":6,"slot":0}""",
        ];

        foreach (var payload in invalidPayloads)
        {
            var r = host.HandleCheckGlass(PlayerId.A, payload);
            Assert.False(r.Accepted);
        }

        // Busy slot (slot 1) rejected.
        var busyRes = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":1}""");
        Assert.False(busyRes.Accepted);
        Assert.Equal("slot_already_selected", busyRes.Reason);

        // Publicly revealed slot (slot 2) rejected.
        var revealedRes = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":2}""");
        Assert.False(revealedRes.Accepted);
        Assert.Equal("slot_already_revealed", revealedRes.Reason);

        // Spoofed actor="B" sent over connection A -> rejected as wrong_connection_actor.
        var spoofedRes = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"actor":"B","slot":0}""");
        Assert.False(spoofedRes.Accepted);
        Assert.Equal("wrong_connection_actor", spoofedRes.Reason);

        // Nothing mutated: seq=11, charges intact, no personal knowledge recorded.
        Assert.Equal(11, host.State.Seq);
        Assert.Equal(1, host.State.Players[PlayerId.A].PersonalCheckCharges);
        Assert.Equal(1, host.State.Players[PlayerId.B].PersonalCheckCharges);
        Assert.Empty(host.State.Players[PlayerId.A].PersonalKnownGlasses);
        Assert.Empty(host.State.Players[PlayerId.B].PersonalKnownGlasses);

        // Valid check on free closed slot 0 now succeeds.
        var validRes = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""");
        Assert.True(validRes.Accepted);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(0, host.State.Players[PlayerId.A].PersonalCheckCharges);
    }

    // IAM-10 / T07: Isolation in both directions BEFORE Shuffle, AFTER Shuffle, and in StateSnapshot recovery
    [Fact]
    public void IAM10_T07_PersonalCheckIsolation_BeforeAndAfterShuffle_AndInRecoverySnapshots()
    {
        const string handSecretA = "CANARY_HAND_A_IAM10";
        const string handSecretB = "CANARY_HAND_B_IAM10";
        const string preShuffle0 = "CANARY_PRE_0_WATER";
        const string preShuffle1 = "CANARY_PRE_1_VODKA";
        const string preShuffle2 = "CANARY_PRE_2_ABSINTHE";
        const string postShuffle0 = "CANARY_POST_0_GIN";
        const string postShuffle1 = "CANARY_POST_1_RUM";
        const string postShuffle2 = "CANARY_POST_2_TEQUILA";

        var (host, _) = CreateMatch([preShuffle0, preShuffle1, preShuffle2], chargesA: 2, chargesB: 2);
        host.State.Players[PlayerId.A].Hand.Add(handSecretA);
        host.State.Players[PlayerId.B].Hand.Add(handSecretB);

        // A checks slot 0, B checks slot 2.
        Assert.True(host.HandleCheckGlass(PlayerId.A, """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""").Accepted);
        Assert.True(host.HandleCheckGlass(PlayerId.B, """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":2}""").Accepted);
        Assert.Equal(13, host.State.Seq);

        // Verify personalized GlassChecked events for both A and B.
        var eventsForA = host.GetMessagesFor(PlayerId.A)
            .Where(m => ProtocolJson.PeekMessageType(m) == ProtocolConstants.TypeGlassChecked)
            .ToList();
        var eventsForB = host.GetMessagesFor(PlayerId.B)
            .Where(m => ProtocolJson.PeekMessageType(m) == ProtocolConstants.TypeGlassChecked)
            .ToList();

        Assert.Equal(2, eventsForA.Count);
        Assert.Equal(2, eventsForB.Count);

        // A's own check has revealedContent; B's check in A's stream has NO revealedContent.
        Assert.Contains(preShuffle0, eventsForA[0]);
        Assert.DoesNotContain("revealedContent", eventsForA[1]);
        Assert.DoesNotContain(preShuffle2, eventsForA[1]);

        // A's check in B's stream has NO revealedContent; B's own check has revealedContent.
        Assert.DoesNotContain("revealedContent", eventsForB[0]);
        Assert.DoesNotContain(preShuffle0, eventsForB[0]);
        Assert.Contains(preShuffle2, eventsForB[1]);

        // Recovery snapshots BEFORE shuffle preserve ONLY owner's personal knowledge.
        string snapABefore = host.GetSnapshotJson(PlayerId.A);
        string snapBBefore = host.GetSnapshotJson(PlayerId.B);

        Assert.Contains(handSecretA, snapABefore);
        Assert.Contains(preShuffle0, snapABefore);
        Assert.DoesNotContain(handSecretB, snapABefore);
        Assert.DoesNotContain(preShuffle1, snapABefore);
        Assert.DoesNotContain(preShuffle2, snapABefore);

        Assert.Contains(handSecretB, snapBBefore);
        Assert.Contains(preShuffle2, snapBBefore);
        Assert.DoesNotContain(handSecretA, snapBBefore);
        Assert.DoesNotContain(preShuffle0, snapBBefore);
        Assert.DoesNotContain(preShuffle1, snapBBefore);

        var preSnapA = ViewProjector.CreateSnapshot(host.State, PlayerId.A);
        int preBoardVersion = preSnapA.BoardVersion;
        string preFingerprint = preSnapA.BoardFingerprint;
        string[] preGlassIds = preSnapA.Board.Select(b => b.GlassId).ToArray();

        // Apply Shuffle: clears PersonalKnownGlasses, increments BoardVersion, regenerates public glass IDs, closes c7 and opens c8.
        var reopened = host.ApplyShuffle(
            newGlassSecrets: [postShuffle0, postShuffle1, postShuffle2],
            boardFingerprint: "b_shuffled_v2");

        Assert.NotNull(reopened);
        Assert.Equal("c8", reopened!.Choice);
        Assert.Equal(ChoiceState.Closed, host.State.ChoiceHistory[new ChoiceKey("m1", 7, "c7")].State);
        Assert.Empty(host.State.Players[PlayerId.A].PersonalKnownGlasses);
        Assert.Empty(host.State.Players[PlayerId.B].PersonalKnownGlasses);

        // Old choice c7 is rejected after shuffle.
        var oldChoiceRes = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""");
        Assert.False(oldChoiceRes.Accepted);

        // Verify boardVersion, boardFingerprint, and all public glassIds changed after shuffle.
        var postSnapA = ViewProjector.CreateSnapshot(host.State, PlayerId.A);
        var postSnapB = ViewProjector.CreateSnapshot(host.State, PlayerId.B);
        Assert.Equal(preBoardVersion + 1, postSnapA.BoardVersion);
        Assert.Equal(postSnapA.BoardVersion, postSnapB.BoardVersion);
        Assert.NotEqual(preFingerprint, postSnapA.BoardFingerprint);
        Assert.Equal("b_shuffled_v2", postSnapA.BoardFingerprint);

        string[] postGlassIdsA = postSnapA.Board.Select(b => b.GlassId).ToArray();
        string[] postGlassIdsB = postSnapB.Board.Select(b => b.GlassId).ToArray();
        Assert.Equal(postGlassIdsA, postGlassIdsB);
        foreach (var oldId in preGlassIds)
        {
            Assert.DoesNotContain(oldId, postGlassIdsA);
        }

        // Recovery snapshots AFTER shuffle must contain ZERO glass secrets (neither old nor new) and ZERO opponent hand secrets.
        string snapAAfterShuffle = host.GetSnapshotJson(PlayerId.A);
        string snapBAfterShuffle = host.GetSnapshotJson(PlayerId.B);

        string[] allGlassSecrets = [preShuffle0, preShuffle1, preShuffle2, postShuffle0, postShuffle1, postShuffle2];
        foreach (var secret in allGlassSecrets)
        {
            Assert.DoesNotContain(secret, snapAAfterShuffle);
            Assert.DoesNotContain(secret, snapBAfterShuffle);
        }

        Assert.Contains(handSecretA, snapAAfterShuffle);
        Assert.DoesNotContain(handSecretB, snapAAfterShuffle);
        Assert.Contains(handSecretB, snapBAfterShuffle);
        Assert.DoesNotContain(handSecretA, snapBAfterShuffle);
    }

    // IAM-10: End-to-end TwoCopySession (Host A + Guest B over two spools and TCP JSONL)
    [Fact]
    public void IAM10_TwoCopySession_BridgePlayerChecked_Shuffle_AndRecoverySnapshots_PreserveT07()
    {
        const string handSecretA = "CANARY_TC_HAND_A";
        const string handSecretB = "CANARY_TC_HAND_B";
        const string glass0 = "CANARY_TC_G0_BEER";
        const string glass1 = "CANARY_TC_G1_VODKA";
        const string glass2 = "CANARY_TC_G2_WATER";
        const string shuffled0 = "CANARY_TC_SHUF_0_SAKE";
        const string shuffled1 = "CANARY_TC_SHUF_1_WINE";
        const string shuffled2 = "CANARY_TC_SHUF_2_SOJU";

        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam10_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam10_b_" + Guid.NewGuid().ToString("N"));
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

            // 1. Copy A performs local CheckGlassAlcohol on slot 0 -> BridgePlayerChecked in dirA.
            WriteAtomicToSidecar(dirA, "0001_check_a", BridgeProtocolJson.Serialize(new BridgePlayerCheckedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgePlayerChecked,
                Match: "m1",
                Turn: 7,
                Choice: "c7",
                Slot: 0,
                Glass: "BP_Glass_C_A0",
                BoardHash: "h_pre")));

            Assert.True(PumpUntil(host, guest, () => guest.ReceivedGlassChecked.Count == 1));

            // Guest B received ONLY the fact of A's check (RevealedContent == null).
            var checkEventAOnGuest = guest.ReceivedGlassChecked[0];
            Assert.Equal("A", checkEventAOnGuest.Actor);
            Assert.Equal(0, checkEventAOnGuest.Slot);
            Assert.Equal(12, checkEventAOnGuest.Seq);
            Assert.Null(checkEventAOnGuest.RevealedContent);

            // Host A knows glass0.
            Assert.Equal(glass0, host.Engine.State.Players[PlayerId.A].PersonalKnownGlasses[0]);

            // 2. Copy B performs local CheckGlassAlcohol on slot 2 -> BridgePlayerChecked in dirB -> CheckGlass over TCP.
            WriteAtomicToSidecar(dirB, "0001_check_b", BridgeProtocolJson.Serialize(new BridgePlayerCheckedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgePlayerChecked,
                Match: "m1",
                Turn: 7,
                Choice: "c7",
                Slot: 2,
                Glass: "BP_Glass_C_B2",
                BoardHash: "h_pre")));

            Assert.True(PumpUntil(host, guest, () => guest.ReceivedGlassChecked.Count == 2));

            // Guest B received its own check WITH revealedContent == glass2.
            var checkEventBOnGuest = guest.ReceivedGlassChecked[1];
            Assert.Equal("B", checkEventBOnGuest.Actor);
            Assert.Equal(2, checkEventBOnGuest.Slot);
            Assert.Equal(13, checkEventBOnGuest.Seq);
            Assert.Equal(glass2, checkEventBOnGuest.RevealedContent);

            // Host A's outbox for B's check must NOT contain glass2!
            var hostOutboxChecked = host.Engine.GetMessagesFor(PlayerId.A)
                .Where(m => ProtocolJson.PeekMessageType(m) == ProtocolConstants.TypeGlassChecked)
                .ToList();
            Assert.Equal(2, hostOutboxChecked.Count);
            Assert.Contains(glass0, hostOutboxChecked[0]);
            Assert.DoesNotContain(glass2, hostOutboxChecked[1]);
            Assert.DoesNotContain("revealedContent", hostOutboxChecked[1]);

            // 3. Recovery snapshot BEFORE shuffle sent to Guest B.
            Assert.True(host.SendSnapshotToGuest());
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedSnapshots.Count == 1));
            string guestSnapBefore = guest.ReceivedSnapshots[0];
            Assert.Contains(glass2, guestSnapBefore);
            Assert.Contains(handSecretB, guestSnapBefore);
            Assert.DoesNotContain(glass0, guestSnapBefore);
            Assert.DoesNotContain(glass1, guestSnapBefore);
            Assert.DoesNotContain(handSecretA, guestSnapBefore);

            // 4. Shuffle occurs -> resets personal knowledge, updates boardVersion/glassIds, reopens choice c8.
            var reopened = host.TriggerShuffle([shuffled0, shuffled1, shuffled2], boardFingerprint: "h_post_shuffle");
            Assert.NotNull(reopened);
            Assert.Equal("c8", reopened!.Choice);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c8" }));

            // 5. Recovery snapshot AFTER shuffle sent to Guest B.
            Assert.True(host.SendSnapshotToGuest());
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedSnapshots.Count == 2));

            string guestSnapAfter = guest.ReceivedSnapshots[1];
            string hostSnapAfter = host.Engine.GetSnapshotJson(PlayerId.A);

            foreach (var secret in new[] { glass0, glass1, glass2, shuffled0, shuffled1, shuffled2 })
            {
                Assert.DoesNotContain(secret, guestSnapAfter);
                Assert.DoesNotContain(secret, hostSnapAfter);
            }

            Assert.DoesNotContain(handSecretA, guestSnapAfter);
            Assert.DoesNotContain(handSecretB, hostSnapAfter);

            // Verify wire lines sent to Guest B never leaked A's secrets or unchecked glasses.
            string allWireToB = string.Join("\n", host.SentToGuestWireLines);
            Assert.DoesNotContain(handSecretA, allWireToB);
            Assert.DoesNotContain(glass0, allWireToB);
            Assert.DoesNotContain(glass1, allWireToB);
            Assert.DoesNotContain(shuffled0, allWireToB);
            Assert.DoesNotContain(shuffled1, allWireToB);
            Assert.DoesNotContain(shuffled2, allWireToB);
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
