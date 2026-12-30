using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// A team of the Abyssal Depths on its way into one floor or inside it: a party's players who used the same static entrance for one mode (or a
/// downward exit of one floor) within the party entrance timer, at most the mode's maxteamsize of them; a player without a party is a team of
/// one. Made when its first use is accepted, so that the members who follow during the entry delay or the build share its instance.
/// </summary>
public sealed class AbyssTeam(int? party, HellDungeonMode mode, int level, int size, double window)
{
    /// <summary>The party's id; null for a player without one.</summary>
    public int? Party { get; } = party;

    public HellDungeonMode Mode { get; } = mode;
    public int Level { get; } = level;

    /// <summary>The places the team may take: maxteamsize for a party, 1 without one.</summary>
    public int Size { get; } = size;

    /// <summary>citypartyentrancetimer / downwardpartyentrancetimer, in seconds from <see cref="Since"/>.</summary>
    public double Window { get; } = window;

    /// <summary>The players accepted or inside (each holds a place).</summary>
    public HashSet<Guid> Members { get; } = [];

    /// <summary>Those of <see cref="Members"/> let into the instance, in order.</summary>
    public List<(Guid Id, string Name)> Entered { get; } = [];

    /// <summary>The clock time the first member went in; null before.</summary>
    public TimeSpan? Since { get; set; }

    /// <summary>Where it goes: a live instance, or a build under way that becomes one; both null before it is matched.</summary>
    public AbyssInstance? Instance { get; set; }
    public AbyssPending? Pending { get; set; }

    /// <summary>Where the team arrives (one HellDungeonPlayerSpawnpoint per team [infer]).</summary>
    public Arrival? Arrival { get; set; }

    /// <summary>The city entrance it used (the party binding's object); null for a team made at a downward exit.</summary>
    public AbyssEntrance? Entrance { get; init; }

    /// <summary>The team of the same players on the next floor.</summary>
    public AbyssTeam? Next { get; set; }

    /// <summary>The players whose clients hold this team's binding (534 or 536 sent, no 535 since), and the owner they were told.</summary>
    internal HashSet<Player> Told { get; } = [];
    internal Guid ToldOwner { get; set; }

    /// <summary>Whether a member may still follow at <paramref name="now"/> (the timer runs from the first entry).</summary>
    public bool Open(TimeSpan now) => Since is not { } since || (now - since).TotalSeconds < Window;

    /// <summary>Nobody waits for it and nobody went in: every accepted use was dropped.</summary>
    public bool Abandoned => Since is null && Members.Count == 0;
}

/// <summary>A floor being built off the world thread, with the teams that go into it (<see cref="AbyssalDepths.Building"/>).</summary>
public sealed class AbyssPending(HellDungeonMode mode, HellDungeonMap map, Arrival back, Task<AbyssBuild> task)
{
    public HellDungeonMode Mode { get; } = mode;
    public HellDungeonMap Map { get; } = map;
    public Arrival Back { get; } = back;
    public Task<AbyssBuild> Task { get; } = task;
    public List<AbyssTeam> Teams { get; } = [];
    public bool Failed => Task.IsFaulted || Task.IsCanceled;
}

/// <summary>
/// The teams of the Abyssal Depths, their matchmaking and the static entrance's party binding (analysis/work/stageR/abyss/SPEC.md §3b).
/// </summary>
public sealed partial class AbyssalDepths
{
    /// <summary>The Features indices of the matchmaking (server side only: the client reads none of them); a server sets them with Client:FeatureSwitches.</summary>
    private const int ReservedSpaceInSoftCap = 132, LastPartyCheck = 133, PartyCheck = 134, AllianceCheck = 135, GuildCheck = 136, StartTimeOffsetActive = 153;

    /// <summary>How long a party left counts as a player's last party for switch 133 [assume].</summary>
    public const double LastPartySeconds = 3600;

    /// <summary>The city teams whose members may still follow (and those whose binding must still be cleared).</summary>
    private readonly List<AbyssTeam> _teams = [];
    private readonly List<AbyssPending> _pending = [];

    private bool Switch(int index) => LoginWorld.Feature(world.Config, index);

    private int? PartyOf(Player p) => world.Parties.Of(p.Character.Id)?.Id;

    // ---- the teams ----

    /// <summary>A new team of <paramref name="p"/> for a floor, <paramref name="p"/> its first member.</summary>
    public AbyssTeam NewTeam(Player p, HellDungeonMode mode, int level, AbyssEntrance? entrance = null)
    {
        var party = PartyOf(p);
        var team = new AbyssTeam(party, mode, level, party is null ? 1 : Math.Max(1, mode.MaxTeam),
            level == 0 ? Data?.CityPartySeconds ?? 60 : Data?.DownwardPartySeconds ?? 300) { Entrance = entrance };
        team.Members.Add(p.Character.Id);
        return team;
    }

    /// <summary>
    /// The team <paramref name="p"/> goes in with from <paramref name="entrance"/>: its party's at the same entrance and mode with a free place whose timer
    /// runs (or whose first member is still on the way), else a new one. The place is taken here, at the accepted use.
    /// </summary>
    private AbyssTeam JoinTeam(Player p, AbyssEntrance entrance, HellDungeonMode mode)
    {
        if (PartyOf(p) is { } party)
            foreach (var t in _teams)
                if (t.Party == party && t.Mode == mode && t.Entrance == entrance && !t.Abandoned && Joinable(t))
                {
                    t.Members.Add(p.Character.Id);
                    return t;
                }
        var team = NewTeam(p, mode, 0, entrance);
        _teams.Add(team);
        return team;
    }

    /// <summary>Whether another member may still take a place in <paramref name="t"/>: its timer, its size, its instance (or build) alive and not in its shutdown.</summary>
    private bool Joinable(AbyssTeam t) =>
        t.Members.Count < t.Size && t.Open(world.Clock.Now) && t.Pending is not { Failed: true }
        && (t.Instance is not { } i || !i.Closed && world.Clock.Now < i.ShutdownStartAt);

    /// <summary>An accepted player no longer goes in: its place is free again; a team nobody waits for gives up its places in the instance.</summary>
    public void Withdraw(Player p, AbyssTeam team)
    {
        foreach (var (id, _) in team.Entered)
            if (id == p.Character.Id) return; // inside: its place stays taken
        team.Members.Remove(p.Character.Id);
        if (!team.Abandoned) return;
        team.Instance?.Teams.Remove(team);
        team.Pending?.Teams.Remove(team);
    }

    // ---- the matchmaking ----

    /// <summary>
    /// Gives <paramref name="team"/> its instance: with AbyssalDepths:SharedInstances one of the mode and floor that takes it (<see cref="Match"/>), else its
    /// own new floor, which later teams can be matched into. False when the map set has no such floor.
    /// </summary>
    public bool Assign(AbyssTeam team, Player p, Arrival back)
    {
        var (live, building) = world.Config.AbyssalDepthsShared ? Match(team, p) : default;
        if (live is not null)
        {
            team.Instance = live;
            live.Teams.Add(team);
            Log.Info("world", $"abyssal depths: '{p.Character.Name}' matched into {live} with {live.Teams.Count - 1} other team(s)");
            return true;
        }
        building ??= Build(team.Mode, team.Level, back);
        if (building is null) return false;
        team.Pending = building;
        building.Teams.Add(team);
        return true;
    }

    /// <summary>
    /// The instance (or the build under way) <paramref name="team"/> is matched into (SPEC §3b). The difficulty level's instance pool is how many instances
    /// stay open to newcomers: max(minimuminstancepool, flexibleinstancepool × the running ones, rounded up); fewer open ones → none, so a new
    /// one is made (the client's own check of the data: a pool share above 0.8 "would lead to a very large number of new instances and nearly no
    /// matchmaking") [infer]. Else the oldest [assume] that is open (<see cref="Takes"/>), has the places (<see cref="HasRoom"/>) and holds nobody the
    /// team must not meet (<see cref="Barred"/>).
    /// </summary>
    private (AbyssInstance? Live, AbyssPending? Building) Match(AbyssTeam team, Player p)
    {
        var (minimum, flexible) = team.Mode.PoolAt(team.Level);
        int running = 0, open = 0;
        AbyssInstance? best = null;
        AbyssPending? building = null;
        foreach (var i in _instances.Values)
        {
            if (i.Closed || i.Mode != team.Mode || i.Level != team.Level) continue;
            running++;
            if (!Takes(i) || Count(i).Soft >= i.SoftLimit) continue;
            open++;
            if ((best is null || i.Created < best.Created) && HasRoom(team, Count(i), i.SoftLimit, i.Map.HardCapSpace) && !Barred(team, p, i.Teams)
                && !i.Entered.Contains(p.Character.Id)) // it was there already and left [assume]
                best = i;
        }
        foreach (var b in _pending)
        {
            if (b.Failed || b.Mode != team.Mode || b.Map.Level != team.Level) continue;
            running++;
            var count = Count(b.Teams, 0);
            if (count.Soft >= b.Map.SoftLimit) continue;
            open++;
            if (building is null && HasRoom(team, count, b.Map.SoftLimit, b.Map.HardCapSpace) && !Barred(team, p, b.Teams)) building = b;
        }
        if (open < Math.Max(minimum, (int)Math.Ceiling(flexible * running))) return default;
        return best is not null ? (best, null) : (null, building);
    }

    /// <summary>
    /// Whether <paramref name="i"/> still takes new teams: before its clusterclosetime, and (switch 153) started at most
    /// clustermaximumstarttimeoffset ago [assume: the client only reads the value; with the data's 360 s against a close time of 300 s it never decides].
    /// </summary>
    private bool Takes(AbyssInstance i)
    {
        var now = world.Clock.Now;
        return now < i.CloseAt && (!Switch(StartTimeOffsetActive) || (now - i.Created).TotalSeconds <= i.Map.MaxStartOffsetSeconds);
    }

    /// <summary>The players of an instance: <c>Soft</c> those the soft limit counts, <c>All</c> with every place its teams can still fill.</summary>
    private (int Soft, int All) Count(AbyssInstance i)
    {
        var inside = i.Arriving.Count;
        if (world.Maps.Find(i.Id) is { } map)
            foreach (var p in map.FighterPlayers)
                if (!i.Arriving.ContainsKey(p.Character.Id)) inside++;
        return Count(i.Teams, inside);
    }

    /// <summary>
    /// <paramref name="inside"/> players, plus those accepted and on their way; the places kept for party members who have not used the entrance yet
    /// count for the soft limit only with switch 132 HellDungeonsGroupModeMatchmakingIncludeReservedSpaceForSoftCap (off) [infer: its name].
    /// </summary>
    private (int Soft, int All) Count(List<AbyssTeam> teams, int inside)
    {
        var now = world.Clock.Now;
        int coming = 0, kept = 0;
        foreach (var t in teams)
        {
            coming += t.Members.Count - t.Entered.Count;
            if (t.Open(now)) kept += t.Size - t.Members.Count;
        }
        var all = inside + coming + kept;
        return (Switch(ReservedSpaceInSoftCap) ? all : inside + coming, all);
    }

    /// <summary>
    /// Whether the whole <paramref name="team"/> fits: fewer players than the soft limit, and with it (its open places counted) at most the soft limit plus
    /// hardplayercapspace, the space for the party members who follow [infer: 2 for the duo, 3 for the trio maps], so a floor is never over-filled.
    /// </summary>
    private static bool HasRoom(AbyssTeam team, (int Soft, int All) count, int soft, int space) => count.Soft < soft && count.All + team.Size <= soft + space;

    /// <summary>
    /// Whether <paramref name="p"/>'s team must not meet one of <paramref name="teams"/>, by the matchmaking switches: 134 the same party (its other
    /// members), 133 the party one of them left last, 136 the same guild, 135 (off officially) an allied guild [infer: their names]. Checked for every
    /// member of the party, since they can follow.
    /// </summary>
    private bool Barred(AbyssTeam team, Player p, List<AbyssTeam> teams)
    {
        if (teams.Count == 0) return false;
        var (last, party, alliance, guild) = (Switch(LastPartyCheck), Switch(PartyCheck), Switch(AllianceCheck), Switch(GuildCheck));
        bool Pair(Guid a, Guid b)
        {
            if (a == b) return true;
            var (pa, pb) = (world.Parties.Of(a)?.Id, world.Parties.Of(b)?.Id);
            if (party && pa is not null && pa == pb) return true;
            if (last)
            {
                var (la, lb) = (world.Parties.LastOf(a, LastPartySeconds), world.Parties.LastOf(b, LastPartySeconds));
                if (la is not null && (la == pb || la == lb) || lb is not null && lb == pa) return true;
            }
            return guild && world.Guilds.Same(a, b) || alliance && world.Alliances.Allied(a, b);
        }
        var mates = world.Parties.Of(p.Character.Id)?.Members;
        foreach (var other in teams)
        {
            if (party && team.Party is not null && team.Party == other.Party) return true;
            foreach (var b in other.Members)
            {
                if (Pair(p.Character.Id, b)) return true;
                if (mates is null) continue;
                foreach (var m in mates)
                    if (!m.Companion && Pair(m.Id, b)) return true;
            }
        }
        return false;
    }

    /// <summary>The build of floor <paramref name="level"/> of <paramref name="mode"/>, started; null when the data has no such map.</summary>
    public AbyssPending? Build(HellDungeonMode mode, int level, Arrival back)
    {
        if (world.Clusters is not { } store || Data is not { } data || data.MapAt(mode, level, Rng) is not { } map) return null;
        var faction = HellDungeonGenerator.PickFaction(data, Rng);
        var seed = Rng.Next();
        var guid = Guid.NewGuid();
        var pending = new AbyssPending(mode, map, back, Task.Run(() =>
        {
            var layout = HellDungeonGenerator.Build(store, data, mode, map, faction, HellDungeonIds.InstanceId(guid), new Random(seed));
            var template = store.FromLayout(layout);
            if (template.Problems.Count > 0) Log.Warn("data", $"abyssal depths {layout.Id}: {template.Problems[0]}");
            return new AbyssBuild(guid, mode, map, faction, layout, layout.Write(), template);
        }));
        _pending.Add(pending);
        Log.Info("world", $"abyssal depths: building {mode.Name} floor {level + 1} ({map.Id})");
        return pending;
    }

    /// <summary>A finished build as its live instance (once: a second call returns the same), its teams counted in.</summary>
    public AbyssInstance Complete(AbyssPending pending)
    {
        var instance = Register(pending.Task.Result, pending.Back);
        _pending.Remove(pending);
        foreach (var team in pending.Teams)
        {
            (team.Instance, team.Pending) = (instance, null);
            instance.Teams.Add(team);
        }
        pending.Teams.Clear();
        return instance;
    }

    /// <summary>Every tick, after the entries: a finished build somebody waits for becomes its instance; a failed or abandoned one goes.</summary>
    private void UpdateBuilds()
    {
        for (var i = _pending.Count - 1; i >= 0; i--)
        {
            var b = _pending[i];
            if (b.Failed)
            {
                Log.Warn("world", $"abyssal depths build of {b.Map.Id} failed: {b.Task.Exception?.InnerException?.Message}");
                _pending.RemoveAt(i);
            }
            else if (!b.Task.IsCompleted) continue;
            else if (b.Teams.Count == 0) _pending.RemoveAt(i);
            else Complete(b);
        }
    }

    /// <summary>
    /// A downward exit of <paramref name="from"/> taken by <paramref name="p"/>: the next floor (difficulty level + 1 of the same map set) with the team it is in
    /// on this one, when that team went down within downwardpartyentrancetimer and <paramref name="p"/> is still in its party; else a new team, matched
    /// as at the entrance (<see cref="Assign"/>). The team's instance is ready, or its build is under way. Null when the map set has no deeper floor.
    /// </summary>
    public AbyssTeam? NextFloor(Player p, AbyssInstance from)
    {
        AbyssTeam? here = null;
        foreach (var t in from.Teams)
            if (t.Members.Contains(p.Character.Id)) here = t;
        if (here is not null && here.Party != PartyOf(p)) here = null;
        if (here?.Next is { Abandoned: false } next && Joinable(next))
        {
            next.Members.Add(p.Character.Id);
            return next;
        }
        var team = NewTeam(p, from.Mode, from.Level + 1);
        if (!Assign(team, p, from.Back)) return null;
        if (here is not null) here.Next = team;
        return team;
    }

    // ---- the static entrance's party binding (SPEC §2.5) ----

    /// <summary>
    /// The member another one joins through <paramref name="team"/>'s binding: the first who went in and is still in the party; null when there is no
    /// binding: nobody went in, the timer (citypartyentrancetimer) is over, the entrance is Closed ("before the gate closes"), the floor is gone or
    /// shutting down, or whoever went in has left the party.
    /// </summary>
    private (Guid Id, string Name)? Binder(AbyssTeam team)
    {
        if (team is not { Since: not null, Instance: { Closed: false } instance, Party: { } party, Entrance: { State: AbyssEntranceState.Open, Map: not null } }
            || !team.Open(world.Clock.Now) || world.Clock.Now >= instance.ShutdownStartAt) return null;
        foreach (var m in team.Entered)
            if (world.Parties.Of(m.Id)?.Id == party) return m;
        return null;
    }

    /// <summary>GameTimeStamp of the end of the team's timer (key 6; the client shows the earlier of it and the entrance's next change).</summary>
    private long BindingEnd(AbyssTeam team) => world.GameNow + (team.Since!.Value + TimeSpan.FromSeconds(team.Window) - world.Clock.Now).Ticks;

    /// <summary>
    /// EntrancePartyBindingInfos (536) for <paramref name="viewer"/>, sent right after its 638 (a client makes the entrance without bindings, and 536 replaces all
    /// it has): its party's bindings at <paramref name="entrance"/>; null when there are none.
    /// </summary>
    public EntrancePartyBindingInfosEvent? Bindings(AbyssEntrance entrance, Player viewer)
    {
        if (_teams.Count == 0 || PartyOf(viewer) is not { } party) return null;
        List<(AbyssTeam Team, Guid Id, string Name)>? found = null;
        foreach (var t in _teams)
        {
            if (t.Entrance != entrance || t.Party != party || t.Members.Count >= t.Size || Binder(t) is not { } binder) continue;
            found ??= [];
            found.RemoveAll(f => f.Team.Mode == t.Mode); // the client adds by (party, mode): one each
            found.Add((t, binder.Id, binder.Name));
        }
        if (found is null) return null;
        foreach (var (t, owner, _) in found)
        {
            t.ToldOwner = owner;
            t.Told.Add(viewer);
        }
        return new EntrancePartyBindingInfosEvent
        {
            ddn = entrance.Id, bqz = party, bq0 = [.. found.Select(f => f.Team.Mode.Id)], bq1 = [.. found.Select(f => f.Id)], bq2 = [.. found.Select(f => f.Name)],
            bq3 = [.. found.Select(f => f.Team.Instance!.Id)], bq4 = [.. found.Select(f => BindingEnd(f.Team))],
        };
    }

    /// <summary>
    /// Every tick (nothing to do while no team is on its way): each city team's binding to the players of its entrance's map who know the entrance:
    /// EntrancePartyBindingCreated (534) to a party member that has not got it (also one who joined the party since), Cleared (535) to one who has
    /// left the party, and to all once the binding ends or the last place is taken. A member already accepted keeps it. Then the teams that
    /// are over go.
    /// </summary>
    private void UpdateBindings()
    {
        for (var i = _teams.Count - 1; i >= 0; i--)
        {
            var team = _teams[i];
            var binder = Binder(team);
            if (team.Entrance is { Map: { } map } entrance)
            {
                if (binder is { } b && b.Id != team.ToldOwner)
                {
                    team.ToldOwner = b.Id;
                    team.Told.Clear(); // a new 534 replaces the client's entry
                }
                if (binder is not null || team.Told.Count > 0)
                    foreach (var p in map.FighterPlayers)
                    {
                        if (p.Session.Status != Network.SessionStatus.InWorld || !p.Visibility.Knows(entrance)) continue; // whoever goes in is loading
                        var told = team.Told.Contains(p);
                        var bound = binder is not null && PartyOf(p) == team.Party && (team.Members.Count < team.Size || told && team.Members.Contains(p.Character.Id));
                        if (bound == told) continue;
                        if (bound)
                        {
                            team.Told.Add(p);
                            p.Session.Send(new EntrancePartyBindingCreatedEvent
                            {
                                ddn = entrance.Id, eae = binder!.Value.Id, eaf = binder.Value.Name, eag = team.Instance!.Id, eah = team.Mode.Id, eai = team.Party!.Value, eaj = BindingEnd(team),
                            });
                        }
                        else
                        {
                            team.Told.Remove(p);
                            p.Session.Send(new EntrancePartyBindingClearedEvent { ddn = entrance.Id, eab = team.Instance!.Id, eac = team.Mode.Id, ead = team.Party!.Value });
                        }
                    }
            }
            if (team.Abandoned || !team.Open(world.Clock.Now) || team.Instance is { Closed: true } || team.Pending is { Failed: true } || team.Entrance?.Map is null) _teams.RemoveAt(i);
        }
    }
}
