namespace PukeySidecar.Core;

public enum PlayerId
{
    A,
    B,
}

public static class PlayerIdExtensions
{
    public static string ToWire(this PlayerId id) => id == PlayerId.A ? "A" : "B";

    public static PlayerId ParseWire(string actor) => actor switch
    {
        "A" => PlayerId.A,
        "B" => PlayerId.B,
        _ => throw new ArgumentOutOfRangeException(nameof(actor), actor, "Expected 'A' or 'B'."),
    };

    public static PlayerId Opponent(this PlayerId id) => id == PlayerId.A ? PlayerId.B : PlayerId.A;
}

public enum ChoiceState
{
    Open,
    Reserved,
    Reconciling,
    Paused,
    Closed,
}

public sealed class GlassSlotState
{
    public int Slot { get; }
    public string PublicId { get; set; }
    public string SecretContent { get; set; }
    public PlayerId? SelectedBy { get; set; }
    public bool IsPubliclyRevealed { get; set; }

    public GlassSlotState(int slot, string secretContent, int boardVersion = 1)
    {
        Slot = slot;
        SecretContent = secretContent;
        PublicId = $"g_v{boardVersion}_s{slot}";
    }
}

public sealed class PlayerState
{
    public const string PersonalCheckCardId = "CheckGlassAlcohol";
    public const string PersonalCheckCardNameRu = "Проверка";
    public const int PersonalCheckRequiredAlcohol = 1;

    public const string TwoHandsCardId = "TwoHands";
    public const string TwoHandsCardNameRu = "Две руки";
    public const int TwoHandsRequiredAlcohol = 2;

    public const string DemonLiverCardId = "DemonLiver";
    public const string DemonLiverCardNameRu = "Печень демона";
    public const string DemonLiverPerkId = "DemonLiver";
    public const int DemonLiverRequiredAlcohol = 0;
    public const int DefaultDemonLiverDeltaPerLevel = 4;

    public PlayerId Id { get; }
    public List<string> Hand { get; } = new();
    public Dictionary<int, string> PersonalKnownGlasses { get; } = new();
    public int PersonalCheckCharges { get; set; } = 1;
    public int TwoHandsCharges { get; set; } = 1;
    public int TwoHandsExtraChoices { get; set; }
    public bool IsTwoHandsActive => TwoHandsExtraChoices > 0;
    public int DemonLiverCharges { get; set; } = 1;
    public int DemonLiverLevel { get; set; }
    public int DemonLiverAlcoholMaxBonus { get; set; }
    public int AlcoholCurrent { get; set; }
    public int AlcoholMax { get; set; } = 100;
    public bool IsBusted { get; set; }

    public PlayerState(PlayerId id)
    {
        Id = id;
    }

    public bool HasPersonalCheckResource() =>
        PersonalCheckCharges > 0 ||
        Hand.Any(c => string.Equals(c, PersonalCheckCardId, StringComparison.Ordinal) ||
                      string.Equals(c, PersonalCheckCardNameRu, StringComparison.Ordinal));

    public bool TryConsumePersonalCheckResource()
    {
        int cardIdx = Hand.FindIndex(c =>
            string.Equals(c, PersonalCheckCardId, StringComparison.Ordinal) ||
            string.Equals(c, PersonalCheckCardNameRu, StringComparison.Ordinal));
        if (cardIdx >= 0)
        {
            Hand.RemoveAt(cardIdx);
            return true;
        }

        if (PersonalCheckCharges > 0)
        {
            PersonalCheckCharges--;
            return true;
        }

        return false;
    }

    public bool HasTwoHandsResource() =>
        TwoHandsCharges > 0 ||
        Hand.Any(c => string.Equals(c, TwoHandsCardId, StringComparison.Ordinal) ||
                      string.Equals(c, TwoHandsCardNameRu, StringComparison.Ordinal));

    public bool TryConsumeTwoHandsResource()
    {
        int cardIdx = Hand.FindIndex(c =>
            string.Equals(c, TwoHandsCardId, StringComparison.Ordinal) ||
            string.Equals(c, TwoHandsCardNameRu, StringComparison.Ordinal));
        if (cardIdx >= 0)
        {
            Hand.RemoveAt(cardIdx);
            return true;
        }

        if (TwoHandsCharges > 0)
        {
            TwoHandsCharges--;
            return true;
        }

        return false;
    }

    public bool HasDemonLiverResource() =>
        DemonLiverCharges > 0 ||
        Hand.Any(c => string.Equals(c, DemonLiverCardId, StringComparison.Ordinal) ||
                      string.Equals(c, DemonLiverCardNameRu, StringComparison.Ordinal));

    public bool TryConsumeDemonLiverResource()
    {
        int cardIdx = Hand.FindIndex(c =>
            string.Equals(c, DemonLiverCardId, StringComparison.Ordinal) ||
            string.Equals(c, DemonLiverCardNameRu, StringComparison.Ordinal));
        if (cardIdx >= 0)
        {
            Hand.RemoveAt(cardIdx);
            return true;
        }

        if (DemonLiverCharges > 0)
        {
            DemonLiverCharges--;
            return true;
        }

        return false;
    }
}

public sealed class GlobalRuleState
{
    public const string TrickTaxRuleId = "TrickTax";

    public string? ActiveRuleId { get; set; }
    public int TaxAlcohol { get; set; }
    public int RequiredAlcoholAddition { get; set; }
    public HashSet<PlayerId> TriggeredActorsThisTurn { get; } = new();

    public bool IsActive => !string.IsNullOrWhiteSpace(ActiveRuleId);

    public void ResetTurnTriggers() => TriggeredActorsThisTurn.Clear();
}

public sealed class ChoiceRecord
{
    public ChoiceKey Key { get; }
    public PlayerId Actor { get; }
    public int[] AllowedSlots { get; }
    public ChoiceState State { get; set; } = ChoiceState.Open;
    public int? ReservedSlot { get; set; }

    public ChoiceRecord(ChoiceKey key, PlayerId actor, int[] allowedSlots)
    {
        Key = key;
        Actor = actor;
        AllowedSlots = allowedSlots.ToArray();
    }
}

public sealed record TurnBoundarySnapshot(
    int Turn,
    int Seq,
    string SnapshotJsonA,
    string SnapshotJsonB);

public sealed class MatchState
{
    public string MatchId { get; internal set; }
    public int Turn { get; set; }
    public int Seq { get; set; }
    public string Phase { get; set; } = "SelectGlass";
    public string? PhaseBeforePause { get; set; }
    public bool IsPaused { get; set; }
    public string? PauseReason { get; set; }
    public bool CanExitFromPause { get; set; }
    public string? Outcome { get; set; }
    public string? MatchEndReason { get; set; }
    public int? FinalSeq { get; set; }
    public bool IsMatchEnded => Outcome is not null;
    public int BoardVersion { get; set; } = 1;
    public string BoardFingerprint { get; set; } = "b_v1";
    public Dictionary<PlayerId, PlayerState> Players { get; }
    public GlassSlotState[] Board { get; }
    public GlobalRuleState GlobalRule { get; } = new();
    public ChoiceRecord? ActiveChoice { get; set; }
    public Dictionary<ChoiceKey, ChoiceRecord> ChoiceHistory { get; } = new();
    public List<TurnBoundarySnapshot> TurnBoundarySnapshots { get; } = new();

    public MatchState(
        string matchId,
        int turn,
        int initialSeq,
        string[]? glassSecrets = null)
    {
        MatchId = matchId;
        Turn = turn;
        Seq = initialSeq;
        Players = new Dictionary<PlayerId, PlayerState>
        {
            [PlayerId.A] = new PlayerState(PlayerId.A),
            [PlayerId.B] = new PlayerState(PlayerId.B),
        };

        var secrets = glassSecrets ?? ["secret_glass_0", "secret_glass_1", "secret_glass_2"];
        if (secrets.Length != 3)
            throw new ArgumentException("Board must have exactly 3 slots.", nameof(glassSecrets));

        Board = new[]
        {
            new GlassSlotState(0, secrets[0]),
            new GlassSlotState(1, secrets[1]),
            new GlassSlotState(2, secrets[2]),
        };
    }

    public int[] GetAvailableSlots() =>
        Board.Where(g => g.SelectedBy is null).Select(g => g.Slot).ToArray();

    public void ResetPersonalKnowledge()
    {
        Players[PlayerId.A].PersonalKnownGlasses.Clear();
        Players[PlayerId.B].PersonalKnownGlasses.Clear();
    }

    public void ResetTwoHandsActive()
    {
        Players[PlayerId.A].TwoHandsExtraChoices = 0;
        Players[PlayerId.B].TwoHandsExtraChoices = 0;
    }

    public void ResetGlobalRuleTurnTriggers()
    {
        GlobalRule.ResetTurnTriggers();
    }

    public void RegeneratePublicGlassIds(string? boardFingerprint = null)
    {
        BoardFingerprint = string.IsNullOrWhiteSpace(boardFingerprint)
            ? $"b_v{BoardVersion}"
            : boardFingerprint;

        for (int i = 0; i < Board.Length; i++)
        {
            Board[i].PublicId = $"g_v{BoardVersion}_s{Board[i].Slot}";
        }
    }

    public void ResetForRematch(string newMatchId, int initialTurn = 0, int alcoholMaxA = 100, int alcoholMaxB = 100)
    {
        if (string.IsNullOrWhiteSpace(newMatchId))
            throw new ArgumentException("Match id must be non-empty.", nameof(newMatchId));

        MatchId = newMatchId;
        Turn = initialTurn;
        Seq = 0;
        Phase = "SelectGlass";
        PhaseBeforePause = null;
        IsPaused = false;
        PauseReason = null;
        CanExitFromPause = false;
        Outcome = null;
        MatchEndReason = null;
        FinalSeq = null;
        BoardVersion = 1;
        ActiveChoice = null;
        ChoiceHistory.Clear();
        TurnBoundarySnapshots.Clear();

        GlobalRule.ActiveRuleId = null;
        GlobalRule.TaxAlcohol = 0;
        GlobalRule.RequiredAlcoholAddition = 0;
        GlobalRule.ResetTurnTriggers();

        ResetPlayerForRematch(Players[PlayerId.A], alcoholMaxA);
        ResetPlayerForRematch(Players[PlayerId.B], alcoholMaxB);

        for (int i = 0; i < Board.Length; i++)
        {
            Board[i].SelectedBy = null;
            Board[i].IsPubliclyRevealed = false;
        }
        RegeneratePublicGlassIds();
    }

    private static void ResetPlayerForRematch(PlayerState player, int alcoholMax)
    {
        player.Hand.Clear();
        player.PersonalKnownGlasses.Clear();
        player.PersonalCheckCharges = 1;
        player.TwoHandsCharges = 1;
        player.TwoHandsExtraChoices = 0;
        player.DemonLiverCharges = 1;
        player.DemonLiverLevel = 0;
        player.DemonLiverAlcoholMaxBonus = 0;
        player.AlcoholCurrent = 0;
        player.AlcoholMax = alcoholMax;
        player.IsBusted = false;
    }
}
