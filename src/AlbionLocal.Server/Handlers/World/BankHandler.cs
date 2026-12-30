using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The bank (stage 6 SPEC §6b): a city bank's vault per character and city (one for all cities under Bank:Shared, <see
/// cref="MergeVaults"/>), the default tab only (the official
/// client sells no other); beside it the guild vault of a guild island or hideout (Systems/GuildVaults.cs). The client builds the default tab itself, with the Guid bgf.u0[0] (<see cref="DefaultTab"/>), so
/// no BankVaultInfo (413) is sent: a tab missing from its key 2 would be deleted. The main view's tab is attached on the
/// RegisterToObject of the bank (<see cref="PushBankVault"/>), another view on ContainerOpen. Moving items in and out is the
/// ordinary InventoryMoveItem with the vault's container Guid (<see cref="Player.FindContainer"/>) or InventoryMoveGivenItems
/// (shift+click), 128 slots and the CityBank weight limit; the vault is saved with the character (Character.Vaults, schema
/// v7 bank_items).
/// </summary>
public sealed partial class WorldSession
{
    /// <summary>The default vault tab's Guid: bgf.u0[0] (bgf cctor 0x1805C4310 stores it at element 0, the verifier).</summary>
    public static readonly Guid DefaultTab = new("7deb25d2-b3d8-4c7d-a0fa-2778d2eb0bd9");

    /// <summary>The RC of a refused ContainerOpen (any non-zero code makes the client read keys 0-2 and close the view; not traced which it shows).</summary>
    public const short ContainerRefused = 1;

    /// <summary>
    /// RegisterToObject (op 45) also marks the object the player's client is busy with (a bank, a marketplace): ContainerOpen
    /// requires it. UnRegisterFromObject (op 46, no response class: unanswered as before) clears it and closes the vault tabs
    /// of that bank still open (as the last ContainerClose does), so a vault's container Guid works only at the bank; for the open
    /// loot bag it clears <see cref="Player.OpenBag"/>.
    /// </summary>
    [Handles(OperationCodes.UnRegisterFromObject, Status = SessionStatus.InWorld)]
    private AlbionResponse? UnRegisterFromObject(UnRegisterFromObjectRequest req)
    {
        if (Player is not { } player) return null;
        if (player.RegisteredTo == req.ahc) player.RegisteredTo = null;
        if (player.OpenBag?.Id == req.ahc) player.OpenBag = null; // stageM loot-moves: a closed loot window takes nothing more
        DetachVaults(player, v => v.Building == req.ahc);
        return null;
    }

    /// <summary>
    /// The container Guid of a vault (AttachItemContainer key 1): made from the character and the vault key, so it is the same
    /// for every opening (Q-B1: whether official uses the tab Guid itself is open; a Guid of its own is safe).
    /// </summary>
    public static Guid VaultContainerId(Guid character, string vaultKey)
    {
        var hash = MD5.HashData(Encoding.UTF8.GetBytes($"albionlocal:vault:{character}:{vaultKey}"));
        hash[6] = (byte)((hash[6] & 0x0F) | 0x30); // version 3 (name based, MD5)
        hash[8] = (byte)((hash[8] & 0x3F) | 0x80);
        return new Guid(hash);
    }

    /// <summary>
    /// ContainerOpen (op 98, re: 0 the bank's object id, 1 view slot 0 main / 1 additional, 2 tab Guid). Checked: the object is a
    /// bankbuilding on the player's map that its client registered to, and the tab is the default one. Then the tab is
    /// attached (<see cref="AttachVault"/>) and the response {0, 1, 2} with RC 0 follows (the client ignores an RC-0 body): items
    /// before the container, the container after the open, or the client drops it. A refusal: RC ≠ 0 with keys 0-2 echoed
    /// (the client closes the view). The client sends it only for a view it fills itself (another tab, the additional view):
    /// the main view's default tab comes with the RegisterToObject (<see cref="PushBankVault"/>).
    /// </summary>
    [Handles(OperationCodes.ContainerOpen, Status = SessionStatus.InWorld)]
    private AlbionResponse? ContainerOpen(ContainerOpenRequest req)
    {
        if (Player is not { Map: { } map } player) return null;
        var answer = new ContainerOpenResponse { aok = req.hi, aol = req.hj, aom = req.hk };
        AlbionResponse Refuse(string why)
        {
            Log.Info(Name, $"'{player.Character.Name}' ContainerOpen of object {req.hi} (view {req.hj}, tab {req.hk}) refused: {why}");
            answer.ReturnCode = ContainerRefused;
            return answer;
        }
        if (!map.Objects.TryGetValue(req.hi, out var o) || o is not Building { Template.Kind: "bankbuilding" } bank)
            return Refuse("not a bank on the player's map");
        if (player.RegisteredTo != req.hi) return Refuse("the client did not register to the bank (RegisterToObject)");
        if (BankUnusable(player, bank) is { } unusable) return Refuse(unusable);
        if (world.GuildVaults.Find(req.hk) is { } guildTab)
        {
            if (!world.GuildVaults.Offers(player, guildTab, BankLocation(player))) return Refuse("a guild vault tab of another place");
            if (!world.GuildVaults.May(player, guildTab, VaultRight.Inspect)) return Refuse($"no right to look into the guild vault tab '{guildTab.Name}'");
            AttachGuildTab(player, bank, req.hj, guildTab);
            return answer;
        }
        if (req.hk != DefaultTab)
        {
            // StageR assets: a recovery vault tab of this bank (RecoveryVaultPlayerInfo 414; the client's ck9.y1 0x180B32D50 asks for it so).
            if (Systems.Recovery.Find(player.Character, req.hk) is not { } recovery || !Systems.Recovery.At(world, player.Character, BankLocation(player)).Contains(recovery))
                return Refuse("only the default tab exists (tab purchase is not made) and it is no recovery tab of this bank");
            AttachRecovery(player, bank, req.hj, recovery);
            return answer;
        }
        AttachVault(player, bank, req.hj, req.hk);
        return answer;
    }

    /// <summary>
    /// The bank part of RegisterToObject (op 45) on a bankbuilding of the player's map: the default tab is attached into the
    /// main view (view 0) at once, without a ContainerOpen. The client builds its bank when it registers (cot.ab2 0x180B9CE50,
    /// from cos.a5 right after sending RegisterToObject): the player vault (ckv) with the default tab bgf.u0[0], which it puts
    /// into view slot 0 itself (ckv.s 0x180B3C4D0 → cla.d(tab, 0, send: false) → ck9.y1(false) 0x180B32D50: a local empty
    /// container registered under the bank's id and the tab Guid, no ContainerOpen). The vault window then shows that tab
    /// (VaultView.Show 0x181514AA0: a filled slot is not opened again) and waits for its AttachItemContainer, which c13.b
    /// 0x180A2E270 binds by key 0 (the bank) and key 2 (the tab) and which gives the container its Guid (key 1). Not captured
    /// (Q-B1: the capture 002835 has no opened vault); without it the window stayed empty and no move was possible. The
    /// capture does show how the official server answers RegisterToObject on other buildings: the building's info event and
    /// AccessStatus {0 the object id} (CraftBuildingInfo / MeldBuildingInfo + AccessStatus, the market only AccessStatus).
    /// For a bank that info event is most likely BankVaultInfo (413), which SPEC 6b keeps unsent, so neither is sent here
    /// and the order of this push follows the client code only: a bank capture should be checked for BankVaultInfo /
    /// AccessStatus before the AttachItemContainer. Nothing while knocked down or beyond <see cref="StationRange"/>.
    /// </summary>
    private void PushBankVault(Player player, long building)
    {
        if (player.Map is not { } map || !map.Objects.TryGetValue(building, out var o) || o is not Building { Template.Kind: "bankbuilding" } bank)
            return;
        if (BankUnusable(player, bank) is { } why)
        {
            Log.Info(Name, $"'{player.Character.Name}' registered to the bank {bank.Id}: no vault, {why}");
            return;
        }
        AttachVault(player, bank, 0, DefaultTab);
        // StageR assets: the player's recovery tabs this bank holds (RecoveryVaultPlayerInfo 414 → clg.yc → clb.s 0x180B41AC0, which also drops
        // the tabs missing from it, so an emptied tab goes too); nothing for a character that never had one.
        Systems.Recovery.Sweep(world, player);
        var location = BankLocation(player);
        if (player.Character.Recoveries.Count > 0)
            SendEvent(Systems.Recovery.Info(world, bank.Id, location, Systems.Recovery.At(world, player.Character, location)));
        world.GuildVaults.Tell(player, bank.Id, location);
    }

    /// <summary>
    /// Attaches the guild vault tab <paramref name="tab"/> into view <paramref name="view"/>, as <see cref="AttachVault"/> a tab of the player's
    /// own: the container is the one everybody has (<see cref="Systems.GuildVaults.Open"/>), so the item objects are the same for all viewers.
    /// </summary>
    private void AttachGuildTab(Player player, Building bank, int view, GuildVaultTab tab)
    {
        var container = world.GuildVaults.Open(tab, (type, entry) => MakeItem(type, entry, _ => true));
        if (!player.OpenVaults.TryGetValue(container.Id, out var vault))
            player.OpenVaults[container.Id] = vault = new Vault($"guild:{tab.Location}|{tab.Id}", container, bank.Id, tab.Id, world.Economy.GuildVaultWeightLimit)
            {
                GuildTab = tab, Recovery = tab.Recovery is not null,
            };
        vault.Views.Add(view);
        foreach (var item in container.Items) SendItem(item);
        SendEvent(new AttachItemContainerEvent
        {
            bst = bank.Id, bsu = container.Id, bsv = tab.Id, bsw = container.ObjectIds(), bsy = container.Size,
            Extra = new() { [6] = false },
        });
        Log.Info(Name, $"'{player.Character.Name}' opened the guild vault tab '{tab.Name}' in view {view} ({container.Count} item(s))");
    }

    /// <summary>The player's view of <paramref name="tab"/> closes (the right to it is lost, or the tab goes).</summary>
    internal void CloseGuildTab(GuildVaultTab tab)
    {
        if (Player is { } player) DetachVaults(player, v => v.GuildTab == tab);
    }

    /// <summary>
    /// ContainerManageSubContainer (op 100, sq {0 the bank, 1 location, 2 action, 3 tab, 4 price a7m, 5 name, 6 icon, 7 int, 8 colour}): a guild
    /// vault tab bought, deleted or changed (<see cref="Systems.GuildVaults.Manage"/>). The client changes its own list at once, so a refusal
    /// sends the tabs again.
    /// </summary>
    [Handles(OperationCodes.ContainerManageSubContainer, Status = SessionStatus.InWorld)]
    private AlbionResponse? ContainerManageSubContainer(ContainerManageSubContainerRequest req)
    {
        if (Player is not { Map: { } map } player) return null;
        string? why;
        short code;
        if (map.Objects.GetValueOrDefault(req.g9) is not Building { Template.Kind: "bankbuilding" } bank || BankUnusable(player, bank) is not null)
            (code, why) = (Systems.GuildVaults.OutOfRange, "no bank in reach");
        else code = world.GuildVaults.Manage(player, req.hb, req.hc, req.hd, req.he, req.hf, req.hh, out why);
        if (code != 0)
        {
            Log.Info(Name, $"'{player.Character.Name}' ContainerManageSubContainer {req.hb} of {req.hc} refused ({code}): {why}");
            if (player.RegisteredTo == req.g9) world.GuildVaults.Tell(player, req.g9, BankLocation(player));
        }
        return new GenericResponse { ReturnCode = code };
    }

    /// <summary>The vault location the bank of the player's map opens: the shared vault (Bank:Shared), a hideout's own, an island's home city's,
    /// else the map's cluster.</summary>
    private string BankLocation(Player player) =>
        world.Config.BankShared ? Character.SharedVault : world.Hideouts.VaultLocation(player.Map!) ?? Systems.Islands.VaultLocation(player.Map!);

    /// <summary>
    /// Attaches the recovery tab <paramref name="recovery"/> into view <paramref name="view"/>, as <see cref="AttachVault"/> a tab (key 2 the
    /// recovery tab's Guid), as a <see cref="Vault.Recovery"/> vault: the ordinary moves do not reach it, only InventoryRecoverItem /
    /// InventoryRecoverAllItems (31/32, RecoveryHandler).
    /// </summary>
    private void AttachRecovery(Player player, Building bank, int view, RecoveryTab recovery)
    {
        var key = Systems.Recovery.Key(recovery.Tab);
        var id = VaultContainerId(player.Character.Id, key);
        if (!player.OpenVaults.TryGetValue(id, out var vault))
        {
            var saved = player.Character.Vaults.GetValueOrDefault(key) ?? [];
            var container = new Container(id, Math.Max(world.Economy.BankSlots, saved.Count));
            var usable = SpellUsable(player.Progression);
            for (var slot = 0; slot < saved.Count; slot++)
            {
                if (saved[slot] is not { } entry) continue;
                if (world.Items.Find(entry.Name) is { CanCreate: true } type) container.Put(slot, MakeItem(type, entry, usable));
                else container.Unloaded[slot] = entry;
            }
            vault = new Vault(key, container, bank.Id, recovery.Tab, double.MaxValue) { Recovery = true };
            player.OpenVaults[id] = vault;
        }
        vault.Views.Add(view);
        foreach (var item in vault.Container.Items) SendItem(item);
        SendEvent(new AttachItemContainerEvent
        {
            bst = bank.Id, bsu = vault.Container.Id, bsv = recovery.Tab, bsw = vault.Container.ObjectIds(), bsy = vault.Container.Size,
            Extra = new() { [6] = false },
        });
        Log.Info(Name, $"'{player.Character.Name}' opened the recovery tab {recovery.Tab} of {recovery.Origin} in view {view} ({vault.Container.Count} item(s))");
    }

    /// <summary>Why <paramref name="player"/> may not use <paramref name="bank"/> now (knocked down, or farther than the stations'
    /// <see cref="StationRange"/> from its centre), or null.</summary>
    private static string? BankUnusable(Player player, Building bank) =>
        player.Combat.Down is not null ? "knocked down"
        : Vector2.Distance(player.PositionAt(DateTime.UtcNow), bank.Position) > StationRange ? "out of range" : null;

    /// <summary>
    /// Attaches a vault tab of <paramref name="bank"/> into the client's view <paramref name="view"/>: loaded from the character
    /// on its first opening (the container Guid of <see cref="VaultContainerId"/>), then every stored item as an object
    /// (New*Item) and AttachItemContainer (99) {0 bank, 1 the vault's container Guid, 2 the tab, 3 the object id per slot (128,
    /// 0 = empty), 5 the slot count, 6 false}. A tab open already (in the other view, or attached again) gets the same objects
    /// and the same container Guid, so the client gets no second container.
    /// </summary>
    private Vault AttachVault(Player player, Building bank, int view, Guid tab)
    {
        // StageH islands (SPEC §0.2): an island's bank opens its home city's vault (world.xml bankgroup). StageP hideouts (SPEC §5): a hideout's
        // bank its own vault (Hideouts:BankVault Own), never a city's.
        var key = Character.VaultKey(BankLocation(player), tab);
        var id = VaultContainerId(player.Character.Id, key);
        if (!player.OpenVaults.TryGetValue(id, out var vault))
        {
            // Back from the shared vault only into a city's (PLAYERCITY_*) vault, never an island's or the outlands' own.
            var city = player.Map!.Template?.Info.Type.StartsWith("PLAYERCITY_", StringComparison.Ordinal) == true;
            if ((world.Config.BankShared || city) && MergeVaults(player.Character, key, tab, world.Economy.BankSlots) is > 0 and var merged)
                Log.Info(Name, $"'{player.Character.Name}': {merged} item(s) of its other vaults moved into the vault {key} (Bank:Shared {world.Config.BankShared})");
            var container = new Container(id, world.Economy.BankSlots);
            var saved = player.Character.Vaults.GetValueOrDefault(key) ?? [];
            var usable = SpellUsable(player.Progression);
            for (var slot = 0; slot < saved.Count; slot++)
            {
                if (saved[slot] is not { } entry) continue;
                if (slot < container.Size && world.Items.Find(entry.Name) is { CanCreate: true } type) container.Put(slot, MakeItem(type, entry, usable));
                else if (slot < container.Size) container.Unloaded[slot] = entry;
                else Log.Warn(Name, $"vault {key} of '{player.Character.Name}': slot {slot} beyond {container.Size}, kept unsent");
            }
            vault = new Vault(key, container, bank.Id, tab, world.Economy.BankWeightLimit);
            player.OpenVaults[id] = vault;
        }
        vault.Views.Add(view);
        foreach (var item in vault.Container.Items) SendItem(item);
        SendEvent(new AttachItemContainerEvent
        {
            bst = bank.Id, bsu = vault.Container.Id, bsv = tab, bsw = vault.Container.ObjectIds(), bsy = vault.Container.Size,
            Extra = new() { [6] = false }, // [6] c15.r: false
        });
        Log.Info(Name, $"'{player.Character.Name}' opened the vault {key} in view {view} ({vault.Container.Count} item(s))");
        return vault;
    }

    /// <summary>
    /// Bank:Shared (PVE-DESIGN step 12): moves the items of a character's other vaults of <paramref name="tab"/> into the vault
    /// <paramref name="into"/> before it is opened, so a change of the setting loses nothing. Into the shared vault come the
    /// city vaults (in key order); into a city's vault (Bank:Shared false again; the caller merges only at a PLAYERCITY_*
    /// cluster's bank) comes the shared one. Under Bank:Shared every bankbuilding opens the shared vault: the city banks,
    /// the island banks and the outlands' (T1_BANK_OUTLAND) too. Each item takes the lowest
    /// free slot below <paramref name="slots"/>; what does not fit stays where it was (for a later opening), an emptied vault
    /// is dropped. The weight limit is not checked (it only refuses moves in). Returns the number of items moved.
    /// </summary>
    public static int MergeVaults(Character c, string into, Guid tab, int slots)
    {
        var suffix = $"|{tab}";
        var shared = Character.VaultKey(Character.SharedVault, tab);
        var sources = c.Vaults.Keys.Where(k => k != into && k.EndsWith(suffix, StringComparison.Ordinal) && (into == shared || k == shared))
            .Order(StringComparer.Ordinal).ToList();
        if (sources.Count == 0) return 0;
        var target = c.Vaults.GetValueOrDefault(into) ?? [];
        var moved = 0;
        var free = 0;
        foreach (var source in sources)
        {
            var items = c.Vaults[source];
            for (var slot = 0; slot < items.Count; slot++)
            {
                if (items[slot] is not { } item) continue;
                while (free < slots && free < target.Count && target[free] is not null) free++;
                if (free >= slots) break;
                while (target.Count <= free) target.Add(null);
                target[free] = item;
                items[slot] = null;
                moved++;
            }
            if (items.All(i => i is null)) c.Vaults.Remove(source);
        }
        if (moved > 0) c.Vaults[into] = target;
        return moved;
    }

    /// <summary>
    /// ContainerClose (op 99, rc: the same three keys; no response class, so the bare RC-0 answer): the view is closed; when no
    /// view shows the tab any more the vault is saved and its objects dropped, with DetachItemContainer (100) {0 its container
    /// Guid} (optional officially, Q-B2).
    /// </summary>
    [Handles(OperationCodes.ContainerClose, Status = SessionStatus.InWorld)]
    private AlbionResponse? ContainerClose(ContainerCloseRequest req)
    {
        if (Player is not { } player) return null;
        if (player.OpenVaults.Values.FirstOrDefault(v => v.Building == req.g6 && v.Tab == req.g8) is { } vault
            && vault.Views.Remove(req.g7) && vault.Views.Count == 0)
            DetachVaults(player, v => ReferenceEquals(v, vault));
        return new GenericResponse();
    }

    /// <summary>
    /// Saves and drops the open vaults of the player that <paramref name="which"/> picks, each with DetachItemContainer (100)
    /// {0 its container Guid}: the last view closed, the bank unregistered, or another object registered to.
    /// </summary>
    private void DetachVaults(Player player, Func<Vault, bool> which)
    {
        var closing = player.OpenVaults.Values.Where(which).ToList();
        if (closing.Count == 0) return;
        player.SaveItems();
        foreach (var vault in closing)
        {
            player.OpenVaults.Remove(vault.Container.Id);
            SendEvent(new DetachItemContainerEvent { b20 = vault.Container.Id });
            if (vault.GuildTab is { } tab) world.GuildVaults.Closed(tab);
            Log.Info(Name, $"'{player.Character.Name}' closed the vault {vault.Key}");
        }
    }

    /// <summary>Saves and drops every open vault of the player (it leaves the world).</summary>
    private static void CloseVaults(Player player)
    {
        if (player.OpenVaults.Count == 0) return;
        player.SaveItems();
        var tabs = player.OpenVaults.Values.Select(v => v.GuildTab).OfType<GuildVaultTab>().ToList();
        player.OpenVaults.Clear();
        foreach (var tab in tabs) player.World.GuildVaults.Closed(tab);
    }
}
