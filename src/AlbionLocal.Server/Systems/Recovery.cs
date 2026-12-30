using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The recovery vaults (analysis/work/stageR/assets/SPEC.md "Recovery"): a vault that can no longer be reached (a hideout's own bank when the
/// hideout is gone) is moved into recovery vault tabs of its owner, held by a city bank (<see cref="Character.Recoveries"/>). The bank shows
/// them as the recovery vault (RecoveryVaultPlayerInfo 414, client clg/clh on the bank's cot.ab2 0x180B9CE50), the Asset Overview as tabs of
/// that city's location with bbr 13 and the recovery info (adl keys 12-14). Items leave only by InventoryRecoverItem / InventoryRecoverAllItems
/// (31/32), after the wait and for the fee of the client data (<see cref="ItemFee"/>). Under <see cref="World.Sync"/>.
/// </summary>
public static class Recovery
{
    /// <summary>a5t.RecoveryType: Hideout, HideoutAvalonRoads (bcv.abo: 4 + (the hideout's zone is a road)).</summary>
    public const byte TypeHideout = 4, TypeHideoutAvalonRoads = 5;

    /// <summary>bbr of a player recovery vault tab (cfi.l 0x1808A94D0: 13; 14 the guild's).</summary>
    public const int PlayerRecoveryTab = 13;

    /// <summary>hideouts.bin &lt;itemrecovery feefactor="450"&gt; and &lt;avalonroads feefactor="450"&gt; (bgf.abo(4/5) +0x10).</summary>
    public const double FeeFactor = 450;

    /// <summary>hideouts.bin notclaimabletime="604800" (both kinds; bgf.abo +0x18): the official wait before the items can be taken.</summary>
    public static readonly TimeSpan DataWait = TimeSpan.FromSeconds(604_800);

    /// <summary>InventoryRecoverAllItems' answer (g7q): 0x504 the price changed, 0x505 no room, 0x506 not enough silver, 1 an internal error
    /// (below 0x507); used for InventoryRecoverItem too [assume].</summary>
    public const short PriceChanged = 0x504, NoSpace = 0x505, NoSilver = 0x506, Refused = 1;

    /// <summary>AssetOverviewRecoverPlayerVault: ASSET_OVERVIEW_RECOVERY_INITIATION_PENDING_TABS (gp4 0x5259).</summary>
    public const short PendingTabs = 21081;

    /// <summary>The wait before a recovery tab's items can be taken: AssetOverview:RecoveryWaitHours, −1 = the data's.</summary>
    public static TimeSpan Wait(World world) => world.Config.AssetRecoveryWaitHours < 0 ? DataWait : TimeSpan.FromHours(world.Config.AssetRecoveryWaitHours);

    /// <summary>The created time sent to the client (414 key 8, adl key 12): the client allows taking at created + the data's wait (a6f.jr), so
    /// a configured wait moves it by the difference.</summary>
    public static long SentCreated(World world, RecoveryTab t) => t.Created - (DataWait - Wait(world)).Ticks;

    /// <summary>Whether the wait of <paramref name="t"/> is over.</summary>
    public static bool Claimable(World world, RecoveryTab t) => world.GameNow >= t.Created + Wait(world).Ticks;

    /// <summary>
    /// The fee of one stack, a7m raw (a6f.v 0x180934270): 0 for a weightless item; else the a7m product weight × fasttravelfactor × feefactor
    /// (a7m.p: a × b / 10000, truncated), rounded up to whole silver (a7m.o 0x180944120), × the count. The client then gives the global
    /// discount (bgf.abp; <see cref="Pricing.Accepts"/>). Free with AssetOverview:RecoveryCharge false.
    /// </summary>
    public static long ItemFee(World world, ItemTemplate type, int count)
    {
        if (!world.Config.AssetRecoveryCharge || FeeFactor < 1) return 0;
        var weight = A7m(type.Weight);
        if (weight == 0) return 0;
        var x = weight * A7m(type.FastTravelFactor) / Pricing.A7m * A7m(FeeFactor) / Pricing.A7m;
        var silver = x / Pricing.A7m + (x % Pricing.A7m > 0 ? 1 : 0);
        return checked(silver * Math.Max(count, 1) * Pricing.A7m);
    }

    /// <summary>a7m.e(double) 0x180943590: × 10000, rounded half to even (a float data value as the client reads it).</summary>
    private static long A7m(double v) => (long)Math.Round((double)(float)v * Pricing.A7m, MidpointRounding.ToEven);

    /// <summary>The recovery tab <paramref name="tab"/> of <paramref name="c"/>, or null.</summary>
    public static RecoveryTab? Find(Character c, Guid tab) => c.Recoveries.FirstOrDefault(r => r.Tab == tab);

    /// <summary>The key of a recovery tab in <see cref="Character.Vaults"/>.</summary>
    public static string Key(Guid tab) => Character.VaultKey(Character.RecoveryVault, tab);

    /// <summary>The recovery tabs of <paramref name="c"/> a bank of vault location <paramref name="location"/> holds (every bank under
    /// Bank:Shared), oldest first; tabs with nothing left are left out.</summary>
    public static List<RecoveryTab> At(World world, Character c, string location) =>
        [.. c.Recoveries.Where(r => (world.Config.BankShared || r.Location == location) && Holds(c, r)).OrderBy(r => r.Created)];

    private static bool Holds(Character c, RecoveryTab r) => c.Vaults.TryGetValue(Key(r.Tab), out var items) && items.Any(i => i is not null);

    /// <summary>RecoveryVaultPlayerInfo (414, ayd): 0 the bank, 1 its vault location, 2-5 the tabs' Guids, names, icons, colours (clb.s 0x180B41AC0
    /// requires them of one length), 6 origins, 7 RecoveryTypes, 8 created times.</summary>
    public static RecoveryVaultPlayerInfoEvent Info(World world, long bank, string location, IReadOnlyList<RecoveryTab> tabs) => new()
    {
        ddn = bank, bth = location, bti = [.. tabs.Select(t => t.Tab)], btj = [.. tabs.Select(t => t.Name)],
        btk = [.. tabs.Select(_ => world.Economy.BankTabIcon)], btl = [.. tabs.Select(_ => world.Economy.BankTabColor)],
        ds5 = [.. tabs.Select(t => t.Origin)], ds6 = [.. tabs.Select(t => t.Type)], ds7 = [.. tabs.Select(t => SentCreated(world, t))],
    };

    /// <summary>
    /// Moves every vault tab of <paramref name="c"/> at <paramref name="location"/> that holds anything into a recovery tab each (a new Guid,
    /// the tab name of the bank's default tab) held by <paramref name="target"/>. An online player's open tabs there are saved and closed
    /// first. Returns the number of tabs made.
    /// </summary>
    public static int Evacuate(World world, Character c, Player? online, string location, string target, byte type, string origin)
    {
        var prefix = location + "|";
        if (online is not null)
        {
            var open = online.OpenVaults.Values.Where(v => v.Key.StartsWith(prefix, StringComparison.Ordinal)).ToList();
            if (open.Count > 0)
            {
                online.SaveItems();
                foreach (var v in open)
                {
                    online.OpenVaults.Remove(v.Container.Id);
                    online.Session.Send(new DetachItemContainerEvent { b20 = v.Container.Id });
                }
            }
        }
        var made = 0;
        foreach (var key in c.Vaults.Keys.Where(k => k.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList())
        {
            var items = c.Vaults[key];
            c.Vaults.Remove(key);
            if (items.All(i => i is null)) continue;
            var tab = Guid.NewGuid();
            c.Vaults[Key(tab)] = items;
            c.Recoveries.Add(new RecoveryTab(tab, target, type, origin, world.Economy.BankTabName, world.GameNow));
            made++;
        }
        if (made > 0) Log.Info("world", $"'{c.Name}': {made} vault tab(s) of {location} moved into recovery at {target} (type {type})");
        return made;
    }

    /// <summary>
    /// Where the items of hideout <paramref name="h"/> go for <paramref name="c"/>: the city nearest to its zone (Hideouts.NearestCityVault), for a
    /// zone of the roads (RecoveryType 5; hideouts.bin avalonroads names the five royal city banks) and when no city is reached the city of the
    /// character's last visit, else Thetford's [assume: the official choice among the cities is not known].
    /// </summary>
    public static (string Target, byte Type) Destination(World world, Character c, string zone) => CityFor(world, c.LastCity, zone);

    /// <summary><see cref="Destination"/> with the last city itself (null for a guild's vault: Thetford's when no city is reached).</summary>
    public static (string Target, byte Type) CityFor(World world, string? lastCity, string zone)
    {
        var road = world.Roads.IsRoad(zone);
        var near = road ? zone : world.Hideouts.NearestCityVault(zone);
        if (near != zone) return (near, road ? TypeHideoutAvalonRoads : TypeHideout);
        var city = string.IsNullOrEmpty(lastCity) ? AssetOverview.FallbackCluster : lastCity;
        return (world.Hideouts.NearestCityVault(city), road ? TypeHideoutAvalonRoads : TypeHideout);
    }

    /// <summary>
    /// Hideouts.Remove: every character's own vault of <paramref name="h"/> goes into recovery (online players in memory, the others loaded,
    /// changed and saved at once). A save of a character queued just before is caught later by <see cref="Sweep"/>.
    /// </summary>
    public static void HideoutRemoved(World world, Hideout h)
    {
        var prefix = h.Instance + "|";
        foreach (var stored in world.Characters.List())
        {
            var online = world.Parties.Online(stored.Id);
            var c = online?.Character ?? stored;
            if (!c.Vaults.Keys.Any(k => k.StartsWith(prefix, StringComparison.Ordinal))) continue;
            var (target, type) = Destination(world, c, h.Cluster);
            if (Evacuate(world, c, online, h.Instance, target, type, h.Cluster) == 0) continue;
            if (online is not null) world.Saves.MarkChanged(c);
            else world.Characters.Save(c);
        }
    }

    /// <summary>
    /// A character's hideout vaults whose hideout is gone (a database of before the recovery vaults, or a save that raced the removal) go into
    /// recovery now: at the bank and the Asset Overview. The zone is not known any more: the last city decides and is the origin [assume].
    /// </summary>
    public static void Sweep(World world, Player p)
    {
        var c = p.Character;
        var gone = c.Vaults.Keys.Select(k => k[..Math.Max(0, k.LastIndexOf('|'))])
            .Where(l => HideoutData.IsInstance(l) && world.Hideouts.Find(l) is null).Distinct(StringComparer.Ordinal).ToList();
        var made = 0;
        foreach (var location in gone)
        {
            var city = string.IsNullOrEmpty(c.LastCity) ? AssetOverview.FallbackCluster : c.LastCity;
            var (target, type) = Destination(world, c, city);
            made += Evacuate(world, c, p, location, target, type, city);
        }
        if (made > 0) world.Saves.MarkChanged(c);
    }
}
