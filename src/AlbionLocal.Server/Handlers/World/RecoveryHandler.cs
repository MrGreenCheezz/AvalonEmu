using System.Globalization;
using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The recovery vaults (analysis/work/stageR/assets/SPEC.md "Recovery"; logic in Systems/Recovery.cs): taking items out of an open recovery tab
/// (InventoryRecoverItem 31, InventoryRecoverAllItems 32) and starting a recovery by hand (AssetOverviewRecoverPlayerVault 527 from the Asset
/// Overview, RecoverVaultFromHideout 413 from the hideout's surface).
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>The recovery data of an open recovery tab: the guild's own (its bank managers only), else the character's; null = none, or no right.</summary>
    private RecoveryTab? TabOf(Player player, Vault source) => source.GuildTab is not { } guild ? Recovery.Find(player.Character, source.Tab)
        : world.GuildVaults.May(player, guild, VaultRight.Remove) ? guild.Recovery : null;

    /// <summary>
    /// InventoryRecoverItem (op 31, wl; c13.b 0x180A2DA80): 0 the recovery slot, 1 the recovery tab's container, 2 its revision, 3 the target
    /// slot, 4 the target container (the inventory or an open bank tab), 5 its revision, 6 the fee the client showed (a7m, after the global
    /// discount). The client has already put the item into the target (it checked the fee and the silver itself, error 0x29). Checked: the
    /// wait is over (a6f.jr), the target slot is empty and takes it (a vault tab's weight limit), the fee (<see cref="Recovery.ItemFee"/>,
    /// <see cref="Pricing.Accepts"/>) and the silver; then the silver is taken (UpdateMoney) and the item put (InventoryPutItem with the target's
    /// revision). A refusal puts it back into the recovery slot (the source's revision) with the g7q code of 32 [assume: 31's own codes are not traced].
    /// </summary>
    [Handles(OperationCodes.InventoryRecoverItem, Status = SessionStatus.InWorld)]
    private AlbionResponse? InventoryRecoverItem(InventoryRecoverItemRequest req)
    {
        if (Player is not { } player) return null;
        Item? back = null;
        AlbionResponse Refuse(short code, string why)
        {
            Log.Info(Name, $"'{player.Character.Name}' InventoryRecoverItem {req.r4}#{req.r3} → {req.r7}#{req.r6} refused: {why}");
            if (back is not null) SendEvent(new InventoryPutItemEvent { ckw = back.Id, ckx = req.r3, cky = req.r4, ckz = req.r5 });
            return new GenericResponse { ReturnCode = code };
        }
        if (!player.OpenVaults.TryGetValue(req.r4, out var source) || !source.Recovery || TabOf(player, source) is not { } tab)
            return Refuse(Recovery.Refused, "not an open recovery tab");
        if (req.r3 < 0 || req.r3 >= source.Container.Size || source.Container[req.r3] is not { } item) return Refuse(Recovery.Refused, "no item there");
        back = item;
        var to = player.FindContainer(req.r7);
        if (to is null || to == player.Inventory.Equipment || req.r6 < 0 || req.r6 >= to.Size) return Refuse(Recovery.Refused, "not the inventory or an open bank tab");
        if (!Recovery.Claimable(world, tab)) return Refuse(Recovery.Refused, $"the wait is not over ({Recovery.Wait(world).TotalHours:0.#} h)");
        if (to[req.r6] is not null || to.Unloaded[req.r6] is not null || !to.Fits(item, req.r6) || !VaultTakes(player, to, item.Template, item.Count, source.Container))
            return Refuse(Recovery.NoSpace, "the target slot does not take it");
        var fee = Recovery.ItemFee(world, item.Template, item.Count);
        if (!Pricing.Accepts(req.r9, fee, world.Config.GoldPriceIndex))
            return Refuse(Recovery.PriceChanged, string.Create(CultureInfo.InvariantCulture, $"the client's fee {req.r9 / 10000.0:0.####} is not the server's {fee / 10000.0:0.####}"));
        if (!Wallet.TrySpend(player, req.r9, $"recovering {item.Template.Name}")) return Refuse(Recovery.NoSilver, "not enough silver");
        source.Container.Take(req.r3);
        to.Put(req.r6, item);
        SendEvent(new InventoryPutItemEvent { ckw = item.Id, ckx = req.r6, cky = req.r7, ckz = req.r8 });
        player.SaveItems();
        Log.Info(Name, $"'{player.Character.Name}' recovered '{item.Template.Name}' from {tab.Origin}");
        return new GenericResponse();
    }

    /// <summary>
    /// InventoryRecoverAllItems (op 32, wk; "Retrieve all"): 0 the recovery tab's container, 1 the target container, 2 the total fee the client
    /// showed (a6f.v over every stack). All or nothing: the wait, the room (a free slot each, a vault tab's weight limit), the fee and the
    /// silver; then each item goes into the lowest free slot (InventoryPutItem). g7q codes: 0 done, 0x504 the price changed, 0x505 no room,
    /// 0x506 not enough silver, 1 otherwise.
    /// </summary>
    [Handles(OperationCodes.InventoryRecoverAllItems, Status = SessionStatus.InWorld)]
    private AlbionResponse? InventoryRecoverAllItems(InventoryRecoverAllItemsRequest req)
    {
        if (Player is not { } player) return null;
        AlbionResponse Refuse(short code, string why)
        {
            Log.Info(Name, $"'{player.Character.Name}' InventoryRecoverAllItems {req.r0} → {req.r1} refused: {why}");
            return new GenericResponse { ReturnCode = code };
        }
        if (!player.OpenVaults.TryGetValue(req.r0, out var source) || !source.Recovery || TabOf(player, source) is not { } tab)
            return Refuse(Recovery.Refused, "not an open recovery tab");
        var to = player.FindContainer(req.r1);
        if (to is null || to == player.Inventory.Equipment) return Refuse(Recovery.Refused, "not the inventory or an open bank tab");
        if (!world.GuildVaults.Allows(player, to, VaultRight.Put)) return Refuse(Recovery.Refused, "no right to put into the guild vault");
        if (!Recovery.Claimable(world, tab)) return Refuse(Recovery.Refused, $"the wait is not over ({Recovery.Wait(world).TotalHours:0.#} h)");
        var items = Enumerable.Range(0, source.Container.Size).Where(s => source.Container[s] is not null).Select(s => (Slot: s, Item: source.Container[s]!)).ToList();
        if (items.Count == 0) return Refuse(Recovery.Refused, "the tab is empty");
        var free = Enumerable.Range(0, to.Size).Where(s => to[s] is null && to.Unloaded[s] is null).ToList();
        if (free.Count < items.Count) return Refuse(Recovery.NoSpace, $"{items.Count} item(s), {free.Count} free slot(s)");
        if (player.OpenVaults.Values.FirstOrDefault(v => v.Container == to) is { } target && Weight(to) + items.Sum(e => Weight(e.Item.Template) * e.Item.Count) > target.WeightLimit)
            return Refuse(Recovery.NoSpace, "beyond the bank tab's weight limit");
        var fee = items.Sum(e => Recovery.ItemFee(world, e.Item.Template, e.Item.Count));
        if (!Pricing.Accepts(req.r2, fee, world.Config.GoldPriceIndex))
            return Refuse(Recovery.PriceChanged, string.Create(CultureInfo.InvariantCulture, $"the client's fee {req.r2 / 10000.0:0.####} is not the server's {fee / 10000.0:0.####}"));
        if (!Wallet.TrySpend(player, req.r2, $"recovering {items.Count} item(s)")) return Refuse(Recovery.NoSilver, "not enough silver");
        for (var i = 0; i < items.Count; i++)
        {
            source.Container.Take(items[i].Slot);
            to.Put(free[i], items[i].Item);
            SendEvent(new InventoryPutItemEvent { ckw = items[i].Item.Id, ckx = free[i], cky = to.Id });
        }
        player.SaveItems();
        Log.Info(Name, $"'{player.Character.Name}' recovered {items.Count} item(s) from {tab.Origin}");
        return new GenericResponse();
    }

    /// <summary>
    /// AssetOverviewRecoverPlayerVault (op 527, pb {0 the location's Guid}; the Asset Overview's Recover button, shown for a row with adf key 8):
    /// the player's vault of that hideout location goes into recovery now (<see cref="StartRecovery"/>). RC 0 makes the client fetch the list
    /// again (gp4.mq); 21081 = tabs of that city still wait (ASSET_OVERVIEW_RECOVERY_INITIATION_PENDING_TABS).
    /// </summary>
    [Handles(OperationCodes.AssetOverviewRecoverPlayerVault, Status = SessionStatus.InWorld)]
    private AlbionResponse? AssetOverviewRecoverPlayerVault(AssetOverviewRecoverPlayerVaultRequest req)
    {
        if (Player is not { } player) return null;
        var location = AssetOverview.Locations(world, player).FirstOrDefault(l => l.Id == req.b4);
        if (location is null || world.Hideouts.Find(location.Vault) is not { } h)
        {
            Log.Info(Name, $"'{player.Character.Name}' AssetOverviewRecoverPlayerVault {req.b4}: no hideout vault of the player");
            return new GenericResponse { ReturnCode = Recovery.Refused };
        }
        return new GenericResponse { ReturnCode = StartRecovery(player, h) };
    }

    /// <summary>
    /// RecoverVaultFromHideout (op 413, zq {0 the hideout's surface object}; HideoutSurfaceRecoverView): as 527 for that hideout. The answer
    /// (da5) is a bare code: 0 HIDEOUT_SUR_RECOVER_SUCCESS, else HIDEOUT_SUR_RECOVER_ERROR.
    /// </summary>
    [Handles(OperationCodes.RecoverVaultFromHideout, Status = SessionStatus.InWorld)]
    private AlbionResponse? RecoverVaultFromHideout(RecoverVaultFromHideoutRequest req)
    {
        if (Player is not { } player) return null;
        if (player.Map?.Objects.GetValueOrDefault(req.za) is not HideoutObject { Hideout: var h })
        {
            Log.Info(Name, $"'{player.Character.Name}' RecoverVaultFromHideout {req.za}: no hideout on the map");
            return new GenericResponse { ReturnCode = Recovery.Refused };
        }
        return new GenericResponse { ReturnCode = StartRecovery(player, h) };
    }

    /// <summary>
    /// A recovery by hand of the player's own vault of <paramref name="h"/> (<see cref="Recovery.Evacuate"/>, to <see cref="Recovery.Destination"/>):
    /// refused with 21081 while a recovery tab at that city still waits [assume: what "pending" means is not traced], with 1 when the player has
    /// nothing there. Returns the code.
    /// </summary>
    private short StartRecovery(Player player, Hideout h)
    {
        var c = player.Character;
        var (target, type) = Recovery.Destination(world, c, h.Cluster);
        if (Recovery.At(world, c, target).Any(r => !Recovery.Claimable(world, r)))
        {
            Log.Info(Name, $"'{c.Name}' recovery of {h}: tabs at {target} still wait");
            return Recovery.PendingTabs;
        }
        if (Recovery.Evacuate(world, c, player, h.Instance, target, type, h.Cluster) == 0)
        {
            Log.Info(Name, $"'{c.Name}' recovery of {h}: nothing in its vault");
            return Recovery.Refused;
        }
        world.Saves.MarkChanged(c);
        return 0;
    }
}
