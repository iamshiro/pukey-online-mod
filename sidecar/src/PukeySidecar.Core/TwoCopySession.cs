using System.Net;
using System.Text.Json;

namespace PukeySidecar.Core;

/// <summary>
/// Routes HostEngine's IBridgeAdapter calls in a two-copy match:
/// - PlayerId.B (remote Guest, rendered as Bartender on Host Copy A) -> FileSpoolBridgeAdapter on Copy A.
/// - PlayerId.A (local Player on Host Copy A) -> confirmed via BridgePlayerSelected from Copy A.
/// </summary>
internal sealed class HostTwoCopyBridgeProxy : IBridgeAdapter
{
    private readonly FileSpoolBridgeAdapter _spool;
    private readonly Dictionary<ChoiceKey, ChoiceKey> _bridgeToHostKey = new();
    private readonly Dictionary<ChoiceKey, ChoiceKey> _hostToBridgeKey = new();
    private readonly Queue<(ChoiceKey HostKey, PlayerId Actor, int Slot)> _queuedRemoteExecutions = new();
    private BridgeReadyMessage? _activeReady;
    private BridgeReadyMessage? _lastDispatchedReady;
    private int _localPlayerACalls;
    private int _remoteDispatchedThisTurn;
    private int _extraBridgeKeySeq;

    public int CallCount => _spool.CallCount + Volatile.Read(ref _localPlayerACalls);
    public int RemoteBridgeCallCount => _spool.CallCount;
    public int LocalPlayerCallCount => Volatile.Read(ref _localPlayerACalls);
    public bool RequireBridgeReadyForRemoteExecute { get; set; } = true;
    public bool AllowDirectExtraTwoHandsExecute { get; set; }

    public HostTwoCopyBridgeProxy(FileSpoolBridgeAdapter spool)
    {
        _spool = spool;
    }

    public int? BusySlotForTurn(int turn) =>
        _activeReady is not null && _activeReady.Turn == turn ? _activeReady.Busy : null;

    public void ExecuteGlassSelection(ChoiceKey key, PlayerId actor, int slot)
    {
        if (actor == PlayerId.A)
        {
            // Local Player A already executed this choice directly in Copy A.
            Interlocked.Increment(ref _localPlayerACalls);
            return;
        }

        // In live UE4SS, GA_Fam_SelectGlass_C runs once per turn; a 2nd selection in the same turn (Two Hands)
        // is dispatched directly to PukeyBridge for direct g:Select(Bartender) without waiting for a 2nd BridgeReady.
        bool canDirectExtra = AllowDirectExtraTwoHandsExecute && _remoteDispatchedThisTurn >= 1;
        if (!canDirectExtra && RequireBridgeReadyForRemoteExecute && (_activeReady is null || _activeReady.Turn != key.Turn))
        {
            _queuedRemoteExecutions.Enqueue((key, actor, slot));
            return;
        }

        var ready = _activeReady;
        var readyKey = ready?.Key;
        _lastDispatchedReady = ready;
        _activeReady = null;
        _remoteDispatchedThisTurn++;
        DispatchRemoteToSpool(key, actor, slot, readyKey);
    }

    public void OnBridgeReady(BridgeReadyMessage ready)
    {
        if (_queuedRemoteExecutions.Count > 0 && _queuedRemoteExecutions.Peek().HostKey.Turn == ready.Turn)
        {
            var pending = _queuedRemoteExecutions.Dequeue();
            _lastDispatchedReady = ready;
            _activeReady = null;
            _remoteDispatchedThisTurn++;
            DispatchRemoteToSpool(pending.HostKey, pending.Actor, pending.Slot, ready.Key);
            return;
        }

        _activeReady = ready;
    }

    public void RestoreReadyAfterNotExecuted()
    {
        if (_activeReady is null && _lastDispatchedReady is not null)
        {
            _activeReady = _lastDispatchedReady;
            _lastDispatchedReady = null;
            if (_remoteDispatchedThisTurn > 0)
                _remoteDispatchedThisTurn--;
        }
    }

    public void ResetForNewTurn()
    {
        _activeReady = null;
        _lastDispatchedReady = null;
        _queuedRemoteExecutions.Clear();
        _remoteDispatchedThisTurn = 0;
    }

    public void ResetForNewMatch()
    {
        ResetForNewTurn();
        _bridgeToHostKey.Clear();
        _hostToBridgeKey.Clear();
        _extraBridgeKeySeq = 0;
    }

    public ChoiceKey ResolveHostKey(ChoiceKey bridgeKey) =>
        _bridgeToHostKey.TryGetValue(bridgeKey, out var hostKey) ? hostKey : bridgeKey;

    public ChoiceKey ResolveBridgeKey(ChoiceKey hostKey) =>
        _hostToBridgeKey.TryGetValue(hostKey, out var bridgeKey) ? bridgeKey : hostKey;

    private void DispatchRemoteToSpool(ChoiceKey hostKey, PlayerId actor, int slot, ChoiceKey? readyKey = null)
    {
        ChoiceKey targetKey;
        if (readyKey is not null)
        {
            targetKey = readyKey;
        }
        else
        {
            targetKey = hostKey;
            while (_bridgeToHostKey.ContainsKey(targetKey))
            {
                targetKey = new ChoiceKey(hostKey.Match, hostKey.Turn, $"{hostKey.Choice}_extra{++_extraBridgeKeySeq}");
            }
        }
        _bridgeToHostKey[targetKey] = hostKey;
        _hostToBridgeKey[hostKey] = targetKey;
        _spool.ExecuteGlassSelection(targetKey, actor, slot);
    }
}

public sealed record MatchOutcomeAgreement(bool IsAgreed, string Summary);

public static class MatchOutcomeFormatter
{
    public static string FormatOutcomeRu(string? outcome) => outcome switch
    {
        ProtocolConstants.OutcomeWinnerA => "Победа A",
        ProtocolConstants.OutcomeWinnerB => "Победа B",
        ProtocolConstants.OutcomeDraw => "Ничья",
        _ => "Партия продолжается",
    };

    public static string FormatSummaryRu(MatchEndedEvent ev) =>
        $"ФИНАЛ ПАРТИИ: {FormatOutcomeRu(ev.Outcome)} ({ev.Reason}) | Счёт A={ev.AlcoholA}/{ev.MaxA}, B={ev.AlcoholB}/{ev.MaxB} | finalSeq={ev.Seq}";

    public static MatchOutcomeAgreement VerifyAgreement(TwoCopyHostSession host, TwoCopyGuestSession guest)
    {
        var hostEnd = host.MatchEnded;
        var guestEnd = guest.ReceivedMatchEnded;
        if (hostEnd is null || guestEnd is null)
        {
            return new MatchOutcomeAgreement(
                false,
                $"MISMATCH: missing MatchEnded (host={(hostEnd?.Outcome ?? "none")}, guest={(guestEnd?.Outcome ?? "none")})");
        }

        bool sameOutcome = string.Equals(hostEnd.Outcome, guestEnd.Outcome, StringComparison.Ordinal);
        bool sameReason = string.Equals(hostEnd.Reason, guestEnd.Reason, StringComparison.Ordinal);
        bool sameSeq = hostEnd.Seq == guestEnd.Seq &&
                       host.Engine.State.Seq == guest.LastSeq &&
                       hostEnd.Seq == host.Engine.State.Seq;

        if (sameOutcome && sameReason && sameSeq)
        {
            return new MatchOutcomeAgreement(
                true,
                $"AGREED: {FormatOutcomeRu(hostEnd.Outcome)} ({hostEnd.Reason}), A={hostEnd.AlcoholA}/{hostEnd.MaxA}, B={hostEnd.AlcoholB}/{hostEnd.MaxB}, finalSeq={hostEnd.Seq}");
        }

        return new MatchOutcomeAgreement(
            false,
            $"MISMATCH: host=({hostEnd.Outcome}/{hostEnd.Reason}/seq={host.Engine.State.Seq}), guest=({guestEnd.Outcome}/{guestEnd.Reason}/seq={guest.LastSeq})");
    }
}

/// <summary>
/// Coordinates Host Copy A (FileSpoolBridgeAdapter), authoritative HostEngine, and TCP JSONL server for Guest B.
/// </summary>
public sealed class TwoCopyHostSession : IDisposable
{
    private readonly HostTwoCopyBridgeProxy _bridgeProxy;
    private int _sentOutboxCursor;
    private bool _syncBoardSentToCurrentGuest;
    private bool _syncStatusSentToCurrentGuest;
    private bool _resendActiveChoiceToGuest;
    private BridgeSyncDrinkerStatusCommand? _lastSyncStatusForGuest;
    private readonly Queue<int> _queuedLocalPlayerASlots = new();
    private readonly HashSet<int> _earlyLockedGuestBSlots = new();
    private bool _exitedByLeave;
    private bool _disposed;

    public FileSpoolBridgeAdapter Bridge { get; }
    public HostEngine Engine { get; }
    public IHostPeerTransport Server { get; }
    public bool IsPaused => Engine.State.IsPaused;
    public string? PauseReason => Engine.State.PauseReason;
    public bool CanExitFromPause => Engine.State.CanExitFromPause;
    public bool EnableSlotLockBroadcast { get; set; }
    public bool AllowDirectExtraTwoHandsExecute
    {
        get => _bridgeProxy.AllowDirectExtraTwoHandsExecute;
        set => _bridgeProxy.AllowDirectExtraTwoHandsExecute = value;
    }

    public int BoundPort => Server is TcpJsonlHostServer tcp ? tcp.BoundPort : 0;
    public int RemoteBridgeCallCount => _bridgeProxy.RemoteBridgeCallCount;
    public int LocalPlayerCallCount => _bridgeProxy.LocalPlayerCallCount;
    public BridgeBoardStateMessage? LastHostBoardState { get; private set; }
    public BridgeTurnResolvedMessage? LastHostTurnResolved { get; private set; }
    public BridgeTurnResolvedMessage? LastGuestTurnResolved { get; private set; }
    public TurnResolutionComparison? LastComparison { get; private set; }
    public MatchEndedEvent? MatchEnded => Engine.EmittedMatchEnded;
    public MatchPausedMessage? LastMatchPaused => Engine.LastMatchPaused;
    public List<string> SentToGuestWireLines { get; } = new();

    public event Action<string>? OnLog;
    public event Action<MatchPausedMessage>? OnMatchPaused;
    public event Action<ReconnectAcceptedMessage>? OnGuestReconnected;

    public TwoCopyHostSession(
        string matchId,
        int turn,
        int initialSeq,
        string ipcDir,
        IPAddress bindAddress,
        int port,
        string[]? glassSecrets = null,
        TimeSpan? confirmationTimeout = null,
        bool clearSpool = false)
        : this(
            matchId,
            turn,
            initialSeq,
            ipcDir,
            new TcpJsonlHostServer(bindAddress, port),
            glassSecrets,
            confirmationTimeout,
            clearSpool)
    {
    }

    public TwoCopyHostSession(
        string matchId,
        int turn,
        int initialSeq,
        string ipcDir,
        IHostPeerTransport serverTransport,
        string[]? glassSecrets = null,
        TimeSpan? confirmationTimeout = null,
        bool clearSpool = false)
    {
        Bridge = new FileSpoolBridgeAdapter(ipcDir, confirmationTimeout);
        if (clearSpool)
        {
            Bridge.ClearSpool();
        }

        _bridgeProxy = new HostTwoCopyBridgeProxy(Bridge);
        Bridge.HostToBridgeKeyMapper = _bridgeProxy.ResolveBridgeKey;
        Bridge.BridgeToHostKeyMapper = _bridgeProxy.ResolveHostKey;
        var state = new MatchState(matchId, turn, initialSeq, glassSecrets);
        Engine = new HostEngine(state, _bridgeProxy)
        {
            AutoAdvanceOpponentChoice = true,
            OpponentPreReservedSlotsProvider = actor =>
            {
                if (actor == PlayerId.B)
                {
                    var reserved = new HashSet<int>(_queuedLocalPlayerASlots);
                    int? busy = _bridgeProxy.BusySlotForTurn(Engine!.State.Turn);
                    if (busy is >= 0 and <= 2) reserved.Add(busy.Value);
                    return reserved.ToArray();
                }

                return _earlyLockedGuestBSlots.ToArray();
            },
        };

        Server = serverTransport ?? throw new ArgumentNullException(nameof(serverTransport));
        Server.OnGuestConnected += () =>
        {
            _syncBoardSentToCurrentGuest = false;
            _syncStatusSentToCurrentGuest = false;
            _resendActiveChoiceToGuest = _sentOutboxCursor > 0 && !Engine.State.IsPaused;
            Log($"Guest B connected ({Server.TransportDescription}).");
        };
        Server.OnGuestDisconnected += () =>
        {
            _syncBoardSentToCurrentGuest = false;
            _syncStatusSentToCurrentGuest = false;
            Log("Guest B disconnected.");
            if (IsMatchActive && !_exitedByLeave)
            {
                var paused = Engine.PauseMatch(ProtocolConstants.PauseReasonGuestDisconnected, canExit: true);
                Lobby?.MarkPaused(paused.Reason);
                Log(FormatPauseLog(paused));
                OnMatchPaused?.Invoke(paused);
            }
        };
    }

    private bool IsMatchActive =>
        !Engine.State.IsMatchEnded &&
        (Lobby is { MatchStarted: true } ||
         (Lobby is null &&
          (Engine.State.ActiveChoice is not null ||
           Engine.State.ChoiceHistory.Count > 0 ||
           Engine.State.TurnBoundarySnapshots.Count > 0)));

    public RoomLobby? Lobby { get; private set; }
    public RoomLobby EnableLobby(string code, string mod = RoomLobby.CurrentMod)
    {
        var tcp = Server as TcpJsonlHostServer;
        if (tcp != null) tcp.LobbyCode = code;
        Lobby = new RoomLobby(code, mod, Server.SendLine, Engine.State.MatchId, () => tcp?.DropGuest());
        Lobby.OnLeaveReceived += HandleSafeExitFromPause;
        Server.OnGuestDisconnected += Lobby.Disconnect;
        if (Server is SteamGatewayHostTransport)
        {
            // Implicitly accept the incoming Valve SDR session on Host by sending a harmless hello line
            // as soon as the friend joins the Steam lobby (prevents SDR AcceptSession deadlock).
            Server.OnGuestConnected += () => Server.SendLine("{\"v\":0,\"type\":\"SteamHello\"}");
        }
        return Lobby;
    }

    public void LeaveFromPause()
    {
        _exitedByLeave = true;
        Lobby?.Leave();
        if (Lobby is null)
        {
            SendToGuest(ProtocolJson.Serialize(new { v = 0, type = "RoomLeave", roomCode = "" }));
            if (Server is TcpJsonlHostServer tcp)
                tcp.DropGuest();
        }
        Log("Безопасный выход из паузы (Host A).");
    }

    private void HandleSafeExitFromPause()
    {
        _exitedByLeave = true;
        Log("Безопасный выход из паузы (получен RoomLeave от Guest B).");
    }

    internal static string FormatPauseLog(MatchPausedMessage msg)
    {
        string reasonRu = msg.Reason switch
        {
            ProtocolConstants.PauseReasonGuestDisconnected => "соперник отключился",
            ProtocolConstants.PauseReasonSeqMismatch => "расхождение seq",
            ProtocolConstants.PauseReasonReconcileFailed => "сверка не удалась",
            _ => msg.Reason,
        };
        return $"ПАУЗА: {reasonRu} (match={msg.Match}, seq={msg.Seq}, canExit={msg.CanExit}) — ожидание переподключения или выход.";
    }

    public void Start()
    {
        Server.Start();
        Log($"Host transport ready ({Server.TransportDescription}), IPC={Bridge.IpcRootDirectory}");
    }

    public ChoiceRequestedMessage OpenInitialChoice(string choiceId, PlayerId firstActor, int[]? slots = null)
    {
        if (Lobby is { MatchStarted: false }) throw new InvalidOperationException("match_not_started");
        var opened = Engine.OpenChoice(choiceId, firstActor, slots ?? Engine.State.GetAvailableSlots());
        FlushOutboxToGuest();
        Log($"Opened initial choice {opened.Choice} for {opened.Actor} slots=[{string.Join(",", opened.Slots)}]");
        return opened;
    }

    public void Tick()
    {
        if (Lobby != null)
        {
            Lobby.DrainHost(Server, HandleGuestWireLine);
            if (!Lobby.MatchStarted) return;
        }

        // 1. Poll Host Copy A bridge spool.
        foreach (var record in Bridge.PollInbound())
        {
            HandleHostBridgeRecord(record);
        }

        // 2. Check confirmation timeout for Copy A.
        if (Bridge.CheckConfirmationTimeout(Engine))
        {
            Log($"Confirmation timeout on Copy A -> Reconciling (seq={Engine.State.Seq})");
        }

        // 3. Drain TCP messages from Guest B.
        while (Lobby == null && Server.TryDequeueLine(out var line))
        {
            HandleGuestWireLine(line);
        }

        // 4. Forward SyncBoard / SyncDrinkerStatus (if cached and guest connected) and all queued protocol messages to Guest B.
        TrySendCachedSyncBoard();
        TrySendCachedSyncStatus();
        TryResendActiveChoiceToReconnectedGuest();
        FlushOutboxToGuest();
    }

    public CommandResult SubmitLocalPlayerASelection(int slot)
    {
        if (Lobby is { MatchStarted: false }) return new CommandResult(false, "rejected", "match_not_started");
        var active = Engine.State.ActiveChoice;
        if (active is null)
            return new CommandResult(false, "rejected", "no_open_choice");

        var cmdJson = ProtocolJson.Serialize(new ChooseGlassCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeChooseGlass,
            Match: active.Key.Match,
            Turn: active.Key.Turn,
            Choice: active.Key.Choice,
            Slot: slot));

        var res = Engine.HandleChooseGlass(PlayerId.A, cmdJson);
        if (res.Accepted)
        {
            var confirm = Engine.HandleBridgeConfirmation(active.Key, slot);
            Log($"Player A selected slot {slot} -> {confirm.Status}, seq={Engine.State.Seq}");
            FlushOutboxToGuest();
            return confirm;
        }

        Log($"Player A selection slot={slot} rejected: {res.Status} ({res.Reason})");
        return res;
    }

    public CommandResult SubmitLocalPlayerACheck(int slot)
    {
        if (Lobby is { MatchStarted: false }) return new CommandResult(false, "rejected", "match_not_started");
        var cmdJson = ProtocolJson.Serialize(new CheckGlassCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeCheckGlass,
            Match: Engine.State.MatchId,
            Turn: Engine.State.Turn,
            Slot: slot));

        var res = Engine.HandleCheckGlass(PlayerId.A, cmdJson);
        if (res.Accepted)
        {
            string revealed = Engine.State.Players[PlayerId.A].PersonalKnownGlasses.TryGetValue(slot, out var r) ? r : "?";
            Log($"Player A checked slot {slot} -> revealed='{revealed}', seq={Engine.State.Seq}");
            if (Engine.State.GlobalRule.IsActive)
            {
                PublishAuthoritativeDrinkerStatus("GlobalRuleUpdated");
            }
            FlushOutboxToGuest();
        }
        else
        {
            Log($"Player A check slot={slot} rejected: {res.Status} ({res.Reason})");
        }

        return res;
    }

    public CommandResult SubmitLocalPlayerAUseTwoHands()
    {
        if (Lobby is { MatchStarted: false }) return new CommandResult(false, "rejected", "match_not_started");
        var cmdJson = ProtocolJson.Serialize(new UseTwoHandsCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeUseTwoHands,
            Match: Engine.State.MatchId,
            Turn: Engine.State.Turn));

        var res = Engine.HandleUseTwoHands(PlayerId.A, cmdJson);
        if (res.Accepted)
        {
            Log($"Player A activated TwoHands -> seq={Engine.State.Seq}");
            if (Engine.State.GlobalRule.IsActive)
            {
                PublishAuthoritativeDrinkerStatus("GlobalRuleUpdated");
            }
            FlushOutboxToGuest();
        }
        else
        {
            Log($"Player A UseTwoHands rejected: {res.Status} ({res.Reason})");
        }

        return res;
    }

    public CommandResult SubmitLocalPlayerAUseDemonLiver(int level = 1, int? alcoholMaxDelta = null)
    {
        if (Lobby is { MatchStarted: false }) return new CommandResult(false, "rejected", "match_not_started");
        var cmdJson = ProtocolJson.Serialize(new UseDemonLiverCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeUseDemonLiver,
            Match: Engine.State.MatchId,
            Turn: Engine.State.Turn,
            Level: level,
            AlcoholMaxDelta: alcoholMaxDelta));

        var res = Engine.HandleUseDemonLiver(PlayerId.A, cmdJson);
        if (res.Accepted)
        {
            var a = Engine.State.Players[PlayerId.A];
            Log($"Player A activated DemonLiver (level={level}) -> A.AlcoholMax={a.AlcoholMax}, seq={Engine.State.Seq}");
            PublishAuthoritativeDrinkerStatus("PerkUpdated");
            FlushOutboxToGuest();
        }
        else
        {
            Log($"Player A UseDemonLiver rejected: {res.Status} ({res.Reason})");
        }

        return res;
    }

    public CommandResult ActivateGlobalRule(string ruleId, int taxAlcohol = 1, int requiredAlcoholAddition = 0)
    {
        if (Lobby is { MatchStarted: false }) return new CommandResult(false, "rejected", "match_not_started");
        var res = Engine.ActivateGlobalRule(ruleId, taxAlcohol, requiredAlcoholAddition);
        if (res.Accepted)
        {
            Log($"Activated global rule '{ruleId}' (taxAlcohol={taxAlcohol}, reqAdd={requiredAlcoholAddition}) -> seq={Engine.State.Seq}");
            FlushOutboxToGuest();
        }
        else
        {
            Log($"ActivateGlobalRule '{ruleId}' rejected: {res.Status} ({res.Reason})");
        }

        return res;
    }

    private void PublishAuthoritativeDrinkerStatus(string phase, bool alsoSyncHostBridge = false)
    {
        var a = Engine.State.Players[PlayerId.A];
        var b = Engine.State.Players[PlayerId.B];
        string choiceId = Engine.State.ActiveChoice?.Key.Choice ?? "c1";

        if (alsoSyncHostBridge)
        {
            // Host Copy A sees Player=A, Bartender=B.
            var hostStatus = new BridgeSyncDrinkerStatusCommand(
                V: BridgeProtocolConstants.Version,
                Type: BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus,
                Match: Engine.State.MatchId,
                Turn: Engine.State.Turn,
                Choice: choiceId,
                Phase: phase,
                PlayerAlcohol: a.AlcoholCurrent,
                PlayerAlcoholMax: a.AlcoholMax,
                BartenderAlcohol: b.AlcoholCurrent,
                BartenderAlcoholMax: b.AlcoholMax);
            Bridge.SendSyncDrinkerStatus(hostStatus);
            Log($"Sent BridgeSyncDrinkerStatus ({phase}) to Host Copy A (A={a.AlcoholCurrent}/{a.AlcoholMax}, B={b.AlcoholCurrent}/{b.AlcoholMax}).");
        }

        // Guest Copy B sees Player=B, Bartender=A.
        _lastSyncStatusForGuest = new BridgeSyncDrinkerStatusCommand(
            V: BridgeProtocolConstants.Version,
            Type: BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus,
            Match: Engine.State.MatchId,
            Turn: Engine.State.Turn,
            Choice: choiceId,
            Phase: phase,
            PlayerAlcohol: b.AlcoholCurrent,
            PlayerAlcoholMax: b.AlcoholMax,
            BartenderAlcohol: a.AlcoholCurrent,
            BartenderAlcoholMax: a.AlcoholMax);
        _syncStatusSentToCurrentGuest = false;
        TrySendCachedSyncStatus();
    }

    public ChoiceRequestedMessage? TriggerShuffle(
        string[]? newGlassSecrets = null,
        int[]? newAllowedSlots = null,
        string? boardFingerprint = null)
    {
        var reopened = Engine.ApplyShuffle(newGlassSecrets, newAllowedSlots, boardFingerprint);
        Log($"Shuffle applied: boardVersion={Engine.State.BoardVersion}, fingerprint={Engine.State.BoardFingerprint}, reopenedChoice={reopened?.Choice ?? "none"}");
        FlushOutboxToGuest();
        return reopened;
    }

    public bool SendSnapshotToGuest()
    {
        if (Lobby is { MatchStarted: false }) return false;
        if (!Server.IsGuestConnected)
            return false;

        string snapForB = Engine.GetSnapshotJson(PlayerId.B);
        bool sent = SendToGuest(snapForB);
        if (sent)
        {
            Log($"Sent StateSnapshot (seq={Engine.State.Seq}, boardVersion={Engine.State.BoardVersion}) to Guest B.");
        }
        return sent;
    }

    private void HandleHostBridgeRecord(BridgeInboundRecord record)
    {
        if (record.Message is null)
        {
            Log($"Ignored malformed Copy A bridge file {record.FileName}: {record.ParseError}");
            return;
        }

        switch (record.Message)
        {
            case BridgeBoardStateMessage boardState:
                bool isSkillMutation = string.Equals(boardState.Reason, "skill_mutation", StringComparison.Ordinal);
                bool isDeckPreview = string.Equals(boardState.Reason, "deck", StringComparison.Ordinal);
                bool hashChanged = LastHostBoardState is not null &&
                                   !string.Equals(LastHostBoardState.BoardHash, boardState.BoardHash, StringComparison.Ordinal);
                bool isNewRoundSameTurn = !isSkillMutation &&
                                          !isDeckPreview &&
                                          hashChanged &&
                                          LastHostBoardState!.Turn == boardState.Turn &&
                                          (Engine.State.Phase is "TurnResolved" or "BothSelected" ||
                                           (Engine.State.ActiveChoice is { State: ChoiceState.Closed } &&
                                            Engine.State.Board.Any(g => g.SelectedBy is not null)));
                bool isInitialPlacedToShuffle =
                    string.Equals(LastHostBoardState?.Reason, "placed", StringComparison.Ordinal) &&
                    string.Equals(boardState.Reason, "shuffle", StringComparison.Ordinal) &&
                    Engine.State.Board.All(g => g.SelectedBy is null) &&
                    Engine.State.Players.Values.All(p => p.PersonalKnownGlasses.Count == 0);
                bool isMidTurnShuffle = !isSkillMutation &&
                                        !isDeckPreview &&
                                        hashChanged &&
                                        !isNewRoundSameTurn &&
                                        !isInitialPlacedToShuffle &&
                                        LastHostBoardState!.Turn == boardState.Turn &&
                                        !string.Equals(LastHostBoardState!.Reason, "deck", StringComparison.Ordinal);
                LastHostBoardState = boardState;
                _syncBoardSentToCurrentGuest = false;
                Log($"Copy A BridgeBoardState turn={boardState.Turn} hash={boardState.BoardHash} reason={boardState.Reason ?? "board"} slots=[{string.Join(",", boardState.Slots.Select(s => $"{s.Slot}:id{s.DrinkId}/{s.Alcohol}x{s.Multiplier}"))}]");
                if (isSkillMutation)
                {
                    if (!Engine.State.IsMatchEnded && !Engine.State.IsPaused)
                    {
                        PopulateDefaultSecretsFromBoardState(boardState, refreshKnownSlots: true);
                        TrySendCachedSyncBoard();
                    }
                    break;
                }
                if (isDeckPreview)
                {
                    if (boardState.Turn != Engine.State.Turn)
                    {
                        MaybeAdvanceToNewTurn(boardState.Turn, forceReset: false);
                    }
                    else if (Engine.State.Phase is "TurnResolved" or "BothSelected")
                    {
                        MaybeAdvanceToNewTurn(boardState.Turn, forceReset: true);
                    }
                    PopulateDefaultSecretsFromBoardState(boardState);
                    TrySendCachedSyncBoard();
                    FlushOutboxToGuest();
                    break;
                }
                MaybeAdvanceToNewTurn(boardState.Turn, forceReset: isNewRoundSameTurn);
                if (isMidTurnShuffle &&
                    !Engine.State.IsMatchEnded &&
                    !Engine.State.IsPaused &&
                    Engine.State.ActiveChoice is not { State: ChoiceState.Reserved or ChoiceState.Reconciling })
                {
                    string[]? shuffleSecrets = ShouldPopulateSecretsFromBoardState()
                        ? FormatBoardStateSecrets(boardState)
                        : null;
                    Engine.ApplyShuffle(shuffleSecrets, boardFingerprint: boardState.BoardHash);
                    Log($"Mid-turn Shuffle detected from BridgeBoardState hash={boardState.BoardHash} -> boardVersion={Engine.State.BoardVersion}");
                }
                else
                {
                    PopulateDefaultSecretsFromBoardState(boardState);
                }
                TrySendCachedSyncBoard();
                FlushOutboxToGuest();
                break;

            case BridgeReadyMessage ready:
                Bridge.ApplyInbound(Engine, record);
                Log($"Copy A BridgeReady choice={ready.Choice} turn={ready.Turn} busy={ready.Busy} slots=[{string.Join(",", ready.Slots)}]");
                _bridgeProxy.OnBridgeReady(ready);
                break;

            case BridgePlayerSelectedMessage playerSelected:
                Bridge.ApplyInbound(Engine, record);
                Log($"Copy A BridgePlayerSelected slot={playerSelected.Slot} glass={playerSelected.Glass}");
                if (Engine.State.IsMatchEnded)
                {
                    Log($"Ignoring Copy A BridgePlayerSelected(slot={playerSelected.Slot}): match already ended ({Engine.State.Outcome}).");
                    break;
                }
                if (Engine.State.ActiveChoice is { State: ChoiceState.Open, Actor: PlayerId.A })
                {
                    SubmitLocalPlayerASelection(playerSelected.Slot);
                }
                else
                {
                    _queuedLocalPlayerASlots.Enqueue(playerSelected.Slot);
                    Log($"Queued Player A slot={playerSelected.Slot} until A's choice opens (queued={_queuedLocalPlayerASlots.Count}).");
                    if (EnableSlotLockBroadcast)
                    {
                        var lockCmd = new BridgeLockSlotCommand(
                            V: BridgeProtocolConstants.Version,
                            Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                            Match: Engine.State.MatchId,
                            Turn: Engine.State.Turn,
                            Slot: playerSelected.Slot);
                        SendToGuest(BridgeProtocolJson.Serialize(lockCmd));
                        Log($"Sent BridgeLockSlot(turn={Engine.State.Turn}, slot={playerSelected.Slot}) to Guest B.");
                    }
                }
                break;

            case BridgePlayerCheckedMessage playerChecked:
                Bridge.ApplyInbound(Engine, record);
                Log($"Copy A BridgePlayerChecked slot={playerChecked.Slot} glass={playerChecked.Glass}");
                if (Engine.State.IsMatchEnded) break;
                SubmitLocalPlayerACheck(playerChecked.Slot);
                break;

            case BridgePlayerUsedTwoHandsMessage:
                Log("Copy A BridgePlayerUsedTwoHands");
                if (Engine.State.IsMatchEnded) break;
                SubmitLocalPlayerAUseTwoHands();
                break;

            case BridgePerkAppliedMessage perkApplied:
                Log($"Copy A BridgePerkApplied perk={perkApplied.Perk} delta={perkApplied.AlcoholMaxDelta} newMax={perkApplied.NewAlcoholMax}");
                if (Engine.State.IsMatchEnded) break;
                if (string.Equals(perkApplied.Perk, PlayerState.DemonLiverPerkId, StringComparison.Ordinal))
                {
                    SubmitLocalPlayerAUseDemonLiver(level: 1, alcoholMaxDelta: perkApplied.AlcoholMaxDelta);
                }
                break;

            case BridgePlayerStatusChangedMessage statusChanged:
                Bridge.ApplyInbound(Engine, record);
                Log($"Copy A BridgePlayerStatusChanged Alcohol={statusChanged.AlcoholCurrent}/{statusChanged.AlcoholMax} (dAlc={statusChanged.AlcoholDelta}, dMax={statusChanged.AlcoholMaxDelta})");
                if (Engine.State.IsMatchEnded || Engine.State.IsPaused) break;
                var hostStatusRes = Engine.ApplyMidTurnStatusChange(PlayerId.A, statusChanged.AlcoholCurrent, statusChanged.AlcoholMax);
                if (hostStatusRes.Accepted)
                {
                    PublishAuthoritativeDrinkerStatus("OpponentStatusUpdated", alsoSyncHostBridge: false);
                }
                break;

            case BridgeGlobalRuleActivatedMessage ruleActivated:
                Log($"Copy A BridgeGlobalRuleActivated rule={ruleActivated.Rule} skillItemId={ruleActivated.SkillItemId}");
                ActivateGlobalRule(ruleActivated.Rule);
                break;

            case BridgeTurnResolvedMessage hostResolved:
                Bridge.ApplyInbound(Engine, record);
                bool isNonResolvingStatusPhase = hostResolved.Phase is "TurnStart" or "PerkUpdated";
                if (!isNonResolvingStatusPhase)
                {
                    LastHostTurnResolved = hostResolved;
                }
                // Copy A is authoritative: Player=A, Bartender=B.
                bool wasEnded = Engine.State.IsMatchEnded;
                var matchEnded = Engine.ApplyTurnResolved(
                    alcoholA: hostResolved.PlayerAlcohol,
                    alcoholMaxA: hostResolved.PlayerAlcoholMax,
                    bustedA: hostResolved.PlayerBusted,
                    alcoholB: hostResolved.BartenderAlcohol,
                    alcoholMaxB: hostResolved.BartenderAlcoholMax,
                    bustedB: hostResolved.BartenderBusted,
                    phase: hostResolved.Phase);

                Log($"Copy A BridgeTurnResolved phase={hostResolved.Phase} A={hostResolved.PlayerAlcohol}/{hostResolved.PlayerAlcoholMax} B={hostResolved.BartenderAlcohol}/{hostResolved.BartenderAlcoholMax}");

                if (!wasEnded && matchEnded is not null)
                {
                    Log(MatchOutcomeFormatter.FormatSummaryRu(matchEnded));
                    FlushOutboxToGuest();
                }

                // Send authoritative mirrored drinker status to Guest B (Player=B, Bartender=A).
                _lastSyncStatusForGuest = new BridgeSyncDrinkerStatusCommand(
                    V: BridgeProtocolConstants.Version,
                    Type: BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus,
                    Match: hostResolved.Match,
                    Turn: hostResolved.Turn,
                    Choice: hostResolved.Choice,
                    Phase: hostResolved.Phase,
                    PlayerAlcohol: hostResolved.BartenderAlcohol,
                    PlayerAlcoholMax: hostResolved.BartenderAlcoholMax,
                    BartenderAlcohol: hostResolved.PlayerAlcohol,
                    BartenderAlcoholMax: hostResolved.PlayerAlcoholMax);
                _syncStatusSentToCurrentGuest = false;
                TrySendCachedSyncStatus();

                if (!isNonResolvingStatusPhase)
                {
                    // Send strictly T07-filtered snapshot to Guest B.
                    string snapForB = Engine.GetSnapshotJson(PlayerId.B);
                    SendToGuest(snapForB);
                    TryCompareResolutions();
                }
                break;

            default:
                var mappedRecord = RemapBridgeKey(record);
                var outcome = Bridge.ApplyInbound(Engine, mappedRecord);
                Log($"Copy A {record.Message.Type} -> {outcome.Action} (seq={Engine.State.Seq})");
                if (outcome.Action == "reconciled_not_executed")
                {
                    _bridgeProxy.RestoreReadyAfterNotExecuted();
                }
                else if (outcome.Action == "reconciled_unknown_paused" && Engine.LastMatchPaused is { } pausedMsg)
                {
                    Lobby?.MarkPaused(pausedMsg.Reason);
                    if (Server.IsGuestConnected)
                    {
                        SendToGuest(ProtocolJson.Serialize(pausedMsg));
                    }
                    Log(FormatPauseLog(pausedMsg));
                    OnMatchPaused?.Invoke(pausedMsg);
                }
                while (!Engine.State.IsPaused &&
                       !Engine.State.IsMatchEnded &&
                       _queuedLocalPlayerASlots.Count > 0 &&
                       Engine.State.ActiveChoice is { State: ChoiceState.Open, Actor: PlayerId.A })
                {
                    int queuedSlot = _queuedLocalPlayerASlots.Dequeue();
                    SubmitLocalPlayerASelection(queuedSlot);
                }
                FlushOutboxToGuest();
                break;
        }
    }

    private void HandleGuestWireLine(string line)
    {
        var type = ProtocolJson.PeekMessageType(line);
        if (type == ProtocolConstants.TypeReconnectRequest)
        {
            HandleGuestReconnectRequest(line);
            return;
        }

        if (type == "RoomLeave")
        {
            HandleSafeExitFromPause();
            if (Server is TcpJsonlHostServer tcp)
                tcp.DropGuest();
            return;
        }

        if (type == ProtocolConstants.TypeChooseGlass)
        {
            var parsedChoose = ProtocolJson.ParseChooseGlass(line);
            if (parsedChoose.IsValid && parsedChoose.Value is { } chooseCmd &&
                Engine.State.ActiveChoice is { State: ChoiceState.Open, Actor: PlayerId.B } openChoice &&
                openChoice.Key == new ChoiceKey(chooseCmd.Match, chooseCmd.Turn, chooseCmd.Choice) &&
                (_queuedLocalPlayerASlots.Contains(chooseCmd.Slot) || _bridgeProxy.BusySlotForTurn(chooseCmd.Turn) == chooseCmd.Slot))
            {
                Log($"Guest B ChooseGlass(slot={chooseCmd.Slot}) rejected: slot_taken_by_host (Host A already holds slot {chooseCmd.Slot} on Copy A).");
                if (EnableSlotLockBroadcast)
                {
                    var relockCmd = new BridgeLockSlotCommand(
                        V: BridgeProtocolConstants.Version,
                        Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                        Match: Engine.State.MatchId,
                        Turn: Engine.State.Turn,
                        Slot: chooseCmd.Slot);
                    SendToGuest(BridgeProtocolJson.Serialize(relockCmd));
                }

                // C7: Reopen a fresh ChoiceRequested for B without the host-held slot so Guest B is not deadlocked by _sentChoiceKeysForB.
                int[] remainingForB = openChoice.AllowedSlots
                    .Where(s => s != chooseCmd.Slot &&
                                !_queuedLocalPlayerASlots.Contains(s) &&
                                _bridgeProxy.BusySlotForTurn(chooseCmd.Turn) != s)
                    .ToArray();
                if (remainingForB.Length > 0)
                {
                    openChoice.State = ChoiceState.Closed;
                    var reopened = Engine.OpenNextActorChoice(PlayerId.B, allowedSlots: remainingForB);
                    Log($"Reopened choice {reopened.Choice} for Guest B after slot_taken_by_host slots=[{string.Join(",", reopened.Slots)}].");
                    FlushOutboxToGuest();
                }
                return;
            }

            var res = Engine.HandleChooseGlass(PlayerId.B, line);
            Log($"Guest B ChooseGlass -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
            if (res.Accepted && EnableSlotLockBroadcast && Engine.State.ActiveChoice?.ReservedSlot is { } lockedSlot)
            {
                Bridge.SendLockSlot(new BridgeLockSlotCommand(
                    V: BridgeProtocolConstants.Version,
                    Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                    Match: Engine.State.MatchId,
                    Turn: Engine.State.Turn,
                    Slot: lockedSlot));
                Log($"Sent BridgeLockSlot(turn={Engine.State.Turn}, slot={lockedSlot}) to Host Copy A.");
            }
            FlushOutboxToGuest();
            return;
        }

        if (type == ProtocolConstants.TypeCheckGlass)
        {
            var res = Engine.HandleCheckGlass(PlayerId.B, line);
            Log($"Guest B CheckGlass -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"} (host A sees fact only)");
            if (res.Accepted && Engine.State.GlobalRule.IsActive)
            {
                PublishAuthoritativeDrinkerStatus("GlobalRuleUpdated", alsoSyncHostBridge: true);
            }
            FlushOutboxToGuest();
            return;
        }

        if (type == ProtocolConstants.TypeUseTwoHands)
        {
            var res = Engine.HandleUseTwoHands(PlayerId.B, line);
            Log($"Guest B UseTwoHands -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
            if (res.Accepted && Engine.State.GlobalRule.IsActive)
            {
                PublishAuthoritativeDrinkerStatus("GlobalRuleUpdated", alsoSyncHostBridge: true);
            }
            FlushOutboxToGuest();
            return;
        }

        if (type == ProtocolConstants.TypeUseDemonLiver)
        {
            var res = Engine.HandleUseDemonLiver(PlayerId.B, line);
            Log($"Guest B UseDemonLiver -> accepted={res.Accepted}, status={res.Status}, reason={res.Reason ?? "-"}");
            if (res.Accepted)
            {
                PublishAuthoritativeDrinkerStatus("PerkUpdated", alsoSyncHostBridge: true);
            }
            FlushOutboxToGuest();
            return;
        }

        if (type == BridgeProtocolConstants.TypeBridgePlayerStatusChanged)
        {
            var parsed = BridgeProtocolJson.ParseInbound(line);
            if (parsed.IsValid && parsed.Value is BridgePlayerStatusChangedMessage guestStatus)
            {
                Log($"Guest B BridgePlayerStatusChanged Alcohol={guestStatus.AlcoholCurrent}/{guestStatus.AlcoholMax} (dAlc={guestStatus.AlcoholDelta}, dMax={guestStatus.AlcoholMaxDelta})");
                if (!Engine.State.IsMatchEnded && !Engine.State.IsPaused)
                {
                    var guestStatusRes = Engine.ApplyMidTurnStatusChange(PlayerId.B, guestStatus.AlcoholCurrent, guestStatus.AlcoholMax);
                    if (guestStatusRes.Accepted)
                    {
                        var a = Engine.State.Players[PlayerId.A];
                        var b = Engine.State.Players[PlayerId.B];
                        string choiceId = Engine.State.ActiveChoice?.Key.Choice ?? guestStatus.Choice;
                        var hostSync = new BridgeSyncDrinkerStatusCommand(
                            V: BridgeProtocolConstants.Version,
                            Type: BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus,
                            Match: Engine.State.MatchId,
                            Turn: Engine.State.Turn,
                            Choice: choiceId,
                            Phase: "OpponentStatusUpdated",
                            PlayerAlcohol: a.AlcoholCurrent,
                            PlayerAlcoholMax: a.AlcoholMax,
                            BartenderAlcohol: b.AlcoholCurrent,
                            BartenderAlcoholMax: b.AlcoholMax);
                        Bridge.SendSyncDrinkerStatus(hostSync);
                        Log($"Sent BridgeSyncDrinkerStatus (OpponentStatusUpdated) to Host Copy A (A={a.AlcoholCurrent}/{a.AlcoholMax}, B={b.AlcoholCurrent}/{b.AlcoholMax}).");
                    }
                }
            }
            return;
        }

        if (type == BridgeProtocolConstants.TypeBridgeLockSlot)
        {
            var parsedLock = BridgeProtocolJson.ParseLockSlot(line);
            if (parsedLock.IsValid && parsedLock.Value is { } guestLock &&
                !Engine.State.IsMatchEnded && !Engine.State.IsPaused &&
                guestLock.Turn == Engine.State.Turn &&
                guestLock.Slot is >= 0 and <= 2)
            {
                if (_queuedLocalPlayerASlots.Contains(guestLock.Slot))
                {
                    Log($"Ignored Guest B early BridgeLockSlot(slot={guestLock.Slot}): already held by Host A.");
                }
                else
                {
                    _earlyLockedGuestBSlots.Add(guestLock.Slot);
                    if (EnableSlotLockBroadcast)
                    {
                        Bridge.SendLockSlot(new BridgeLockSlotCommand(
                            V: BridgeProtocolConstants.Version,
                            Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                            Match: Engine.State.MatchId,
                            Turn: Engine.State.Turn,
                            Slot: guestLock.Slot));
                        Log($"Forwarded Guest B early BridgeLockSlot(turn={Engine.State.Turn}, slot={guestLock.Slot}) to Host Copy A.");
                    }
                }
            }
            return;
        }

        if (type == BridgeProtocolConstants.TypeBridgeBoardState)
        {
            var parsed = BridgeProtocolJson.ParseInbound(line);
            if (parsed.IsValid && parsed.Value is BridgeBoardStateMessage guestBoardState)
            {
                bool isSkillMutation = string.Equals(guestBoardState.Reason, "skill_mutation", StringComparison.Ordinal);
                if (!Engine.State.IsMatchEnded && !Engine.State.IsPaused && isSkillMutation && guestBoardState.Turn == Engine.State.Turn)
                {
                    string choiceId = Engine.State.ActiveChoice?.Key.Choice ?? guestBoardState.Choice;
                    var normalized = guestBoardState with
                    {
                        Match = Engine.State.MatchId,
                        Turn = Engine.State.Turn,
                        Choice = choiceId,
                    };
                    LastHostBoardState = normalized;
                    PopulateDefaultSecretsFromBoardState(normalized, refreshKnownSlots: true);
                    var syncCmd = new BridgeSyncBoardCommand(
                        V: BridgeProtocolConstants.Version,
                        Type: BridgeProtocolConstants.TypeBridgeSyncBoard,
                        Match: normalized.Match,
                        Turn: normalized.Turn,
                        Choice: normalized.Choice,
                        BoardHash: normalized.BoardHash,
                        Slots: normalized.Slots);
                    Bridge.SendSyncBoard(syncCmd);
                    Log($"Guest B board skill_mutation applied (turn={normalized.Turn}, hash={normalized.BoardHash}) -> synced to Host Copy A.");
                }
                else
                {
                    Log($"Ignored Guest B BridgeBoardState (reason={guestBoardState.Reason ?? "null"}, turn={guestBoardState.Turn}, hostTurn={Engine.State.Turn}, ended={Engine.State.IsMatchEnded}, paused={Engine.State.IsPaused}).");
                }
            }
            return;
        }

        if (type == BridgeProtocolConstants.TypeBridgeTurnResolved)
        {
            var parsed = BridgeProtocolJson.ParseInbound(line);
            if (parsed.IsValid && parsed.Value is BridgeTurnResolvedMessage guestResolved)
            {
                LastGuestTurnResolved = guestResolved;
                Log($"Guest B BridgeTurnResolved phase={guestResolved.Phase} Player(B)={guestResolved.PlayerAlcohol}/{guestResolved.PlayerAlcoholMax} Bartender(A)={guestResolved.BartenderAlcohol}/{guestResolved.BartenderAlcoholMax}");
                TryCompareResolutions();
            }
            return;
        }

        Log($"Ignored unexpected Guest wire message type={type ?? "null"}");
    }

    private void HandleGuestReconnectRequest(string line)
    {
        var parsedReq = ProtocolJson.ParseReconnectRequest(line);
        int clientLastSeq = parsedReq.IsValid && parsedReq.Value is not null ? parsedReq.Value.LastSeq : Engine.State.Seq;

        var res = Engine.HandleReconnectRequest(line);
        if (res.Accepted && res.AcceptedMessage is not null)
        {
            _exitedByLeave = false;
            _sentOutboxCursor = Engine.Outbox.Count;
            _resendActiveChoiceToGuest = false;
            Lobby?.MarkReconnected();

            SendToGuest(ProtocolJson.Serialize(res.AcceptedMessage));

            // C7: Replay missed GlassSelected(A) for current turn and MatchEnded when Guest reconnected with lastSeq < host.Seq.
            if (clientLastSeq < Engine.State.Seq)
            {
                foreach (var ev in Engine.EmittedGlassSelected)
                {
                    if (ev.Actor == "A" && ev.Turn == Engine.State.Turn && ev.Seq > clientLastSeq)
                    {
                        SendToGuest(ProtocolJson.Serialize(ev));
                        Log($"Replayed missed GlassSelected(A, turn={ev.Turn}, slot={ev.Slot}, seq={ev.Seq}) to reconnected Guest B.");
                    }
                }

                if (Engine.EmittedMatchEnded is { } endedEv && endedEv.Seq > clientLastSeq)
                {
                    SendToGuest(ProtocolJson.Serialize(endedEv));
                    Log($"Replayed missed MatchEnded(seq={endedEv.Seq}, outcome={endedEv.Outcome}) to reconnected Guest B.");
                }
            }

            // Sync board and authoritative drinker status to Guest Copy B without triggering a duplicate Drink.
            _syncBoardSentToCurrentGuest = false;
            TrySendCachedSyncBoard();
            PublishAuthoritativeDrinkerStatus("ReconnectSync", alsoSyncHostBridge: false);

            // C7: Flush any Player A selections queued while Guest was disconnected/paused.
            while (!Engine.State.IsPaused &&
                   !Engine.State.IsMatchEnded &&
                   _queuedLocalPlayerASlots.Count > 0 &&
                   Engine.State.ActiveChoice is { State: ChoiceState.Open, Actor: PlayerId.A })
            {
                int queuedSlot = _queuedLocalPlayerASlots.Dequeue();
                SubmitLocalPlayerASelection(queuedSlot);
            }
            FlushOutboxToGuest();

            Log($"Guest B reconnected (match={res.AcceptedMessage.Match}, seq={res.AcceptedMessage.Seq}, openChoice={res.AcceptedMessage.OpenChoice?.Choice ?? "none"}).");
            OnGuestReconnected?.Invoke(res.AcceptedMessage);
            return;
        }

        if (res.PausedMessage is not null)
        {
            _sentOutboxCursor = Engine.Outbox.Count;
            Lobby?.MarkPaused(res.PausedMessage.Reason);
            SendToGuest(ProtocolJson.Serialize(res.PausedMessage));
            Log(FormatPauseLog(res.PausedMessage));
            OnMatchPaused?.Invoke(res.PausedMessage);
            return;
        }

        Log($"Rejected invalid ReconnectRequest: {res.Reason ?? "invalid"}");
    }

    private BridgeInboundRecord RemapBridgeKey(BridgeInboundRecord record)
    {
        if (record.Message is null)
            return record;

        var hostKey = _bridgeProxy.ResolveHostKey(record.Message.Key);
        if (hostKey == record.Message.Key)
            return record;

        BridgeInboundMessage remapped = record.Message switch
        {
            BridgeConfirmedMessage c => c with { Match = hostKey.Match, Turn = hostKey.Turn, Choice = hostKey.Choice },
            BridgeRejectedMessage r => r with { Match = hostKey.Match, Turn = hostKey.Turn, Choice = hostKey.Choice },
            BridgeBoardExpiredMessage e => e with { Match = hostKey.Match, Turn = hostKey.Turn, Choice = hostKey.Choice },
            BridgeReconcileResultMessage rr => rr with { Match = hostKey.Match, Turn = hostKey.Turn, Choice = hostKey.Choice },
            _ => record.Message,
        };

        return record with { Message = remapped };
    }

    private void TrySendCachedSyncBoard()
    {
        if (Engine.State.IsPaused || _syncBoardSentToCurrentGuest || LastHostBoardState is null || !Server.IsGuestConnected)
            return;

        var syncCmd = new BridgeSyncBoardCommand(
            V: BridgeProtocolConstants.Version,
            Type: BridgeProtocolConstants.TypeBridgeSyncBoard,
            Match: LastHostBoardState.Match,
            Turn: LastHostBoardState.Turn,
            Choice: LastHostBoardState.Choice,
            BoardHash: LastHostBoardState.BoardHash,
            Slots: LastHostBoardState.Slots);

        if (SendToGuest(BridgeProtocolJson.Serialize(syncCmd)))
        {
            _syncBoardSentToCurrentGuest = true;
            Log($"Sent BridgeSyncBoard (hash={syncCmd.BoardHash}) to Guest B.");
        }
    }

    private void TrySendCachedSyncStatus()
    {
        if (Engine.State.IsPaused || _syncStatusSentToCurrentGuest || _lastSyncStatusForGuest is null || !Server.IsGuestConnected)
            return;

        if (SendToGuest(BridgeProtocolJson.Serialize(_lastSyncStatusForGuest)))
        {
            _syncStatusSentToCurrentGuest = true;
            Log($"Sent BridgeSyncDrinkerStatus (turn={_lastSyncStatusForGuest.Turn} B={_lastSyncStatusForGuest.PlayerAlcohol}/{_lastSyncStatusForGuest.PlayerAlcoholMax} A={_lastSyncStatusForGuest.BartenderAlcohol}/{_lastSyncStatusForGuest.BartenderAlcoholMax}) to Guest B.");
        }
    }

    private void TryResendActiveChoiceToReconnectedGuest()
    {
        if (Engine.State.IsPaused || !_resendActiveChoiceToGuest || !Server.IsGuestConnected)
            return;

        _resendActiveChoiceToGuest = false;
        if (Engine.State.ActiveChoice is { State: ChoiceState.Open } active)
        {
            var msg = new ChoiceRequestedMessage(
                V: ProtocolConstants.Version,
                Type: ProtocolConstants.TypeChoiceRequested,
                Match: active.Key.Match,
                Turn: active.Key.Turn,
                Choice: active.Key.Choice,
                Actor: active.Actor.ToWire(),
                Slots: active.AllowedSlots.ToArray());
            SendToGuest(ProtocolJson.Serialize(msg));
            Log($"Resent active ChoiceRequested ({active.Key.Choice}, actor={active.Actor}) to reconnected Guest B.");
        }
    }

    private void FlushOutboxToGuest()
    {
        if (Engine.State.IsPaused || !Server.IsGuestConnected)
            return;

        var outbox = Engine.Outbox;
        while (_sentOutboxCursor < outbox.Count)
        {
            var env = outbox[_sentOutboxCursor];
            if (env.Recipient == PlayerId.B)
            {
                if (!SendToGuest(env.Json))
                    break;
            }
            _sentOutboxCursor++;
        }
    }

    private bool SendToGuest(string jsonLine)
    {
        if (!Server.SendLine(jsonLine))
            return false;

        SentToGuestWireLines.Add(jsonLine);
        return true;
    }

    private void TryCompareResolutions()
    {
        if (LastHostTurnResolved is null || LastGuestTurnResolved is null)
            return;

        LastComparison = Engine.CompareGuestResolution(LastGuestTurnResolved);
        Log($"Turn resolution comparison: {LastComparison.Summary}");
    }

    public bool AutoStartRematchOnTurnZero { get; set; } = true;

    public string StartRematch(string? newMatchId = null, int initialTurn = 0, PlayerId firstActor = PlayerId.B)
    {
        string nextMatchId = Engine.ResetForRematch(newMatchId, initialTurn);
        _bridgeProxy.ResetForNewMatch();
        _queuedLocalPlayerASlots.Clear();
        _earlyLockedGuestBSlots.Clear();
        LastHostTurnResolved = null;
        LastGuestTurnResolved = null;
        LastComparison = null;
        _lastSyncStatusForGuest = null;
        _syncStatusSentToCurrentGuest = false;

        var startedJson = JsonSerializer.Serialize(new
        {
            v = ProtocolConstants.Version,
            type = "MatchStarted",
            roomCode = Lobby?.RoomCode ?? string.Empty,
            match = nextMatchId,
            modVersion = Lobby?.ModVersion ?? RoomLobby.CurrentMod,
        });
        SendToGuest(startedJson);

        var opened = Engine.OpenNextActorChoice(firstActor);
        FlushOutboxToGuest();
        Log($"Started rematch match={nextMatchId} turn={initialTurn}: opened {opened.Choice} for {opened.Actor} slots=[{string.Join(",", opened.Slots)}]");
        return nextMatchId;
    }

    private void MaybeAdvanceToNewTurn(int boardTurn, bool forceReset = false)
    {
        if (Engine.State.IsMatchEnded)
        {
            if (AutoStartRematchOnTurnZero && boardTurn == 0)
            {
                StartRematch(initialTurn: 0);
                return;
            }
            Log($"Ignoring board advance to turn {boardTurn}: match already ended ({Engine.State.Outcome}, finalSeq={Engine.State.FinalSeq}).");
            return;
        }

        if (boardTurn == Engine.State.Turn && !forceReset)
            return;

        if (Engine.State.ActiveChoice is { State: ChoiceState.Open } openOld)
        {
            openOld.State = ChoiceState.Closed;
        }

        if (Engine.State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling })
        {
            Log($"Skipping turn advance to {boardTurn}: active choice {Engine.State.ActiveChoice.Key.Choice} is {Engine.State.ActiveChoice.State}.");
            return;
        }

        Engine.State.Turn = boardTurn;
        Engine.State.Phase = "SelectGlass";
        Engine.State.ResetPersonalKnowledge();
        Engine.State.ResetTwoHandsActive();
        Engine.State.ResetGlobalRuleTurnTriggers();
        Engine.State.BoardVersion++;
        for (int i = 0; i < Engine.State.Board.Length; i++)
        {
            Engine.State.Board[i].SelectedBy = null;
            Engine.State.Board[i].IsPubliclyRevealed = false;
        }
        Engine.State.RegeneratePublicGlassIds();

        _bridgeProxy.ResetForNewTurn();
        _queuedLocalPlayerASlots.Clear();
        _earlyLockedGuestBSlots.Clear();
        LastHostTurnResolved = null;
        LastGuestTurnResolved = null;
        LastComparison = null;

        var opened = Engine.OpenNextActorChoice(PlayerId.B);
        Log($"Advanced to turn {boardTurn}: opened {opened.Choice} for {opened.Actor} slots=[{string.Join(",", opened.Slots)}]");
    }

    private bool ShouldPopulateSecretsFromBoardState() =>
        Engine.State.Board.All(g =>
            g.SecretContent.StartsWith("secret_glass_", StringComparison.Ordinal) ||
            g.SecretContent.StartsWith("drink:", StringComparison.Ordinal));

    private void PopulateDefaultSecretsFromBoardState(BridgeBoardStateMessage boardState, bool refreshKnownSlots = false)
    {
        if (!ShouldPopulateSecretsFromBoardState())
            return;

        var formatted = FormatBoardStateSecrets(boardState);
        for (int i = 0; i < Engine.State.Board.Length && i < formatted.Length; i++)
        {
            Engine.State.Board[i].SecretContent = formatted[i];
            if (refreshKnownSlots)
            {
                foreach (var player in Engine.State.Players.Values)
                {
                    if (player.PersonalKnownGlasses.ContainsKey(i))
                    {
                        player.PersonalKnownGlasses[i] = formatted[i];
                    }
                }
            }
        }
    }

    private static string[] FormatBoardStateSecrets(BridgeBoardStateMessage boardState) =>
        boardState.Slots
            .OrderBy(s => s.Slot)
            .Select(s => $"drink:{s.DrinkId}:alc:{s.Alcohol}:x{s.Multiplier:0.##}")
            .ToArray();

    private void Log(string message) => OnLog?.Invoke($"[HOST] {message}");

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Server.Dispose();
    }
}

/// <summary>
/// Coordinates Guest Copy B (FileSpoolBridgeAdapter) and TCP JSONL client to Sidecar Host A.
/// </summary>
public sealed class TwoCopyGuestSession : IDisposable
{
    private readonly Queue<(ChoiceKey Key, int Slot)> _queuedRemoteExecutes = new();
    private readonly Queue<(int Turn, int Slot)> _queuedLocalPlayerBSlots = new();
    private readonly HashSet<ChoiceKey> _sentChoiceKeysForB = new();
    private readonly HashSet<ChoiceKey> _dispatchedBridgeKeys = new();
    private int _extraBridgeKeySeq;
    private int _remoteDispatchedTurn = -1;
    private int _remoteDispatchedInTurn;
    private bool _awaitingRemoteConfirm;
    private bool _leaving;
    private bool _disposed;

    public FileSpoolBridgeAdapter Bridge { get; }
    public IGuestPeerTransport Client { get; }
    public bool RequireBridgeReadyForRemoteExecute { get; set; } = true;
    public bool AllowDirectExtraTwoHandsExecute { get; set; }

    public bool IsPaused { get; private set; }
    public string? PauseReason { get; private set; }
    public bool CanExitFromPause { get; private set; }
    public MatchPausedMessage? LastMatchPaused { get; private set; }
    public ReconnectAcceptedMessage? LastReconnectAccepted { get; private set; }
    public string? LastMatchId { get; private set; }

    public ChoiceRequestedMessage? LastChoiceRequestedForB { get; private set; }
    public ChoiceRequestedMessage? LastChoiceRequested { get; private set; }
    public List<ChoiceRequestedMessage> ReceivedChoiceRequested { get; } = new();
    public BridgeReadyMessage? PendingBridgeReady { get; private set; }
    public BridgeSyncBoardCommand? LastSyncBoard { get; private set; }
    public BridgeSyncDrinkerStatusCommand? LastSyncDrinkerStatus { get; private set; }
    public BridgeTurnResolvedMessage? LastTurnResolved { get; private set; }
    public List<GlassSelectedEvent> ReceivedGlassSelected { get; } = new();
    public List<GlassCheckedEvent> ReceivedGlassChecked { get; } = new();
    public List<TwoHandsActivatedEvent> ReceivedTwoHandsActivated { get; } = new();
    public List<PerkActivatedEvent> ReceivedPerkActivated { get; } = new();
    public List<GlobalRuleActivatedEvent> ReceivedGlobalRuleActivated { get; } = new();
    public List<GlobalRuleTriggeredEvent> ReceivedGlobalRuleTriggered { get; } = new();
    public MatchEndedEvent? ReceivedMatchEnded { get; private set; }
    public int ReceivedMatchEndedCount { get; private set; }
    public string? LastOutcome { get; private set; }
    public List<string> ReceivedSnapshots { get; } = new();
    public List<string> ReceivedWireLines { get; } = new();
    public int LocalConfirmedCount { get; private set; }
    public int LastSeq { get; private set; }
    public string LastPhase { get; private set; } = "SelectGlass";

    public event Action<string>? OnLog;
    public event Action<MatchPausedMessage>? OnMatchPaused;
    public event Action<ReconnectAcceptedMessage>? OnReconnectAccepted;

    public TwoCopyGuestSession(
        string ipcDir,
        TimeSpan? confirmationTimeout = null,
        bool clearSpool = false)
        : this(ipcDir, new TcpJsonlGuestClient(), confirmationTimeout, clearSpool)
    {
    }

    public TwoCopyGuestSession(
        string ipcDir,
        IGuestPeerTransport clientTransport,
        TimeSpan? confirmationTimeout = null,
        bool clearSpool = false)
    {
        Bridge = new FileSpoolBridgeAdapter(ipcDir, confirmationTimeout);
        if (clearSpool)
        {
            Bridge.ClearSpool();
        }

        Client = clientTransport ?? throw new ArgumentNullException(nameof(clientTransport));
        Client.OnDisconnected += () =>
        {
            Log("Disconnected from Host A.");
            bool matchWasActive = ReceivedMatchEnded is null &&
                (Lobby is { MatchStarted: true } || (Lobby is null && LastMatchId is not null));
            if (matchWasActive && !_leaving)
            {
                IsPaused = true;
                PauseReason = ProtocolConstants.PauseReasonGuestDisconnected;
                CanExitFromPause = true;
                LastPhase = "Paused";
                Log($"ПАУЗА: соперник отключился / потеряна связь (match={LastMatchId ?? "?"}, seq={LastSeq}) — ожидание переподключения или выход.");
            }
        };
    }

    public RoomLobby? Lobby { get; private set; }
    public RoomLobby EnableLobby(string code, string mod = RoomLobby.CurrentMod)
    {
        if (Client is WebSocketJsonlGuestTransport ws) ws.RequireHost = true;
        Lobby = new RoomLobby(code, mod, Client.SendLine);
        Client.OnDisconnected += Lobby.Disconnect;
        return Lobby;
    }

    public void Connect(string host, int port)
    {
        if (Client is not TcpJsonlGuestClient tcpClient)
            throw new InvalidOperationException("Connect(host, port) is only supported for TCP guest transport.");

        tcpClient.Connect(host, port);
        Lobby?.Join();
        Log($"Connected to Host {host}:{port}, IPC={Bridge.IpcRootDirectory}");
    }

    public void ConnectRelay()
    {
        if (Client is not WebSocketJsonlGuestTransport wsClient)
            throw new InvalidOperationException("ConnectRelay() is only supported for WebSocket relay guest transport.");

        wsClient.Connect();
        Lobby?.Join();
        Log($"Connected to Host via {wsClient.TransportDescription}, IPC={Bridge.IpcRootDirectory}");
    }

    private long _lastLobbyJoinTickMs;

    public void ConnectSteam()
    {
        if (Client is not SteamGatewayGuestTransport steamClient)
            throw new InvalidOperationException("ConnectSteam() is only supported for Steam gateway guest transport.");

        steamClient.OnHostConnected += () =>
        {
            _lastLobbyJoinTickMs = Environment.TickCount64;
            Lobby?.Join();
        };
        steamClient.Connect();
        if (steamClient.IsHostConnected)
        {
            _lastLobbyJoinTickMs = Environment.TickCount64;
            Lobby?.Join();
        }
        Log($"Connected to Steam gateway {steamClient.TransportDescription}, IPC={Bridge.IpcRootDirectory}");
    }

    public bool SendReconnectRequest(string matchId, int lastSeq, string? roomCode = null, string? modVersion = null)
    {
        var req = new ReconnectRequestMessage(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeReconnectRequest,
            RoomCode: roomCode ?? Lobby?.RoomCode ?? string.Empty,
            Match: matchId,
            LastSeq: lastSeq,
            ModVersion: modVersion ?? Lobby?.ModVersion ?? RoomLobby.CurrentMod,
            ProtocolVersion: ProtocolConstants.Version);
        bool sent = Client.SendLine(ProtocolJson.Serialize(req));
        Log($"Sent ReconnectRequest match={matchId} lastSeq={lastSeq} ok={sent}");
        return sent;
    }

    public void ConnectForReconnect(string host, int port, string matchId, int lastSeq)
    {
        if (Client is not TcpJsonlGuestClient tcpClient)
            throw new InvalidOperationException("ConnectForReconnect(host, port, ...) is only supported for TCP guest transport.");

        LastMatchId = matchId;
        LastSeq = lastSeq;
        tcpClient.Connect(host, port);
        SendReconnectRequest(matchId, lastSeq);
        Log($"Reconnecting to Host {host}:{port} (match={matchId}, lastSeq={lastSeq}), IPC={Bridge.IpcRootDirectory}");
    }

    public void ConnectRelayForReconnect(string matchId, int lastSeq)
    {
        if (Client is not WebSocketJsonlGuestTransport wsClient)
            throw new InvalidOperationException("ConnectRelayForReconnect(...) is only supported for WebSocket relay guest transport.");

        LastMatchId = matchId;
        LastSeq = lastSeq;
        wsClient.Connect();
        SendReconnectRequest(matchId, lastSeq);
        Log($"Reconnecting to Host via {wsClient.TransportDescription} (match={matchId}, lastSeq={lastSeq}), IPC={Bridge.IpcRootDirectory}");
    }

    public void ConnectSteamForReconnect(string matchId, int lastSeq)
    {
        if (Client is not SteamGatewayGuestTransport steamClient)
            throw new InvalidOperationException("ConnectSteamForReconnect(...) is only supported for Steam gateway guest transport.");

        LastMatchId = matchId;
        LastSeq = lastSeq;
        steamClient.OnHostConnected += () => SendReconnectRequest(matchId, lastSeq);
        steamClient.Connect();
        if (steamClient.IsHostConnected)
        {
            SendReconnectRequest(matchId, lastSeq);
        }
        Log($"Reconnecting to Steam gateway {steamClient.TransportDescription} (match={matchId}, lastSeq={lastSeq}), IPC={Bridge.IpcRootDirectory}");
    }

    public void LeaveFromPause()
    {
        _leaving = true;
        if (Lobby is not null)
        {
            Lobby.Leave();
        }
        else
        {
            Client.SendLine(ProtocolJson.Serialize(new { v = 0, type = "RoomLeave", roomCode = "" }));
        }
        IsPaused = false;
        PauseReason = null;
        CanExitFromPause = false;
        Log("Безопасный выход из паузы (Guest B).");
    }

    public void Tick()
    {
        // 1. Drain TCP lines from Host A.
        while (Client.TryDequeueLine(out var line))
        {
            if (Lobby?.Consume(line) != true) HandleHostWireLine(line);
        }

        if (Lobby is { MatchStarted: false })
        {
            if (!Lobby.HostConnected && Lobby.Reason is null &&
                Client is SteamGatewayGuestTransport steamClient && steamClient.IsHostConnected)
            {
                long now = Environment.TickCount64;
                if (now - _lastLobbyJoinTickMs >= 1500)
                {
                    _lastLobbyJoinTickMs = now;
                    Lobby.Join();
                }
            }
            return;
        }

        // 2. Poll Guest Copy B bridge spool.
        foreach (var record in Bridge.PollInbound())
        {
            HandleGuestBridgeRecord(record);
        }
    }

    public bool SendChooseGlass(int slot, ChoiceKey? explicitKey = null)
    {
        if (IsPaused || Lobby is { MatchStarted: false }) return false;
        var key = explicitKey ?? (LastChoiceRequestedForB is not null
            ? new ChoiceKey(LastChoiceRequestedForB.Match, LastChoiceRequestedForB.Turn, LastChoiceRequestedForB.Choice)
            : null);

        if (key is null)
        {
            Log($"Cannot send ChooseGlass(slot={slot}): no ChoiceRequested for B yet.");
            return false;
        }

        var cmd = new ChooseGlassCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeChooseGlass,
            Match: key.Match,
            Turn: key.Turn,
            Choice: key.Choice,
            Slot: slot);

        bool sent = Client.SendLine(ProtocolJson.Serialize(cmd));
        if (sent)
        {
            _sentChoiceKeysForB.Add(key);
        }
        Log($"Sent ChooseGlass key=({key.Match},{key.Turn},{key.Choice}) slot={slot} ok={sent}");
        return sent;
    }

    public bool SendCheckGlass(int slot, string? matchId = null, int? turn = null)
    {
        if (IsPaused || Lobby is { MatchStarted: false }) return false;
        string? resolvedMatch = matchId
            ?? LastChoiceRequestedForB?.Match
            ?? LastChoiceRequested?.Match
            ?? LastSyncBoard?.Match;
        int? resolvedTurn = turn
            ?? LastChoiceRequestedForB?.Turn
            ?? LastChoiceRequested?.Turn
            ?? LastSyncBoard?.Turn;

        if (string.IsNullOrWhiteSpace(resolvedMatch) || !resolvedTurn.HasValue)
        {
            Log($"Cannot send CheckGlass(slot={slot}): match/turn unknown yet.");
            return false;
        }

        var cmd = new CheckGlassCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeCheckGlass,
            Match: resolvedMatch,
            Turn: resolvedTurn.Value,
            Slot: slot);

        bool sent = Client.SendLine(ProtocolJson.Serialize(cmd));
        Log($"Sent CheckGlass match={resolvedMatch} turn={resolvedTurn.Value} slot={slot} ok={sent}");
        return sent;
    }

    public bool SendUseTwoHands(string? matchId = null, int? turn = null)
    {
        if (IsPaused || Lobby is { MatchStarted: false }) return false;
        string? resolvedMatch = matchId
            ?? LastChoiceRequestedForB?.Match
            ?? LastChoiceRequested?.Match
            ?? LastSyncBoard?.Match;
        int? resolvedTurn = turn
            ?? LastChoiceRequestedForB?.Turn
            ?? LastChoiceRequested?.Turn
            ?? LastSyncBoard?.Turn;

        if (string.IsNullOrWhiteSpace(resolvedMatch) || !resolvedTurn.HasValue)
        {
            Log("Cannot send UseTwoHands: match/turn unknown yet.");
            return false;
        }

        var cmd = new UseTwoHandsCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeUseTwoHands,
            Match: resolvedMatch,
            Turn: resolvedTurn.Value);

        bool sent = Client.SendLine(ProtocolJson.Serialize(cmd));
        Log($"Sent UseTwoHands match={resolvedMatch} turn={resolvedTurn.Value} ok={sent}");
        return sent;
    }

    public bool SendUseDemonLiver(
        int level = 1,
        int? alcoholMaxDelta = null,
        string? matchId = null,
        int? turn = null)
    {
        if (IsPaused || Lobby is { MatchStarted: false }) return false;
        string? resolvedMatch = matchId
            ?? LastChoiceRequestedForB?.Match
            ?? LastChoiceRequested?.Match
            ?? LastSyncBoard?.Match;
        int? resolvedTurn = turn
            ?? LastChoiceRequestedForB?.Turn
            ?? LastChoiceRequested?.Turn
            ?? LastSyncBoard?.Turn;

        if (string.IsNullOrWhiteSpace(resolvedMatch) || !resolvedTurn.HasValue)
        {
            Log("Cannot send UseDemonLiver: match/turn unknown yet.");
            return false;
        }

        var cmd = new UseDemonLiverCommand(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeUseDemonLiver,
            Match: resolvedMatch,
            Turn: resolvedTurn.Value,
            Level: level,
            AlcoholMaxDelta: alcoholMaxDelta);

        bool sent = Client.SendLine(ProtocolJson.Serialize(cmd));
        Log($"Sent UseDemonLiver match={resolvedMatch} turn={resolvedTurn.Value} level={level} ok={sent}");
        return sent;
    }

    private void HandleHostWireLine(string line)
    {
        ReceivedWireLines.Add(line);
        var type = ProtocolJson.PeekMessageType(line);

        switch (type)
        {
            case BridgeProtocolConstants.TypeBridgeSyncBoard:
            {
                var parsed = BridgeProtocolJson.ParseSyncBoard(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    LastSyncBoard = parsed.Value;
                    Bridge.SendSyncBoard(parsed.Value);
                    Log($"Forwarded BridgeSyncBoard hash={parsed.Value.BoardHash} to Copy B bridge.");
                }
                break;
            }

            case BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus:
            {
                var parsed = BridgeProtocolJson.ParseSyncDrinkerStatus(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    LastSyncDrinkerStatus = parsed.Value;
                    Bridge.SendSyncDrinkerStatus(parsed.Value);
                    Log($"Forwarded BridgeSyncDrinkerStatus (Player={parsed.Value.PlayerAlcohol}/{parsed.Value.PlayerAlcoholMax}, Bartender={parsed.Value.BartenderAlcohol}/{parsed.Value.BartenderAlcoholMax}) to Copy B bridge.");
                }
                break;
            }

            case BridgeProtocolConstants.TypeBridgeLockSlot:
            {
                var parsed = BridgeProtocolJson.ParseLockSlot(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    Bridge.SendLockSlot(parsed.Value);
                    Log($"Forwarded BridgeLockSlot (turn={parsed.Value.Turn}, slot={parsed.Value.Slot}) to Copy B bridge.");
                }
                break;
            }

            case ProtocolConstants.TypeChoiceRequested:
            {
                var parsed = ProtocolJson.ParseChoiceRequested(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    if (LastMatchId is not null && !string.Equals(LastMatchId, parsed.Value.Match, StringComparison.Ordinal))
                    {
                        ResetForNewMatch(parsed.Value.Match);
                    }
                    LastMatchId = parsed.Value.Match;
                    ReceivedChoiceRequested.Add(parsed.Value);
                    LastChoiceRequested = parsed.Value;
                    LastPhase = "SelectGlass";
                    if (parsed.Value.Actor == "B")
                    {
                        LastChoiceRequestedForB = parsed.Value;
                        while (_queuedLocalPlayerBSlots.Count > 0)
                        {
                            var queued = _queuedLocalPlayerBSlots.Dequeue();
                            if (queued.Turn != parsed.Value.Turn)
                            {
                                Log($"Discarded stale queued local Player B slot={queued.Slot} from turn={queued.Turn} (current turn={parsed.Value.Turn}).");
                                continue;
                            }
                            if (!parsed.Value.Slots.Contains(queued.Slot))
                            {
                                Log($"Discarded unavailable queued local Player B slot={queued.Slot} for choice={parsed.Value.Choice}.");
                                continue;
                            }
                            Log($"Flushing queued local Player B slot={queued.Slot} for new choice={parsed.Value.Choice}.");
                            SendChooseGlass(queued.Slot);
                            break;
                        }
                    }
                    Log($"Received ChoiceRequested choice={parsed.Value.Choice} actor={parsed.Value.Actor} slots=[{string.Join(",", parsed.Value.Slots)}]");
                }
                break;
            }

            case "MatchStarted":
            {
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("match", out var matchProp) && matchProp.ValueKind == JsonValueKind.String)
                    {
                        string newMatch = matchProp.GetString() ?? string.Empty;
                        if (!string.IsNullOrWhiteSpace(newMatch) &&
                            (ReceivedMatchEnded is not null || (LastMatchId is not null && !string.Equals(LastMatchId, newMatch, StringComparison.Ordinal))))
                        {
                            ResetForNewMatch(newMatch);
                        }
                    }
                }
                catch (JsonException)
                {
                    // Ignore malformed MatchStarted.
                }
                break;
            }

            case ProtocolConstants.TypeGlassSelected:
            {
                var parsed = ProtocolJson.ParseGlassSelected(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    LastMatchId = ev.Match;
                    ReceivedGlassSelected.Add(ev);
                    LastSeq = ev.Seq;
                    int distinctActorsThisTurn = ReceivedGlassSelected
                        .Where(e => e.Turn == ev.Turn)
                        .Select(e => e.Actor)
                        .Distinct(StringComparer.Ordinal)
                        .Count();
                    LastPhase = distinctActorsThisTurn >= 2 ? "BothSelected" : "SelectionConfirmed";
                    Log($"Received GlassSelected actor={ev.Actor} slot={ev.Slot} seq={ev.Seq}");

                    // Host A's selection must be replayed by Bartender on Guest Copy B.
                    if (ev.Actor == "A")
                    {
                        if (_remoteDispatchedTurn != ev.Turn)
                        {
                            _remoteDispatchedTurn = ev.Turn;
                            _remoteDispatchedInTurn = 0;
                            _awaitingRemoteConfirm = false;
                        }
                        var evKey = new ChoiceKey(ev.Match, ev.Turn, ev.Choice);
                        bool canDirectExtra = AllowDirectExtraTwoHandsExecute && _remoteDispatchedInTurn >= 1 && !_awaitingRemoteConfirm;
                        if (_awaitingRemoteConfirm || (!canDirectExtra && RequireBridgeReadyForRemoteExecute && (PendingBridgeReady is null || PendingBridgeReady.Turn != ev.Turn)))
                        {
                            _queuedRemoteExecutes.Enqueue((evKey, ev.Slot));
                            Log($"Queued BridgeExecute(turn={ev.Turn}, slot={ev.Slot}) until Copy B is ready (awaitingConfirm={_awaitingRemoteConfirm}).");
                        }
                        else
                        {
                            _remoteDispatchedInTurn++;
                            DispatchRemoteAOnCopyB(evKey, ev.Slot);
                        }
                    }
                }
                break;
            }

            case ProtocolConstants.TypeTwoHandsActivated:
            {
                var parsed = ProtocolJson.ParseTwoHandsActivated(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedTwoHandsActivated.Add(ev);
                    LastSeq = ev.Seq;
                    Log($"Received TwoHandsActivated actor={ev.Actor} turn={ev.Turn} seq={ev.Seq}");
                }
                break;
            }

            case ProtocolConstants.TypePerkActivated:
            {
                var parsed = ProtocolJson.ParsePerkActivated(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedPerkActivated.Add(ev);
                    LastSeq = ev.Seq;
                    Log($"Received PerkActivated actor={ev.Actor} perk={ev.Perk} level={ev.Level} delta=+{ev.AlcoholMaxDelta} newMax={ev.NewAlcoholMax} seq={ev.Seq}");
                }
                break;
            }

            case ProtocolConstants.TypeGlobalRuleActivated:
            {
                var parsed = ProtocolJson.ParseGlobalRuleActivated(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedGlobalRuleActivated.Add(ev);
                    LastSeq = ev.Seq;
                    Log($"Received GlobalRuleActivated rule={ev.Rule} taxAlcohol={ev.TaxAlcohol} reqAdd={ev.RequiredAlcoholAddition} seq={ev.Seq}");
                }
                break;
            }

            case ProtocolConstants.TypeGlobalRuleTriggered:
            {
                var parsed = ProtocolJson.ParseGlobalRuleTriggered(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedGlobalRuleTriggered.Add(ev);
                    LastSeq = ev.Seq;
                    Log($"Received GlobalRuleTriggered rule={ev.Rule} actor={ev.Actor} delta=+{ev.AlcoholDelta} newAlcohol={ev.NewAlcohol} seq={ev.Seq}");
                }
                break;
            }

            case ProtocolConstants.TypeGlassChecked:
            {
                var parsed = ProtocolJson.ParseGlassChecked(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedGlassChecked.Add(ev);
                    LastSeq = ev.Seq;
                    if (ev.Actor == "B")
                    {
                        Log($"Received GlassChecked actor=B slot={ev.Slot} seq={ev.Seq} revealedContent='{ev.RevealedContent ?? "null"}'");
                    }
                    else
                    {
                        // Opponent A checked a glass: Guest B sees ONLY the fact (no reveal in Copy B).
                        Log($"Received GlassChecked actor={ev.Actor} slot={ev.Slot} seq={ev.Seq} (opponent fact only, content hidden)");
                    }
                }
                break;
            }

            case ProtocolConstants.TypeMatchEnded:
            {
                var parsed = ProtocolJson.ParseMatchEnded(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var ev = parsed.Value;
                    ReceivedMatchEndedCount++;
                    ReceivedMatchEnded = ev;
                    LastSeq = ev.Seq;
                    LastPhase = "MatchEnded";
                    LastOutcome = ev.Outcome;
                    Log(MatchOutcomeFormatter.FormatSummaryRu(ev));
                }
                break;
            }

            case ProtocolConstants.TypeMatchPaused:
            {
                var parsed = ProtocolJson.ParseMatchPaused(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var msg = parsed.Value;
                    LastMatchPaused = msg;
                    LastMatchId = msg.Match;
                    IsPaused = true;
                    PauseReason = msg.Reason;
                    CanExitFromPause = msg.CanExit;
                    LastPhase = "Paused";
                    Lobby?.MarkPaused(msg.Reason);
                    Log(TwoCopyHostSession.FormatPauseLog(msg));
                    OnMatchPaused?.Invoke(msg);
                }
                break;
            }

            case ProtocolConstants.TypeReconnectAccepted:
            {
                var parsed = ProtocolJson.ParseReconnectAccepted(line);
                if (parsed.IsValid && parsed.Value is not null)
                {
                    var msg = parsed.Value;
                    LastReconnectAccepted = msg;
                    LastMatchId = msg.Match;
                    LastSeq = msg.Seq;
                    LastPhase = msg.Snapshot.Phase;
                    LastOutcome = msg.Snapshot.Outcome;
                    IsPaused = false;
                    PauseReason = null;
                    CanExitFromPause = false;
                    Lobby?.MarkReconnected();

                    string snapJson = ProtocolJson.Serialize(msg.Snapshot);
                    ReceivedSnapshots.Add(snapJson);

                    if (msg.OpenChoice is not null)
                    {
                        ReceivedChoiceRequested.Add(msg.OpenChoice);
                        LastChoiceRequested = msg.OpenChoice;
                        if (msg.OpenChoice.Actor == "B")
                        {
                            LastChoiceRequestedForB = msg.OpenChoice;
                        }
                    }

                    Log($"ReconnectAccepted match={msg.Match} seq={msg.Seq} phase={msg.Snapshot.Phase} openChoice={msg.OpenChoice?.Choice ?? "none"}");
                    OnReconnectAccepted?.Invoke(msg);
                }
                break;
            }

            case ProtocolConstants.TypeStateSnapshot:
            {
                ReceivedSnapshots.Add(line);
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.TryGetProperty("seq", out var seqProp) && seqProp.TryGetInt32(out int seq))
                        LastSeq = seq;
                    if (root.TryGetProperty("phase", out var phaseProp) && phaseProp.ValueKind == JsonValueKind.String)
                        LastPhase = phaseProp.GetString() ?? LastPhase;
                    if (root.TryGetProperty("outcome", out var outcomeProp) && outcomeProp.ValueKind == JsonValueKind.String)
                        LastOutcome = outcomeProp.GetString() ?? LastOutcome;
                }
                catch (JsonException)
                {
                    // Ignore malformed snapshot.
                }
                Log($"Received StateSnapshot seq={LastSeq} phase={LastPhase}");
                break;
            }
        }
    }

    private void HandleGuestBridgeRecord(BridgeInboundRecord record)
    {
        if (record.Message is null)
        {
            Log($"Ignored malformed Copy B bridge file {record.FileName}: {record.ParseError}");
            return;
        }

        switch (record.Message)
        {
            case BridgeReadyMessage ready:
                PendingBridgeReady = ready;
                Log($"Copy B BridgeReady choice={ready.Choice} turn={ready.Turn} busy={ready.Busy} slots=[{string.Join(",", ready.Slots)}]");
                if (_queuedRemoteExecutes.Count > 0 && _queuedRemoteExecutes.Peek().Key.Turn == ready.Turn)
                {
                    var pending = _queuedRemoteExecutes.Dequeue();
                    if (_remoteDispatchedTurn != ready.Turn)
                    {
                        _remoteDispatchedTurn = ready.Turn;
                        _remoteDispatchedInTurn = 0;
                    }
                    _remoteDispatchedInTurn++;
                    DispatchRemoteAOnCopyB(pending.Key, pending.Slot);
                }
                break;

            case BridgePlayerSelectedMessage playerSelected:
                Log($"Copy B BridgePlayerSelected slot={playerSelected.Slot} glass={playerSelected.Glass}");
                if (LastChoiceRequestedForB is not null)
                {
                    var currentKey = new ChoiceKey(LastChoiceRequestedForB.Match, LastChoiceRequestedForB.Turn, LastChoiceRequestedForB.Choice);
                    if (_sentChoiceKeysForB.Contains(currentKey))
                    {
                        _queuedLocalPlayerBSlots.Enqueue((playerSelected.Turn, playerSelected.Slot));
                        Log($"Queued local Player B slot={playerSelected.Slot} (already sent {currentKey.Choice}; waiting for next ChoiceRequested).");
                        // Immediately notify Host A to lock this 2nd TwoHands slot so Host A cannot collide on it.
                        Client.SendLine(BridgeProtocolJson.Serialize(new BridgeLockSlotCommand(
                            V: BridgeProtocolConstants.Version,
                            Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                            Match: playerSelected.Match,
                            Turn: playerSelected.Turn,
                            Slot: playerSelected.Slot)));
                    }
                    else
                    {
                        SendChooseGlass(playerSelected.Slot);
                    }
                }
                else
                {
                    _queuedLocalPlayerBSlots.Enqueue((playerSelected.Turn, playerSelected.Slot));
                    Log($"Queued local Player B slot={playerSelected.Slot} (waiting for ChoiceRequested for B).");
                    Client.SendLine(BridgeProtocolJson.Serialize(new BridgeLockSlotCommand(
                        V: BridgeProtocolConstants.Version,
                        Type: BridgeProtocolConstants.TypeBridgeLockSlot,
                        Match: playerSelected.Match,
                        Turn: playerSelected.Turn,
                        Slot: playerSelected.Slot)));
                }
                break;

            case BridgePlayerCheckedMessage playerChecked:
                Log($"Copy B BridgePlayerChecked slot={playerChecked.Slot} glass={playerChecked.Glass}");
                SendCheckGlass(playerChecked.Slot, playerChecked.Match, playerChecked.Turn);
                break;

            case BridgePlayerUsedTwoHandsMessage usedTwoHands:
                Log("Copy B BridgePlayerUsedTwoHands");
                SendUseTwoHands(usedTwoHands.Match, usedTwoHands.Turn);
                break;

            case BridgePerkAppliedMessage perkApplied:
                Log($"Copy B BridgePerkApplied perk={perkApplied.Perk} delta={perkApplied.AlcoholMaxDelta}");
                if (string.Equals(perkApplied.Perk, PlayerState.DemonLiverPerkId, StringComparison.Ordinal))
                {
                    SendUseDemonLiver(level: 1, alcoholMaxDelta: perkApplied.AlcoholMaxDelta, matchId: perkApplied.Match, turn: perkApplied.Turn);
                }
                break;

            case BridgePlayerStatusChangedMessage statusChanged:
                Log($"Copy B BridgePlayerStatusChanged Alcohol={statusChanged.AlcoholCurrent}/{statusChanged.AlcoholMax} (dAlc={statusChanged.AlcoholDelta}, dMax={statusChanged.AlcoholMaxDelta}) -> sent to Host");
                if (!IsPaused && ReceivedMatchEnded is null)
                {
                    Client.SendLine(BridgeProtocolJson.Serialize(statusChanged));
                }
                break;

            case BridgeBoardStateMessage boardState:
                if (!IsPaused && ReceivedMatchEnded is null &&
                    string.Equals(boardState.Reason, "skill_mutation", StringComparison.Ordinal))
                {
                    Client.SendLine(BridgeProtocolJson.Serialize(boardState));
                    Log($"Copy B BridgeBoardState(skill_mutation) turn={boardState.Turn} hash={boardState.BoardHash} -> sent to Host");
                }
                break;

            case BridgeConfirmedMessage confirmed:
                if (confirmed.Ended)
                {
                    LocalConfirmedCount++;
                    PendingBridgeReady = null;
                    _awaitingRemoteConfirm = false;
                    // Flush any queued 2nd TwoHands glass from Host A directly now that GA_Fam_SelectGlass_C has ended.
                    if (AllowDirectExtraTwoHandsExecute &&
                        _queuedRemoteExecutes.Count > 0 &&
                        _queuedRemoteExecutes.Peek().Key.Turn == confirmed.Turn)
                    {
                        var extra = _queuedRemoteExecutes.Dequeue();
                        _remoteDispatchedInTurn++;
                        DispatchRemoteAOnCopyB(extra.Key, extra.Slot);
                    }
                }
                Log($"Copy B BridgeConfirmed choice={confirmed.Choice} slot={confirmed.Slot} ended={confirmed.Ended}");
                break;

            case BridgeTurnResolvedMessage resolved:
                LastTurnResolved = resolved;
                if (ReceivedMatchEnded is null)
                {
                    LastPhase = resolved.Phase;
                }
                Client.SendLine(BridgeProtocolJson.Serialize(resolved));
                Log($"Copy B BridgeTurnResolved phase={resolved.Phase} Player(B)={resolved.PlayerAlcohol}/{resolved.PlayerAlcoholMax} Bartender(A)={resolved.BartenderAlcohol}/{resolved.BartenderAlcoholMax} -> sent to Host");
                break;

            default:
                Log($"Copy B {record.Message.Type} ({record.Message.Match}/{record.Message.Turn}/{record.Message.Choice})");
                break;
        }
    }

    private void ResetForNewMatch(string newMatchId)
    {
        LastMatchId = newMatchId;
        LastSeq = 0;
        LastPhase = "SelectGlass";
        LastOutcome = null;
        ReceivedMatchEnded = null;
        LastChoiceRequested = null;
        LastChoiceRequestedForB = null;
        LastTurnResolved = null;
        PendingBridgeReady = null;
        IsPaused = false;
        PauseReason = null;
        CanExitFromPause = false;
        _queuedRemoteExecutes.Clear();
        _queuedLocalPlayerBSlots.Clear();
        _sentChoiceKeysForB.Clear();
        _dispatchedBridgeKeys.Clear();
        _extraBridgeKeySeq = 0;
        _remoteDispatchedTurn = -1;
        _remoteDispatchedInTurn = 0;
        _awaitingRemoteConfirm = false;
        Log($"Reset guest state for rematch match={newMatchId}.");
    }

    private void DispatchRemoteAOnCopyB(ChoiceKey hostKey, int slot)
    {
        ChoiceKey targetKey;
        if (PendingBridgeReady is not null)
        {
            targetKey = PendingBridgeReady.Key;
            PendingBridgeReady = null;
        }
        else
        {
            targetKey = hostKey;
            while (_dispatchedBridgeKeys.Contains(targetKey))
            {
                targetKey = new ChoiceKey(hostKey.Match, hostKey.Turn, $"{hostKey.Choice}_extra{++_extraBridgeKeySeq}");
            }
        }
        _dispatchedBridgeKeys.Add(targetKey);
        _awaitingRemoteConfirm = true;
        Bridge.ExecuteGlassSelection(targetKey, PlayerId.A, slot);
        Log($"Dispatched BridgeExecute(choice={targetKey.Choice}, slot={slot}) to Copy B bridge.");
    }

    private void Log(string message) => OnLog?.Invoke($"[GUEST] {message}");

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Client.Dispose();
    }
}
