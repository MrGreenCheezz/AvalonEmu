using System.Numerics;
using AlbionLocal.Server;
using AlbionLocal.Server.Bots;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;

namespace AlbionLocal.SelfTest;

/// <summary>
/// The self-test's check of the observer counts the visibility trackers keep (<see cref="Map.Observed"/> is one look at them): installed for
/// the whole run (Program.cs), it recounts every object of every world after each tick (<see cref="Map.CheckObserverCounts"/>) and fails the
/// test that ticked a wrong count.
/// </summary>
internal static class ObserverCountCheck
{
    private static readonly List<string> Errors = [];
    private static long _ticks;

    public static long Ticks => Interlocked.Read(ref _ticks);

    public static void Install()
    {
        World.AfterTick = w =>
        {
            Interlocked.Increment(ref _ticks);
            foreach (var e in Map.CheckObserverCounts(w)) Add(e);
        };
        // And the broadcasts serialized once (AlbionSession.SendShared): each recipient's own build gives the same bytes.
        AlbionLocal.Server.Network.AlbionSession.SharedEventCheck = e =>
        {
            Interlocked.Increment(ref _shared);
            Add(e);
        };
    }

    private static long _shared;

    /// <summary>The shared sends that differed from the recipient's own build so far (0: every one was byte-identical).</summary>
    public static long SharedDifferences => Interlocked.Read(ref _shared);

    private static void Add(string e)
    {
        lock (Errors)
            if (Errors.Count < 10) Errors.Add(e);
    }

    public static void Reset()
    {
        lock (Errors) Errors.Clear();
    }

    public static void ThrowIfAny()
    {
        lock (Errors)
            if (Errors.Count > 0) throw new Exception($"observer counts or shared events wrong: {string.Join("; ", Errors)}");
    }
}

/// <summary>A busy scenario for <see cref="ObserverCountCheck"/>: walking, fighting humans and bots on two maps, with joins, second Joins, disconnects and returns all along.</summary>
public static class ObserverCountTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("observer counts: humans walking and fighting on 1207, joining, joining again, leaving and coming back; the kept counts equal a recount after every tick, shared broadcasts byte-identical", Busy),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static readonly ClusterPvp Yellow = new(PvpRule.PvpAllowed, PlayersAreLethal: false, WarningType: "yellow");

    private static void Busy()
    {
        ObserverCountCheck.Install(); // also when this test runs alone through --only
        using var f = new BotTest.Field(new BotOptions { Enabled = true, MaxTotal = 100, MaxPerMap = 40, CrimesAgainstBots = false }, BotTest.NoPopulation, Yellow, cluster: "1207");
        var template = Client.Clusters!.Get("1207");
        var nav = f.World.Bots.Nav.Preload(template);
        var spots = template.MobSpawnPoints.Select(p => nav.Grid.Nearest(p.Position, 20)).OfType<Vector2>().ToList();
        Check(spots.Count > 20, "1207 has walkable spots by its mobs");
        var random = new Random(3);
        var spell = Client.Spells!.IdOf("FIRESTAFFBOLT2");
        var humans = new List<(WorldSession Session, FakePeer Peer, Player Player)>();
        var made = 0;
        var peers = new List<FakePeer>(); // every human's, the ones gone included
        (WorldSession, FakePeer, Player) Join(Vector2 at)
        {
            var joined = f.Join($"Obs{made++}", at, edit: c =>
                c.Equipment[0] = new InventoryItem("T4_MAIN_FIRESTAFF") { Active = ["FIRESTAFFBOLT2", "FIRESTAFFIGNITE2_SPREAD", "PYROBLAST_SKILLSHOT"] });
            peers.Add(joined.Peer);
            return joined;
        }
        for (var i = 0; i < 8; i++) humans.Add(Join(spots[i / 2 * spots.Count / 4])); // in pairs: two see the same mobs and each other
        lock (f.World.Sync)
            for (var i = 0; i < 20; i++)
                f.World.Bots.Spawn(f.Map, i % 2 == 0 ? BotRole.Gatherer : BotRole.Patrol, 4, spots[random.Next(spots.Count)], 0);
        var ticksBefore = ObserverCountCheck.Ticks;
        var observed = 0;
        var tick = 0;
        f.Run(90, () =>
        {
            tick++;
            for (var i = 0; i < humans.Count; i++)
            {
                var (session, _, player) = humans[i];
                if (session.Player != player || player.Map is not { } map) continue;
                if ((tick + i) % 10 != 0) continue;
                var at = player.PositionAt(DateTime.UtcNow);
                AlbionRequest req;
                Mob? target = null;
                foreach (var o in map.Grid!.Around(map.Grid.CellOf(at), 1))
                    if (o is Mob { Dead: false } mob && Vector2.Distance(mob.Position, at) < 12) target = mob;
                if ((tick + i) % 20 == 0 && target is not null)
                    req = new CastStartRequest { wf = f.World.GameNow, dx = 0, d0 = spell, d1 = target.Id, d4 = (byte)(tick & 0x7F) };
                else
                {
                    // Now and then a long walk (to another spot of the map: a pass that leaves and enters many cells), else a short one.
                    var to = (tick + i) % 70 == 0 ? spots[random.Next(spots.Count)] : nav.Grid.Nearest(at + new Vector2(random.Next(-15, 16), random.Next(-15, 16)), 10) ?? at;
                    req = new MoveRequest { wf = f.World.GameNow, v6 = [at.X, at.Y], v8 = [to.X, to.Y], v9 = 5.5f, v7 = 0 };
                }
                session.OnRequest(Request(req, null), encrypted: false);
            }
            foreach (var o in f.Map.Objects.Values)
                if (o is Mob m && f.Map.Observed(m)) { observed++; break; }
            // The churn: a disconnect, a fresh character in its place, a second Join on one connection, a return of a left one.
            if (tick % 131 == 60 && humans.Count > 2)
            {
                var gone = humans[tick / 131 % humans.Count];
                gone.Session.OnDisconnected("test");
                humans.Remove(gone);
            }
            if (tick % 131 == 0) humans.Add(Join(spots[random.Next(spots.Count)])); // Field.Join takes the (reentrant) world lock again
            if (tick % 173 == 0 && humans.Count > 0)
            {
                var again = humans[tick / 173 % humans.Count];
                again.Session.OnRequest(Request(new JoinRequest { ss = again.Player.Character.Id }, 2), encrypted: false);
                if (again.Session.Player is { } p) humans[humans.IndexOf(again)] = (again.Session, again.Peer, p);
            }
        });
        Check(ObserverCountCheck.Ticks - ticksBefore >= 1800, $"every tick checked ({ObserverCountCheck.Ticks - ticksBefore})");
        Check(observed > 1000, $"mobs observed in most ticks ({observed} of {tick})");
        var shared = peers.SelectMany(p => p.Events.Where(e => e.Shared).Distinct()).GroupBy(e => e).Count(g => g.Count() >= 2);
        Check(shared > 0, $"broadcasts built once reached two humans or more ({shared}), each byte-identical to the human's own build (SharedEventCheck)");
        ObserverCountCheck.ThrowIfAny();
    }
}
