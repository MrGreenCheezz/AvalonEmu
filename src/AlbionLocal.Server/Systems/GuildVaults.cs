using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The guild vaults (analysis/work/guild-vault/SPEC.md): the bank building of a guild island and of a hideout shows, beside the player's own
/// vault, the owner guild's tabs (GuildVaultInfo 412). A tab is bought from the guild account (gamedata GuildIslandVault TabCost), has 500 slots
/// that everybody who opens it shares, its own access rights (AccessStatus 209, changed with 198) and its chest log (157). A move is an ordinary
/// inventory move into or out of the tab's container: <see cref="Player.SaveItems"/> after it calls <see cref="Moved"/>, which compares the
/// container with what was known before and tells the other viewers, writes the log and saves both sides together. The tabs of a hideout that is
/// gone become the guild's recovery tabs at a city bank (415). Guilds:Vault false: no tab is shown (the saved ones stay). Under <see cref="World.Sync"/>.
/// </summary>
public sealed class GuildVaults
{
    /// <summary>ContainerManageSubContainer's (100) refusals: too far, no right, not a guild vault, all tabs bought, another price, too little silver, anything else.</summary>
    public const short OutOfRange = 4000, AccessDenied = 4003, NotInGuildVault = 4004, MaxContainers = 4005, PriceChanged = 4008, NotEnoughSilver = 4010, Refused = 1;

    /// <summary>AccessRightsChangeSettings' (198) refusal; the chest log's (157) and the log flag's answers (442: logging is on).</summary>
    public const short RightsDenied = 7921, ChestNotFound = 6280, NoLogPermission = 6281, LoggingOn = 17681;

    /// <summary>The longest tab name, and the most entries of an access list [assume: the client's limits are not traced].</summary>
    public const int NameLength = 32, MaxAccess = 200;

    /// <summary>The roles an entry of a custom access list may have (accessrights.xml AccessRightsContainers; the owner is the guild itself).</summary>
    private static readonly string[] Roles = ["coowner", "user", "supplier", "blacklist"];

    private readonly World world;
    private readonly IGuildVaultStore? store;
    private readonly Dictionary<Guid, GuildVaultTab> _tabs = [];

    public GuildVaults(World world, IGuildVaultStore? store)
    {
        this.world = world;
        this.store = store;
        if (store is null) return;
        foreach (var tab in store.LoadVaultTabs())
            if (tab.Empty && (tab.Deleted || tab.Recovery is not null)) store.DeleteVaultTab(tab.Id);
            else
            {
                tab.Deleted = false; // items in a deleted tab: the server stopped before the taker's save, they are back
                _tabs[tab.Id] = tab;
            }
        var purged = store.PurgeVaultLogs(new DateTime(world.GameNow, DateTimeKind.Utc).AddDays(-Guilds.LogKeepDays).Ticks);
        if (_tabs.Count > 0 || purged > 0) Log.Info("guild", $"{_tabs.Count} guild vault tab(s) loaded, {purged} chest log row(s) older than {Guilds.LogKeepDays} days dropped");
    }

    public bool Enabled => world.Config.GuildVault && world.Guilds.Enabled;

    /// <summary>The tab <paramref name="id"/>; null = no guild vault tab (or they are off).</summary>
    public GuildVaultTab? Find(Guid id) => Enabled ? _tabs.GetValueOrDefault(id) : null;

    /// <summary>The guild whose vault the banks of <paramref name="map"/> show, and its location; null = none (only a guild island and a hideout have one).</summary>
    public (Guild Guild, string Location)? Place(Map map)
    {
        if (!Enabled) return null;
        var owner = world.Islands.Find(map.Cluster) is { Guild: true } island ? island.Owner : world.Hideouts.Find(map.Cluster)?.Guild;
        return owner is { } id && world.Guilds.ById(id) is { } g ? (g, map.Cluster) : null;
    }

    /// <summary>The bought tabs of <paramref name="guild"/> at <paramref name="location"/> in their order.</summary>
    public List<GuildVaultTab> Tabs(Guid guild, string location) =>
        [.. _tabs.Values.Where(t => t.Guild == guild && t.Recovery is null && t.Location == location).OrderBy(t => t.Position)];

    /// <summary>The recovery tabs of <paramref name="guild"/> that hold anything and that a bank of <paramref name="location"/> keeps (every bank under Bank:Shared).</summary>
    public List<GuildVaultTab> Recoveries(Guid guild, string location) =>
        [.. _tabs.Values.Where(t => t.Guild == guild && !t.Empty && t.Recovery is { } r && (world.Config.BankShared || r.Location == location)).OrderBy(t => t.Recovery!.Created)];

    /// <summary>Whether the bank <paramref name="location"/> on the player's map gives access to <paramref name="tab"/>.</summary>
    public bool Offers(Player p, GuildVaultTab tab, string location) =>
        tab.Recovery is null ? p.Map is { } map && Place(map) is { } place && place.Guild.Id == tab.Guild && place.Location == tab.Location
            : Recoveries(tab.Guild, location).Contains(tab);

    // ---- rights (SPEC §2)

    private GuildMember? Member(Player p, GuildVaultTab tab) => world.Guilds.ById(tab.Guild)?.Find(p.Character.Id);

    /// <summary>A member of the owner guild with MANAGE_BANKS: the owner of all its tabs.</summary>
    private bool Manages(Player p, GuildVaultTab tab) =>
        world.Guilds.ById(tab.Guild) is { } g && g.Find(p.Character.Id) is { } me && g.Has(me, GuildRoles.ManageBanks);

    /// <summary>
    /// The client's own check (a6r.g, SPEC §2): the owner may everything; a blacklisted one nothing; else the best of the roles the player has
    /// through everyone, itself, the owner guild, its guild, its tags and its alliance. A recovery tab is the owner's only.
    /// </summary>
    public bool May(Player p, GuildVaultTab tab, VaultRight right)
    {
        if (Manages(p, tab)) return true;
        if (tab.Recovery is not null) return false;
        var roles = RolesOf(p, tab).ToHashSet(StringComparer.Ordinal);
        if (roles.Contains("blacklist")) return false;
        return roles.Contains("coowner") || right switch
        {
            VaultRight.Inspect or VaultRight.Put => roles.Contains("user") || roles.Contains("supplier"),
            VaultRight.Remove => roles.Contains("user"),
            _ => false,
        };
    }

    private IEnumerable<string> RolesOf(Player p, GuildVaultTab tab)
    {
        var id = p.Character.Id;
        var member = Member(p, tab) is not null;
        switch (tab.Preset)
        {
            case 1: return member ? ["user"] : [];
            case 2: return ["user"];
            case 3: break;
            default: return [];
        }
        var groups = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "@_Everyone", $"@P_{id}" };
        if (member) groups.Add("@_Guild");
        if (world.Guilds.Of(id) is { } mine && mine.Find(id) is { } me)
        {
            groups.Add($"@G_{mine.Id}");
            foreach (var t in mine.Held(me)) groups.Add($"@T_{mine.Id}_{t.Id}");
            if (world.Alliances.OfGuild(mine.Id) is { } alliance) groups.Add($"@A_{alliance.Id}");
        }
        return tab.Access.Where(a => groups.Contains(a.Group)).Select(a => a.Role);
    }

    /// <summary>
    /// Whether an ordinary move of <paramref name="p"/> may take from (<see cref="VaultRight.Remove"/>) or put into (<see cref="VaultRight.Put"/>)
    /// <paramref name="c"/>: always unless it is a guild vault tab.
    /// </summary>
    public bool Allows(Player p, Container c, VaultRight right) =>
        !p.OpenVaults.TryGetValue(c.Id, out var v) || v.GuildTab is not { } tab || Enabled && May(p, tab, right);

    // ---- what the client is told (SPEC §1)

    /// <summary>
    /// The guild part of a bank's window, after RegisterToObject and after every change: at a guild island or hideout GuildVaultInfo (412) and per
    /// tab its AccessStatus (209, key 3 the tab); at any other bank RecoveryVaultGuildInfo (415) when the player manages its guild's vaults and
    /// recovery tabs wait there.
    /// </summary>
    public void Tell(Player p, long bank, string location)
    {
        if (p.Map is not { } map || !Enabled) return;
        if (Place(map) is { } place)
        {
            var tabs = Tabs(place.Guild.Id, place.Location);
            p.Session.Send(new GuildVaultInfoEvent
            {
                ddn = bank, bth = place.Location, bti = [.. tabs.Select(t => t.Id)], btj = [.. tabs.Select(t => t.Name)], btk = [.. tabs.Select(t => t.Icon)],
                btl = [.. tabs.Select(t => t.Colour)],
            });
            foreach (var tab in tabs) p.Session.Send(Status(bank, tab, place.Guild.Name));
        }
        else if (world.Guilds.Of(p.Character.Id) is { } g && Recoveries(g.Id, location) is { Count: > 0 } lost && Manages(p, lost[0]))
            p.Session.Send(new RecoveryVaultGuildInfoEvent
            {
                ddn = bank, bth = location, bti = [.. lost.Select(t => t.Id)], btj = [.. lost.Select(t => t.Name)], btk = [.. lost.Select(t => t.Icon)],
                btl = [.. lost.Select(t => t.Colour)], ds2 = [.. lost.Select(t => t.Recovery!.Origin)], ds3 = [.. lost.Select(t => t.Recovery!.Type)],
                ds4 = [.. lost.Select(t => Recovery.SentCreated(world, t.Recovery!))],
            });
    }

    /// <summary>AccessStatus (209) of a tab: 0 the bank, 1 the preset, 3 the tab, 4 the groups, 5 their roles, 6 their names.</summary>
    private static AccessStatusEvent Status(long bank, GuildVaultTab tab, string guildName)
    {
        List<VaultAccess> rows = tab.Preset == 3 ? [.. tab.Access.Where(a => a.Group != "@_Owner")]
            : [new("@_Guild", tab.Preset >= 1 ? "user" : "noaccess", guildName), new("@_Everyone", tab.Preset == 2 ? "user" : "noaccess", "")];
        rows.Insert(0, new VaultAccess("@_Owner", "owner", ""));
        return new AccessStatusEvent
        {
            ddn = bank, bq5 = tab.Preset, bq7 = tab.Id, bq8 = [.. rows.Select(r => r.Group)], bq9 = [.. rows.Select(r => r.Role)], bra = [.. rows.Select(r => r.Name)],
        };
    }

    /// <summary>Everybody at a bank of the tab's place gets its tabs and their rights again; who may no longer look into an open tab has it closed.</summary>
    private void Announce(Map map)
    {
        RightsChanged();
        foreach (var p in map.Players.Values)
            if (p.RegisteredTo is { } id && map.Objects.GetValueOrDefault(id) is Building { Template.Kind: "bankbuilding" }) Tell(p, id, map.Cluster);
    }

    /// <summary>A guild's tags or members changed: an open tab closes for whoever lost the right to look into it.</summary>
    public void RightsChanged()
    {
        foreach (var tab in _tabs.Values.Where(t => t.Container is not null).ToList())
            foreach (var p in Viewers(tab))
                if (!Enabled || !May(p, tab, VaultRight.Inspect)) p.Session.CloseGuildTab(tab);
    }

    /// <summary>The players that have <paramref name="tab"/> open.</summary>
    private List<Player> Viewers(GuildVaultTab tab) =>
        [.. world.Maps.Maps.SelectMany(m => m.Players.Values).Where(p => p.OpenVaults.Values.Any(v => v.GuildTab == tab))];

    // ---- the tabs (SPEC §1)

    /// <summary>
    /// ContainerManageSubContainer (100 {0 bank, 1 location, 2 action, 3 tab, 4 price, 5 name, 6 icon, 7 int, 8 colour}) by a member with
    /// MANAGE_BANKS: 1 buys a tab (the client makes its Guid) for the next TabCost out of the guild account, 2 deletes an empty one, 3 changes its
    /// name, icon and colour. The client applies 2 and 3 at once, so a refusal sends the tabs as they are. Returns the ReturnCode, 0 = done.
    /// </summary>
    public short Manage(Player p, int action, Guid id, long price, string? name, string? icon, int colour, out string? why)
    {
        why = null;
        if (p.Map is not { } map || Place(map) is not { } place) return Why(NotInGuildVault, "no guild vault here", out why);
        var g = place.Guild;
        if (g.Find(p.Character.Id) is not { } me || !g.Has(me, GuildRoles.ManageBanks)) return Why(AccessDenied, "no MANAGE_BANKS right", out why);
        var tabs = Tabs(g.Id, place.Location);
        var label = (name ?? "").Trim();
        var valid = label.Length is > 0 and <= NameLength && !label.Any(char.IsControl);
        var sign = icon ?? "";
        if (sign.Length > Guilds.TagIconLength) sign = "";
        if (action == 1)
        {
            var costs = world.Economy.GuildVaultTabCosts;
            if (tabs.Count >= costs.Count) return Why(MaxContainers, $"{tabs.Count} tabs already", out why);
            if (!valid) return Why(Refused, "invalid name", out why);
            if (id == Guid.Empty || id == Network.WorldSession.DefaultTab || _tabs.ContainsKey(id)) return Why(Refused, $"the tab id {id} is taken", out why);
            var cost = costs[tabs.Count] * Pricing.A7m;
            if (!Pricing.Accepts(price, cost, world.Config.GoldPriceIndex)) return Why(PriceChanged, $"the client's price {price / Pricing.A7m} is not {cost / Pricing.A7m}", out why);
            var tab = new GuildVaultTab
            {
                Id = id, Guild = g.Id, Location = place.Location, Position = tabs.Count == 0 ? 0 : tabs[^1].Position + 1, Name = label, Icon = sign, Colour = colour, Logging = true,
            };
            if (g.SilverA7m < price) return Why(NotEnoughSilver, "not enough silver in the guild account", out why);
            store?.SaveVaultTab(tab); // before the silver goes: a failed save buys nothing
            if (price > 0 && !world.Guilds.SpendAccount(g, price, $"guild vault tab '{label}'"))
            {
                store?.DeleteVaultTab(id);
                return Why(Refused, "the guild account could not be saved", out why);
            }
            _tabs[id] = tab;
            if (price > 0) world.Guilds.AddLog(g, GuildLogType.Silver, GuildLogReason.VaultPurchase, me.Name, PlaceName(map), -price);
        }
        else
        {
            if (tabs.Find(t => t.Id == id) is not { } tab) return Why(Refused, $"no tab {id} here", out why);
            if (action == 3)
            {
                if (!valid && label != tab.Name) return Why(Refused, "invalid name", out why);
                (tab.Name, tab.Icon, tab.Colour) = (label, sign, colour);
                store?.SaveVaultTab(tab);
            }
            else if (action == 2)
            {
                if (!tab.Empty) return Why(Refused, $"the tab '{tab.Name}' is not empty", out why); // [choice] nothing in it may be lost
                foreach (var viewer in Viewers(tab)) viewer.Session.CloseGuildTab(tab);
                _tabs.Remove(id);
                tab.Deleted = true; // the row goes at the next start: the save of who emptied it may still be under way
                store?.SaveVaultTab(tab);
            }
            else return Why(Refused, $"unknown action {action}", out why);
        }
        Log.Info("guild", $"'{me.Name}' {(action switch { 1 => "buys", 2 => "deletes", _ => "changes" })} the vault tab '{label}' of guild '{g.Name}' in {place.Location}");
        Announce(map);
        return 0;
    }

    private static short Why(short code, string text, out string? why)
    {
        why = text;
        return code;
    }

    /// <summary>The place in the account log's "Purchase of guild vault in {0}": the island's city or the hideout's zone.</summary>
    private string PlaceName(Map map) =>
        world.Hideouts.ZoneName(world.Hideouts.Find(map.Cluster)?.Cluster ?? world.Islands.Find(map.Cluster)?.City ?? map.Cluster);

    /// <summary>
    /// AccessRightsChangeSettings (198 {2 tab, 3 preset, 4 groups, 5 roles}) on a tab of the player's place, by its owners and the coowners (who
    /// cannot touch the coowners); the preset 3 takes the list. Every change is an access-right log row; going private stops the chest log, as
    /// the client's window says. Returns the ReturnCode, 0 = done.
    /// </summary>
    public short SetAccess(Player p, Guid id, int preset, string[]? groups, string[]? roles)
    {
        if (p.Map is not { } map || Place(map) is not { } place || Tabs(place.Guild.Id, place.Location).Find(t => t.Id == id) is not { } tab || preset is < 0 or > 3) return RightsDenied;
        if (!May(p, tab, VaultRight.Change)) return RightsDenied;
        var owner = Manages(p, tab);
        var access = preset == 3 ? new List<VaultAccess>() : tab.Access;
        if (preset == 3)
        {
            for (var i = 0; i < Math.Min(groups?.Length ?? 0, roles?.Length ?? 0) && access.Count < MaxAccess; i++)
                if (Array.IndexOf(Roles, roles![i]) >= 0 && (owner || roles[i] != "coowner") && access.All(a => a.Group != groups![i])
                    && (tab.Access.Find(a => a.Group == groups![i])?.Name ?? NameOf(groups![i], place.Guild)) is { } name)
                    access.Add(new VaultAccess(groups![i], roles[i], name));
            if (!owner) access = [.. tab.Access.Where(a => a.Role == "coowner"), .. access.Where(a => !tab.Access.Any(o => o.Group == a.Group && o.Role == "coowner"))];
        }
        var at = world.GameNow;
        var rows = new List<AccessLogEntry>();
        void Row(string group, string name, string from, string to) => rows.Add(new AccessLogEntry(p.Character.Name, group, name, from, to, tab.Preset, preset, at));
        if (preset == 3)
            foreach (var group in tab.Access.Concat(access).Select(a => a.Group).Distinct().ToList())
            {
                var (before, after) = (tab.Access.Find(a => a.Group == group), access.Find(a => a.Group == group));
                if (before?.Role != after?.Role) Row(group, (after ?? before)!.Name, before?.Role ?? "", after?.Role ?? "");
            }
        else if (preset != tab.Preset) Row("", "", "", "");
        if (preset == 1 && tab.Preset != 1) tab.Logging = false;
        (tab.Preset, tab.Access) = (preset, access);
        store?.SaveVaultTab(tab);
        if (rows.Count > 0) store?.AddAccessLogs(tab.Id, rows);
        Log.Info("guild", $"'{p.Character.Name}' sets the access of the vault tab '{tab.Name}' of guild '{place.Guild.Name}': preset {preset}, {access.Count} entr(ies)");
        Announce(map);
        return 0;
    }

    /// <summary>The text the client shows for a group key (a tag's is "guild|tag|icon|colour", a6s.a 0x180935fc0); null = no such group.</summary>
    private string? NameOf(string group, Guild owner)
    {
        if (group is "@_Everyone") return "";
        if (group is "@_Guild") return owner.Name;
        if (group.Length < 4 || group[0] != '@' || group[2] != '_') return null;
        var key = group[3..];
        if (group[1] == 'T')
            return key.LastIndexOf('_') is > 0 and var cut && Guid.TryParse(key[..cut], out var guild) && Guid.TryParse(key[(cut + 1)..], out var tagId)
                && world.Guilds.ById(guild) is { } g && g.Tag(tagId) is { } tag ? $"{g.Name}|{tag.Name}|{tag.Icon}|{tag.Colour}" : null;
        if (!Guid.TryParse(key, out var id)) return null;
        return group[1] switch
        {
            'P' => world.Parties.Online(id)?.Character.Name ?? world.Saves.Load(id)?.Name,
            'G' => world.Guilds.ById(id)?.Name,
            'A' => world.Alliances.ById(id)?.Name,
            _ => null,
        };
    }

    // ---- moves (SPEC §4, §5)

    /// <summary>The live container of <paramref name="tab"/>, made with <paramref name="make"/> from the saved items when nobody has it open.</summary>
    public Container Open(GuildVaultTab tab, Func<ItemTemplate, InventoryItem, Item> make)
    {
        if (tab.Container is { } open) return open;
        var container = new Container(Network.WorldSession.VaultContainerId(tab.Guild, tab.Id.ToString()), Math.Max(world.Economy.GuildVaultSlots, tab.Items.Count));
        for (var slot = 0; slot < tab.Items.Count; slot++)
            if (tab.Items[slot] is { } entry)
            {
                if (world.Items.Find(entry.Name) is { CanCreate: true } type) container.Put(slot, make(type, entry));
                else container.Unloaded[slot] = entry;
            }
        tab.Shown = Slots(container);
        return tab.Container = container;
    }

    /// <summary>A player closed the tab; its item objects go with the last viewer.</summary>
    public void Closed(GuildVaultTab tab)
    {
        if (Viewers(tab).Count > 0) return;
        tab.Container = null;
        tab.Shown = [];
    }

    private static VaultSlot?[] Slots(Container c) =>
        [.. Enumerable.Range(0, c.Size).Select(s => c[s] is { } i ? new VaultSlot(i.Id, i.Template.Name, i.Quality, i.Count) : null)];

    /// <summary>
    /// After an item change of <paramref name="p"/> that has <paramref name="tab"/> open (<see cref="Player.SaveItems"/>): when the tab changed, its
    /// items are kept with the character (<see cref="Character.GuildVaults"/>, one transaction with its inventory), the other viewers get the new
    /// objects, the changed counts and the container's InventoryState (without a revision, as after a loot take), and the chest log the
    /// difference per item. False = nothing changed.
    /// </summary>
    public bool Moved(Player p, GuildVaultTab tab)
    {
        if (tab.Container is not { } container) return false;
        var (before, now) = (tab.Shown, Slots(container));
        if (before.AsSpan().SequenceEqual(now)) return false;
        tab.Shown = now;
        tab.Items = Inventory.Records(container, id => world.Spells?.Name(id));
        tab.Revision++;
        p.Character.GuildVaults[tab.Id] = new GuildVaultItems(tab.Id, tab.Revision, tab.Items);

        var known = before.OfType<VaultSlot>().ToDictionary(s => s.Id);
        var viewers = Viewers(tab);
        viewers.Remove(p);
        foreach (var viewer in viewers)
        {
            foreach (var item in container.Items)
                if (!known.TryGetValue(item.Id, out var old) || old.Count != item.Count) viewer.Session.SendItem(item);
            viewer.Session.Send(new InventoryStateEvent { ck0 = container.ObjectIds(), ck2 = container.Id });
        }
        if (!tab.Logging || tab.Recovery is not null) return true;
        var delta = new Dictionary<(string Type, int Quality), int>();
        foreach (var s in now.OfType<VaultSlot>()) delta[(s.Type, s.Quality)] = delta.GetValueOrDefault((s.Type, s.Quality)) + s.Count;
        foreach (var s in before.OfType<VaultSlot>()) delta[(s.Type, s.Quality)] = delta.GetValueOrDefault((s.Type, s.Quality)) - s.Count;
        var rows = delta.Where(d => d.Value != 0).Select(d => new ChestLogEntry(p.Character.Name, d.Key.Type, d.Key.Quality, d.Value, world.GameNow)).ToList();
        try { if (rows.Count > 0) store?.AddChestLogs(tab.Id, rows); }
        catch (Exception ex) { Log.Warn("guild", $"chest log of the vault tab '{tab.Name}' not saved: {ex.Message}"); }
        return true;
    }

    /// <summary>
    /// After <see cref="Moved"/> and once the character is marked for saving: it is stored in one transaction with everybody whose own change of
    /// the tab is not written yet, so no crash can leave an item on both sides or on none.
    /// </summary>
    public void Link(Player p, GuildVaultTab tab)
    {
        tab.Changers.RemoveWhere(id => id != p.Character.Id && !world.Saves.Pending(id));
        world.Saves.SaveWith(p.Character, tab.Changers);
        tab.Changers.Add(p.Character.Id);
    }

    // ---- logs (SPEC §4)

    /// <summary>The tab a log request means: by its Guid, else by its container's; null = none of a guild.</summary>
    private GuildVaultTab? Of(Guid container, Guid tab) => Find(tab) ?? (Enabled ? _tabs.Values.FirstOrDefault(t => t.Container?.Id == container) : null);

    /// <summary>GetChestLogs (157): null = not a guild vault tab. VIEW_CHEST_LOGS of the owner guild is needed (<see cref="NoLogPermission"/>).</summary>
    public (short Code, IReadOnlyList<ChestLogEntry> Rows)? ChestLogs(Player p, Guid container, Guid id, int moves, string? player, int days, int offset, int count)
    {
        if (Of(container, id) is not { } tab) return null;
        if (Member(p, tab) is not { } me || !world.Guilds.ById(tab.Guild)!.Has(me, GuildRoles.ViewChestLogs)) return (NoLogPermission, []);
        return (0, store?.ChestLogs(tab.Id, Since(days), moves, (player ?? "").Trim(), Math.Max(offset, 0), Math.Clamp(count, 0, 1000)) ?? []);
    }

    /// <summary>GetAccessRightLogs (158) of a guild vault tab, for whoever may change its rights; null = not a tab, or no right.</summary>
    public IReadOnlyList<AccessLogEntry>? AccessLogs(Player p, Guid id, string? player, int days, int offset, int count) =>
        Find(id) is { } tab && May(p, tab, VaultRight.Change)
            ? store?.AccessLogs(tab.Id, Since(days), (player ?? "").Trim(), Math.Max(offset, 0), Math.Clamp(count, 0, 1000)) : null;

    private long Since(int days) => new DateTime(world.GameNow, DateTimeKind.Utc).AddDays(-Math.Clamp(days <= 0 ? Guilds.LogKeepDays : days, 1, Guilds.LogKeepDays)).Ticks;

    /// <summary>GetSavingChestLogsFlag (442): whether the tab's moves are logged.</summary>
    public bool Logging(Guid container, Guid id) => Of(container, id)?.Logging == true;

    /// <summary>SetSavingChestLogsFlag (441) by whoever may change the tab's rights; false = refused.</summary>
    public bool SetLogging(Player p, Guid container, Guid id, bool on)
    {
        if (Of(container, id) is not { } tab || !May(p, tab, VaultRight.Change)) return false;
        tab.Logging = on;
        store?.SaveVaultTab(tab);
        Log.Info("guild", $"'{p.Character.Name}' switches the chest log of the vault tab '{tab.Name}' {(on ? "on" : "off")}");
        return true;
    }

    // ---- a vault that goes (SPEC §6)

    /// <summary>
    /// Hideouts.Remove: the guild's tabs there become recovery tabs (415) at the city bank <see cref="Recovery.CityFor"/>
    /// names, with the wait and the fee of the personal ones; an empty tab just goes.
    /// </summary>
    public void HideoutRemoved(Hideout h)
    {
        foreach (var tab in _tabs.Values.Where(t => t.Location == h.Instance && t.Recovery is null).ToList())
        {
            foreach (var viewer in Viewers(tab)) viewer.Session.CloseGuildTab(tab);
            if (tab.Empty)
            {
                _tabs.Remove(tab.Id);
                tab.Deleted = true;
            }
            else
            {
                var (target, type) = Recovery.CityFor(world, null, h.Cluster);
                (tab.Location, tab.Recovery) = (target, new RecoveryTab(tab.Id, target, type, h.Cluster, tab.Name, world.GameNow));
                Log.Info("guild", $"the vault tab '{tab.Name}' of {h} waits for its guild at {target}");
            }
            store?.SaveVaultTab(tab);
        }
    }

    /// <summary>
    /// The guild is disbanded: what its tabs hold goes into recovery tabs of <paramref name="to"/>, who also gets the account
    /// (Guilds.PayOutAccount) [choice: the official fate is not known], saved before the guild's rows go. Nobody to give it to (the last member's
    /// character is deleted): lost, with a warning.
    /// </summary>
    public void GuildDeleted(Guild g, GuildMember? to, bool receiverDeleted)
    {
        var tabs = _tabs.Values.Where(t => t.Guild == g.Id).ToList();
        foreach (var tab in tabs)
        {
            foreach (var viewer in Viewers(tab)) viewer.Session.CloseGuildTab(tab);
            _tabs.Remove(tab.Id);
        }
        var full = tabs.Where(t => !t.Empty).ToList();
        if (full.Count == 0) return;
        var c = to is null || receiverDeleted ? null : world.Parties.Online(to.Id)?.Character ?? world.Saves.Load(to.Id);
        if (c is null)
        {
            Log.Warn("guild", $"guild '{g.Name}' deleted with items in {full.Count} vault tab(s): nobody to give them to, lost");
            return;
        }
        foreach (var tab in full)
        {
            var zone = world.Hideouts.Find(tab.Location)?.Cluster ?? world.Islands.Find(tab.Location)?.City ?? tab.Recovery?.Location ?? c.LastCity;
            var (target, type) = tab.Recovery is { } r ? (r.Location, r.Type) : Recovery.CityFor(world, c.LastCity, zone);
            var id = Guid.NewGuid();
            c.Vaults[Recovery.Key(id)] = [.. tab.Items];
            c.Recoveries.Add(new RecoveryTab(id, target, type, tab.Recovery?.Origin ?? zone, tab.Name, world.GameNow));
        }
        world.Saves.SaveNow(c);
        world.Saves.SaveWith(c, full.SelectMany(t => t.Changers).ToHashSet());
        world.Saves.Flush(); // the guild's rows, with the tabs, go right after this
        Log.Info("guild", $"the items of {full.Count} vault tab(s) of the disbanded guild '{g.Name}' wait for '{c.Name}' in recovery");
    }
}
