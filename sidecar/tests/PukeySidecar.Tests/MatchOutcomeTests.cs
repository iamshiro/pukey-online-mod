using System.Net;
using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class MatchOutcomeTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // IAM-13 (1): Winner A (B busts) & Winner B (A busts), including exact AlcoholCurrent == AlcoholMax threshold.
    [Fact]
    public void IAM13_WinnerA_And_WinnerB_ComputedDeterministically_WithSingleMatchEndedAndT07Snapshot()
    {
        const string secretHandA = "CANARY_HAND_A_IAM13";
        const string secretHandB = "CANARY_HAND_B_IAM13";
        const string secretGlass = "CANARY_GLASS_IAM13";

        // Case 1: B busts (18/16), A safe (9/16) -> WinnerA / BustB.
        var stateAWin = new MatchState("m1", turn: 4, initialSeq: 14, [secretGlass, "g1", "g2"]);
        stateAWin.Players[PlayerId.A].Hand.Add(secretHandA);
        stateAWin.Players[PlayerId.B].Hand.Add(secretHandB);
        var hostAWin = new HostEngine(stateAWin, new SimulatedBridge());

        var evAWin = hostAWin.ApplyTurnResolved(
            alcoholA: 9, alcoholMaxA: 16, bustedA: false,
            alcoholB: 18, alcoholMaxB: 16, bustedB: true);

        Assert.NotNull(evAWin);
        Assert.Equal(ProtocolConstants.TypeMatchEnded, evAWin!.Type);
        Assert.Equal(ProtocolConstants.OutcomeWinnerA, evAWin.Outcome);
        Assert.Equal(ProtocolConstants.ReasonBustB, evAWin.Reason);
        Assert.Equal(15, evAWin.Seq);
        Assert.Equal(15, hostAWin.State.Seq);
        Assert.Equal("MatchEnded", hostAWin.State.Phase);
        Assert.True(hostAWin.State.IsMatchEnded);

        // Published exactly once to both A and B.
        var msgsA = hostAWin.GetMessagesFor(PlayerId.A);
        var msgsB = hostAWin.GetMessagesFor(PlayerId.B);
        Assert.Single(msgsA);
        Assert.Single(msgsB);
        var parsedA = ProtocolJson.ParseMatchEnded(msgsA[0]);
        var parsedB = ProtocolJson.ParseMatchEnded(msgsB[0]);
        Assert.True(parsedA.IsValid);
        Assert.True(parsedB.IsValid);
        Assert.Equal(evAWin, parsedA.Value);
        Assert.Equal(evAWin, parsedB.Value);

        // Duplicate ApplyTurnResolved must be idempotent (no second MatchEnded, no seq bump).
        var duplicate = hostAWin.ApplyTurnResolved(9, 16, false, 18, 16, true);
        Assert.Equal(evAWin, duplicate);
        Assert.Equal(15, hostAWin.State.Seq);
        Assert.Single(hostAWin.GetMessagesFor(PlayerId.A));
        Assert.Single(hostAWin.GetMessagesFor(PlayerId.B));

        // StateSnapshot exposes matchEnded + outcome while preserving T07 isolation.
        string snapA = hostAWin.GetSnapshotJson(PlayerId.A);
        string snapB = hostAWin.GetSnapshotJson(PlayerId.B);
        using (var docA = JsonDocument.Parse(snapA))
        using (var docB = JsonDocument.Parse(snapB))
        {
            Assert.True(docA.RootElement.GetProperty("matchEnded").GetBoolean());
            Assert.Equal("WinnerA", docA.RootElement.GetProperty("outcome").GetString());
            Assert.True(docB.RootElement.GetProperty("matchEnded").GetBoolean());
            Assert.Equal("WinnerA", docB.RootElement.GetProperty("outcome").GetString());
        }
        Assert.DoesNotContain(secretHandB, snapA);
        Assert.DoesNotContain(secretHandA, snapB);
        Assert.DoesNotContain(secretGlass, snapA);
        Assert.DoesNotContain(secretGlass, snapB);

        // Case 2: A hits exact AlcoholMax (16/16, even if bustedA flag is false) -> WinnerB / BustA.
        var stateBWin = new MatchState("m2", turn: 3, initialSeq: 8);
        var hostBWin = new HostEngine(stateBWin, new SimulatedBridge());

        var evBWin = hostBWin.ApplyTurnResolved(
            alcoholA: 16, alcoholMaxA: 16, bustedA: false,
            alcoholB: 10, alcoholMaxB: 16, bustedB: false);

        Assert.NotNull(evBWin);
        Assert.Equal(ProtocolConstants.OutcomeWinnerB, evBWin!.Outcome);
        Assert.Equal(ProtocolConstants.ReasonBustA, evBWin.Reason);
        Assert.Equal(9, evBWin.Seq);
        Assert.True(hostBWin.State.Players[PlayerId.A].IsBusted);
        Assert.False(hostBWin.State.Players[PlayerId.B].IsBusted);
        Assert.Equal("MatchEnded", hostBWin.State.Phase);
    }

    // IAM-13 (2): Dedicated test for simultaneous bust -> Draw (SimultaneousBust), both sides agree on outcome & seq.
    [Fact]
    public void IAM13_SimultaneousBust_EndsInDraw_BothSidesAgreeOnOutcomeAndSeq()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam13_draw_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam13_draw_b_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dirA);
        Directory.CreateDirectory(dirB);

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: "m_draw",
                turn: 3,
                initialSeq: 10,
                ipcDir: dirA,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true);

            host.Start();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c1" }));

            // Both A and B reach/exceed AlcoholMax on the same turn (A=16/16, B=18/16).
            WriteAtomicToSidecar(dirA, "0001_resolved_host", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: "m_draw",
                Turn: 3,
                Choice: "c1",
                Phase: "BustBoth",
                PlayerAlcohol: 16,
                PlayerAlcoholMax: 16,
                BartenderAlcohol: 18,
                BartenderAlcoholMax: 16,
                PlayerBusted: true,
                BartenderBusted: true)));

            // Guest reports mirrored resolution (Player=B=18/16, Bartender=A=16/16).
            WriteAtomicToSidecar(dirB, "0001_resolved_guest", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: "m_draw",
                Turn: 3,
                Choice: "c1",
                Phase: "BustBoth",
                PlayerAlcohol: 18,
                PlayerAlcoholMax: 16,
                BartenderAlcohol: 16,
                BartenderAlcoholMax: 16,
                PlayerBusted: true,
                BartenderBusted: true)));

            Assert.True(PumpUntil(host, guest, () =>
                host.MatchEnded is not null &&
                guest.ReceivedMatchEnded is not null &&
                host.LastComparison is not null));

            Assert.Equal(ProtocolConstants.OutcomeDraw, host.MatchEnded!.Outcome);
            Assert.Equal(ProtocolConstants.ReasonSimultaneousBust, host.MatchEnded.Reason);
            Assert.Equal(ProtocolConstants.OutcomeDraw, guest.ReceivedMatchEnded!.Outcome);
            Assert.Equal(ProtocolConstants.ReasonSimultaneousBust, guest.ReceivedMatchEnded.Reason);
            Assert.Equal(1, guest.ReceivedMatchEndedCount);
            Assert.Equal(11, host.Engine.State.Seq);
            Assert.Equal(11, guest.LastSeq);
            Assert.Equal("MatchEnded", host.Engine.State.Phase);
            Assert.Equal("MatchEnded", guest.LastPhase);

            var agreement = MatchOutcomeFormatter.VerifyAgreement(host, guest);
            Assert.True(agreement.IsAgreed, agreement.Summary);
            Assert.Contains("Ничья", agreement.Summary);
            Assert.True(host.LastComparison!.IsMatch, host.LastComparison.Summary);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    // IAM-13 (3): Late commands after MatchEnded are rejected without bumping seq or invoking bridge.
    [Fact]
    public void IAM13_LateCommandsAfterMatchEnded_AreRejectedWithoutChangingSeqOrCallingBridge()
    {
        var state = new MatchState("m_closed", turn: 5, initialSeq: 20);
        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge);
        host.OpenChoice("c20", PlayerId.B, [0, 1, 2]);

        var ended = host.ApplyTurnResolved(
            alcoholA: 8, alcoholMaxA: 16, bustedA: false,
            alcoholB: 17, alcoholMaxB: 16, bustedB: true);

        Assert.NotNull(ended);
        int finalSeq = host.State.Seq;
        Assert.Equal(21, finalSeq);
        Assert.Equal("MatchEnded", host.State.Phase);
        Assert.Equal(ChoiceState.Closed, host.State.ActiveChoice!.State);

        var chooseLate = host.HandleChooseGlass(
            PlayerId.B,
            """{"v":0,"type":"ChooseGlass","match":"m_closed","turn":5,"choice":"c20","slot":1}""");
        Assert.False(chooseLate.Accepted);
        Assert.Equal("match_ended", chooseLate.Reason);

        var checkLate = host.HandleCheckGlass(
            PlayerId.A,
            """{"v":0,"type":"CheckGlass","match":"m_closed","turn":5,"slot":0}""");
        Assert.False(checkLate.Accepted);
        Assert.Equal("match_ended", checkLate.Reason);

        var twoHandsLate = host.HandleUseTwoHands(
            PlayerId.B,
            """{"v":0,"type":"UseTwoHands","match":"m_closed","turn":5}""");
        Assert.False(twoHandsLate.Accepted);
        Assert.Equal("match_ended", twoHandsLate.Reason);

        var perkLate = host.HandleUseDemonLiver(
            PlayerId.A,
            """{"v":0,"type":"UseDemonLiver","match":"m_closed","turn":5,"level":1}""");
        Assert.False(perkLate.Accepted);
        Assert.Equal("match_ended", perkLate.Reason);

        var ruleLate = host.ActivateGlobalRule(GlobalRuleState.TrickTaxRuleId);
        Assert.False(ruleLate.Accepted);
        Assert.Equal("match_ended", ruleLate.Reason);

        Assert.Throws<InvalidOperationException>(() => host.OpenChoice("c21", PlayerId.A, [0, 1, 2]));
        Assert.Throws<InvalidOperationException>(() => host.ApplyShuffle());

        Assert.Equal(0, bridge.CallCount);
        Assert.Equal(finalSeq, host.State.Seq);
    }

    // IAM-13 (4): Host swap — two full consecutive runs (Run 1: PC1 hosts as A; Run 2: PC2 hosts as A).
    // Both sides agree on outcome and final seq in both runs.
    [Fact]
    public void IAM13_HostSwap_TwoConsecutiveFullRuns_BothSidesAgreeOnOutcomeAndFinalSeq()
    {
        // Run 1: PC1 is Host (A), PC2 is Guest (B) -> Guest B busts -> WinnerA.
        var run1 = RunFullTwoCopyMatchToOutcome(
            matchId: "m_run1_host_pc1",
            alcoholA: 9,
            maxA: 16,
            bustedA: false,
            alcoholB: 18,
            maxB: 16,
            bustedB: true);

        Assert.Equal(ProtocolConstants.OutcomeWinnerA, run1.HostOutcome);
        Assert.Equal(ProtocolConstants.OutcomeWinnerA, run1.GuestOutcome);
        Assert.Equal(run1.HostFinalSeq, run1.GuestFinalSeq);
        Assert.True(run1.Agreement.IsAgreed, run1.Agreement.Summary);
        Assert.True(run1.TurnComparison.IsMatch, run1.TurnComparison.Summary);

        // Run 2 (Host Swap): PC2 is now Host (A), PC1 is Guest (B) -> Host A busts -> WinnerB.
        var run2 = RunFullTwoCopyMatchToOutcome(
            matchId: "m_run2_host_pc2",
            alcoholA: 16,
            maxA: 16,
            bustedA: true,
            alcoholB: 11,
            maxB: 16,
            bustedB: false);

        Assert.Equal(ProtocolConstants.OutcomeWinnerB, run2.HostOutcome);
        Assert.Equal(ProtocolConstants.OutcomeWinnerB, run2.GuestOutcome);
        Assert.Equal(run2.HostFinalSeq, run2.GuestFinalSeq);
        Assert.True(run2.Agreement.IsAgreed, run2.Agreement.Summary);
        Assert.True(run2.TurnComparison.IsMatch, run2.TurnComparison.Summary);
    }

    private static (string HostOutcome, string GuestOutcome, int HostFinalSeq, int GuestFinalSeq, MatchOutcomeAgreement Agreement, TurnResolutionComparison TurnComparison)
        RunFullTwoCopyMatchToOutcome(
            string matchId,
            int alcoholA,
            int maxA,
            bool bustedA,
            int alcoholB,
            int maxB,
            bool bustedB)
    {
        string dirHost = Path.Combine(Path.GetTempPath(), $"pukey_iam13_{matchId}_h_" + Guid.NewGuid().ToString("N"));
        string dirGuest = Path.Combine(Path.GetTempPath(), $"pukey_iam13_{matchId}_g_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dirHost);
        Directory.CreateDirectory(dirGuest);

        try
        {
            using var host = new TwoCopyHostSession(
                matchId: matchId,
                turn: 0,
                initialSeq: 0,
                ipcDir: dirHost,
                bindAddress: IPAddress.Loopback,
                port: 0,
                clearSpool: true);

            host.Start();
            host.OpenInitialChoice("c1", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirGuest, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c1" }));

            // Turn 0: Guest B selects slot 1, Host A selects slot 2.
            Assert.True(guest.SendChooseGlass(1));
            WriteAtomicToSidecar(dirHost, "0001_ready_b", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, matchId, 0, "h_fam_1", [0, 1, 2], 0, "h0")));
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirHost) is not null));
            WriteAtomicToSidecar(dirHost, "0002_conf_b", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, matchId, 0, "h_fam_1", 1, "G1", true)));

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequested is { Choice: "c2", Actor: "A" }));

            WriteAtomicToSidecar(dirGuest, "0001_ready_a", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, matchId, 0, "g_fam_1", [0, 2], 1, "h0")));
            Assert.True(PumpUntil(host, guest, () => guest.PendingBridgeReady is { Choice: "g_fam_1" }));

            Assert.True(host.SubmitLocalPlayerASelection(2).Accepted);
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirGuest) is not null));
            WriteAtomicToSidecar(dirGuest, "0002_conf_a", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, matchId, 0, "g_fam_1", 2, "G2", true)));

            Assert.True(PumpUntil(host, guest, () => guest.ReceivedGlassSelected.Count == 2 && guest.LocalConfirmedCount == 1));

            // Turn 0 resolves with bust -> MatchEnded.
            WriteAtomicToSidecar(dirHost, "0003_resolved_host", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: matchId,
                Turn: 0,
                Choice: "c2",
                Phase: "TurnResolved",
                PlayerAlcohol: alcoholA,
                PlayerAlcoholMax: maxA,
                BartenderAlcohol: alcoholB,
                BartenderAlcoholMax: maxB,
                PlayerBusted: bustedA,
                BartenderBusted: bustedB)));

            // Guest reports mirrored drinker status (Player=B, Bartender=A).
            WriteAtomicToSidecar(dirGuest, "0003_resolved_guest", BridgeProtocolJson.Serialize(new BridgeTurnResolvedMessage(
                V: 0,
                Type: BridgeProtocolConstants.TypeBridgeTurnResolved,
                Match: matchId,
                Turn: 0,
                Choice: "c2",
                Phase: "TurnResolved",
                PlayerAlcohol: alcoholB,
                PlayerAlcoholMax: maxB,
                BartenderAlcohol: alcoholA,
                BartenderAlcoholMax: maxA,
                PlayerBusted: bustedB,
                BartenderBusted: bustedA)));

            Assert.True(PumpUntil(host, guest, () =>
                host.MatchEnded is not null &&
                guest.ReceivedMatchEnded is not null &&
                host.LastComparison is not null));

            // Late Guest command after MatchEnded is ignored without bumping seq.
            int seqBeforeLate = host.Engine.State.Seq;
            Assert.True(guest.SendChooseGlass(0));
            PumpUntil(host, guest, () => false, timeoutMs: 120);
            Assert.Equal(seqBeforeLate, host.Engine.State.Seq);
            Assert.Equal(seqBeforeLate, guest.LastSeq);
            Assert.Equal(1, guest.ReceivedMatchEndedCount);

            var agreement = MatchOutcomeFormatter.VerifyAgreement(host, guest);
            return (
                host.MatchEnded!.Outcome,
                guest.ReceivedMatchEnded!.Outcome,
                host.Engine.State.Seq,
                guest.LastSeq,
                agreement,
                host.LastComparison!);
        }
        finally
        {
            TryDeleteDir(dirHost);
            TryDeleteDir(dirGuest);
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
