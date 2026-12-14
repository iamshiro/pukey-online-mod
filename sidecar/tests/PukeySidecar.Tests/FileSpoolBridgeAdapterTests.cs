using System.Text;
using System.Text.Json;
using PukeySidecar.Core;
using Xunit;

namespace PukeySidecar.Tests;

public sealed class FileSpoolBridgeAdapterTests : IDisposable
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);
    private readonly string _tempIpcDir;

    public FileSpoolBridgeAdapterTests()
    {
        _tempIpcDir = Path.Combine(Path.GetTempPath(), "pukey-ipc-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempIpcDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempIpcDir))
                Directory.Delete(_tempIpcDir, recursive: true);
        }
        catch (IOException)
        {
            // Best-effort cleanup of temp directory.
        }
    }

    private static void WriteAtomicToSidecar<T>(FileSpoolBridgeAdapter adapter, string fileName, T payload)
    {
        string tmp = Path.Combine(adapter.ToSidecarDirectory, fileName + ".tmp");
        string final = Path.Combine(adapter.ToSidecarDirectory, fileName + ".json");
        File.WriteAllText(tmp, BridgeProtocolJson.Serialize(payload), Utf8NoBom);
        File.Move(tmp, final, overwrite: true);
    }

    private static (HostEngine Host, FileSpoolBridgeAdapter Adapter, FakeClock Clock) CreateHarness(
        string ipcDir,
        TimeSpan? timeout = null)
    {
        var clock = new FakeClock(new DateTimeOffset(2026, 12, 14, 19, 0, 0, TimeSpan.Zero));
        var adapter = new FileSpoolBridgeAdapter(
            ipcRootDirectory: ipcDir,
            confirmationTimeout: timeout ?? TimeSpan.FromSeconds(5),
            clock: clock.GetUtcNow);
        var state = new MatchState("m1", turn: 7, initialSeq: 11);
        state.Board[2].SelectedBy = PlayerId.A;
        var host = new HostEngine(state, adapter);
        return (host, adapter, clock);
    }

    [Fact]
    public void AtomicDeliveryAndConfirmation_ProcessesReadyAndConfirmed_IgnoresTmpFiles()
    {
        var (host, adapter, _) = CreateHarness(_tempIpcDir);

        // Leave an unfinished .tmp file in to_sidecar/ — adapter must ignore it.
        string tmpOnlyPath = Path.Combine(adapter.ToSidecarDirectory, "0001_partial.tmp");
        File.WriteAllText(tmpOnlyPath, """{"v":0,"type":"BridgeReady",""", Utf8NoBom);

        WriteAtomicToSidecar(adapter, "0002_ready", new BridgeReadyMessage(
            V: 0,
            Type: BridgeProtocolConstants.TypeBridgeReady,
            Match: "m1",
            Turn: 7,
            Choice: "c7",
            Slots: [0, 1],
            Busy: 2,
            BoardHash: "hash_t7"));

        var readyOutcomes = adapter.PollAndProcess(host);
        Assert.Single(readyOutcomes);
        Assert.Equal("bridge_ready", readyOutcomes[0].Action);
        Assert.NotNull(adapter.LastReady);
        Assert.Equal("hash_t7", adapter.LastReady!.BoardHash);
        Assert.True(File.Exists(tmpOnlyPath)); // .tmp untouched
        Assert.Empty(Directory.GetFiles(adapter.ToSidecarDirectory, "*.json")); // .json consumed & deleted

        host.OpenChoice(adapter.LastReady.Choice, PlayerId.B, adapter.LastReady.Slots);

        const string chooseJson = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        var res = host.HandleChooseGlass(PlayerId.B, chooseJson);
        Assert.True(res.Accepted);
        Assert.Equal("reserved", res.Status);
        Assert.Equal(1, adapter.CallCount);
        Assert.Empty(host.EmittedGlassSelected);
        Assert.Equal(11, host.State.Seq);

        // Verify BridgeExecute was written atomically to to_bridge/ with no leftover .tmp files.
        Assert.Empty(Directory.GetFiles(adapter.ToBridgeDirectory, "*.tmp"));
        var outboundFiles = Directory.GetFiles(adapter.ToBridgeDirectory, "*.json");
        Assert.Single(outboundFiles);

        using var doc = JsonDocument.Parse(File.ReadAllText(outboundFiles[0], Utf8NoBom));
        Assert.Equal(0, doc.RootElement.GetProperty("v").GetInt32());
        Assert.Equal("BridgeExecute", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("m1", doc.RootElement.GetProperty("match").GetString());
        Assert.Equal(7, doc.RootElement.GetProperty("turn").GetInt32());
        Assert.Equal("c7", doc.RootElement.GetProperty("choice").GetString());
        Assert.Equal(1, doc.RootElement.GetProperty("slot").GetInt32());

        // Simulate bridge executing Select + K2_EndAbility and writing BridgeConfirmed.
        WriteAtomicToSidecar(adapter, "0003_confirmed", new BridgeConfirmedMessage(
            V: 0,
            Type: BridgeProtocolConstants.TypeBridgeConfirmed,
            Match: "m1",
            Turn: 7,
            Choice: "c7",
            Slot: 1,
            Glass: "BP_Glass_C_2147480001",
            Ended: true));

        var confirmOutcomes = adapter.PollAndProcess(host);
        Assert.Single(confirmOutcomes);
        Assert.Equal("confirmed", confirmOutcomes[0].Action);
        Assert.Equal(1, adapter.CallCount);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(12, host.State.Seq);
        Assert.Equal(1, host.EmittedGlassSelected[0].Slot);
        Assert.Null(adapter.PendingExecution);
    }

    [Fact]
    public void DuplicateCommandsAndDuplicateConfirmations_WriteSingleBridgeExecuteAndIncrementSeqOnce()
    {
        var (host, adapter, _) = CreateHarness(_tempIpcDir);
        host.OpenChoice("c7", PlayerId.B, [0, 1]);

        const string chooseSlot1 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        const string chooseSlot0 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":0}""";

        Assert.True(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);
        Assert.False(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);
        Assert.False(host.HandleChooseGlass(PlayerId.B, chooseSlot0).Accepted);

        // Only 1 BridgeExecute file in to_bridge/.
        Assert.Equal(1, adapter.CallCount);
        Assert.Single(Directory.GetFiles(adapter.ToBridgeDirectory, "*.json"));

        // Deliver duplicate BridgeConfirmed messages.
        WriteAtomicToSidecar(adapter, "0001_conf1", new BridgeConfirmedMessage(
            0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "c7", 1, "BP_Glass_C_1", true));
        WriteAtomicToSidecar(adapter, "0002_conf2", new BridgeConfirmedMessage(
            0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "c7", 1, "BP_Glass_C_1", true));

        var outcomes = adapter.PollAndProcess(host);
        Assert.Equal(2, outcomes.Count);
        Assert.Equal("confirmed", outcomes[0].Action);
        Assert.Equal("ignored_duplicate_confirmation", outcomes[1].Action);
        Assert.Equal(12, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);

        // Post-confirmation duplicate command must still not write another BridgeExecute.
        Assert.False(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);
        Assert.Equal(1, adapter.CallCount);
        Assert.Single(Directory.GetFiles(adapter.ToBridgeDirectory, "*.json"));
    }

    [Fact]
    public void TimeoutAndLostResponse_ReconcileExecuted_CompletesWithoutBlindRetry()
    {
        var (host, adapter, clock) = CreateHarness(_tempIpcDir, timeout: TimeSpan.FromSeconds(3));
        host.OpenChoice("c7", PlayerId.B, [0, 1]);

        const string chooseSlot1 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);
        Assert.Equal(1, adapter.CallCount);
        Assert.Equal(0, adapter.ReconcileCount);

        // Before timeout: still Reserved, no BridgeReconcile sent.
        clock.Advance(TimeSpan.FromSeconds(2));
        adapter.PollAndProcess(host);
        Assert.Equal(ChoiceState.Reserved, host.State.ActiveChoice!.State);
        Assert.Equal(0, adapter.ReconcileCount);

        // After timeout: transitions to Reconciling and writes BridgeReconcile (never a second BridgeExecute).
        clock.Advance(TimeSpan.FromSeconds(2));
        adapter.PollAndProcess(host);
        Assert.Equal(ChoiceState.Reconciling, host.State.ActiveChoice!.State);
        Assert.Equal("Reconciling", host.State.Phase);
        Assert.Equal(1, adapter.CallCount);
        Assert.Equal(1, adapter.ReconcileCount);

        // Verify to_bridge/ contains 1 BridgeExecute and 1 BridgeReconcile.
        var outbound = Directory.GetFiles(adapter.ToBridgeDirectory, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .Select(f => JsonDocument.Parse(File.ReadAllText(f, Utf8NoBom)).RootElement.GetProperty("type").GetString())
            .ToArray();
        Assert.Equal(["BridgeExecute", "BridgeReconcile"], outbound);

        // Duplicate command during Reconciling must not re-invoke bridge.
        var dup = host.HandleChooseGlass(PlayerId.B, chooseSlot1);
        Assert.False(dup.Accepted);
        Assert.Equal("ignored_duplicate", dup.Status);
        Assert.Equal(1, adapter.CallCount);

        // Bridge answers BridgeReconcileResult(executed, slot=1).
        WriteAtomicToSidecar(adapter, "0001_reconcile_exec", new BridgeReconcileResultMessage(
            0, BridgeProtocolConstants.TypeBridgeReconcileResult, "m1", 7, "c7", "executed", 1));

        var outcomes = adapter.PollAndProcess(host);
        Assert.Single(outcomes);
        Assert.Equal("reconciled_executed", outcomes[0].Action);
        Assert.Equal(ChoiceState.Closed, host.State.ActiveChoice!.State);
        Assert.Equal(12, host.State.Seq);
        Assert.Single(host.EmittedGlassSelected);
        Assert.Equal(1, host.EmittedGlassSelected[0].Slot);
        Assert.Equal(1, adapter.CallCount);
    }

    [Fact]
    public void TimeoutAndReconcileNotExecuted_ReopensNewChoiceWithoutIncrementingSeq()
    {
        var (host, adapter, clock) = CreateHarness(_tempIpcDir, timeout: TimeSpan.FromSeconds(2));
        host.OpenChoice("c7", PlayerId.B, [0, 1]);

        const string chooseSlot1 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);

        clock.Advance(TimeSpan.FromSeconds(3));
        adapter.PollAndProcess(host);
        Assert.Equal(ChoiceState.Reconciling, host.State.ActiveChoice!.State);
        Assert.Equal(1, adapter.ReconcileCount);

        WriteAtomicToSidecar(adapter, "0001_reconcile_not_exec", new BridgeReconcileResultMessage(
            0, BridgeProtocolConstants.TypeBridgeReconcileResult, "m1", 7, "c7", "not_executed", null));

        var outcomes = adapter.PollAndProcess(host);
        Assert.Single(outcomes);
        Assert.Equal("reconciled_not_executed", outcomes[0].Action);
        Assert.NotNull(outcomes[0].ReopenedChoice);
        Assert.Equal("c8", outcomes[0].ReopenedChoice!.Choice);
        Assert.Equal([0, 1], outcomes[0].ReopenedChoice!.Slots);
        Assert.Equal(11, host.State.Seq);
        Assert.Empty(host.EmittedGlassSelected);
        Assert.Equal(ChoiceState.Open, host.State.ActiveChoice!.State);
        Assert.Equal("c8", host.State.ActiveChoice.Key.Choice);
    }

    [Fact]
    public void TimeoutAndReconcileUnknown_PausesMatchWithoutRetryOrSeqChange()
    {
        var (host, adapter, clock) = CreateHarness(_tempIpcDir, timeout: TimeSpan.FromSeconds(2));
        host.OpenChoice("c7", PlayerId.B, [0, 1]);

        const string chooseSlot1 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);

        clock.Advance(TimeSpan.FromSeconds(3));
        adapter.PollAndProcess(host);
        Assert.Equal(ChoiceState.Reconciling, host.State.ActiveChoice!.State);

        WriteAtomicToSidecar(adapter, "0001_reconcile_unknown", new BridgeReconcileResultMessage(
            0, BridgeProtocolConstants.TypeBridgeReconcileResult, "m1", 7, "c7", "unknown", null));

        var outcomes = adapter.PollAndProcess(host);
        Assert.Single(outcomes);
        Assert.Equal("reconciled_unknown_paused", outcomes[0].Action);
        Assert.Equal(ChoiceState.Paused, host.State.ActiveChoice!.State);
        Assert.Equal("PausedAwaitingExit", host.State.Phase);
        Assert.Equal(11, host.State.Seq);
        Assert.Empty(host.EmittedGlassSelected);
        Assert.Equal(1, adapter.CallCount);
    }

    [Fact]
    public void IncompleteConfirmationOrRejectedDuringReserved_TriggersReconcileWithoutConfirming()
    {
        var (host, adapter, _) = CreateHarness(_tempIpcDir);
        host.OpenChoice("c7", PlayerId.B, [0, 1]);

        const string chooseSlot1 = """{"v":0,"type":"ChooseGlass","match":"m1","turn":7,"choice":"c7","slot":1}""";
        Assert.True(host.HandleChooseGlass(PlayerId.B, chooseSlot1).Accepted);

        // ended=false is NOT sufficient execution proof.
        WriteAtomicToSidecar(adapter, "0001_incomplete", new BridgeConfirmedMessage(
            0, BridgeProtocolConstants.TypeBridgeConfirmed, "m1", 7, "c7", 1, "BP_Glass_C_1", Ended: false));

        var outcomes = adapter.PollAndProcess(host);
        Assert.Single(outcomes);
        Assert.Equal("reconcile_incomplete_confirmation", outcomes[0].Action);
        Assert.Equal(ChoiceState.Reconciling, host.State.ActiveChoice!.State);
        Assert.Equal(1, adapter.ReconcileCount);
        Assert.Equal(11, host.State.Seq);
        Assert.Empty(host.EmittedGlassSelected);
    }

    [Fact]
    public void ReleaseAi_WritesAtomicBridgeReleaseAiCommand()
    {
        var (_, adapter, _) = CreateHarness(_tempIpcDir);
        adapter.ReleaseAi(new ChoiceKey("m1", 7, "c7"));

        Assert.Equal(1, adapter.ReleaseAiCount);
        var files = Directory.GetFiles(adapter.ToBridgeDirectory, "*.json");
        Assert.Single(files);
        using var doc = JsonDocument.Parse(File.ReadAllText(files[0], Utf8NoBom));
        Assert.Equal("BridgeReleaseAi", doc.RootElement.GetProperty("type").GetString());
        Assert.Equal("c7", doc.RootElement.GetProperty("choice").GetString());
    }

    private sealed class FakeClock
    {
        private DateTimeOffset _now;

        public FakeClock(DateTimeOffset start) => _now = start;

        public DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
