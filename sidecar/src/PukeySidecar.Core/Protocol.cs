using System.Text.Json;
using System.Text.Json.Serialization;

namespace PukeySidecar.Core;

public static class ProtocolConstants
{
    public const int Version = 0;
    public const string TypeChoiceRequested = "ChoiceRequested";
    public const string TypeChooseGlass = "ChooseGlass";
    public const string TypeGlassSelected = "GlassSelected";
    public const string TypeCheckGlass = "CheckGlass";
    public const string TypeGlassChecked = "GlassChecked";
    public const string TypeUseTwoHands = "UseTwoHands";
    public const string TypeTwoHandsActivated = "TwoHandsActivated";
    public const string TypeUseDemonLiver = "UseDemonLiver";
    public const string TypePerkActivated = "PerkActivated";
    public const string TypeGlobalRuleActivated = "GlobalRuleActivated";
    public const string TypeGlobalRuleTriggered = "GlobalRuleTriggered";
    public const string TypeMatchEnded = "MatchEnded";
    public const string TypeStateSnapshot = "StateSnapshot";
    public const string TypeReconnectRequest = "ReconnectRequest";
    public const string TypeReconnectAccepted = "ReconnectAccepted";
    public const string TypeMatchPaused = "MatchPaused";

    public const string PauseReasonGuestDisconnected = "guest_disconnected";
    public const string PauseReasonSeqMismatch = "seq_mismatch";
    public const string PauseReasonReconcileFailed = "reconcile_failed";

    public const string OutcomeWinnerA = "WinnerA";
    public const string OutcomeWinnerB = "WinnerB";
    public const string OutcomeDraw = "Draw";

    public const string ReasonBustB = "BustB";
    public const string ReasonBustA = "BustA";
    public const string ReasonSimultaneousBust = "SimultaneousBust";
}

public sealed record ChoiceKey(string Match, int Turn, string Choice);

public sealed record ChoiceRequestedMessage(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("slots")] int[] Slots);

public sealed record ChooseGlassCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("slot")] int Slot);

public sealed record GlassSelectedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("choice")] string Choice,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("seq")] int Seq);

public sealed record CheckGlassCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("actor")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Actor = null);

public sealed record GlassCheckedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("revealedContent")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? RevealedContent);

public sealed record UseTwoHandsCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("actor")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Actor = null);

public sealed record TwoHandsActivatedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("seq")] int Seq);

public sealed record UseDemonLiverCommand(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("level")] int Level = 1,
    [property: JsonPropertyName("alcoholMaxDelta")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    int? AlcoholMaxDelta = null,
    [property: JsonPropertyName("actor")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Actor = null);

public sealed record PerkActivatedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("perk")] string Perk,
    [property: JsonPropertyName("level")] int Level,
    [property: JsonPropertyName("alcoholMaxDelta")] int AlcoholMaxDelta,
    [property: JsonPropertyName("newAlcoholMax")] int NewAlcoholMax,
    [property: JsonPropertyName("seq")] int Seq);

public sealed record GlobalRuleActivatedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("rule")] string Rule,
    [property: JsonPropertyName("taxAlcohol")] int TaxAlcohol,
    [property: JsonPropertyName("requiredAlcoholAddition")] int RequiredAlcoholAddition,
    [property: JsonPropertyName("seq")] int Seq);

public sealed record GlobalRuleTriggeredEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("rule")] string Rule,
    [property: JsonPropertyName("actor")] string Actor,
    [property: JsonPropertyName("alcoholDelta")] int AlcoholDelta,
    [property: JsonPropertyName("newAlcohol")] int NewAlcohol,
    [property: JsonPropertyName("seq")] int Seq);

public sealed record MatchEndedEvent(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("outcome")] string Outcome,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("alcoholA")] int AlcoholA,
    [property: JsonPropertyName("maxA")] int MaxA,
    [property: JsonPropertyName("alcoholB")] int AlcoholB,
    [property: JsonPropertyName("maxB")] int MaxB);

public sealed record ReconnectRequestMessage(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("roomCode")] string RoomCode,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("lastSeq")] int LastSeq,
    [property: JsonPropertyName("modVersion")] string ModVersion,
    [property: JsonPropertyName("protocolVersion")] int ProtocolVersion);

public sealed record ReconnectAcceptedMessage(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("snapshot")] PlayerViewSnapshot Snapshot,
    [property: JsonPropertyName("openChoice")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    ChoiceRequestedMessage? OpenChoice = null);

public sealed record MatchPausedMessage(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("canExit")] bool CanExit);

public sealed record ParseResult<T>(bool IsValid, T? Value, string? ErrorReason);

public static class ProtocolJson
{
    public static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false,
    };

    public static string Serialize<T>(T message) =>
        JsonSerializer.Serialize(message, SerializerOptions);

    public static ParseResult<ChoiceRequestedMessage> ParseChoiceRequested(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeChoiceRequested)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!root.TryGetProperty("slots", out var slotsElem) || slotsElem.ValueKind != JsonValueKind.Array)
                return new(false, null, "invalid_slots");

            var slots = new List<int>();
            foreach (var item in slotsElem.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Number || !item.TryGetInt32(out int s))
                    return new(false, null, "invalid_slot_item");
                slots.Add(s);
            }

            return new(true, new ChoiceRequestedMessage(v, type, match, turn, choice, actor, slots.ToArray()), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<ChooseGlassCommand> ParseChooseGlass(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeChooseGlass)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            if (!TryGetStrictInt(root, "slot", out int slot))
                return new(false, null, "invalid_slot");

            return new(true, new ChooseGlassCommand(v, type, match, turn, choice, slot), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<GlassSelectedEvent> ParseGlassSelected(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeGlassSelected)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "choice", out string? choice) || string.IsNullOrWhiteSpace(choice))
                return new(false, null, "invalid_choice");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!TryGetStrictInt(root, "slot", out int slot))
                return new(false, null, "invalid_slot");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            return new(true, new GlassSelectedEvent(v, type, match, turn, choice, actor, slot, seq), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<CheckGlassCommand> ParseCheckGlass(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeCheckGlass)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictInt(root, "slot", out int slot))
                return new(false, null, "invalid_slot");

            string? actor = null;
            if (root.TryGetProperty("actor", out var actorElem) && actorElem.ValueKind != JsonValueKind.Null)
            {
                if (actorElem.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_actor");
                actor = actorElem.GetString();
                if (string.IsNullOrWhiteSpace(actor))
                    return new(false, null, "invalid_actor");
            }

            return new(true, new CheckGlassCommand(v, type, match, turn, slot, actor), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<GlassCheckedEvent> ParseGlassChecked(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeGlassChecked)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!TryGetStrictInt(root, "slot", out int slot))
                return new(false, null, "invalid_slot");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            string? revealedContent = null;
            if (root.TryGetProperty("revealedContent", out var revElem) && revElem.ValueKind != JsonValueKind.Null)
            {
                if (revElem.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_revealed_content");
                revealedContent = revElem.GetString();
            }

            return new(true, new GlassCheckedEvent(v, type, match, turn, actor, slot, seq, revealedContent), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<UseTwoHandsCommand> ParseUseTwoHands(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeUseTwoHands)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            string? actor = null;
            if (root.TryGetProperty("actor", out var actorElem) && actorElem.ValueKind != JsonValueKind.Null)
            {
                if (actorElem.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_actor");
                actor = actorElem.GetString();
                if (string.IsNullOrWhiteSpace(actor))
                    return new(false, null, "invalid_actor");
            }

            return new(true, new UseTwoHandsCommand(v, type, match, turn, actor), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<TwoHandsActivatedEvent> ParseTwoHandsActivated(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeTwoHandsActivated)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            return new(true, new TwoHandsActivatedEvent(v, type, match, turn, actor, seq), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<UseDemonLiverCommand> ParseUseDemonLiver(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeUseDemonLiver)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            int level = 1;
            if (root.TryGetProperty("level", out var levelElem) && levelElem.ValueKind != JsonValueKind.Null)
            {
                if (levelElem.ValueKind != JsonValueKind.Number || !levelElem.TryGetInt32(out level))
                    return new(false, null, "invalid_level");
            }

            int? alcoholMaxDelta = null;
            if (root.TryGetProperty("alcoholMaxDelta", out var deltaElem) && deltaElem.ValueKind != JsonValueKind.Null)
            {
                if (deltaElem.ValueKind != JsonValueKind.Number || !deltaElem.TryGetInt32(out int parsedDelta))
                    return new(false, null, "invalid_delta");
                alcoholMaxDelta = parsedDelta;
            }

            string? actor = null;
            if (root.TryGetProperty("actor", out var actorElem) && actorElem.ValueKind != JsonValueKind.Null)
            {
                if (actorElem.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_actor");
                actor = actorElem.GetString();
                if (string.IsNullOrWhiteSpace(actor))
                    return new(false, null, "invalid_actor");
            }

            return new(true, new UseDemonLiverCommand(v, type, match, turn, level, alcoholMaxDelta, actor), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<PerkActivatedEvent> ParsePerkActivated(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypePerkActivated)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!TryGetStrictString(root, "perk", out string? perk) || string.IsNullOrWhiteSpace(perk))
                return new(false, null, "invalid_perk");

            if (!TryGetStrictInt(root, "level", out int level) || level < 1 || level > 4)
                return new(false, null, "invalid_level");

            if (!TryGetStrictInt(root, "alcoholMaxDelta", out int delta) || delta <= 0)
                return new(false, null, "invalid_delta");

            if (!TryGetStrictInt(root, "newAlcoholMax", out int newMax) || newMax <= 0)
                return new(false, null, "invalid_alcohol_max");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            return new(true, new PerkActivatedEvent(v, type, match, turn, actor, perk, level, delta, newMax, seq), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<GlobalRuleActivatedEvent> ParseGlobalRuleActivated(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeGlobalRuleActivated)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "rule", out string? rule) || string.IsNullOrWhiteSpace(rule))
                return new(false, null, "invalid_rule");

            if (!TryGetStrictInt(root, "taxAlcohol", out int taxAlcohol) || taxAlcohol < 0)
                return new(false, null, "invalid_tax_alcohol");

            if (!TryGetStrictInt(root, "requiredAlcoholAddition", out int reqAdd) || reqAdd < 0)
                return new(false, null, "invalid_required_alcohol_addition");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            return new(true, new GlobalRuleActivatedEvent(v, type, match, turn, rule, taxAlcohol, reqAdd, seq), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<GlobalRuleTriggeredEvent> ParseGlobalRuleTriggered(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeGlobalRuleTriggered)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictString(root, "rule", out string? rule) || string.IsNullOrWhiteSpace(rule))
                return new(false, null, "invalid_rule");

            if (!TryGetStrictString(root, "actor", out string? actor) || (actor != "A" && actor != "B"))
                return new(false, null, "invalid_actor");

            if (!TryGetStrictInt(root, "alcoholDelta", out int alcoholDelta) || alcoholDelta < 0)
                return new(false, null, "invalid_alcohol_delta");

            if (!TryGetStrictInt(root, "newAlcohol", out int newAlcohol) || newAlcohol < 0)
                return new(false, null, "invalid_new_alcohol");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            return new(true, new GlobalRuleTriggeredEvent(v, type, match, turn, rule, actor, alcoholDelta, newAlcohol, seq), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<MatchEndedEvent> ParseMatchEnded(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeMatchEnded)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "turn", out int turn) || turn < 0)
                return new(false, null, "invalid_turn");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            if (!TryGetStrictString(root, "outcome", out string? outcome) ||
                (outcome != ProtocolConstants.OutcomeWinnerA &&
                 outcome != ProtocolConstants.OutcomeWinnerB &&
                 outcome != ProtocolConstants.OutcomeDraw))
            {
                return new(false, null, "invalid_outcome");
            }

            if (!TryGetStrictString(root, "reason", out string? reason) ||
                (reason != ProtocolConstants.ReasonBustB &&
                 reason != ProtocolConstants.ReasonBustA &&
                 reason != ProtocolConstants.ReasonSimultaneousBust))
            {
                return new(false, null, "invalid_reason");
            }

            if (!TryGetStrictInt(root, "alcoholA", out int alcoholA))
                return new(false, null, "invalid_alcohol_a");

            if (!TryGetStrictInt(root, "maxA", out int maxA) || maxA <= 0)
                return new(false, null, "invalid_max_a");

            if (!TryGetStrictInt(root, "alcoholB", out int alcoholB))
                return new(false, null, "invalid_alcohol_b");

            if (!TryGetStrictInt(root, "maxB", out int maxB) || maxB <= 0)
                return new(false, null, "invalid_max_b");

            return new(true, new MatchEndedEvent(v, type, match, turn, seq, outcome, reason, alcoholA, maxA, alcoholB, maxB), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<ReconnectRequestMessage> ParseReconnectRequest(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeReconnectRequest)
                return new(false, null, "invalid_type");

            string roomCode = string.Empty;
            if (root.TryGetProperty("roomCode", out var roomProp) && roomProp.ValueKind != JsonValueKind.Null)
            {
                if (roomProp.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_room_code");
                roomCode = roomProp.GetString() ?? string.Empty;
            }

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "lastSeq", out int lastSeq) || lastSeq < 0)
                return new(false, null, "invalid_last_seq");

            string modVersion = string.Empty;
            if (root.TryGetProperty("modVersion", out var modProp) && modProp.ValueKind != JsonValueKind.Null)
            {
                if (modProp.ValueKind != JsonValueKind.String)
                    return new(false, null, "invalid_mod_version");
                modVersion = modProp.GetString() ?? string.Empty;
            }

            if (!TryGetStrictInt(root, "protocolVersion", out int protocolVersion) || protocolVersion != ProtocolConstants.Version)
                return new(false, null, "invalid_protocol_version");

            return new(true, new ReconnectRequestMessage(v, type, roomCode, match, lastSeq, modVersion, protocolVersion), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<ReconnectAcceptedMessage> ParseReconnectAccepted(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeReconnectAccepted)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            if (!root.TryGetProperty("snapshot", out var snapProp) || snapProp.ValueKind != JsonValueKind.Object)
                return new(false, null, "invalid_snapshot");

            var snapshot = JsonSerializer.Deserialize<PlayerViewSnapshot>(snapProp.GetRawText(), SerializerOptions);
            if (snapshot is null)
                return new(false, null, "invalid_snapshot");

            ChoiceRequestedMessage? openChoice = null;
            if (root.TryGetProperty("openChoice", out var choiceProp) && choiceProp.ValueKind != JsonValueKind.Null)
            {
                if (choiceProp.ValueKind != JsonValueKind.Object)
                    return new(false, null, "invalid_open_choice");
                var parsedChoice = ParseChoiceRequested(choiceProp.GetRawText());
                if (!parsedChoice.IsValid || parsedChoice.Value is null)
                    return new(false, null, parsedChoice.ErrorReason ?? "invalid_open_choice");
                openChoice = parsedChoice.Value;
            }

            return new(true, new ReconnectAcceptedMessage(v, type, match, seq, snapshot, openChoice), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static ParseResult<MatchPausedMessage> ParseMatchPaused(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return new(false, null, "payload_not_object");

            if (!TryGetStrictInt(root, "v", out int v) || v != ProtocolConstants.Version)
                return new(false, null, "invalid_version");

            if (!TryGetStrictString(root, "type", out string? type) || type != ProtocolConstants.TypeMatchPaused)
                return new(false, null, "invalid_type");

            if (!TryGetStrictString(root, "match", out string? match) || string.IsNullOrWhiteSpace(match))
                return new(false, null, "invalid_match");

            if (!TryGetStrictInt(root, "seq", out int seq) || seq < 0)
                return new(false, null, "invalid_seq");

            if (!TryGetStrictString(root, "reason", out string? reason) ||
                (reason != ProtocolConstants.PauseReasonGuestDisconnected &&
                 reason != ProtocolConstants.PauseReasonSeqMismatch &&
                 reason != ProtocolConstants.PauseReasonReconcileFailed))
            {
                return new(false, null, "invalid_reason");
            }

            if (!root.TryGetProperty("canExit", out var canExitProp) ||
                (canExitProp.ValueKind != JsonValueKind.True && canExitProp.ValueKind != JsonValueKind.False))
            {
                return new(false, null, "invalid_can_exit");
            }

            return new(true, new MatchPausedMessage(v, type, match, seq, reason, canExitProp.GetBoolean()), null);
        }
        catch (JsonException)
        {
            return new(false, null, "malformed_json");
        }
    }

    public static string? PeekMessageType(string jsonLine)
    {
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
                return null;
            return TryGetStrictString(root, "type", out var t) ? t : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryGetStrictInt(JsonElement obj, string propertyName, out int value)
    {
        value = default;
        if (!obj.TryGetProperty(propertyName, out var prop))
            return false;
        if (prop.ValueKind != JsonValueKind.Number)
            return false;
        return prop.TryGetInt32(out value);
    }

    private static bool TryGetStrictString(JsonElement obj, string propertyName, out string? value)
    {
        value = null;
        if (!obj.TryGetProperty(propertyName, out var prop))
            return false;
        if (prop.ValueKind != JsonValueKind.String)
            return false;
        value = prop.GetString();
        return value is not null;
    }
}
