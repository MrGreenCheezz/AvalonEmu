using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>StageR fw-zone (analysis/work/stageR/fw-zone/SPEC.md §2-3): the bandit assault's standings and the zerg debuff's debug info.</summary>
public sealed partial class WorldSession
{
    /// <summary>
    /// RequestRedZoneEventStandings (op 540, aac {}): aiu {0 a7m[] standings by faction − 1}; de3.h 0x180ad9eb0 copies each entry into its own
    /// array of the same length where it grew (<see cref="Systems.RedZoneEvents.Standings"/>, all 0 while no event ran).
    /// </summary>
    [Handles(OperationCodes.RequestRedZoneEventStandings, Status = SessionStatus.InWorld)]
    private RequestRedZoneEventStandingsResponse RequestRedZoneEventStandings(RequestRedZoneEventStandingsRequest req) =>
        new() { ble = world.RedZone.Standings() };

    /// <summary>
    /// GetZergDebuffInfo (op 541, acy {0 long, 1 Guid, 2 int level}), sent when the mouse is over a player's Disarray icon: agt {0 int level, 1 Guid
    /// group id, 2 long the group's battle mounts' cost}, of which the tooltip shows the level, the cost and what is over the free 15
    /// (SpellEffectDisplay.ShowTooltipForZergDebuffResponse 0x1814B77D0). Key 0 is taken for the object id of the player shown, key 1 for its
    /// character id [infer]; the own player when neither is one here.
    /// </summary>
    [Handles(OperationCodes.GetZergDebuffInfo, Status = SessionStatus.InWorld)]
    private GetZergDebuffInfoResponse GetZergDebuffInfo(GetZergDebuffInfoRequest req)
    {
        var here = Player?.Map?.Players.Values;
        var shown = (here?.FirstOrDefault(p => p.Id == req.ajc || p.Character.Id == req.ajd) ?? Player)?.PvpState.Disarray ?? default;
        return new() { a5a = shown.Level, a5b = shown.Group, a5c = shown.MountCost };
    }
}
