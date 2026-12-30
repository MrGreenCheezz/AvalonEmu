using System.Numerics;
using AlbionLocal.Photon.Serialization;
using AlbionLocal.Server;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.HideoutTest;

namespace AlbionLocal.SelfTest;

/// <summary>
/// The guild vault, the guild's own access tags and the chest log (analysis/work/guild-vault/SPEC.md), in a hideout of 2305 (<see cref="HideoutTest"/>'s
/// fixture).
/// </summary>
public static class GuildVaultTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("guild vault: access tags (324 made, 327 rights, 328 given beside the role, 330-333, 331 public ones, 325 deleted), kept over a restart", Tags),
        ("guild vault: tabs bought from the account (100, 412), one container for two viewers, rights (198, 209), chest log (157, 441, 442, 158), kept over a restart", Vault),
        ("guild vault: a tab two members changed is saved with both characters in one write; a gone hideout's tab waits at the city (415), a disbanded guild's goes to its master", Going),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static Guid Id(object? v) => v is byte[] b ? new Guid(b) : Guid.Empty;

    private static T Fill<T>(Dictionary<byte, object?> parameters) where T : new()
    {
        var t = new T();
        AlbionSerializer.FillFields(t, parameters);
        return t;
    }

    private static Guid[] Ids(object? v) => [.. ((byte[])v!).Chunk(16).Select(b => new Guid(b))];

    private static Building BankOf(Member m) => m.Player.Map!.Objects.Values.OfType<Building>().First(b => b.Template.Kind == "bankbuilding");

    /// <summary>The member walks to the bank of its map and its client registers to it.</summary>
    private static Building AtBank(Fixture f, Member m)
    {
        var bank = BankOf(m);
        f.Move(m, bank.Position + new Vector2(2, 0));
        f.Call(m, new RegisterToObjectRequest { zg = bank.Id });
        return bank;
    }

    /// <summary>ContainerOpen of a tab into the additional view; the container's Guid, null when refused.</summary>
    private static Guid? Open(Fixture f, Member m, Guid tab) =>
        f.Call(m, new ContainerOpenRequest { hi = BankOf(m).Id, hj = 1, hk = tab }) is { ReturnCode: 0 } ? m.Player.OpenVaults.Values.Single(v => v.Tab == tab).Container.Id : null;

    private static void Move(Fixture f, Member m, Guid from, int slot, Guid to, int target) =>
        f.Call(m, new InventoryMoveItemRequest { ru = slot, rv = from, rx = target, ry = to });

    private static int Count(Member m, string item) => m.Player.Inventory.Bag.Items.Where(i => i.Template.Name == item).Sum(i => i.Count);

    private static int SlotOf(Member m, string item) => m.Player.Inventory.Bag.IndexOf(m.Player.Inventory.Bag.Items.First(i => i.Template.Name == item));

    /// <summary>The wolves' hideout with Anna (its master) and Bert (a recruit) inside at the bank.</summary>
    private static (Member Anna, Member Bert, Hideout Hideout, Guild Guild) Inside(Fixture f)
    {
        var (anna, h, surface) = Built(f, ("T5_WOOD", 5));
        var bert = f.Join("Bert", surface.Position + new Vector2(8, 0), items: [("T5_ORE", 7)]);
        f.Into(anna, bert);
        Through(f, anna, surface.Id);
        Through(f, bert, surface.Id);
        var (a, b) = (f.Rejoin(anna.Id), f.Rejoin(bert.Id));
        AtBank(f, a);
        AtBank(f, b);
        return (a, b, h, f.World.Guilds.Of(a.Id)!);
    }

    private static short? Buy(Fixture f, Member m, Guid tab, long silver, string name) =>
        f.Call(m, new ContainerManageSubContainerRequest { g9 = BankOf(m).Id, hb = 1, hc = tab, hd = silver * Pricing.A7m, he = name, hf = "icon_tag_chest", hh = 7 })?.ReturnCode;

    private static void Tags()
    {
        using var f = new Fixture();
        var (anna, bert) = (f.Join("Anna", Vector2.Zero), f.Join("Bert", new Vector2(3, 0)));
        var g = f.Guild(anna, "Wolves");
        f.Into(anna, bert);
        GuildMember Bert() => g.Find(bert.Id)!;

        f.Call(bert, new CreateGuildAccessTagRequest { iy = "Mine", iz = "x", i0 = 1, i1 = true });
        var from = bert.Peer.Events.Count;
        f.Call(anna, new CreateGuildAccessTagRequest { iy = "Banker", iz = "icon_x", i0 = 5, i1 = true });
        f.Call(anna, new CreateGuildAccessTagRequest { iy = "banker", iz = "x", i0 = 1, i1 = true }); // the name is taken
        var banker = g.AccessTags[^1];
        Check(g.AccessTags.Count == 9 && banker is { Name: "Banker", Colour: 5, Mask: 0 } && Of(bert.Peer, EventCodes.GuildFullAccessTagsUpdated, from).Last() is var table
              && Ids(table[1]).Contains(banker.Id) && ((string[])table[2]!).Contains("Banker"), "324: one tag by the master, none by the recruit, no second name; 349 to the members");

        f.Call(anna, new FlagGuildAccessTagGuildPermissionRequest { lt = banker.Id, lu = GuildRoles.ManageBanks, lv = true, lw = true });
        f.Call(anna, new AssignGuildAccessTagRequest { cj = bert.Player.Character.Name, ck = banker.Id });
        Check(Bert().Role == GuildRole.Recruit && g.Has(Bert(), GuildRoles.ManageBanks) && !g.Has(Bert(), GuildRoles.CreateTags), "327 and 328: the recruit manages the banks beside its role");

        f.Call(bert, new UpdateGuildAccessTagRequest { ahe = banker.Id, ahf = "Thief", ahg = "y", ahh = 1, ahi = true });
        var editors = f.Call(anna, new ModifyGuildAccessTagEditorsRequest { vz = banker.Id, v0 = [banker.Id], v1 = [] });
        f.Call(bert, new FlagGuildAccessTagGuildPermissionRequest { lt = banker.Id, lu = 256, lv = true, lw = true }); // may not pass WITHDRAW_SILVER on
        f.Call(bert, new UpdateGuildAccessTagRequest { ahe = banker.Id, ahf = "Keeper", ahg = "y", ahh = 1, ahi = true });
        Check(editors is { ReturnCode: 0 } && Ids(editors.Parameters[0]).SequenceEqual([banker.Id]) && banker is { Name: "Keeper", Colour: 1, Mask: GuildRoles.ManageBanks },
              $"330: the holder may edit the tag now (333), before it could not, and gives no right it may not pass on (got '{banker.Name}', {banker.Mask})");

        var open = f.Call(anna, new RequestPublicAccessTagsRequest { aam = "wolves" });
        f.Call(anna, new ChangeAccessTagPublicFlagRequest { d5 = banker.Id, d6 = false });
        var hidden = f.Call(anna, new RequestPublicAccessTagsRequest { aam = "wolves" });
        Check(((string[])open!.Parameters[1]!).Contains("Keeper") && !((string[])hidden!.Parameters[1]!).Contains("Keeper"), "331: the public tags of a guild; 332 takes one off the list");

        f.Restart();
        g = f.World.Guilds.Find("Wolves")!;
        Check(g.Tag(banker.Id) is { Name: "Keeper", Public: false, Editors.Count: 1 } && g.Has(Bert(), GuildRoles.ManageBanks), "after a restart: the tag, its right and its holder");

        anna = f.Rejoin(anna.Id);
        f.Call(anna, new DeleteGuildAccessTagRequest { jh = g.MasterTag });
        f.Call(anna, new DeleteGuildAccessTagRequest { jh = banker.Id });
        Check(g.AccessTags.Count == 8 && g.Tag(g.MasterTag) is not null && !g.Has(Bert(), GuildRoles.ManageBanks) && Bert().OwnTags.Count == 0, "325: the tag goes from its holder too; the master's stays");
    }

    private static void Vault()
    {
        using var f = new Fixture();
        var (anna, bert, h, g) = Inside(f);
        var bank = BankOf(anna);
        var info = Of(anna.Peer, EventCodes.GuildVaultInfo).Last();
        Check(info[1] is string place && place == h.Instance && Of(bert.Peer, EventCodes.GuildVaultInfo).Any(), "RegisterToObject at the hideout's bank: GuildVaultInfo 412 with its location");

        g.SilverA7m = 400_000 * Pricing.A7m;
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var from = bert.Peer.Events.Count;
        var codes = new[] { Buy(f, bert, first, 0, "Ore"), Buy(f, anna, first, 0, "Ore"), Buy(f, anna, second, 1, "Wood"), Buy(f, anna, second, 375_000, "Wood"), Buy(f, anna, Guid.NewGuid(), 750_000, "More") };
        info = Of(bert.Peer, EventCodes.GuildVaultInfo, from).Last();
        var logs = f.Call(anna, new GetGuildAccountLogsRequest { mv = g.Id, my = 10, m2 = 7 });
        Check(codes.SequenceEqual([GuildVaults.AccessDenied, (short)0, GuildVaults.PriceChanged, (short)0, GuildVaults.NotEnoughSilver]) && g.SilverA7m == 25_000 * Pricing.A7m
              && Ids(info[2]).SequenceEqual([first, second]) && info[3] is string[] and ["Ore", "Wood"] && Of(bert.Peer, EventCodes.AccessStatus, from).Any(p => Id(p.GetValueOrDefault((byte)3)) == second)
              && logs is { ReturnCode: 0 }, $"100: no right 4003, the first tab free, another price 4008, 375,000 out of the account, too little 4010; 412 and 209 to the others (got {string.Join(", ", codes)})");

        // Anna puts wood into the first tab, Bert sees it and takes a part.
        var (box, same) = (Open(f, anna, first), Open(f, bert, first));
        var (annaBag, bertBag) = (anna.Player.Character.InventoryContainer, bert.Player.Character.InventoryContainer);
        from = bert.Peer.Events.Count;
        Move(f, anna, annaBag, SlotOf(anna, "T5_WOOD"), box!.Value, 3);
        var state = Of(bert.Peer, EventCodes.InventoryState, from).LastOrDefault();
        Check(box == same && anna.Player.FindContainer(box.Value) == bert.Player.FindContainer(box.Value) && Count(anna, "T5_WOOD") == 0
              && Of(bert.Peer, EventCodes.NewSimpleItem, from).Any() && state is not null && Id(state[2]) == box && ((long[])state[0]!)[3] != 0,
              "one container for both: the other viewer gets the new object and the tab's state");
        from = anna.Peer.Events.Count;
        f.Call(bert, new InventorySplitStackIntoRequest { sh = 3, si = box.Value, sj = bertBag, sk = bert.Player.Inventory.Bag.FreeSlot(), sn = 2 });
        Check(Count(bert, "T5_WOOD") == 2 && Of(anna.Peer, EventCodes.InventoryState, from).Any() && Of(anna.Peer, EventCodes.NewSimpleItem, from).Any(), "a part taken: the count and the state go to the other viewer");

        // The log: +5 by Anna, -2 by Bert; the recruit may not read it; the flag.
        var log = f.Call(anna, new GetChestLogsRequest { mh = box.Value, mi = first, mk = 101, mn = 7 });
        var taken = f.Call(anna, new GetChestLogsRequest { mi = first, mk = 101, ml = 2, mn = 7 });
        Check(log!.Parameters[0] is string[] { Length: 2 } who && who[0].StartsWith("Bert") && log.Parameters[3] is int[] and [-2, 5]
              && ((short[])log.Parameters[1]!)[0] == Client.Items.Find("T5_WOOD")!.Index && taken!.Parameters[3] is int[] and [-2]
              && f.Call(bert, new GetChestLogsRequest { mi = first, mk = 101 }) is { ReturnCode: GuildVaults.NoLogPermission }
              && f.Call(anna, new GetSavingChestLogsFlagRequest { ox = first }) is { ReturnCode: GuildVaults.LoggingOn }, "157: both moves, newest first, the withdrawals alone, 6281 without the right; 442: 17681");
        f.Call(anna, new SetSavingChestLogsFlagRequest { af9 = first, aga = false });
        Check(f.Call(anna, new GetSavingChestLogsFlagRequest { ox = first }) is { ReturnCode: 0 }, "441 switches the log off");

        // Rights: a recruit cannot change them; closed puts Bert out; as a supplier it puts in and takes nothing.
        AccessRightsChangeSettingsRequest Rights(int preset, string role = "supplier") =>
            new() { d = bank.Id, f = first, g = preset, h = [$"@P_{bert.Id}", "@X_nobody"], i = [role, "user"] };
        var refused = f.Call(bert, Rights(0));
        from = bert.Peer.Events.Count;
        var closed = f.Call(anna, Rights(0));
        Check(refused is { ReturnCode: GuildVaults.RightsDenied } && closed is { ReturnCode: 0 } && Of(bert.Peer, EventCodes.DetachItemContainer, from).Any(p => Id(p[0]) == box)
              && Open(f, bert, first) is null && anna.Player.OpenVaults.ContainsKey(box.Value), "198: 7921 without the right; a closed tab closes for the member, not for the owner");
        f.Call(anna, Rights(3));
        Open(f, bert, first);
        Move(f, bert, bertBag, SlotOf(bert, "T5_ORE"), box.Value, 0);
        Move(f, bert, box.Value, 3, bertBag, bert.Player.Inventory.Bag.FreeSlot());
        f.Call(bert, new InventoryMoveGivenItemsRequest { ro = box.Value, rq = bertBag, rs = [bert.Player.FindContainer(box.Value)![3]!.Id] });
        f.Call(bert, new InventoryDestroyItemRequest { ri = bert.Player.FindContainer(box.Value)![3]!.Id });
        var status = Of(bert.Peer, EventCodes.AccessStatus).Last(p => Id(p.GetValueOrDefault((byte)3)) == first);
        var rights = f.Call(anna, new GetAccessRightLogsRequest { l3 = bank.Id, l5 = first, l7 = 50, l9 = 7 });
        Check(Count(bert, "T5_ORE") == 0 && Count(bert, "T5_WOOD") == 2 && bert.Player.FindContainer(box.Value)![3] is { Count: 3 }
              && status[1] is 3 && ((string[])status[4]!).SequenceEqual(["@_Owner", $"@P_{bert.Id}"]) && ((string[])status[6]!)[1] == bert.Player.Character.Name
              && Fill<GetAccessRightLogsResponse>(rights!.Parameters) is { ar4: ["supplier", ""], ar6: [3, 0] },
              $"a supplier puts in, takes out nothing by any way; 209 names it; 158 has the mode and the new role (ore {Count(bert, "T5_ORE")}, wood {Count(bert, "T5_WOOD")}, left "
              + $"{bert.Player.FindContainer(box.Value)?[3]?.Count}, 209 {status[1]} [{string.Join(", ", (string[])status[4]!)}] [{string.Join(", ", (string[])status[6]!)}])");

        var full = f.Call(anna, new ContainerManageSubContainerRequest { g9 = bank.Id, hb = 2, hc = first });
        var empty = f.Call(anna, new ContainerManageSubContainerRequest { g9 = bank.Id, hb = 2, hc = second });
        f.Restart();
        var kept = f.World.GuildVaults.Tabs(g.Id, h.Instance);
        Check(full is { ReturnCode: not 0 } && empty is { ReturnCode: 0 } && kept is [{ Name: "Ore", Preset: 3, Logging: false } tab] && tab.Items[0] is { Name: "T5_ORE", Count: 7 } && tab.Items[3] is { Name: "T5_WOOD", Count: 3 }
              && f.Characters.Find(bert.Id)!.Inventory.All(i => i?.Name != "T5_ORE"), "only an empty tab can be deleted; after a restart the tab, its rights and both stacks are there, and not in the bag too");
    }

    private static void Going()
    {
        using var f = new Fixture(new ServerConfig { AssetRecoveryWaitHours = 0 });
        var (anna, bert, h, g) = Inside(f);
        var tab = Guid.NewGuid();
        Buy(f, anna, tab, 0, "Ore");
        var box = Open(f, bert, tab)!.Value;
        Open(f, anna, tab);
        Move(f, bert, bert.Player.Character.InventoryContainer, SlotOf(bert, "T5_ORE"), box, 0);
        Check(f.World.Saves.Pending(bert.Id), "the depositor's save waits its 2 s");
        Move(f, anna, box, 0, anna.Player.Character.InventoryContainer, anna.Player.Inventory.Bag.FreeSlot());
        f.World.Saves.Flush(); // only what is queued now: Anna's take, with Bert's deposit
        Check(f.Characters.Find(anna.Id)!.Inventory.Any(i => i?.Name == "T5_ORE") && f.Characters.Find(bert.Id)!.Inventory.All(i => i?.Name != "T5_ORE")
              && f.Characters.LoadVaultTabs().Single().Empty, "the take is written together with the deposit it rests on: the ore is saved once");

        Move(f, anna, anna.Player.Character.InventoryContainer, SlotOf(anna, "T5_ORE"), box, 0);
        lock (f.World.Sync) f.World.Hideouts.Remove(h, "test");
        var target = f.World.Hideouts.NearestCityVault("2305");
        Check(f.World.GuildVaults.Recoveries(g.Id, target) is [{ Recovery: { Origin: "2305", Type: Recovery.TypeHideout } } lost] && lost.Items.Any(i => i?.Name == "T5_ORE") && !anna.Player.OpenVaults.ContainsKey(box),
              $"the hideout gone: its guild tab waits at {target}");

        _ = Client.Clusters!.Get(target);
        var bankAt = Client.Clusters.Get(target).Buildings.First(b => b.Template.Kind == "bankbuilding");
        var outside = f.Rejoin(anna.Id);
        f.Tele(outside, target, bankAt.Position + new Vector2(2, 0));
        var city = f.Rejoin(anna.Id);
        AtBank(f, city);
        var info = Of(city.Peer, EventCodes.RecoveryVaultGuildInfo).LastOrDefault();
        var opened = f.Call(city, new ContainerOpenRequest { hi = BankOf(city).Id, hj = 1, hk = tab });
        var id = city.Player.OpenVaults.Values.Single(v => v.Tab == tab).Container.Id;
        var fee = Recovery.ItemFee(f.World, Client.Items.Find("T5_ORE")!, 7);
        var back = f.Call(city, new InventoryRecoverAllItemsRequest { r0 = id, r1 = city.Player.Character.InventoryContainer, r2 = fee });
        Check(info is not null && Ids(info[2]).SequenceEqual([tab]) && info[6] is string[] and ["2305"] && opened is { ReturnCode: 0 } && city.Player.FindContainer(id) is null
              && back is { ReturnCode: 0 } && Count(city, "T5_ORE") == 7, $"415 at the city bank, the tab opened (no ordinary moves) and its items recovered for the fee (RC {back?.ReturnCode})");

        // Disbanded with a full tab: the master's own recovery vault, and nothing is left of the guild's.
        lock (f.World.Sync)
        {
            var again = f.World.GuildVaults.Find(tab)!;
            again.Items = [new InventoryItem("T5_WOOD", 5)];
            f.World.Guilds.Disband(g);
        }
        var saved = f.Characters.Find(anna.Id)!;
        Check(saved.Recoveries is [{ Name: "Ore" } mine] && saved.Vaults[Recovery.Key(mine.Tab)][0] is { Name: "T5_WOOD", Count: 5 } && f.Characters.LoadVaultTabs().Count == 0 && f.World.GuildVaults.Find(tab) is null,
              "the guild disbanded: what its vault held is in the master's recovery vault, saved");
    }
}
