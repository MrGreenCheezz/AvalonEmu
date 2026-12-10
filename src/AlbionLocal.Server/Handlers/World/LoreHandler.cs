using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The lore snippets' operations (analysis/work/stageR/lore/SPEC.md §3, §4); the rules are in <see cref="Systems.LoreSnippets"/>. The claim
/// rides on the client's generic simple action (DoSimpleActionStart / DoSimpleActionCancel, r0.SimpleAction): ClaimLoreSnippet (11),
/// the dragon teleporter (12), the Dragon Area Spirit Essence statue (13) and the mists OpenMistsWispCage (3) run here;
/// any other action gets the empty response and a warning.
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>RequestLoreSnippetStates (op 542, z8 {0 int[]}): the claimed flags of the asked lore.xml indices (aiq {0 int[], 1 bool[]}).</summary>
    [Handles(OperationCodes.RequestLoreSnippetStates, Status = SessionStatus.InWorld)]
    private AlbionResponse? RequestLoreSnippetStates(RequestLoreSnippetStatesRequest req)
    {
        if (Player is not { } player) return new RequestLoreSnippetStatesResponse().FillEmpty();
        return world.Lore.States(player.Character, req.aag);
    }

    /// <summary>
    /// DoSimpleActionStart (op 445, r0 {0 time, 1 counter, 2 action, 3 target object, 4 flag, 5 position, 6 direction, 7, 8}; c32.i 0x180A683E0):
    /// ClaimLoreSnippet, UseTeleporterNode, UseDragonAreaRunestone and OpenMistsWispCage start their channels
    /// (aes {0 counter, 1 action, 2 end}; a non-zero rc when refused).
    /// </summary>
    [Handles(OperationCodes.DoSimpleActionStart, Status = SessionStatus.InWorld)]
    private AlbionResponse? DoSimpleActionStart(DoSimpleActionStartRequest req)
    {
        if (Player is { } player && req.ju == Systems.LoreSnippets.ClaimAction) return world.Lore.Start(player, req);
        if (Player is { } teleporter && req.ju == 12) return world.DragonAreas.SimpleActionStart(teleporter, req);
        if (Player is { } runestone && req.ju == Systems.DragonAreas.RunestoneAction) return world.DragonAreas.StartRunestone(runestone, req);
        if (Player is { } cage && req.ju == Systems.Mists.OpenCagedWispAction) return world.Mists.StartCagedWisp(cage, req);
        Log.Warn(Name, $"DoSimpleActionStart action {req.ju} is not run here: sending the empty response");
        return new DoSimpleActionStartResponse().FillEmpty();
    }

    /// <summary>DoSimpleActionCancel (op 446, rz {0 time, 1 counter}): a lore claim of that counter dropped (493), aer {0 counter}; otherwise as before.</summary>
    [Handles(OperationCodes.DoSimpleActionCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? DoSimpleActionCancel(DoSimpleActionCancelRequest req)
    {
        if (Player is { } player && world.Lore.Cancel(player, req.js)) return new DoSimpleActionCancelResponse { aqz = req.js, Extra = { [0] = req.js } };
        if (Player is { } key && world.DragonAreas.CancelKeySimpleAction(key, req.js))
            return new DoSimpleActionCancelResponse { aqz = req.js, Extra = { [0] = req.js } };
        if (Player is { } teleporter && world.DragonAreas.CancelTeleporterUse(teleporter, req.js))
            return new DoSimpleActionCancelResponse { aqz = req.js, Extra = { [0] = req.js } };
        if (Player is { } runestone && world.DragonAreas.CancelRunestone(runestone, req.js))
            return new DoSimpleActionCancelResponse { aqz = req.js, Extra = { [0] = req.js } };
        if (Player is { } cage && world.Mists.CancelCagedWisp(cage, req.js)) return new DoSimpleActionCancelResponse { aqz = req.js, Extra = { [0] = req.js } };
        return new DoSimpleActionCancelResponse().FillEmpty();
    }
}
