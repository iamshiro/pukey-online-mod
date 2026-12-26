using System.Text.Json;
using System.Text.Json.Serialization;

namespace PukeySidecar.Core;

public static class BridgeProtocolConstants
{
    public const int Version = ProtocolConstants.Version;

    // Bridge -> Sidecar (to_sidecar/)
    public const string TypeBridgeReady = "BridgeReady";
    public const string TypeBridgeConfirmed = "BridgeConfirmed";
    public const string TypeBridgeRejected = "BridgeRejected";
    public const string TypeBridgeBoardExpired = "BridgeBoardExpired";
    public const string TypeBridgeReconcileResult = "BridgeReconcileResult";
    public const string TypeBridgePlayerSelected = "BridgePlayerSelected";
    public const string TypeBridgePlayerChecked = "BridgePlayerChecked";
    public const string TypeBridgePlayerUsedTwoHands = "BridgePlayerUsedTwoHands";
    public const string TypeBridgePerkApplied = "BridgePerkApplied";
    public const string TypeBridgePlayerStatusChanged = "BridgePlayerStatusChanged";
    public const string TypeBridgeGlobalRuleActivated = "BridgeGlobalRuleActivated";
    public const string TypeBridgeBoardState = "BridgeBoardState";
    public const string TypeBridgeTurnResolved = "BridgeTurnResolved";

    // Sidecar -> Bridge (to_bridge/)
    public const string TypeBridgeEnable = "BridgeEnable";
    public const string TypeBridgeDisable = "BridgeDisable";
    public const string TypeBridgeExecute = "BridgeExecute";
    public const string TypeBridgeReconcile = "BridgeReconcile";
    public const string TypeBridgeReleaseAi = "BridgeReleaseAi";
    public const string TypeBridgeSyncBoard = "BridgeSyncBoard";
    public const string TypeBridgeSyncDrinkerStatus = "BridgeSyncDrinkerStatus";
    public const string TypeBridgeLockSlot = "BridgeLockSlot";
}

public abstract record BridgeInboundMessage(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice)
{
    [JsonIgnore]
    public ChoiceKey Key => new(Match, Turn, Choice);
}

public sealed record BridgeReadyMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("slots")] int[] Slots,
    [property: JsonPropertyName("busy")] int Busy,
    [property: JsonPropertyName("boardHash")] string BoardHash)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeConfirmedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("glass")] string Glass,
    [property: JsonPropertyName("ended")] bool Ended)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeRejectedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("reason")] string Reason)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeBoardExpiredMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("reason")] string Reason)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeReconcileResultMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("slot")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? Slot)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeGlassSpec(
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("drinkId")] int DrinkId,
    [property: JsonPropertyName("alcohol")] int Alcohol,
    [property: JsonPropertyName("multiplier")] double Multiplier,
    [property: JsonPropertyName("asset")] string Asset);

public sealed record BridgePlayerSelectedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("glass")] string Glass,
    [property: JsonPropertyName("boardHash")] string BoardHash)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgePlayerCheckedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("glass")] string Glass,
    [property: JsonPropertyName("boardHash")] string BoardHash)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgePlayerUsedTwoHandsMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgePerkAppliedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("perk")] string Perk,
    [property: JsonPropertyName("alcoholMaxDelta")] int AlcoholMaxDelta,
    [property: JsonPropertyName("newAlcoholMax")] int NewAlcoholMax)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgePlayerStatusChangedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("alcoholCurrent")] int AlcoholCurrent,
    [property: JsonPropertyName("alcoholMax")] int AlcoholMax,
    [property: JsonPropertyName("alcoholDelta")] int AlcoholDelta,
    [property: JsonPropertyName("alcoholMaxDelta")] int AlcoholMaxDelta)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeGlobalRuleActivatedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("rule")] string Rule,
    [property: JsonPropertyName("skillItemId")] int SkillItemId)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeBoardStateMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("boardHash")] string BoardHash,
    [property: JsonPropertyName("slots")] BridgeGlassSpec[] Slots,
    [property: JsonPropertyName("reason")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Reason = null)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeTurnResolvedMessage(
    int V,
    string Type,
    string Match,
    int Turn,
    string Choice,
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("playerAlcohol")] int PlayerAlcohol,
    [property: JsonPropertyName("playerAlcoholMax")] int PlayerAlcoholMax,
    [property: JsonPropertyName("bartenderAlcohol")] int BartenderAlcohol,
    [property: JsonPropertyName("bartenderAlcoholMax")] int BartenderAlcoholMax,
    [property: JsonPropertyName("playerBusted")] bool PlayerBusted,
    [property: JsonPropertyName("bartenderBusted")] bool BartenderBusted)
    : BridgeInboundMessage(V, Type, Match, Turn, Choice);

public sealed record BridgeExecuteCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("slot")] int Slot);

public sealed record BridgeReconcileCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice);

public sealed record BridgeReleaseAiCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice);

public sealed record BridgeSyncBoardCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("boardHash")] string BoardHash,
    [property: JsonPropertyName("slots")] BridgeGlassSpec[] Slots);

public sealed record BridgeSyncDrinkerStatusCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("playerAlcohol")] int PlayerAlcohol,
    [property: JsonPropertyName("playerAlcoholMax")] int PlayerAlcoholMax,
    [property: JsonPropertyName("bartenderAlcohol")] int BartenderAlcohol,
    [property: JsonPropertyName("bartenderAlcoholMax")] int BartenderAlcoholMax);

public sealed record BridgeLockSlotCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("slot")] int Slot);

public static class BridgeProtocolJson
{
    public static string Serialize<T>(T message) => ProtocolJson.Serialize(message);

    public static ParseResult<BridgeInboundMessage> ParseInbound(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != BridgeProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || string.IsNullOrWhiteSpace(type))
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            return type switch
            {
                BridgeProtocolConstants.TypeBridgeReady => ParseReady(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeConfirmed => ParseConfirmed(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeRejected => ParseRejected(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeBoardExpired => ParseBoardExpired(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeReconcileResult => ParseReconcileResult(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgePlayerSelected => ParsePlayerSelected(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgePlayerChecked => ParsePlayerChecked(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgePlayerUsedTwoHands => new(true, new BridgePlayerUsedTwoHandsMessage(v, type, match, turn, choice), null),
                BridgeProtocolConstants.TypeBridgePerkApplied => ParsePerkApplied(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgePlayerStatusChanged => ParsePlayerStatusChanged(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeGlobalRuleActivated => ParseGlobalRuleActivated(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeBoardState => ParseBoardState(root, v, type, match, turn, choice),
                BridgeProtocolConstants.TypeBridgeTurnResolved => ParseTurnResolved(root, v, type, match, turn, choice),
                _ => new(false, null, "unknown_bridge_message_type"),
            };
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    private static ParseResult<BridgeInboundMessage> ParseReady(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!root.TryGetProperty("slots", out var slotsElem) || slotsElem.ValueKind != JsonValueKind.Array)
            return new(false, null, "invalid_slots");

        var slots = new List<int>();
        foreach (var item in slotsElem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int s))
                return new(false, null, "invalid_slot_item");
            slots.Add(s);
        }

        if (!TryGetStrictInt(root, "busy", out int busy))
            return new(false, null, "invalid_busy");

        if (!TryGetStrictString(root, "boardHash", out string? boardHash) || string.IsNullOrWhiteSpace(boardHash))
            return new(false, null, "invalid_board_hash");

        return new(true, new BridgeReadyMessage(v, type, match, turn, choice, slots.ToArray(), busy, boardHash), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseConfirmed(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictInt(root, "slot", out int slot))
            return new(false, null, "invalid_slot");

        if (!TryGetStrictString(root, "glass", out string? glass) || string.IsNullOrWhiteSpace(glass))
            return new(false, null, "invalid_glass");

        if (!TryGetStrictBool(root, "ended", out bool ended))
            return new(false, null, "invalid_ended");

        return new(true, new BridgeConfirmedMessage(v, type, match, turn, choice, slot, glass, ended), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseRejected(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictInt(root, "slot", out int slot))
            return new(false, null, "invalid_slot");

        if (!TryGetStrictString(root, "reason", out string? reason) || string.IsNullOrWhiteSpace(reason))
            return new(false, null, "invalid_reason");

        return new(true, new BridgeRejectedMessage(v, type, match, turn, choice, slot, reason), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseBoardExpired(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "reason", out string? reason) || string.IsNullOrWhiteSpace(reason))
            return new(false, null, "invalid_reason");

        return new(true, new BridgeBoardExpiredMessage(v, type, match, turn, choice, reason), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseReconcileResult(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "status", out string? status) ||
            (status != "executed" && status != "not_executed" && status != "unknown"))
        {
            return new(false, null, "invalid_status");
        }

        int? slot = null;
        if (root.TryGetProperty("slot", out var slotElem) && slotElem.ValueKind != JsonValueKind.Null)
        {
            if (slotElem.ValueKind != JsonValueKind.Number || !slotElem.TryGetInt32(out int parsedSlot))
                return new(false, null, "invalid_slot");
            slot = parsedSlot;
        }

        if (status == "executed" && !slot.HasValue)
            return new(false, null, "missing_executed_slot");

        return new(true, new BridgeReconcileResultMessage(v, type, match, turn, choice, status, slot), null);
    }

    public static ParseResult<BridgeSyncBoardCommand> ParseSyncBoard(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != BridgeProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != BridgeProtocolConstants.TypeBridgeSyncBoard)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            if (!TryGetStrictString(root, "boardHash", out string? boardHash) || string.IsNullOrWhiteSpace(boardHash))
                return new(false, null, "invalid_board_hash");

            if (!TryParseGlassSpecs(root, out var specs, out var err))
                return new(false, null, err);

            return new(true, new BridgeSyncBoardCommand(v, type, match, turn, choice, boardHash, specs!), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<BridgeSyncDrinkerStatusCommand> ParseSyncDrinkerStatus(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != BridgeProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != BridgeProtocolConstants.TypeBridgeSyncDrinkerStatus)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            string phase = "TurnResolved";
            if (root.TryGetProperty("phase", out var phaseElem) && phaseElem.ValueKind == JsonValueKind.String)
            {
                phase = phaseElem.GetString() ?? "TurnResolved";
            }

            if (!TryGetStrictInt(root, "playerAlcohol", out int playerAlcohol))
                return new(false, null, "invalid_player_alcohol");

            if (!TryGetStrictInt(root, "playerAlcoholMax", out int playerAlcoholMax))
                return new(false, null, "invalid_player_alcohol_max");

            if (!TryGetStrictInt(root, "bartenderAlcohol", out int bartenderAlcohol))
                return new(false, null, "invalid_bartender_alcohol");

            if (!TryGetStrictInt(root, "bartenderAlcoholMax", out int bartenderAlcoholMax))
                return new(false, null, "invalid_bartender_alcohol_max");

            return new(
                true,
                new BridgeSyncDrinkerStatusCommand(
                    v, type, match, turn, choice, phase,
                    playerAlcohol, playerAlcoholMax,
                    bartenderAlcohol, bartenderAlcoholMax),
                null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    private static ParseResult<BridgeInboundMessage> ParsePlayerSelected(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictInt(root, "slot", out int slot))
            return new(false, null, "invalid_slot");

        if (!TryGetStrictString(root, "glass", out string? glass) || string.IsNullOrWhiteSpace(glass))
            return new(false, null, "invalid_glass");

        if (!TryGetStrictString(root, "boardHash", out string? boardHash) || string.IsNullOrWhiteSpace(boardHash))
            return new(false, null, "invalid_board_hash");

        return new(true, new BridgePlayerSelectedMessage(v, type, match, turn, choice, slot, glass, boardHash), null);
    }

    private static ParseResult<BridgeInboundMessage> ParsePlayerChecked(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictInt(root, "slot", out int slot))
            return new(false, null, "invalid_slot");

        if (!TryGetStrictString(root, "glass", out string? glass) || string.IsNullOrWhiteSpace(glass))
            return new(false, null, "invalid_glass");

        if (!TryGetStrictString(root, "boardHash", out string? boardHash) || string.IsNullOrWhiteSpace(boardHash))
            return new(false, null, "invalid_board_hash");

        return new(true, new BridgePlayerCheckedMessage(v, type, match, turn, choice, slot, glass, boardHash), null);
    }

    private static ParseResult<BridgeInboundMessage> ParsePerkApplied(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "perk", out string? perk) || string.IsNullOrWhiteSpace(perk))
            return new(false, null, "invalid_perk");

        if (!TryGetStrictInt(root, "alcoholMaxDelta", out int delta) || delta <= 0)
            return new(false, null, "invalid_delta");

        if (!TryGetStrictInt(root, "newAlcoholMax", out int newMax) || newMax <= 0)
            return new(false, null, "invalid_alcohol_max");

        return new(true, new BridgePerkAppliedMessage(v, type, match, turn, choice, perk, delta, newMax), null);
    }

    private static ParseResult<BridgeInboundMessage> ParsePlayerStatusChanged(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictInt(root, "alcoholCurrent", out int alcoholCurrent))
            return new(false, null, "invalid_alcohol_current");

        if (!TryGetStrictInt(root, "alcoholMax", out int alcoholMax) || alcoholMax <= 0)
            return new(false, null, "invalid_alcohol_max");

        if (!TryGetStrictInt(root, "alcoholDelta", out int alcoholDelta))
            return new(false, null, "invalid_alcohol_delta");

        if (!TryGetStrictInt(root, "alcoholMaxDelta", out int alcoholMaxDelta))
            return new(false, null, "invalid_alcohol_max_delta");

        return new(true, new BridgePlayerStatusChangedMessage(v, type, match, turn, choice, alcoholCurrent, alcoholMax, alcoholDelta, alcoholMaxDelta), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseGlobalRuleActivated(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "rule", out string? rule) || string.IsNullOrWhiteSpace(rule))
            return new(false, null, "invalid_rule");

        if (!TryGetStrictInt(root, "skillItemId", out int skillItemId))
            return new(false, null, "invalid_skill_item_id");

        return new(true, new BridgeGlobalRuleActivatedMessage(v, type, match, turn, choice, rule, skillItemId), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseBoardState(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "boardHash", out string? boardHash) || string.IsNullOrWhiteSpace(boardHash))
            return new(false, null, "invalid_board_hash");

        if (!TryParseGlassSpecs(root, out var specs, out var err))
            return new(false, null, err);

        string? reason = null;
        if (root.TryGetProperty("reason", out var reasonElem) && reasonElem.ValueKind == JsonValueKind.String)
        {
            reason = reasonElem.GetString();
        }

        return new(true, new BridgeBoardStateMessage(v, type, match, turn, choice, boardHash, specs!, reason), null);
    }

    private static ParseResult<BridgeInboundMessage> ParseTurnResolved(
        JsonElement root, int v, string type, string match, int turn, string choice)
    {
        if (!TryGetStrictString(root, "phase", out string? phase) || string.IsNullOrWhiteSpace(phase))
            return new(false, null, "invalid_phase");

        if (!TryGetStrictInt(root, "playerAlcohol", out int playerAlcohol))
            return new(false, null, "invalid_player_alcohol");

        if (!TryGetStrictInt(root, "playerAlcoholMax", out int playerAlcoholMax))
            return new(false, null, "invalid_player_alcohol_max");

        if (!TryGetStrictInt(root, "bartenderAlcohol", out int bartenderAlcohol))
            return new(false, null, "invalid_bartender_alcohol");

        if (!TryGetStrictInt(root, "bartenderAlcoholMax", out int bartenderAlcoholMax))
            return new(false, null, "invalid_bartender_alcohol_max");

        if (!TryGetStrictBool(root, "playerBusted", out bool playerBusted))
            return new(false, null, "invalid_player_busted");

        if (!TryGetStrictBool(root, "bartenderBusted", out bool bartenderBusted))
            return new(false, null, "invalid_bartender_busted");

        return new(
            true,
            new BridgeTurnResolvedMessage(
                v, type, match, turn, choice, phase,
                playerAlcohol, playerAlcoholMax,
                bartenderAlcohol, bartenderAlcoholMax,
                playerBusted, bartenderBusted),
            null);
    }

    private static bool TryParseGlassSpecs(JsonElement root, out BridgeGlassSpec[]? specs, out string? error)
    {
        specs = null;
        error = null;
        if (!root.TryGetProperty("slots", out var slotsElem) || slotsElem.ValueKind != JsonValueKind.Array)
        {
            error = "invalid_slots";
            return false;
        }

        var list = new List<BridgeGlassSpec>();
        foreach (var item in slotsElem.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                error = "invalid_slot_spec";
                return false;
            }

            if (!TryGetStrictInt(item, "slot", out int slot) || slot < 0 || slot > 2)
            {
                error = "invalid_slot_index";
                return false;
            }

            if (!TryGetStrictInt(item, "drinkId", out int drinkId))
            {
                error = "invalid_drink_id";
                return false;
            }

            if (!TryGetStrictInt(item, "alcohol", out int alcohol))
            {
                error = "invalid_alcohol";
                return false;
            }

            if (!item.TryGetProperty("multiplier", out var multElem) ||
                multElem.ValueKind != JsonValueKind.Number ||
                !multElem.TryGetDouble(out double multiplier))
            {
                error = "invalid_multiplier";
                return false;
            }

            string asset = string.Empty;
            if (item.TryGetProperty("asset", out var assetElem) && assetElem.ValueKind == JsonValueKind.String)
            {
                asset = assetElem.GetString() ?? string.Empty;
            }

            list.Add(new BridgeGlassSpec(slot, drinkId, alcohol, multiplier, asset));
        }

        if (list.Count != 3)
        {
            error = "invalid_slots_count";
            return false;
        }

        specs = list.OrderBy(s => s.Slot).ToArray();
        return true;
    }

    public static ParseResult<BridgeLockSlotCommand> ParseLockSlot(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != BridgeProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != BridgeProtocolConstants.TypeBridgeLockSlot)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictInt(root, "slot", out int slot) || slot < 0 || slot > 2)
                return new(false, null, "invalid_slot");

            return new(true, new BridgeLockSlotCommand(v, type, match, turn, slot), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    private static bool TryGetStrictInt(JsonElement obj, string propertyName, out int value)
    {
        value = default;
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return false;
        return prop.TryGetInt32(out value);
    }

    private static bool TryGetStrictString(JsonElement obj, string propertyName, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(propertyName, out var prop) || prop.ValueKind != JsonValueKind.String)
            return false;
        value = prop.GetString();
        return value is not null;
    }

    private static bool TryGetStrictBool(JsonElement obj, string propertyName, out bool value)
    {
        value = default;
        if (!obj.TryGetProperty(propertyName, out var prop))
            return false;
        if (prop.ValueKind == JsonValueKind.True)
        {
            value = true;
            return true;
        }
        if (prop.ValueKind == JsonValueKind.False)
        {
            value = false;
            return true;
        }
        return false;
    }
}
