using System.Text.Json.Serialization;

namespace PukeySidecar.Core;

public sealed record BoardSlotView(
    [property: JsonPropertyName("slot")] int Slot,
    [property: JsonPropertyName("glassId")] string GlassId,
    [property: JsonPropertyName("selectedBy")] string? SelectedBy,
    [property: JsonPropertyName("knownContent")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? KnownContent);

public sealed record PlayerViewSnapshot(
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("match")] string Match,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("seq")] int Seq,
    [property: JsonPropertyName("phase")] string Phase,
    [property: JsonPropertyName("boardVersion")] int BoardVersion,
    [property: JsonPropertyName("boardFingerprint")] string BoardFingerprint,
    [property: JsonPropertyName("viewer")] string Viewer,
    [property: JsonPropertyName("localRole")] string LocalRole,
    [property: JsonPropertyName("remoteRole")] string RemoteRole,
    [property: JsonPropertyName("ownHand")] string[] OwnHand,
    [property: JsonPropertyName("ownCheckCharges")] int OwnCheckCharges,
    [property: JsonPropertyName("ownTwoHandsCharges")] int OwnTwoHandsCharges,
    [property: JsonPropertyName("ownTwoHandsActive")] bool OwnTwoHandsActive,
    [property: JsonPropertyName("ownDemonLiverCharges")] int OwnDemonLiverCharges,
    [property: JsonPropertyName("ownDemonLiverLevel")] int OwnDemonLiverLevel,
    [property: JsonPropertyName("opponentDemonLiverLevel")] int OpponentDemonLiverLevel,
    [property: JsonPropertyName("opponentHandCount")] int OpponentHandCount,
    [property: JsonPropertyName("ownAlcohol")] int OwnAlcohol,
    [property: JsonPropertyName("ownAlcoholMax")] int OwnAlcoholMax,
    [property: JsonPropertyName("opponentAlcohol")] int OpponentAlcohol,
    [property: JsonPropertyName("opponentAlcoholMax")] int OpponentAlcoholMax,
    [property: JsonPropertyName("ownBusted")] bool OwnBusted,
    [property: JsonPropertyName("opponentBusted")] bool OpponentBusted,
    [property: JsonPropertyName("activeGlobalRule")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? ActiveGlobalRule,
    [property: JsonPropertyName("globalRuleTaxAlcohol")] int GlobalRuleTaxAlcohol,
    [property: JsonPropertyName("matchEnded")] bool MatchEnded,
    [property: JsonPropertyName("outcome")]
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Outcome,
    [property: JsonPropertyName("board")] BoardSlotView[] Board);

public static class ViewProjector
{
    public static PlayerViewSnapshot CreateSnapshot(MatchState state, PlayerId viewer)
    {
        var own = state.Players[viewer];
        var opponent = state.Players[viewer.Opponent()];

        // Screen slot 0 is always leftmost for both A and B.
        var board = state.Board
            .OrderBy(g => g.Slot)
            .Select(g =>
            {
                string? selectedRole = g.SelectedBy switch
                {
                    null => null,
                    var id when id == viewer => "Player",
                    _ => "Bartender",
                };

                string? knownContent = null;
                if (g.IsPubliclyRevealed)
                {
                    knownContent = g.SecretContent;
                }
                else if (own.PersonalKnownGlasses.TryGetValue(g.Slot, out var known))
                {
                    knownContent = known;
                }

                return new BoardSlotView(g.Slot, g.PublicId, selectedRole, knownContent);
            })
            .ToArray();

        return new PlayerViewSnapshot(
            V: ProtocolConstants.Version,
            Type: ProtocolConstants.TypeStateSnapshot,
            Match: state.MatchId,
            Turn: state.Turn,
            Seq: state.Seq,
            Phase: state.Phase,
            BoardVersion: state.BoardVersion,
            BoardFingerprint: state.BoardFingerprint,
            Viewer: viewer.ToWire(),
            LocalRole: "Player",
            RemoteRole: "Bartender",
            OwnHand: own.Hand.ToArray(),
            OwnCheckCharges: own.PersonalCheckCharges,
            OwnTwoHandsCharges: own.TwoHandsCharges,
            OwnTwoHandsActive: own.IsTwoHandsActive,
            OwnDemonLiverCharges: own.DemonLiverCharges,
            OwnDemonLiverLevel: own.DemonLiverLevel,
            OpponentDemonLiverLevel: opponent.DemonLiverLevel,
            OpponentHandCount: opponent.Hand.Count,
            OwnAlcohol: own.AlcoholCurrent,
            OwnAlcoholMax: own.AlcoholMax,
            OpponentAlcohol: opponent.AlcoholCurrent,
            OpponentAlcoholMax: opponent.AlcoholMax,
            OwnBusted: own.IsBusted,
            OpponentBusted: opponent.IsBusted,
            ActiveGlobalRule: state.GlobalRule.ActiveRuleId,
            GlobalRuleTaxAlcohol: state.GlobalRule.IsActive ? state.GlobalRule.TaxAlcohol : 0,
            MatchEnded: state.IsMatchEnded,
            Outcome: state.Outcome,
            Board: board);
    }

    public static string SerializeSnapshot(MatchState state, PlayerId viewer) =>
        ProtocolJson.Serialize(CreateSnapshot(state, viewer));
}
