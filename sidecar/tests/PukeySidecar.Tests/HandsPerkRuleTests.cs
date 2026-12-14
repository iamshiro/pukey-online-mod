using System.Net;
using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class HandsPerkRuleTests
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    // IAM-12 (1): Demon Liver changes ONLY the owner's AlcoholMax in both copies via mirrored BridgeSyncDrinkerStatus.
    [Fact]
    public void IAM12_DemonLiver_ChangesOnlyOwnerAlcoholMax_InBothCopies_AndMirrorsViaSyncDrinkerStatus()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam12_dl_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam12_dl_b_" + Guid.NewGuid().ToString("N"));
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
                clearSpool: true);

            // Start with equalized limits 16/16 for A and B.
            host.Engine.State.Players[PlayerId.A].AlcoholMax = 16;
            host.Engine.State.Players[PlayerId.B].AlcoholMax = 16;
            host.Engine.State.Players[PlayerId.A].DemonLiverCharges = 1;
            host.Engine.State.Players[PlayerId.B].DemonLiverCharges = 1;

            host.Start();
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c7" }));

            // Spoofed actor over connection A is rejected without changing limits or seq.
            var spoof = host.Engine.HandleUseDemonLiver(
                PlayerId.A,
                """{"v":0,"type":"UseDemonLiver","match":"m1","turn":7,"level":1,"actor":"B"}""");
            Assert.False(spoof.Accepted);
            Assert.Equal("wrong_connection_actor", spoof.Reason);
            Assert.Equal(16, host.Engine.State.Players[PlayerId.A].AlcoholMax);
            Assert.Equal(16, host.Engine.State.Players[PlayerId.B].AlcoholMax);
            Assert.Equal(11, host.Engine.State.Seq);

            // 1. Host A activates Demon Liver level 1 (+4): A becomes 20, B stays 16.
            var resA = host.SubmitLocalPlayerAUseDemonLiver(level: 1);
            Assert.True(resA.Accepted);
            Assert.Equal(12, host.Engine.State.Seq);
            Assert.Equal(20, host.Engine.State.Players[PlayerId.A].AlcoholMax);
            Assert.Equal(16, host.Engine.State.Players[PlayerId.B].AlcoholMax);
            Assert.Equal(1, host.Engine.State.Players[PlayerId.A].DemonLiverLevel);
            Assert.Equal(0, host.Engine.State.Players[PlayerId.B].DemonLiverLevel);

            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedPerkActivated.Count == 1 &&
                guest.LastSyncDrinkerStatus is { Phase: "PerkUpdated" }));

            var perkEvA = guest.ReceivedPerkActivated[0];
            Assert.Equal("A", perkEvA.Actor);
            Assert.Equal("DemonLiver", perkEvA.Perk);
            Assert.Equal(4, perkEvA.AlcoholMaxDelta);
            Assert.Equal(20, perkEvA.NewAlcoholMax);

            // Guest Copy B receives mirrored BridgeSyncDrinkerStatus: Player(B)=16, Bartender(A)=20.
            string? guestSyncJson1 = PopNextToBridge(dirB);
            Assert.NotNull(guestSyncJson1);
            var guestSync1 = BridgeProtocolJson.ParseSyncDrinkerStatus(guestSyncJson1!).Value!;
            Assert.Equal(16, guestSync1.PlayerAlcoholMax);     // B unchanged!
            Assert.Equal(20, guestSync1.BartenderAlcoholMax);  // A updated!

            // 2. Guest B activates Demon Liver level 2 (+8): B becomes 24, A stays 20.
            Assert.True(guest.SendUseDemonLiver(level: 2));
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedPerkActivated.Count == 2));

            Assert.Equal(13, host.Engine.State.Seq);
            Assert.Equal(20, host.Engine.State.Players[PlayerId.A].AlcoholMax);
            Assert.Equal(24, host.Engine.State.Players[PlayerId.B].AlcoholMax);
            Assert.Equal(2, host.Engine.State.Players[PlayerId.B].DemonLiverLevel);

            // Host Copy A bridge receives BridgeSyncDrinkerStatus: Player(A)=20, Bartender(B)=24.
            string? hostSyncJson = PopNextToBridge(dirA);
            Assert.NotNull(hostSyncJson);
            var hostSync = BridgeProtocolJson.ParseSyncDrinkerStatus(hostSyncJson!).Value!;
            Assert.Equal(20, hostSync.PlayerAlcoholMax);       // A unchanged!
            Assert.Equal(24, hostSync.BartenderAlcoholMax);    // B updated!

            // Guest Copy B bridge receives mirrored BridgeSyncDrinkerStatus: Player(B)=24, Bartender(A)=20.
            string? guestSyncJson2 = null;
            Assert.True(PumpUntil(host, guest, () => (guestSyncJson2 ??= PopNextToBridge(dirB)) is not null));
            var guestSync2 = BridgeProtocolJson.ParseSyncDrinkerStatus(guestSyncJson2!).Value!;
            Assert.Equal(24, guestSync2.PlayerAlcoholMax);     // B updated!
            Assert.Equal(20, guestSync2.BartenderAlcoholMax);  // A unchanged!

            // Snapshots reflect separated limits accurately.
            var snapA = ViewProjector.CreateSnapshot(host.Engine.State, PlayerId.A);
            var snapB = ViewProjector.CreateSnapshot(host.Engine.State, PlayerId.B);
            Assert.Equal(20, snapA.OwnAlcoholMax);
            Assert.Equal(24, snapA.OpponentAlcoholMax);
            Assert.Equal(24, snapB.OwnAlcoholMax);
            Assert.Equal(20, snapB.OpponentAlcoholMax);
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    // IAM-12 (2): Global rule (TrickTax) is activated once by Host and triggers exactly once per side per turn without guest double-count.
    [Fact]
    public void IAM12_GlobalRule_TrickTax_ActivatesOnce_AndTriggersExactlyOncePerSide_WithoutGuestDoubleCount()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam12_gr_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam12_gr_b_" + Guid.NewGuid().ToString("N"));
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
                clearSpool: true);

            host.Engine.State.Players[PlayerId.A].AlcoholCurrent = 2;
            host.Engine.State.Players[PlayerId.A].AlcoholMax = 16;
            host.Engine.State.Players[PlayerId.B].AlcoholCurrent = 3;
            host.Engine.State.Players[PlayerId.B].AlcoholMax = 16;
            host.Engine.EnforceTrickAlcoholCost = true;

            host.Start();
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c7" }));

            // Host activates TrickTax once (seq: 11 -> 12).
            var ruleRes1 = host.ActivateGlobalRule(GlobalRuleState.TrickTaxRuleId, taxAlcohol: 1);
            Assert.True(ruleRes1.Accepted);
            Assert.Equal(12, host.Engine.State.Seq);

            // Second activation of the same rule is rejected without changing seq.
            var ruleRes2 = host.ActivateGlobalRule(GlobalRuleState.TrickTaxRuleId, taxAlcohol: 1);
            Assert.False(ruleRes2.Accepted);
            Assert.Equal("rule_already_active", ruleRes2.Reason);
            Assert.Equal(12, host.Engine.State.Seq);

            Assert.True(PumpUntil(host, guest, () => guest.ReceivedGlobalRuleActivated.Count == 1));
            Assert.Equal(GlobalRuleState.TrickTaxRuleId, guest.ReceivedGlobalRuleActivated[0].Rule);

            // Player A uses CheckGlass (slot 0) -> triggers TrickTax ONCE for A (alcohol: 2 -> 3).
            Assert.True(host.SubmitLocalPlayerACheck(0).Accepted);
            Assert.Equal(3, host.Engine.State.Players[PlayerId.A].AlcoholCurrent);

            // Player A uses TwoHands in the SAME turn -> must NOT trigger TrickTax a second time for A!
            Assert.True(host.SubmitLocalPlayerAUseTwoHands().Accepted);
            Assert.Equal(3, host.Engine.State.Players[PlayerId.A].AlcoholCurrent);

            // Guest B uses CheckGlass (slot 1) -> triggers TrickTax ONCE for B (alcohol: 3 -> 4).
            Assert.True(guest.SendCheckGlass(1));
            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassChecked.Count == 2 &&
                guest.ReceivedGlobalRuleTriggered.Count == 2));
            Assert.Equal(4, host.Engine.State.Players[PlayerId.B].AlcoholCurrent);

            // Guest B uses TwoHands in the SAME turn -> must NOT trigger TrickTax a second time for B!
            Assert.True(guest.SendUseTwoHands());
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedTwoHandsActivated.Count == 2));
            Assert.Equal(4, host.Engine.State.Players[PlayerId.B].AlcoholCurrent);

            // Exactly 1 GlobalRuleTriggered for A and 1 for B (no double-counting!).
            Assert.Equal(2, guest.ReceivedGlobalRuleTriggered.Count);
            Assert.Single(guest.ReceivedGlobalRuleTriggered, e => e.Actor == "A" && e.AlcoholDelta == 1 && e.NewAlcohol == 3);
            Assert.Single(guest.ReceivedGlobalRuleTriggered, e => e.Actor == "B" && e.AlcoholDelta == 1 && e.NewAlcohol == 4);

            // Authoritative mirrored status on Guest matches Host with zero double-count.
            Assert.NotNull(guest.LastSyncDrinkerStatus);
            Assert.Equal(4, guest.LastSyncDrinkerStatus!.PlayerAlcohol);     // B = 4 (3 + 1)
            Assert.Equal(3, guest.LastSyncDrinkerStatus.BartenderAlcohol);   // A = 3 (2 + 1)
        }
        finally
        {
            TryDeleteDir(dirA);
            TryDeleteDir(dirB);
        }
    }

    // IAM-12 (3): RequiredAlcohol enforcement + T07 hand and closed glass isolation across events and snapshots.
    [Fact]
    public void IAM12_RequiredAlcohol_EnforcesTrickCost_AndPreservesT07HandIsolation()
    {
        const string handSecretA = "CANARY_HAND_A_IAM12";
        const string handSecretB = "CANARY_HAND_B_IAM12";
        const string glassSecret0 = "CANARY_GLASS_0_IAM12";
        const string glassSecret1 = "CANARY_GLASS_1_IAM12";
        const string glassSecret2 = "CANARY_GLASS_2_IAM12";

        var state = new MatchState("m1", turn: 7, initialSeq: 11, [glassSecret0, glassSecret1, glassSecret2]);
        state.Players[PlayerId.A].Hand.Add(handSecretA);
        state.Players[PlayerId.B].Hand.Add(handSecretB);
        state.Players[PlayerId.A].AlcoholCurrent = 0;
        state.Players[PlayerId.A].AlcoholMax = 16;
        state.Players[PlayerId.B].AlcoholCurrent = 0;
        state.Players[PlayerId.B].AlcoholMax = 16;

        var bridge = new SimulatedBridge();
        var host = new HostEngine(state, bridge)
        {
            EnforceTrickAlcoholCost = true,
        };
        host.OpenChoice("c7", PlayerId.B, [0, 1, 2]);

        // At AlcoholCurrent = 0: CheckGlass (cost 1) and TwoHands (cost 2) are rejected, DemonLiver (cost 0) is accepted.
        var chk0 = host.HandleCheckGlass(PlayerId.A, """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""");
        Assert.False(chk0.Accepted);
        Assert.Equal("insufficient_alcohol", chk0.Reason);

        var th0 = host.HandleUseTwoHands(PlayerId.A, """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(th0.Accepted);
        Assert.Equal("insufficient_alcohol", th0.Reason);
        Assert.Equal(11, host.State.Seq);

        var dl0 = host.HandleUseDemonLiver(PlayerId.A, """{"v":0,"type":"UseDemonLiver","match":"m1","turn":7,"level":1}""");
        Assert.True(dl0.Accepted);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(20, host.State.Players[PlayerId.A].AlcoholMax);
        Assert.Equal(16, host.State.Players[PlayerId.B].AlcoholMax);

        // At AlcoholCurrent = 1: CheckGlass succeeds, TwoHands (cost 2) still rejected.
        state.Players[PlayerId.A].AlcoholCurrent = 1;
        var chk1 = host.HandleCheckGlass(PlayerId.A, """{"v":0,"type":"CheckGlass","match":"m1","turn":7,"slot":0}""");
        Assert.True(chk1.Accepted);
        var th1 = host.HandleUseTwoHands(PlayerId.A, """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(th1.Accepted);
        Assert.Equal("insufficient_alcohol", th1.Reason);

        // Activate TrickTax with requiredAlcoholAddition = 1 -> TwoHands now requires 2 + 1 = 3.
        Assert.True(host.ActivateGlobalRule(GlobalRuleState.TrickTaxRuleId, taxAlcohol: 1, requiredAlcoholAddition: 1).Accepted);
        state.Players[PlayerId.A].AlcoholCurrent = 2;
        var th2WithTax = host.HandleUseTwoHands(PlayerId.A, """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.False(th2WithTax.Accepted);
        Assert.Equal("insufficient_alcohol", th2WithTax.Reason);

        state.Players[PlayerId.A].AlcoholCurrent = 3;
        var th3WithTax = host.HandleUseTwoHands(PlayerId.A, """{"v":0,"type":"UseTwoHands","match":"m1","turn":7}""");
        Assert.True(th3WithTax.Accepted);

        // Verify T07 isolation in actual serialized JSON snapshots and events for both A and B.
        string snapA = host.GetSnapshotJson(PlayerId.A);
        string snapB = host.GetSnapshotJson(PlayerId.B);

        Assert.Contains(handSecretA, snapA);
        Assert.DoesNotContain(handSecretB, snapA);
        Assert.Contains(glassSecret0, snapA); // A personally checked slot 0
        Assert.DoesNotContain(glassSecret1, snapA);
        Assert.DoesNotContain(glassSecret2, snapA);

        Assert.Contains(handSecretB, snapB);
        Assert.DoesNotContain(handSecretA, snapB);
        Assert.DoesNotContain(glassSecret0, snapB); // B must NOT see A's personal check!
        Assert.DoesNotContain(glassSecret1, snapB);
        Assert.DoesNotContain(glassSecret2, snapB);

        string eventsForA = string.Join("\n", host.GetMessagesFor(PlayerId.A));
        string eventsForB = string.Join("\n", host.GetMessagesFor(PlayerId.B));
        Assert.DoesNotContain(handSecretB, eventsForA);
        Assert.DoesNotContain(handSecretA, eventsForB);
        Assert.DoesNotContain(glassSecret0, eventsForB);
        Assert.DoesNotContain(glassSecret1, eventsForB);
        Assert.DoesNotContain(glassSecret2, eventsForB);
    }

    // IAM-12 (4): Both players activate Two Hands in the same turn on a 3-glass board -> no empty choice, no hang, no desync.
    [Fact]
    public void IAM12_BothPlayersUseTwoHands_OnThreeGlassBoard_ResolvesCleanlyWithoutEmptyChoiceOrDesync()
    {
        string dirA = Path.Combine(Path.GetTempPath(), "pukey_iam12_2h_a_" + Guid.NewGuid().ToString("N"));
        string dirB = Path.Combine(Path.GetTempPath(), "pukey_iam12_2h_b_" + Guid.NewGuid().ToString("N"));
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
                clearSpool: true);

            host.Start();
            host.OpenInitialChoice("c7", PlayerId.B, [0, 1, 2]);

            using var guest = new TwoCopyGuestSession(ipcDir: dirB, clearSpool: true);
            guest.Connect("127.0.0.1", host.BoundPort);
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c7" }));

            // BOTH A and B activate Two Hands up-front on the 3-glass board!
            Assert.True(host.SubmitLocalPlayerAUseTwoHands().Accepted);
            Assert.True(guest.SendUseTwoHands());
            Assert.True(PumpUntil(host, guest, () => guest.ReceivedTwoHandsActivated.Count == 2));
            Assert.True(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);
            Assert.True(host.Engine.State.Players[PlayerId.B].IsTwoHandsActive);
            Assert.Equal(13, host.Engine.State.Seq);

            // First acting player (B) takes 2 glasses: slot 1 (c7), then slot 0 (c8).
            Assert.True(guest.SendChooseGlass(1));
            WriteAtomicToSidecar(dirA, "0001_ready_1", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "a_fam_1", [0, 1, 2], 0, "h7")));
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirA) is not null));
            WriteAtomicToSidecar(dirA, "0002_conf_1", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "a_fam_1", 1, "G1", true)));

            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequestedForB is { Choice: "c8" }));
            Assert.Equal([0, 2], guest.LastChoiceRequestedForB!.Slots);

            Assert.True(guest.SendChooseGlass(0));
            WriteAtomicToSidecar(dirA, "0003_ready_2", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "a_fam_2", [0, 2], 1, "h7")));
            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirA) is not null));
            WriteAtomicToSidecar(dirA, "0004_conf_2", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "a_fam_2", 0, "G0", true)));

            // Second player (A) is guaranteed the remaining 1 slot [2] on c9, even though A also has TwoHands active.
            Assert.True(PumpUntil(host, guest, () => guest.LastChoiceRequested is { Choice: "c9", Actor: "A" }));
            Assert.Equal([2], guest.LastChoiceRequested!.Slots);
            Assert.True(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);

            WriteAtomicToSidecar(dirB, "0001_ready_a", BridgeProtocolJson.Serialize(new BridgeReadyMessage(
                0, BridgeProtocolConstants.TypeBridgeReady, "m1", 7, "b_fam_1", [2], 2, "h7")));
            Assert.True(PumpUntil(host, guest, () => guest.PendingBridgeReady is { Choice: "b_fam_1" }));

            // A picks last glass (slot 2) -> TwoHands extra choice cleared cleanly, NO empty choice, phase BothSelected.
            var selA = host.SubmitLocalPlayerASelection(2);
            Assert.True(selA.Accepted);
            Assert.False(host.Engine.State.Players[PlayerId.A].IsTwoHandsActive);
            Assert.False(host.Engine.State.Players[PlayerId.B].IsTwoHandsActive);
            Assert.Equal("BothSelected", host.Engine.State.Phase);
            Assert.Equal(ChoiceState.Closed, host.Engine.State.ActiveChoice!.State);

            Assert.True(PumpUntil(host, guest, () => PopNextToBridge(dirB) is not null));
            WriteAtomicToSidecar(dirB, "0002_conf_a", BridgeProtocolJson.Serialize(new BridgeConfirmedMessage(
                0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "b_fam_1", 2, "G2", true)));

            Assert.True(PumpUntil(host, guest, () =>
                guest.ReceivedGlassSelected.Count == 3 &&
                guest.LocalConfirmedCount == 1));

            // No empty ChoiceRequested anywhere, exact seq match between Host and Guest.
            Assert.DoesNotContain(guest.ReceivedChoiceRequested, c => c.Slots.Length == 0);
            Assert.Equal(["c7", "c8", "c9"], guest.ReceivedChoiceRequested.Select(c => c.Choice).ToArray());
            Assert.Equal(host.Engine.State.Seq, guest.LastSeq);
            Assert.Equal(16, host.Engine.State.Seq);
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
