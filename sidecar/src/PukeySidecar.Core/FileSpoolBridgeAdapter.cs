using System.Text;

namespace PukeySidecar.Core;

public sealed record PendingBridgeExecution(
    ChoiceKey Key,
    PlayerId Actor,
    int Slot,
    DateTimeOffset DispatchedAtUtc,
    bool ReconcileRequested);

public sealed record BridgeInboundRecord(
    string FileName,
    string RawJson,
    BridgeInboundMessage? Message,
    string? ParseError);

public sealed record BridgeProcessingOutcome(
    BridgeInboundRecord Inbound,
    string Action,
    CommandResult? HostResult = null,
    ChoiceRequestedMessage? ReopenedChoice = null);

/// <summary>
/// Atomic JSON file-spool bridge adapter for local UE4SS <-> Sidecar IPC (IAM-8 / M2).
/// Writes commands to to_bridge/*.tmp -> rename -> *.json and reads/deletes responses from to_sidecar/*.json.
/// </summary>
public sealed class FileSpoolBridgeAdapter : IBridgeAdapter
{
    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _writeLock = new();
    private readonly Func<DateTimeOffset> _clock;
    private int _callCount;
    private int _reconcileCount;
    private int _releaseAiCount;
    private int _syncBoardCount;
    private int _syncDrinkerStatusCount;
    private long _fileSequence;
    private string _sessionNonce = Guid.NewGuid().ToString("N")[..8];

    public string IpcRootDirectory { get; }
    public string ToBridgeDirectory { get; }
    public string ToSidecarDirectory { get; }
    public TimeSpan ConfirmationTimeout { get; }

    public int CallCount => Volatile.Read(ref _callCount);
    public int ReconcileCount => Volatile.Read(ref _reconcileCount);
    public int ReleaseAiCount => Volatile.Read(ref _releaseAiCount);
    public int SyncBoardCount => Volatile.Read(ref _syncBoardCount);
    public int SyncDrinkerStatusCount => Volatile.Read(ref _syncDrinkerStatusCount);
    public PendingBridgeExecution? PendingExecution { get; private set; }
    public BridgeReadyMessage? LastReady { get; private set; }
    public BridgePlayerSelectedMessage? LastPlayerSelected { get; private set; }
    public BridgePlayerCheckedMessage? LastPlayerChecked { get; private set; }
    public BridgePlayerStatusChangedMessage? LastPlayerStatusChanged { get; private set; }
    public BridgeBoardStateMessage? LastBoardState { get; private set; }
    public BridgeTurnResolvedMessage? LastTurnResolved { get; private set; }
    public Func<ChoiceKey, ChoiceKey>? HostToBridgeKeyMapper { get; set; }
    public Func<ChoiceKey, ChoiceKey>? BridgeToHostKeyMapper { get; set; }

    public FileSpoolBridgeAdapter(
        string? ipcRootDirectory = null,
        TimeSpan? confirmationTimeout = null,
        Func<DateTimeOffset>? clock = null)
    {
        IpcRootDirectory = string.IsNullOrWhiteSpace(ipcRootDirectory)
            ? ResolveDefaultIpcDirectory()
            : ipcRootDirectory;
        ToBridgeDirectory = Path.Combine(IpcRootDirectory, "to_bridge");
        ToSidecarDirectory = Path.Combine(IpcRootDirectory, "to_sidecar");
        ConfirmationTimeout = confirmationTimeout ?? TimeSpan.FromSeconds(5);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

        EnsureDirectories();
        _fileSequence = DetectMaxBridgeSequence();
    }

    public static string ResolveDefaultIpcDirectory()
    {
        var envDir = Environment.GetEnvironmentVariable("PUKEY_IPC_DIR");
        if (!string.IsNullOrWhiteSpace(envDir))
            return envDir;

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "PUKEYOnline", "ipc");
    }

    public void EnsureDirectories()
    {
        Directory.CreateDirectory(IpcRootDirectory);
        Directory.CreateDirectory(ToBridgeDirectory);
        Directory.CreateDirectory(ToSidecarDirectory);
    }

    public void ClearSpool()
    {
        lock (_writeLock)
        {
            EnsureDirectories();
            ClearDirectory(ToBridgeDirectory);
            ClearDirectory(ToSidecarDirectory);
            Interlocked.Exchange(ref _fileSequence, 0);
            _sessionNonce = Guid.NewGuid().ToString("N")[..8];
        }
    }

    public void ExecuteGlassSelection(ChoiceKey key, PlayerId actor, int slot)
    {
        Interlocked.Increment(ref _callCount);
        PendingExecution = new PendingBridgeExecution(
            Key: key,
            Actor: actor,
            Slot: slot,
            DispatchedAtUtc: _clock(),
            ReconcileRequested: false);

        var cmd = new BridgeExecuteCommand(
            V: BridgeProtocolConstants.Version,
            Type: BridgeProtocolConstants.TypeBridgeExecute,
            Match: key.Match,
            Turn: key.Turn,
            Choice: key.Choice,
            Slot: slot);

        WriteAtomicToBridge(cmd, "execute");
    }

    public void RequestReconcile(ChoiceKey key)
    {
        Interlocked.Increment(ref _reconcileCount);

        var wireKey = HostToBridgeKeyMapper?.Invoke(key) ?? key;
        if (PendingExecution is not null && (PendingExecution.Key == key || PendingExecution.Key == wireKey))
        {
            PendingExecution = PendingExecution with { ReconcileRequested = true };
        }

        var cmd = new BridgeReconcileCommand(
            V: BridgeProtocolConstants.Version,
            Type: BridgeProtocolConstants.TypeBridgeReconcile,
            Match: wireKey.Match,
            Turn: wireKey.Turn,
            Choice: wireKey.Choice);

        WriteAtomicToBridge(cmd, "reconcile");
    }

    public void ReleaseAi(ChoiceKey key)
    {
        Interlocked.Increment(ref _releaseAiCount);

        var cmd = new BridgeReleaseAiCommand(
            V: BridgeProtocolConstants.Version,
            Type: BridgeProtocolConstants.TypeBridgeReleaseAi,
            Match: key.Match,
            Turn: key.Turn,
            Choice: key.Choice);

        WriteAtomicToBridge(cmd, "release_ai");
    }

    public void SendEnable(string role)
    {
        string normalized = string.Equals(role, "guest", StringComparison.OrdinalIgnoreCase) ? "guest" : "host";
        WriteAtomicToBridge(new { v = BridgeProtocolConstants.Version, type = BridgeProtocolConstants.TypeBridgeEnable, role = normalized }, "enable");
    }

    public void SendDisable()
    {
        WriteAtomicToBridge(new { v = BridgeProtocolConstants.Version, type = BridgeProtocolConstants.TypeBridgeDisable }, "disable");
    }

    public void SendSyncBoard(BridgeSyncBoardCommand cmd)
    {
        Interlocked.Increment(ref _syncBoardCount);
        WriteAtomicToBridge(cmd, "sync_board");
    }

    public void SendSyncDrinkerStatus(BridgeSyncDrinkerStatusCommand cmd)
    {
        Interlocked.Increment(ref _syncDrinkerStatusCount);
        WriteAtomicToBridge(cmd, "sync_status");
    }

    public void SendLockSlot(BridgeLockSlotCommand cmd)
    {
        WriteAtomicToBridge(cmd, "lock_slot");
    }

    /// <summary>
    /// Reads and deletes all completed *.json files in to_sidecar/ in lexicographical order.
    /// Ignores *.tmp files that are still being written.
    /// </summary>
    public IReadOnlyList<BridgeInboundRecord> PollInbound()
    {
        EnsureDirectories();
        var files = Directory.GetFiles(ToSidecarDirectory, "*.json")
            .OrderBy(Path.GetFileName, StringComparer.Ordinal)
            .ToArray();

        var records = new List<BridgeInboundRecord>(files.Length);
        foreach (var file in files)
        {
            var fileName = Path.GetFileName(file);
            if (!TryReadAndDelete(file, out var rawJson))
                continue;

            var parsed = BridgeProtocolJson.ParseInbound(rawJson);
            records.Add(new BridgeInboundRecord(
                FileName: fileName,
                RawJson: rawJson,
                Message: parsed.IsValid ? parsed.Value : null,
                ParseError: parsed.IsValid ? null : parsed.ErrorReason));
        }

        return records;
    }

    /// <summary>
    /// Checks if a pending bridge execution has timed out without confirmation.
    /// On timeout, transitions HostEngine into Reconciling and sends BridgeReconcile (never re-executes).
    /// </summary>
    public bool CheckConfirmationTimeout(HostEngine host)
    {
        var pending = PendingExecution;
        if (pending is null || pending.ReconcileRequested)
            return false;

        var pendingHostKey = BridgeToHostKeyMapper?.Invoke(pending.Key) ?? pending.Key;
        var active = host.State.ActiveChoice;
        if (active is null || active.Key != pendingHostKey || active.State != ChoiceState.Reserved)
            return false;

        if (_clock() - pending.DispatchedAtUtc < ConfirmationTimeout)
            return false;

        host.NotifyBridgeResponseLost(pendingHostKey);
        RequestReconcile(pendingHostKey);
        return true;
    }

    /// <summary>
    /// Polls inbound messages, applies them to HostEngine, and checks confirmation timeout.
    /// </summary>
    public IReadOnlyList<BridgeProcessingOutcome> PollAndProcess(HostEngine host)
    {
        var outcomes = new List<BridgeProcessingOutcome>();
        foreach (var record in PollInbound())
        {
            outcomes.Add(ApplyInbound(host, record));
        }

        CheckConfirmationTimeout(host);
        return outcomes;
    }

    public BridgeProcessingOutcome ApplyInbound(HostEngine host, BridgeInboundRecord record)
    {
        if (record.Message is null)
            return new BridgeProcessingOutcome(record, "ignored_parse_error");

        switch (record.Message)
        {
            case BridgeReadyMessage ready:
                LastReady = ready;
                return new BridgeProcessingOutcome(record, "bridge_ready");

            case BridgeConfirmedMessage confirmed:
                return HandleConfirmed(host, record, confirmed);

            case BridgeRejectedMessage rejected:
                return HandleRejected(host, record, rejected);

            case BridgeBoardExpiredMessage expired:
                return HandleBoardExpired(host, record, expired);

            case BridgeReconcileResultMessage reconcileResult:
                return HandleReconcileResult(host, record, reconcileResult);

            case BridgePlayerSelectedMessage playerSelected:
                LastPlayerSelected = playerSelected;
                return new BridgeProcessingOutcome(record, "bridge_player_selected");

            case BridgePlayerCheckedMessage playerChecked:
                LastPlayerChecked = playerChecked;
                return new BridgeProcessingOutcome(record, "bridge_player_checked");

            case BridgePlayerStatusChangedMessage statusChanged:
                LastPlayerStatusChanged = statusChanged;
                return new BridgeProcessingOutcome(record, "bridge_player_status_changed");

            case BridgeBoardStateMessage boardState:
                LastBoardState = boardState;
                return new BridgeProcessingOutcome(record, "bridge_board_state");

            case BridgeTurnResolvedMessage turnResolved:
                LastTurnResolved = turnResolved;
                return new BridgeProcessingOutcome(record, "bridge_turn_resolved");

            default:
                return new BridgeProcessingOutcome(record, "ignored_unknown");
        }
    }

    private BridgeProcessingOutcome HandleConfirmed(
        HostEngine host,
        BridgeInboundRecord record,
        BridgeConfirmedMessage confirmed)
    {
        if (!confirmed.Ended)
        {
            // Only a completed Select + K2_EndAbility (ended=true) is valid execution proof.
            if (host.State.ActiveChoice is { State: ChoiceState.Reserved } active && active.Key == confirmed.Key)
            {
                host.NotifyBridgeResponseLost(confirmed.Key);
                RequestReconcile(confirmed.Key);
                return new BridgeProcessingOutcome(record, "reconcile_incomplete_confirmation");
            }

            return new BridgeProcessingOutcome(record, "ignored_incomplete_confirmation");
        }

        var result = host.HandleBridgeConfirmation(confirmed.Key, confirmed.Slot);
        if (result.Status is "confirmed" or "ignored_duplicate_confirmation")
        {
            ClearPendingIfMatch(confirmed.Key);
        }
        else if (result.Status == "reconciling")
        {
            RequestReconcile(confirmed.Key);
        }

        return new BridgeProcessingOutcome(record, result.Status, HostResult: result);
    }

    private BridgeProcessingOutcome HandleRejected(
        HostEngine host,
        BridgeInboundRecord record,
        BridgeRejectedMessage rejected)
    {
        if (host.State.ActiveChoice is { State: ChoiceState.Reserved } active && active.Key == rejected.Key)
        {
            host.NotifyBridgeResponseLost(rejected.Key);
            RequestReconcile(rejected.Key);
            return new BridgeProcessingOutcome(record, $"reconciling_after_rejected:{rejected.Reason}");
        }

        return new BridgeProcessingOutcome(record, $"ignored_rejected:{rejected.Reason}");
    }

    private BridgeProcessingOutcome HandleBoardExpired(
        HostEngine host,
        BridgeInboundRecord record,
        BridgeBoardExpiredMessage expired)
    {
        if (host.State.ActiveChoice is { State: ChoiceState.Reserved } active && active.Key == expired.Key)
        {
            host.NotifyBridgeResponseLost(expired.Key);
            RequestReconcile(expired.Key);
            return new BridgeProcessingOutcome(record, $"reconciling_after_board_expired:{expired.Reason}");
        }

        return new BridgeProcessingOutcome(record, $"board_expired:{expired.Reason}");
    }

    private BridgeProcessingOutcome HandleReconcileResult(
        HostEngine host,
        BridgeInboundRecord record,
        BridgeReconcileResultMessage result)
    {
        var active = host.State.ActiveChoice;
        if (active is null || active.Key != result.Key)
            return new BridgeProcessingOutcome(record, "ignored_reconcile_mismatch");

        if (active.State == ChoiceState.Closed)
        {
            ClearPendingIfMatch(result.Key);
            return new BridgeProcessingOutcome(record, "ignored_reconcile_already_closed");
        }

        if (active.State == ChoiceState.Reserved)
        {
            host.NotifyBridgeResponseLost(result.Key);
        }

        switch (result.Status)
        {
            case "executed" when result.Slot.HasValue:
            {
                var hostRes = host.ReconcileWithExecutionProof(result.Key, result.Slot.Value);
                ClearPendingIfMatch(result.Key);
                return new BridgeProcessingOutcome(record, "reconciled_executed", HostResult: hostRes);
            }

            case "not_executed":
            {
                int[] updatedSlots = LastReady is not null &&
                                     LastReady.Match == result.Match &&
                                     LastReady.Turn == result.Turn
                    ? LastReady.Slots
                    : host.State.GetAvailableSlots();

                var reopened = host.ReconcileNotExecuted(result.Key, updatedSlots);
                ClearPendingIfMatch(result.Key);
                return new BridgeProcessingOutcome(record, "reconciled_not_executed", ReopenedChoice: reopened);
            }

            default:
            {
                host.ReconcileIndeterminate(result.Key);
                ClearPendingIfMatch(result.Key);
                return new BridgeProcessingOutcome(record, "reconciled_unknown_paused");
            }
        }
    }

    private void ClearPendingIfMatch(ChoiceKey key)
    {
        if (PendingExecution is not null)
        {
            var pendingHostKey = BridgeToHostKeyMapper?.Invoke(PendingExecution.Key) ?? PendingExecution.Key;
            if (PendingExecution.Key == key || pendingHostKey == key)
            {
                PendingExecution = null;
            }
        }
    }

    private void WriteAtomicToBridge<T>(T message, string tag)
    {
        _ = tag;
        string json = BridgeProtocolJson.Serialize(message);
        lock (_writeLock)
        {
            EnsureDirectories();
            long seq = Interlocked.Increment(ref _fileSequence);
            string baseName = $"{seq:D6}";
            string tmpPath = Path.Combine(ToBridgeDirectory, baseName + ".tmp");
            string finalPath = Path.Combine(ToBridgeDirectory, baseName + ".json");

            WriteAtomicFileWithRetry(tmpPath, finalPath, json);

            // IAM-16 / C5: Write latest sequence pointer + session nonce so a restarted Lua bridge
            // or restarted Sidecar (even with N=1) never stalls waiting on stale sequence numbers.
            string latestTmp = Path.Combine(ToBridgeDirectory, $"latest.{seq}.tmp");
            string latestFinal = Path.Combine(ToBridgeDirectory, "latest.seq");
            string latestContent = $"{seq.ToString(System.Globalization.CultureInfo.InvariantCulture)}:{_sessionNonce}";
            WriteAtomicFileWithRetry(latestTmp, latestFinal, latestContent);
        }
    }

    private static void WriteAtomicFileWithRetry(string tmpPath, string finalPath, string content)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                File.WriteAllText(tmpPath, content, Utf8NoBom);
                File.Move(tmpPath, finalPath, overwrite: true);
                return;
            }
            catch (Exception ex) when ((ex is IOException or UnauthorizedAccessException) && attempt < 4)
            {
                Thread.Sleep(15);
            }
        }
    }

    private long DetectMaxBridgeSequence()
    {
        long max = 0;
        foreach (var file in Directory.GetFiles(ToBridgeDirectory, "*.json"))
        {
            var stem = Path.GetFileNameWithoutExtension(file);
            if (long.TryParse(stem, out long parsed) && parsed > max)
                max = parsed;
        }

        // C5: Also inspect latest.seq so sequence numbers continue monotonically even after Lua consumed prior *.json files.
        string latestPath = Path.Combine(ToBridgeDirectory, "latest.seq");
        if (File.Exists(latestPath))
        {
            try
            {
                string raw = File.ReadAllText(latestPath, Utf8NoBom).Trim();
                int colon = raw.IndexOf(':');
                string numPart = colon >= 0 ? raw[..colon] : raw;
                if (long.TryParse(numPart, out long parsedLatest) && parsedLatest > max)
                    max = parsedLatest;
            }
            catch (IOException)
            {
                // Ignore transient read error on startup.
            }
        }

        return max;
    }

    private static bool TryReadAndDelete(string filePath, out string content)
    {
        content = string.Empty;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                content = File.ReadAllText(filePath, Utf8NoBom).Trim();
                File.Delete(filePath);
                return true;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (IOException) when (attempt < 2)
            {
                Thread.Sleep(15);
            }
        }

        return false;
    }

    private static void ClearDirectory(string dir)
    {
        if (!Directory.Exists(dir))
            return;

        foreach (var file in Directory.GetFiles(dir))
        {
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
                // Ignore transient locked files during best-effort cleanup.
            }
        }
    }
}
