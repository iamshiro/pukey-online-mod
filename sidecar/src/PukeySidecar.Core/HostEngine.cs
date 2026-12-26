namespace PukeySidecar.Core;

public sealed record CommandResult(bool Accepted, string Status, string? Reason = null);

public sealed record OutboundEnvelope(PlayerId Recipient, string Json);

public sealed record TurnResolutionComparison(bool IsMatch, string Summary);

public sealed record ReconnectResult(
    bool Accepted,
    ReconnectAcceptedMessage? AcceptedMessage,
    MatchPausedMessage? PausedMessage,
    string? Reason = null);

public sealed class HostEngine
{
    private readonly IBridgeAdapter _bridge;
    private readonly List<OutboundEnvelope> _outbox = new();
    private readonly List<GlassSelectedEvent> _emittedGlassSelected = new();
    private int _nextChoiceNumber;

    public MatchState State { get; }
    public bool AutoAdvanceOpponentChoice { get; set; }
    public bool EnforceTrickAlcoholCost { get; set; }
    public Func<PlayerId, IReadOnlyCollection<int>>? OpponentPreReservedSlotsProvider { get; set; }
    public int DemonLiverDeltaPerLevel { get; set; } = PlayerState.DefaultDemonLiverDeltaPerLevel;
    public IReadOnlyList<OutboundEnvelope> Outbox => _outbox;
    public IReadOnlyList<GlassSelectedEvent> EmittedGlassSelected => _emittedGlassSelected;
    public MatchEndedEvent? EmittedMatchEnded { get; private set; }
    public MatchPausedMessage? LastMatchPaused { get; private set; }
    public IReadOnlyList<TurnBoundarySnapshot> TurnBoundarySnapshots => State.TurnBoundarySnapshots;

    public HostEngine(MatchState state, IBridgeAdapter bridge)
    {
        State = state;
        _bridge = bridge;
    }

    public string ResetForRematch(
        string? newMatchId = null,
        int initialTurn = 0,
        int? alcoholMaxA = null,
        int? alcoholMaxB = null)
    {
        string nextMatchId = string.IsNullOrWhiteSpace(newMatchId)
            ? ComputeNextMatchId(State.MatchId)
            : newMatchId;
        int maxA = alcoholMaxA ?? State.Players[PlayerId.A].AlcoholMax;
        int maxB = alcoholMaxB ?? State.Players[PlayerId.B].AlcoholMax;

        State.ResetForRematch(nextMatchId, initialTurn, maxA, maxB);
        EmittedMatchEnded = null;
        LastMatchPaused = null;
        _nextChoiceNumber = 1;
        return nextMatchId;
    }

    public static string ComputeNextMatchId(string currentMatchId)
    {
        if (!string.IsNullOrWhiteSpace(currentMatchId) &&
            currentMatchId.Length >= 2 &&
            (currentMatchId[0] == 'm' || currentMatchId[0] == 'M') &&
            int.TryParse(currentMatchId.AsSpan(1), out int n) &&
            n >= 0)
        {
            return $"{currentMatchId[0]}{n + 1}";
        }

        return string.IsNullOrWhiteSpace(currentMatchId) ? "m2" : $"{currentMatchId}_2";
    }

    public ChoiceRequestedMessage OpenChoice(string choiceId, PlayerId actor, int[] slots)
    {
        if (State.IsMatchEnded)
            throw new InvalidOperationException("Cannot open a new choice after the match has ended.");

        if (State.ActiveChoice is { State: ChoiceState.Open or ChoiceState.Reserved or ChoiceState.Reconciling })
            throw new InvalidOperationException("Cannot open a new choice while another choice is active.");

        if (choiceId.StartsWith('c') && int.TryParse(choiceId.AsSpan(1), out int parsedNum) && parsedNum >= _nextChoiceNumber)
        {
            _nextChoiceNumber = parsedNum + 1;
        }

        var key = new ChoiceKey(State.MatchId, State.Turn, choiceId);
        var record = new ChoiceRecord(key, actor, slots);
        State.ActiveChoice = record;
        State.ChoiceHistory[key] = record;

        var message = new ChoiceRequestedMessage(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeChoiceRequested,
            Match: key.Match,
            Turn: key.Turn,
            Choice: key.Choice,
            Actor: actor.ToWire(),
            Slots: slots.ToArray());

        if (State.TurnBoundarySnapshots.Count == 0 || State.TurnBoundarySnapshots[^1].Turn != State.Turn)
        {
            SaveTurnBoundarySnapshots();
        }

        EmitToBoth(ProtocolJson.Serialize(message));
        return message;
    }

    public ChoiceRequestedMessage OpenChoiceFromJson(string choiceRequestedJson)
    {
        var parsed = ProtocolJson.ParseChoiceRequested(choiceRequestedJson);
        if (!parsed.IsValid || parsed.Value is null)
            throw new ArgumentException($"Invalid ChoiceRequested fixture: {parsed.ErrorReason}", nameof(choiceRequestedJson));

        var msg = parsed.Value;
        if (msg.Match != State.MatchId || msg.Turn != State.Turn)
            throw new InvalidOperationException("Fixture match/turn does not match HostEngine state.");

        return OpenChoice(msg.Choice, PlayerIdExtensions.ParseWire(msg.Actor), msg.Slots);
    }

    /// <summary>
    /// Handles a raw ChooseGlass JSON line bound strictly to the sender's connection identity.
    /// Any actor field spoofed inside the JSON payload is ignored.
    /// </summary>
    public CommandResult HandleChooseGlass(PlayerId connectionActor, string rawJsonLine)
    {
        var parsed = ProtocolJson.ParseChooseGlass(rawJsonLine);
        if (!parsed.IsValid || parsed.Value is null)
            return new(false, "rejected", parsed.ErrorReason);

        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        var cmd = parsed.Value;
        var key = new ChoiceKey(cmd.Match, cmd.Turn, cmd.Choice);

        var active = State.ActiveChoice;
        if (active is null)
            return new(false, "rejected", "no_open_choice");

        // Any duplicate/late command for a known choice that is already past Open must never re-invoke bridge.
        if (State.ChoiceHistory.TryGetValue(key, out var historical) && historical.State != ChoiceState.Open)
        {
            return new(false, "ignored_duplicate", $"choice_state_{historical.State}");
        }

        if (active.Key != key)
            return new(false, "rejected", "key_mismatch");

        if (active.Actor != connectionActor)
            return new(false, "rejected", "wrong_connection_actor");

        if (cmd.Slot < 0 || cmd.Slot >= State.Board.Length || !active.AllowedSlots.Contains(cmd.Slot))
            return new(false, "rejected", "invalid_slot");

        if (State.Board[cmd.Slot].SelectedBy is not null)
            return new(false, "rejected", "slot_already_selected");

        // Atomically reserve before invoking the game bridge.
        active.State = ChoiceState.Reserved;
        active.ReservedSlot = cmd.Slot;

        _bridge.ExecuteGlassSelection(active.Key, active.Actor, cmd.Slot);
        return new(true, "reserved");
    }

    public CommandResult HandleBridgeConfirmation(ChoiceKey key, int slot)
    {
        if (!State.ChoiceHistory.TryGetValue(key, out var record))
            return new(false, "rejected", "unknown_choice_key");

        if (record.State == ChoiceState.Closed)
            return new(false, "ignored_duplicate_confirmation", "already_closed");

        if (record.State != ChoiceState.Reserved && record.State != ChoiceState.Reconciling)
            return new(false, "rejected", $"unexpected_state_{record.State}");

        if (record.ReservedSlot != slot)
        {
            // Contradictory bridge response pauses the turn for reconciliation.
            record.State = ChoiceState.Reconciling;
            return new(false, "reconciling", "slot_mismatch");
        }

        return CompleteSelection(record, slot);
    }

    public void NotifyBridgeResponseLost(ChoiceKey key)
    {
        if (State.ActiveChoice is not null && State.ActiveChoice.Key == key && State.ActiveChoice.State == ChoiceState.Reserved)
        {
            State.ActiveChoice.State = ChoiceState.Reconciling;
            State.Phase = "Reconciling";
        }
    }

    public CommandResult ReconcileWithExecutionProof(ChoiceKey key, int executedSlot)
    {
        if (State.ActiveChoice is null || State.ActiveChoice.Key != key)
            return new(false, "rejected", "no_matching_active_choice");

        if (State.ActiveChoice.State != ChoiceState.Reconciling && State.ActiveChoice.State != ChoiceState.Paused)
            return new(false, "rejected", $"not_reconciling_{State.ActiveChoice.State}");

        return CompleteSelection(State.ActiveChoice, executedSlot);
    }

    public ChoiceRequestedMessage ReconcileNotExecuted(ChoiceKey key, int[] updatedSlots)
    {
        if (State.ActiveChoice is null || State.ActiveChoice.Key != key)
            throw new InvalidOperationException("No matching active choice to reconcile.");

        if (State.ActiveChoice.State != ChoiceState.Reconciling && State.ActiveChoice.State != ChoiceState.Paused)
            throw new InvalidOperationException($"Choice is in state {State.ActiveChoice.State}, expected Reconciling/Paused.");

        var actor = State.ActiveChoice.Actor;
        State.ActiveChoice.State = ChoiceState.Closed;
        State.Phase = "SelectGlass";
        return OpenChoice($"c{_nextChoiceNumber++}", actor, updatedSlots);
    }

    public void ReconcileIndeterminate(ChoiceKey key)
    {
        if (State.ActiveChoice is not null && State.ActiveChoice.Key == key && State.ActiveChoice.State == ChoiceState.Reconciling)
        {
            State.ActiveChoice.State = ChoiceState.Paused;
            State.Phase = "PausedAwaitingExit";
            PauseMatch(ProtocolConstants.PauseReasonReconcileFailed, canExit: true, preservePhase: true);
        }
    }

    public TurnBoundarySnapshot SaveTurnBoundarySnapshots()
    {
        var snap = new TurnBoundarySnapshot(
            Turn: State.Turn,
            Seq: State.Seq,
            SnapshotJsonA: ViewProjector.SerializeSnapshot(State, PlayerId.A),
            SnapshotJsonB: ViewProjector.SerializeSnapshot(State, PlayerId.B));
        State.TurnBoundarySnapshots.Add(snap);
        return snap;
    }

    public string? GetLastTurnBoundarySnapshotJson(PlayerId viewer)
    {
        if (State.TurnBoundarySnapshots.Count == 0)
            return null;
        var last = State.TurnBoundarySnapshots[^1];
        return viewer == PlayerId.A ? last.SnapshotJsonA : last.SnapshotJsonB;
    }

    public MatchPausedMessage PauseMatch(string reason, bool canExit = true, bool preservePhase = false)
    {
        if (!State.IsPaused)
        {
            State.PhaseBeforePause = State.Phase;
        }

        State.IsPaused = true;
        State.PauseReason = reason;
        State.CanExitFromPause = canExit;
        if (!preservePhase)
        {
            State.Phase = "Paused";
        }

        var msg = new MatchPausedMessage(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeMatchPaused,
            Match: State.MatchId,
            Seq: State.Seq,
            Reason: reason,
            CanExit: canExit);
        LastMatchPaused = msg;
        EmitToBoth(ProtocolJson.Serialize(msg));
        return msg;
    }

    public void ResumeMatch()
    {
        if (!State.IsPaused)
            return;

        State.IsPaused = false;
        State.PauseReason = null;
        State.CanExitFromPause = false;
        if (!string.IsNullOrWhiteSpace(State.PhaseBeforePause) && State.Phase == "Paused")
        {
            State.Phase = State.PhaseBeforePause;
        }
        State.PhaseBeforePause = null;
    }

    /// <summary>
    /// Handles Guest B's ReconnectRequest (IAM-16 / T09):
    /// - Validates match id and seq monotonicity (lastSeq <= host.Seq).
    /// - On mismatch (lastSeq > host.Seq or wrong match), keeps match paused with seq_mismatch (canExit=true).
    /// - On indeterminate reconcile failure, keeps match paused with reconcile_failed (canExit=true).
    /// - On valid reconnect (before or after confirmation), resumes match without re-invoking the bridge,
    ///   and returns a strictly T07-filtered personal StateSnapshot for B plus open ChoiceRequested if waiting on B.
    /// </summary>
    public ReconnectResult HandleReconnectRequest(string rawJsonLine)
    {
        var parsed = ProtocolJson.ParseReconnectRequest(rawJsonLine);
        if (!parsed.IsValid || parsed.Value is null)
            return new(false, null, null, parsed.ErrorReason);

        var req = parsed.Value;
        if (!string.Equals(req.Match, State.MatchId, StringComparison.Ordinal) || req.LastSeq > State.Seq)
        {
            var paused = PauseMatch(ProtocolConstants.PauseReasonSeqMismatch, canExit: true);
            return new(false, null, paused, ProtocolConstants.PauseReasonSeqMismatch);
        }

        if (State.ActiveChoice is { State: ChoiceState.Paused } ||
            string.Equals(State.PauseReason, ProtocolConstants.PauseReasonReconcileFailed, StringComparison.Ordinal))
        {
            var paused = PauseMatch(ProtocolConstants.PauseReasonReconcileFailed, canExit: true, preservePhase: true);
            return new(false, null, paused, ProtocolConstants.PauseReasonReconcileFailed);
        }

        ResumeMatch();

        var snapshotForB = ViewProjector.CreateSnapshot(State, PlayerId.B);
        ChoiceRequestedMessage? openChoiceForB = null;
        if (State.ActiveChoice is { State: ChoiceState.Open, Actor: PlayerId.B } openChoice)
        {
            openChoiceForB = new ChoiceRequestedMessage(
                V: ProtocolConstants.Version,
                Type: ProtocolConstants.TypeChoiceRequested,
                Match: openChoice.Key.Match,
                Turn: openChoice.Key.Turn,
                Choice: openChoice.Key.Choice,
                Actor: openChoice.Actor.ToWire(),
                Slots: openChoice.AllowedSlots.ToArray());
        }

        var accepted = new ReconnectAcceptedMessage(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeReconnectAccepted,
            Match: State.MatchId,
            Seq: State.Seq,
            Snapshot: snapshotForB,
            OpenChoice: openChoiceForB);

        return new(true, accepted, null, null);
    }

    public ChoiceRequestedMessage NotifyBoardChanged(int[] newAllowedSlots)
    {
        if (State.ActiveChoice is null || State.ActiveChoice.State != ChoiceState.Open)
            throw new InvalidOperationException("Board change can only replace an Open choice.");

        var actor = State.ActiveChoice.Actor;
        State.ActiveChoice.State = ChoiceState.Closed;
        State.BoardVersion++;
        State.RegeneratePublicGlassIds();

        return OpenChoice($"c{_nextChoiceNumber++}", actor, newAllowedSlots);
    }

    /// <summary>
    /// Applies a board Shuffle (IAM-10):
    /// - clears PersonalKnownGlasses for both A and B;
    /// - increments BoardVersion and regenerates public glass IDs and BoardFingerprint;
    /// - updates glass secrets if provided;
    /// - closes any Open choice and opens a new choice with updated slots.
    /// </summary>
    public ChoiceRequestedMessage? ApplyShuffle(
        string[]? newGlassSecrets = null,
        int[]? newAllowedSlots = null,
        string? boardFingerprint = null)
    {
        if (State.IsMatchEnded)
            throw new InvalidOperationException("Cannot shuffle after the match has ended.");

        if (State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling })
            throw new InvalidOperationException("Cannot shuffle while a choice is Reserved or Reconciling.");

        if (newGlassSecrets is not null && newGlassSecrets.Length != State.Board.Length)
            throw new ArgumentException($"Board must have exactly {State.Board.Length} slots.", nameof(newGlassSecrets));

        State.ResetPersonalKnowledge();
        State.BoardVersion++;

        if (newGlassSecrets is not null)
        {
            for (int i = 0; i < State.Board.Length; i++)
            {
                State.Board[i].SecretContent = newGlassSecrets[i];
            }
        }

        State.RegeneratePublicGlassIds(boardFingerprint);

        if (State.ActiveChoice is { State: ChoiceState.Open } openChoice)
        {
            var actor = openChoice.Actor;
            openChoice.State = ChoiceState.Closed;
            var slots = newAllowedSlots ?? State.GetAvailableSlots();
            return OpenChoice($"c{_nextChoiceNumber++}", actor, slots);
        }

        return null;
    }

    /// <summary>
    /// Handles a raw CheckGlass JSON line bound strictly to the sender's connection identity.
    /// Validates match, turn, slot availability, and personal check resource/card before consuming and emitting GlassChecked.
    /// </summary>
    public CommandResult HandleCheckGlass(PlayerId connectionActor, string rawJsonLine)
    {
        var parsed = ProtocolJson.ParseCheckGlass(rawJsonLine);
        if (!parsed.IsValid || parsed.Value is null)
            return new(false, "rejected", parsed.ErrorReason);

        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        var cmd = parsed.Value;
        if (cmd.Actor is not null && cmd.Actor != connectionActor.ToWire())
            return new(false, "rejected", "wrong_connection_actor");

        if (cmd.Match != State.MatchId || cmd.Turn != State.Turn)
            return new(false, "rejected", "key_mismatch");

        if (cmd.Slot < 0 || cmd.Slot >= State.Board.Length)
            return new(false, "rejected", "invalid_slot");

        var glass = State.Board[cmd.Slot];
        if (glass.SelectedBy is not null)
            return new(false, "rejected", "slot_already_selected");

        if (glass.IsPubliclyRevealed)
            return new(false, "rejected", "slot_already_revealed");

        var owner = State.Players[connectionActor];
        if (!owner.HasPersonalCheckResource())
            return new(false, "rejected", "no_check_resource");

        if (EnforceTrickAlcoholCost)
        {
            int requiredAlcohol = PlayerState.PersonalCheckRequiredAlcohol +
                (State.GlobalRule.IsActive ? State.GlobalRule.RequiredAlcoholAddition : 0);
            if (owner.AlcoholCurrent < requiredAlcohol)
                return new(false, "rejected", "insufficient_alcohol");
        }

        return ExecutePersonalCheck(connectionActor, cmd.Slot);
    }

    public void ApplyPersonalCheck(PlayerId actor, int slot)
    {
        if (slot < 0 || slot >= State.Board.Length)
            throw new ArgumentOutOfRangeException(nameof(slot));

        var glass = State.Board[slot];
        if (glass.SelectedBy is not null)
            throw new InvalidOperationException("Cannot check a slot that is already selected.");
        if (glass.IsPubliclyRevealed)
            throw new InvalidOperationException("Cannot check a slot that is already publicly revealed.");
        if (!State.Players[actor].HasPersonalCheckResource())
            throw new InvalidOperationException($"Player {actor} has no personal check resource.");

        ExecutePersonalCheck(actor, slot);
    }

    private CommandResult ExecutePersonalCheck(PlayerId actor, int slot)
    {
        var owner = State.Players[actor];
        if (!owner.TryConsumePersonalCheckResource())
            return new(false, "rejected", "no_check_resource");

        var secret = State.Board[slot].SecretContent;
        owner.PersonalKnownGlasses[slot] = secret;
        State.Seq++;

        var ownerEvent = new GlassCheckedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeGlassChecked,
            Match: State.MatchId,
            Turn: State.Turn,
            Actor: actor.ToWire(),
            Slot: slot,
            Seq: State.Seq,
            RevealedContent: secret);

        var opponentEvent = new GlassCheckedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeGlassChecked,
            Match: State.MatchId,
            Turn: State.Turn,
            Actor: actor.ToWire(),
            Slot: slot,
            Seq: State.Seq,
            RevealedContent: null);

        _outbox.Add(new OutboundEnvelope(actor, ProtocolJson.Serialize(ownerEvent)));
        _outbox.Add(new OutboundEnvelope(actor.Opponent(), ProtocolJson.Serialize(opponentEvent)));
        TryTriggerGlobalRuleForActor(actor);
        return new(true, "checked");
    }

    /// <summary>
    /// Handles a raw UseTwoHands JSON line bound strictly to the sender's connection identity (IAM-11).
    /// Validates match, turn, choice/phase state, available slots, active status, and Two Hands resource.
    /// </summary>
    public CommandResult HandleUseTwoHands(PlayerId connectionActor, string rawJsonLine)
    {
        var parsed = ProtocolJson.ParseUseTwoHands(rawJsonLine);
        if (!parsed.IsValid || parsed.Value is null)
            return new(false, "rejected", parsed.ErrorReason);

        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        var cmd = parsed.Value;
        if (cmd.Actor is not null && cmd.Actor != connectionActor.ToWire())
            return new(false, "rejected", "wrong_connection_actor");

        if (cmd.Match != State.MatchId || cmd.Turn != State.Turn)
            return new(false, "rejected", "key_mismatch");

        if (State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling or ChoiceState.Paused })
            return new(false, "rejected", "invalid_choice_state");

        if (State.Phase is "BothSelected" or "TurnResolved" or "PausedAwaitingExit")
            return new(false, "rejected", "invalid_phase");

        if (State.GetAvailableSlots().Length == 0)
            return new(false, "rejected", "no_available_slots");

        var owner = State.Players[connectionActor];
        if (owner.IsTwoHandsActive)
            return new(false, "rejected", "already_active");

        if (!owner.HasTwoHandsResource())
            return new(false, "rejected", "no_two_hands_resource");

        if (EnforceTrickAlcoholCost)
        {
            int requiredAlcohol = PlayerState.TwoHandsRequiredAlcohol +
                (State.GlobalRule.IsActive ? State.GlobalRule.RequiredAlcoholAddition : 0);
            if (owner.AlcoholCurrent < requiredAlcohol)
                return new(false, "rejected", "insufficient_alcohol");
        }

        return ExecuteUseTwoHands(connectionActor);
    }

    public void ApplyTwoHands(PlayerId actor)
    {
        if (State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling or ChoiceState.Paused })
            throw new InvalidOperationException($"Cannot activate Two Hands while choice is {State.ActiveChoice.State}.");
        if (State.Phase is "BothSelected" or "TurnResolved" or "PausedAwaitingExit")
            throw new InvalidOperationException($"Cannot activate Two Hands in phase {State.Phase}.");
        if (State.GetAvailableSlots().Length == 0)
            throw new InvalidOperationException("Cannot activate Two Hands with no available slots.");
        if (State.Players[actor].IsTwoHandsActive)
            throw new InvalidOperationException($"Player {actor} already has Two Hands active.");
        if (!State.Players[actor].HasTwoHandsResource())
            throw new InvalidOperationException($"Player {actor} has no Two Hands resource.");

        ExecuteUseTwoHands(actor);
    }

    private CommandResult ExecuteUseTwoHands(PlayerId actor)
    {
        var owner = State.Players[actor];
        if (!owner.TryConsumeTwoHandsResource())
            return new(false, "rejected", "no_two_hands_resource");

        owner.TwoHandsExtraChoices = 1;
        State.Seq++;

        var ev = new TwoHandsActivatedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeTwoHandsActivated,
            Match: State.MatchId,
            Turn: State.Turn,
            Actor: actor.ToWire(),
            Seq: State.Seq);

        EmitToBoth(ProtocolJson.Serialize(ev));
        TryTriggerGlobalRuleForActor(actor);
        return new(true, "activated");
    }

    /// <summary>
    /// Handles a raw UseDemonLiver JSON line bound strictly to the sender's connection identity (IAM-12).
    /// Increases AlcoholMax ONLY for the owner without altering the opponent's AlcoholMax.
    /// </summary>
    public CommandResult HandleUseDemonLiver(PlayerId connectionActor, string rawJsonLine)
    {
        var parsed = ProtocolJson.ParseUseDemonLiver(rawJsonLine);
        if (!parsed.IsValid || parsed.Value is null)
            return new(false, "rejected", parsed.ErrorReason);

        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        var cmd = parsed.Value;
        if (cmd.Actor is not null && cmd.Actor != connectionActor.ToWire())
            return new(false, "rejected", "wrong_connection_actor");

        if (cmd.Match != State.MatchId || cmd.Turn != State.Turn)
            return new(false, "rejected", "key_mismatch");

        if (State.ActiveChoice is { State: ChoiceState.Reserved or ChoiceState.Reconciling or ChoiceState.Paused })
            return new(false, "rejected", "invalid_choice_state");

        if (State.Phase is "PausedAwaitingExit")
            return new(false, "rejected", "invalid_phase");

        if (cmd.Level < 1 || cmd.Level > 4)
            return new(false, "rejected", "invalid_level");

        int delta = cmd.AlcoholMaxDelta ?? (DemonLiverDeltaPerLevel * cmd.Level);
        if (delta <= 0)
            return new(false, "rejected", "invalid_delta");

        var owner = State.Players[connectionActor];
        if (!owner.HasDemonLiverResource())
            return new(false, "rejected", "no_demon_liver_resource");

        if (EnforceTrickAlcoholCost)
        {
            int requiredAlcohol = PlayerState.DemonLiverRequiredAlcohol;
            if (owner.AlcoholCurrent < requiredAlcohol)
                return new(false, "rejected", "insufficient_alcohol");
        }

        return ExecuteDemonLiver(connectionActor, cmd.Level, delta);
    }

    public CommandResult ApplyDemonLiver(PlayerId actor, int level = 1, int? alcoholMaxDelta = null)
    {
        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (level < 1 || level > 4)
            return new(false, "rejected", "invalid_level");

        int delta = alcoholMaxDelta ?? (DemonLiverDeltaPerLevel * level);
        if (delta <= 0)
            return new(false, "rejected", "invalid_delta");

        if (!State.Players[actor].HasDemonLiverResource())
            return new(false, "rejected", "no_demon_liver_resource");

        return ExecuteDemonLiver(actor, level, delta);
    }

    private CommandResult ExecuteDemonLiver(PlayerId actor, int level, int delta)
    {
        var owner = State.Players[actor];
        if (!owner.TryConsumeDemonLiverResource())
            return new(false, "rejected", "no_demon_liver_resource");

        owner.DemonLiverLevel = Math.Max(owner.DemonLiverLevel, level);
        owner.DemonLiverAlcoholMaxBonus += delta;
        owner.AlcoholMax += delta;
        owner.IsBusted = owner.AlcoholCurrent >= owner.AlcoholMax;
        State.Seq++;

        var ev = new PerkActivatedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypePerkActivated,
            Match: State.MatchId,
            Turn: State.Turn,
            Actor: actor.ToWire(),
            Perk: PlayerState.DemonLiverPerkId,
            Level: level,
            AlcoholMaxDelta: delta,
            NewAlcoholMax: owner.AlcoholMax,
            Seq: State.Seq);

        EmitToBoth(ProtocolJson.Serialize(ev));
        return new(true, "activated");
    }

    /// <summary>
    /// Authoritatively activates a global match rule once on Host (IAM-12, e.g. TrickTax).
    /// </summary>
    public CommandResult ActivateGlobalRule(
        string ruleId,
        int taxAlcohol = 1,
        int requiredAlcoholAddition = 0)
    {
        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        if (string.IsNullOrWhiteSpace(ruleId))
            return new(false, "rejected", "invalid_rule");
        if (taxAlcohol < 0)
            return new(false, "rejected", "invalid_tax_alcohol");
        if (requiredAlcoholAddition < 0)
            return new(false, "rejected", "invalid_required_alcohol_addition");

        if (State.GlobalRule.IsActive &&
            string.Equals(State.GlobalRule.ActiveRuleId, ruleId, StringComparison.Ordinal))
        {
            return new(false, "rejected", "rule_already_active");
        }

        State.GlobalRule.ActiveRuleId = ruleId;
        State.GlobalRule.TaxAlcohol = taxAlcohol;
        State.GlobalRule.RequiredAlcoholAddition = requiredAlcoholAddition;
        State.GlobalRule.ResetTurnTriggers();
        State.Seq++;

        var ev = new GlobalRuleActivatedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeGlobalRuleActivated,
            Match: State.MatchId,
            Turn: State.Turn,
            Rule: ruleId,
            TaxAlcohol: taxAlcohol,
            RequiredAlcoholAddition: requiredAlcoholAddition,
            Seq: State.Seq);

        EmitToBoth(ProtocolJson.Serialize(ev));
        return new(true, "activated");
    }

    private void TryTriggerGlobalRuleForActor(PlayerId actor)
    {
        if (!State.GlobalRule.IsActive ||
            !string.Equals(State.GlobalRule.ActiveRuleId, GlobalRuleState.TrickTaxRuleId, StringComparison.Ordinal))
        {
            return;
        }

        // Fires at most once per side (A / B) per turn.
        if (!State.GlobalRule.TriggeredActorsThisTurn.Add(actor))
        {
            return;
        }

        int delta = State.GlobalRule.TaxAlcohol;
        var target = State.Players[actor];
        target.AlcoholCurrent += delta;
        target.IsBusted = target.AlcoholCurrent >= target.AlcoholMax;
        State.Seq++;

        var ev = new GlobalRuleTriggeredEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeGlobalRuleTriggered,
            Match: State.MatchId,
            Turn: State.Turn,
            Rule: State.GlobalRule.ActiveRuleId!,
            Actor: actor.ToWire(),
            AlcoholDelta: delta,
            NewAlcohol: target.AlcoholCurrent,
            Seq: State.Seq);

        EmitToBoth(ProtocolJson.Serialize(ev));
    }

    public ChoiceRequestedMessage OpenNextActorChoice(PlayerId nextActor, string? choiceId = null, int[]? allowedSlots = null)
    {
        if (State.ActiveChoice is { State: ChoiceState.Open or ChoiceState.Reserved or ChoiceState.Reconciling })
            throw new InvalidOperationException("Cannot open next actor choice while another choice is active.");

        int[] remaining = allowedSlots ?? State.GetAvailableSlots();
        if (remaining.Length == 0)
            throw new InvalidOperationException("No available slots left on board.");

        State.Phase = "SelectGlass";
        string nextId = string.IsNullOrWhiteSpace(choiceId)
            ? $"c{_nextChoiceNumber++}"
            : choiceId;

        return OpenChoice(nextId, nextActor, remaining);
    }

    public CommandResult ApplyMidTurnStatusChange(PlayerId actor, int alcoholCurrent, int alcoholMax)
    {
        if (State.IsMatchEnded)
            return new(false, "rejected", "match_ended");

        if (State.IsPaused)
            return new(false, "rejected", "match_paused");

        if (alcoholMax <= 0)
            return new(false, "rejected", "invalid_alcohol_max");

        var player = State.Players[actor];
        player.AlcoholCurrent = alcoholCurrent;
        player.AlcoholMax = alcoholMax;
        player.IsBusted = alcoholCurrent >= alcoholMax;
        return new(true, "status_updated");
    }

    public MatchEndedEvent? ApplyTurnResolved(
        int alcoholA,
        int alcoholMaxA,
        bool bustedA,
        int alcoholB,
        int alcoholMaxB,
        bool bustedB,
        string phase = "TurnResolved")
    {
        if (State.IsMatchEnded)
            return EmittedMatchEnded;

        bool isTurnStart = string.Equals(phase, "TurnStart", StringComparison.Ordinal);
        bool isLimitOnly = string.Equals(phase, "PerkUpdated", StringComparison.Ordinal);
        var playerA = State.Players[PlayerId.A];
        var playerB = State.Players[PlayerId.B];

        if (isLimitOnly)
        {
            playerA.AlcoholMax = alcoholMaxA;
            playerB.AlcoholMax = alcoholMaxB;
            return null;
        }

        bool effectiveBustA = !isTurnStart && (bustedA || alcoholA >= alcoholMaxA);
        bool effectiveBustB = !isTurnStart && (bustedB || alcoholB >= alcoholMaxB);

        playerA.AlcoholCurrent = alcoholA;
        playerA.AlcoholMax = alcoholMaxA;
        playerA.IsBusted = effectiveBustA;

        playerB.AlcoholCurrent = alcoholB;
        playerB.AlcoholMax = alcoholMaxB;
        playerB.IsBusted = effectiveBustB;

        if (!effectiveBustA && !effectiveBustB)
        {
            if (!isTurnStart)
            {
                State.Phase = phase;
            }
            SaveTurnBoundarySnapshots();
            return null;
        }

        string outcome;
        string reason;
        if (effectiveBustA && effectiveBustB)
        {
            outcome = ProtocolConstants.OutcomeDraw;
            reason = ProtocolConstants.ReasonSimultaneousBust;
        }
        else if (effectiveBustB)
        {
            outcome = ProtocolConstants.OutcomeWinnerA;
            reason = ProtocolConstants.ReasonBustB;
        }
        else
        {
            outcome = ProtocolConstants.OutcomeWinnerB;
            reason = ProtocolConstants.ReasonBustA;
        }

        if (State.ActiveChoice is { State: not ChoiceState.Closed })
        {
            State.ActiveChoice.State = ChoiceState.Closed;
        }

        State.ResetTwoHandsActive();
        State.Seq++;
        State.Phase = "MatchEnded";
        State.Outcome = outcome;
        State.MatchEndReason = reason;
        State.FinalSeq = State.Seq;

        var ev = new MatchEndedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeMatchEnded,
            Match: State.MatchId,
            Turn: State.Turn,
            Seq: State.Seq,
            Outcome: outcome,
            Reason: reason,
            AlcoholA: alcoholA,
            MaxA: alcoholMaxA,
            AlcoholB: alcoholB,
            MaxB: alcoholMaxB);

        EmittedMatchEnded = ev;
        SaveTurnBoundarySnapshots();
        EmitToBoth(ProtocolJson.Serialize(ev));
        return ev;
    }

    public TurnResolutionComparison CompareGuestResolution(BridgeTurnResolvedMessage guestResolved)
    {
        // Guest sees B as Player and A as Bartender.
        var playerA = State.Players[PlayerId.A];
        var playerB = State.Players[PlayerId.B];

        var mismatches = new List<string>();
        if (guestResolved.PlayerAlcohol != playerB.AlcoholCurrent)
            mismatches.Add($"B.Alcohol(host={playerB.AlcoholCurrent},guest={guestResolved.PlayerAlcohol})");
        if (guestResolved.PlayerAlcoholMax != playerB.AlcoholMax)
            mismatches.Add($"B.AlcoholMax(host={playerB.AlcoholMax},guest={guestResolved.PlayerAlcoholMax})");
        if (guestResolved.PlayerBusted != playerB.IsBusted)
            mismatches.Add($"B.Busted(host={playerB.IsBusted},guest={guestResolved.PlayerBusted})");
        if (guestResolved.BartenderAlcohol != playerA.AlcoholCurrent)
            mismatches.Add($"A.Alcohol(host={playerA.AlcoholCurrent},guest={guestResolved.BartenderAlcohol})");
        if (guestResolved.BartenderAlcoholMax != playerA.AlcoholMax)
            mismatches.Add($"A.AlcoholMax(host={playerA.AlcoholMax},guest={guestResolved.BartenderAlcoholMax})");
        if (guestResolved.BartenderBusted != playerA.IsBusted)
            mismatches.Add($"A.Busted(host={playerA.IsBusted},guest={guestResolved.BartenderBusted})");

        if (mismatches.Count == 0)
        {
            string outcomeSuffix = State.IsMatchEnded ? $", outcome={State.Outcome}" : string.Empty;
            return new TurnResolutionComparison(
                true,
                $"MATCH: seq={State.Seq}, phase={State.Phase}{outcomeSuffix}, A={playerA.AlcoholCurrent}/{playerA.AlcoholMax}, B={playerB.AlcoholCurrent}/{playerB.AlcoholMax}");
        }

        return new TurnResolutionComparison(false, "MISMATCH: " + string.Join("; ", mismatches));
    }

    public string GetSnapshotJson(PlayerId viewer) =>
        ViewProjector.SerializeSnapshot(State, viewer);

    public IReadOnlyList<string> GetMessagesFor(PlayerId viewer) =>
        _outbox.Where(e => e.Recipient == viewer).Select(e => e.Json).ToList();

    private CommandResult CompleteSelection(ChoiceRecord record, int slot)
    {
        record.State = ChoiceState.Closed;
        State.Board[slot].SelectedBy = record.Actor;
        State.Seq++;
        State.Phase = "SelectionConfirmed";

        var ev = new GlassSelectedEvent(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeGlassSelected,
            Match: record.Key.Match,
            Turn: record.Key.Turn,
            Choice: record.Key.Choice,
            Actor: record.Actor.ToWire(),
            Slot: slot,
            Seq: State.Seq);

        _emittedGlassSelected.Add(ev);
        EmitToBoth(ProtocolJson.Serialize(ev));

        int[] remainingSlots = State.GetAvailableSlots();
        var actorState = State.Players[record.Actor];
        if (actorState.TwoHandsExtraChoices > 0)
        {
            var opponentPreReserved = OpponentPreReservedSlotsProvider?.Invoke(record.Actor);
            int[] remainingForActor = opponentPreReserved is { Count: > 0 }
                ? remainingSlots.Where(s => !opponentPreReserved.Contains(s)).ToArray()
                : remainingSlots;

            if (remainingForActor.Length > 0)
            {
                actorState.TwoHandsExtraChoices--;
                State.Phase = "SelectGlass";
                OpenChoice($"c{_nextChoiceNumber++}", record.Actor, remainingForActor);
                return new(true, "confirmed");
            }

            // No free unreserved glasses left for a 2nd pick: clear Two Hands without deadlocking.
            actorState.TwoHandsExtraChoices = 0;
        }

        if (AutoAdvanceOpponentChoice)
        {
            bool opponentHasSelected = State.Board.Any(g => g.SelectedBy == record.Actor.Opponent());
            if (!opponentHasSelected && remainingSlots.Length > 0)
            {
                OpenNextActorChoice(record.Actor.Opponent());
            }
            else
            {
                State.Phase = "BothSelected";
            }
        }

        return new(true, "confirmed");
    }

    private void EmitToBoth(string json)
    {
        _outbox.Add(new OutboundEnvelope(PlayerId.A, json));
        _outbox.Add(new OutboundEnvelope(PlayerId.B, json));
    }
}
