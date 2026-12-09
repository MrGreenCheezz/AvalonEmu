using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The smugglers' crates and the carried objects (analysis/work/stageR/smugglers/SPEC.md §3, §4): the pile pickup (op 518 / 519), the delivery
/// at a Smuggler Stash (op 304 / 305) and the pickup of a dropped carriable (op 439 / 440); the rules are in <see cref="Smugglers"/> and
/// <see cref="Carriables"/>. None of them has a response class: the client's channel class (cyw, cwv, cyv) reads the RC only, 0 = accepted
/// (the events follow), any other = refused (its action state reset) [infer from cyv.ai7 0x180A060D0, the same pattern in cyw and cwv].
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>PickupFromPiledObjectStart (op 518, y5 {0 time, 1 the pile}).</summary>
    [Handles(OperationCodes.PickupFromPiledObjectStart, Status = SessionStatus.InWorld)]
    private AlbionResponse? PickupFromPiledObjectStart(PickupFromPiledObjectStartRequest req)
    {
        if (Player is not { } player) return new GenericResponse { ReturnCode = Smugglers.Refused };
        if (world.Smugglers.StartPile(player, req.x4) is not { } why) return new GenericResponse();
        Log.Info(Name, $"'{player.Character.Name}' PickupFromPiledObjectStart #{req.x4} refused: {why}");
        return new GenericResponse { ReturnCode = Smugglers.Refused };
    }

    /// <summary>PickupFromPiledObjectCancel (op 519, y4: no keys).</summary>
    [Handles(OperationCodes.PickupFromPiledObjectCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? PickupFromPiledObjectCancel(PickupFromPiledObjectCancelRequest req)
    {
        if (Player is { } player) world.Smugglers.Cancel(player, "cancelled by the client");
        return new GenericResponse();
    }

    /// <summary>DeliverCarriableObjectStart (op 304, rw {0 time, 1 the destination}).</summary>
    [Handles(OperationCodes.DeliverCarriableObjectStart, Status = SessionStatus.InWorld)]
    private AlbionResponse? DeliverCarriableObjectStart(DeliverCarriableObjectStartRequest req)
    {
        if (Player is not { } player) return new GenericResponse { ReturnCode = Smugglers.Refused };
        if (world.DragonAreas.TryStartKeyDelivery(player, req.jn, out var dragonWhy))
        {
            if (dragonWhy is null) return new GenericResponse();
            world.DragonAreas.RefuseKeyDelivery(player);
            Log.Info(Name, $"'{player.Character.Name}' dragon key delivery #{req.jn} refused: {dragonWhy}");
            return new GenericResponse { ReturnCode = Smugglers.Refused };
        }
        if (world.Abyss.TryStartDelivery(player, req.jn, out var abyssWhy))
        {
            if (abyssWhy is null) return new GenericResponse();
            Log.Info(Name, $"'{player.Character.Name}' abyssal depths delivery #{req.jn} refused: {abyssWhy}");
            return new GenericResponse { ReturnCode = Smugglers.Refused };
        }
        if (world.Abyss.IsTarget(player, req.jn)) // upstream loot path for targets not handled by the Day 7 shrine/key loop
        {
            if (world.Abyss.StartDeliver(player, req.jn) is not { } no) return new GenericResponse();
            Log.Info(Name, $"'{player.Character.Name}' abyssal depths delivery to #{req.jn} refused: {no}");
            return new GenericResponse { ReturnCode = Smugglers.Refused };
        }
        if (world.Mists.IsHurtWispDestination(player, req.jn))
        {
            if (world.Mists.StartHurtWispDelivery(player, req.jn) is not { } hurtWhy) return new GenericResponse();
            Log.Info(Name, $"'{player.Character.Name}' hurt-wisp delivery #{req.jn} refused: {hurtWhy}");
            return new GenericResponse { ReturnCode = Smugglers.Refused };
        }
        if (world.Smugglers.StartDeliver(player, req.jn) is not { } why) return new GenericResponse();
        Log.Info(Name, $"'{player.Character.Name}' DeliverCarriableObjectStart #{req.jn} refused: {why}");
        return new GenericResponse { ReturnCode = Smugglers.Refused };
    }

    /// <summary>DeliverCarriableObjectCancel (op 305, rv: no keys).</summary>
    [Handles(OperationCodes.DeliverCarriableObjectCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? DeliverCarriableObjectCancel(DeliverCarriableObjectCancelRequest req)
    {
        if (Player is { } player && !world.DragonAreas.CancelKeyDelivery(player, "cancelled by the client")
            && !world.Abyss.CancelDelivery(player, "cancelled by the client")
            && !world.Abyss.CancelDeliver(player, "cancelled by the client")
            && !world.Mists.CancelHurtWispDelivery(player, "cancelled by the client"))
            world.Smugglers.Cancel(player, "cancelled by the client");
        return new GenericResponse();
    }

    /// <summary>PickupCarriableObjectStart (op 439, y3 {0 time, 1 the carriable on the ground}).</summary>
    [Handles(OperationCodes.PickupCarriableObjectStart, Status = SessionStatus.InWorld)]
    private AlbionResponse? PickupCarriableObjectStart(PickupCarriableObjectStartRequest req)
    {
        if (Player is not { } player) return new GenericResponse { ReturnCode = Carriables.Refused };
        if (world.Carriables.StartPickup(player, req.x3) is not { } why) return new GenericResponse();
        Log.Info(Name, $"'{player.Character.Name}' PickupCarriableObjectStart #{req.x3} refused: {why}");
        return new GenericResponse { ReturnCode = Carriables.Refused };
    }

    /// <summary>PickupCarriableObjectCancel (op 440, y2 {0 time}).</summary>
    [Handles(OperationCodes.PickupCarriableObjectCancel, Status = SessionStatus.InWorld)]
    private AlbionResponse? PickupCarriableObjectCancel(PickupCarriableObjectCancelRequest req)
    {
        if (Player is { } player) world.Carriables.CancelPickup(player, "cancelled by the client");
        return new GenericResponse();
    }
}
