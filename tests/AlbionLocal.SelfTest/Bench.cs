using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Photon.Serialization;
using AlbionLocal.Server;
using AlbionLocal.Server.Bots;
using AlbionLocal.Server.Content;
using AlbionLocal.Server.Game;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;

namespace AlbionLocal.SelfTest;

/// <summary>
/// The tick benchmark (--bench=&lt;bots&gt;), not a test: the pve preset on 1207 (Yellow, mobs and nodes) with four humans spread
/// over the map and that many GM bots (gatherers and patrols by halves), 60 game seconds of 50 ms ticks as fast as they run, then
/// the tick's average and peak and <see cref="AlbionLocal.Server.TickProfile"/>'s sections. The real server runs the same tick on
/// a 50 ms timer, so an average near 50 ms is the limit.
/// Options for a realistic load: --bench-humans=&lt;n&gt; humans (default 4), --bench-clusters=&lt;n&gt; populated open-world maps (1207 and
/// the next clusters of its type; bots and humans spread evenly), --bench-fight: every human walks (a Move every 0.5 s) and fights the
/// mobs near it (a fire bolt cast, else an auto attack, every second) through the real handlers. The humans' peers serialize every
/// event and response as the UDP peer does (Protocol18), then drop them; the requests' time is measured apart from the tick's.
/// </summary>
public static class Bench
{
    private static readonly ClusterPvp Yellow = new(PvpRule.PvpAllowed, PlayersAreLethal: false, WarningType: "yellow");

    /// <summary>A human's peer: serializes as <see cref="PhotonPeer"/> does on the world thread, counts, keeps nothing.</summary>
    private sealed class BenchPeer : IPeer
    {
        public static long Events, Bytes, Responses;
        public ushort PeerId => 1;
        public string AppId => "bench";
        public IPEndPoint EndPoint { get; } = new(IPAddress.Loopback, 0);

        private static void Count(Action<ByteWriter> body)
        {
            var w = new ByteWriter();
            body(w);
            var message = new ByteWriter(w.Length + 34);
            message.Byte(0xF3);
            message.Bytes(w.Span);
            Bytes += message.ToArray().Length;
        }

        public void SendOperationResponse(OperationResponse resp, bool encrypt)
        {
            Responses++;
            Count(w => Protocol18.WriteOperationResponse(w, resp));
        }

        public void SendEvent(EventData ev, bool encrypt = false)
        {
            Events++;
            Bytes += PhotonPeer.PlainEventMessage(ev).Length; // as PhotonPeer: a shared (broadcast) event serialized once
        }

        public void SendEventUnsequenced(EventData ev, byte channel) => SendEvent(ev);
        public void SendEventUnreliable(EventData ev, byte channel) => SendEvent(ev);
        public void Disconnect(byte reason = 4) { }
    }

    private sealed record Human(WorldSession Session, Player Player, Map Map, ClusterNav Nav, int Phase);

    public static int Run(int bots, int humans = 4, int clusters = 1, bool fight = false, double seconds = 60)
    {
        var perMap = (bots + clusters - 1) / clusters;
        var options = new BotOptions { Enabled = true, MaxTotal = Math.Max(400, bots), MaxPerMap = Math.Max(40, perMap), CrimesAgainstBots = false };
        using var f = new BotTest.Field(options, BotTest.NoPopulation, Yellow, cluster: "1207");
        var store = AlbionTests.Client.Clusters!;
        var ids = new List<string> { "1207" };
        if (clusters > 1)
        {
            var type = store.World.Find("1207")!.Type;
            foreach (var c in store.World.Clusters.Where(c => c.Type == type && c.Id != "1207").OrderBy(c => c.Id, StringComparer.Ordinal))
            {
                if (ids.Count == clusters) break;
                try
                {
                    if (store.Get(c.Id).MobSpawnPoints.Count >= 50) ids.Add(c.Id);
                }
                catch (Exception e) when (e is IOException or InvalidDataException) { }
            }
        }
        var random = new Random(5);
        var all = new List<Human>();
        var made = 0;
        var spell = AlbionTests.Client.Spells!.IdOf("FIRESTAFFBOLT2");
        for (var m = 0; m < ids.Count; m++)
        {
            var id = ids[m];
            var template = store.Get(id);
            var nav = f.World.Bots.Nav.Preload(template);
            var spots = template.MobSpawnPoints.Select(p => p.Position).Concat(template.Harvestables.Select(h => h.Position))
                .Select(p => nav.Grid.Nearest(p, 20)).OfType<Vector2>().ToList();
            if (spots.Count == 0) throw new InvalidOperationException($"{id}: no walkable spot by its mobs and nodes");
            var map = f.World.Maps.Get(id);
            var mine = humans / ids.Count + (m < humans % ids.Count ? 1 : 0);
            for (var i = 0; i < mine; i++)
            {
                var c = StarterKit.Default.NewCharacter($"Bench{m}x{i}");
                (c.Cluster, c.PositionX, c.PositionY, c.Flag) = (id, 0, 0, Pvp.Blue);
                var at = spots[i * spots.Count / Math.Max(1, mine)];
                (c.PositionX, c.PositionY) = (at.X, at.Y);
                if (fight) c.Equipment[0] = new InventoryItem("T4_MAIN_FIRESTAFF") { Active = ["FIRESTAFFBOLT2", "FIRESTAFFIGNITE2_SPREAD", "PYROBLAST_SKILLSHOT"] };
                f.Characters.Create(c);
                var session = new WorldSession(fight || humans != 4 || clusters != 1 ? new BenchPeer() : new FakePeer(), f.World);
                lock (f.World.Sync) session.OnRequest(AlbionTests.Request(new JoinRequest { ss = c.Id }, 1), encrypted: false);
                if (session.Player is { } p) all.Add(new Human(session, p, map, nav, all.Count));
            }
            lock (f.World.Sync)
            {
                f.World.LoadTemplate(map);
                var want = bots / ids.Count + (m < bots % ids.Count ? 1 : 0);
                for (int i = 0, here = 0; i < want * 3 && here < want; i++)
                    if (f.World.Bots.Spawn(map, made % 2 == 0 ? BotRole.Gatherer : BotRole.Patrol, 4, spots[random.Next(spots.Count)], 0) is not null)
                    {
                        made++;
                        here++;
                    }
            }
        }
        var maps = ids.Select(id => f.World.Maps.Get(id)).ToList();
        var mobs = maps.Sum(m => m.Objects.Values.OfType<Mob>().Count());
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"bench {string.Join(",", ids)}: {made} bots, {all.Count} humans{(fight ? " walking and fighting" : "")}, {mobs} mobs, {seconds:0} game s of 50 ms ticks"));
        var requests = new Stopwatch();
        var requestCount = 0L;
        var tick = 0;
        void Drive() // each human's requests, on its own schedule (the tick spread over the humans by Phase)
        {
            if (!fight) return;
            tick++;
            var now = DateTime.UtcNow;
            foreach (var h in all)
            {
                if ((tick + h.Phase) % 10 != 0 || h.Player.Map != h.Map) continue;
                var at = h.Player.PositionAt(now);
                AlbionRequest? req = null;
                if ((tick + h.Phase) % 20 == 0)
                {
                    Mob? target = null;
                    var best = 12f * 12f;
                    foreach (var o in h.Map.Grid!.Around(h.Map.Grid.CellOf(at), 1))
                        if (o is Mob { Dead: false } mob && Vector2.DistanceSquared(mob.Position, at) is var d && d < best) (target, best) = (mob, d);
                    if (target is not null)
                        req = random.Next(2) == 0
                            ? new CastStartRequest { wf = f.World.GameNow, dx = 0, d0 = spell, d1 = target.Id, d4 = (byte)(tick & 0x7F) }
                            : new AttackStartRequest { wf = f.World.GameNow, co = target.Id };
                }
                if (req is null)
                {
                    var to = h.Nav.Grid.Nearest(at + new Vector2(random.Next(-15, 16), random.Next(-15, 16)), 10) ?? at;
                    req = new MoveRequest { wf = f.World.GameNow, v6 = [at.X, at.Y], v8 = [to.X, to.Y], v9 = 5.5f, v7 = 0 };
                }
                requests.Start();
                h.Session.OnRequest(AlbionTests.Request(req, null), encrypted: false);
                requests.Stop();
                requestCount++;
            }
        }
        f.Run(5, Drive); // warm-up: the JIT, the first paths and aggro
        f.World.Profile.Reset();
        requests.Reset();
        requestCount = 0;
        (BenchPeer.Events, BenchPeer.Bytes, BenchPeer.Responses) = (0, 0, 0);
        var (gen0, gen1, gen2) = (GC.CollectionCount(0), GC.CollectionCount(1), GC.CollectionCount(2));
        var (allocated, paused) = (GC.GetTotalAllocatedBytes(), GC.GetTotalPauseDuration());
        var cpu = ThreadCpu();
        var wall = Stopwatch.StartNew();
        var slow = new List<(double Ms, string Sections)>();
        f.Run(seconds, () => // the slow ticks' sections
        {
            if (f.World.Profile.Last > 20) slow.Add((f.World.Profile.Last, f.World.Profile.Slowest(4)));
            Drive();
        });
        wall.Stop();
        cpu = ThreadCpu() - cpu;
        var ticks = f.World.Profile.Ticks;
        var (average, max, sections) = f.World.Profile.Summary();
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"tick: average {average:0.00} ms, peak {max:0.0} ms over {ticks} ticks ({wall.Elapsed.TotalSeconds:0.0} s wall for {seconds:0} game s); {maps.Sum(m => m.Bots.Count)} bots left"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"cpu: {cpu.TotalMilliseconds / ticks:0.00} ms per tick on the world thread, ticks and requests (the wall times above also hold the machine's stalls)"));
        if (fight)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"requests: {requestCount / (double)ticks:0.0} per tick, {requests.Elapsed.TotalMilliseconds / ticks:0.000} ms per tick ({requests.Elapsed.TotalMilliseconds * 1000 / Math.Max(1, requestCount):0} µs each); "
                + $"sent {BenchPeer.Events / (double)ticks:0} events and {BenchPeer.Responses / (double)ticks:0.0} responses per tick, {BenchPeer.Bytes / 1024.0 / ticks:0.0} KB per tick"));
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"gc: {(GC.GetTotalAllocatedBytes() - allocated) / 1048576.0 / ticks:0.00} MB allocated per tick, collections {GC.CollectionCount(0) - gen0}/{GC.CollectionCount(1) - gen1}/{GC.CollectionCount(2) - gen2} (gen 0/1/2), paused {(GC.GetTotalPauseDuration() - paused).TotalMilliseconds:0} ms, heap {GC.GetTotalMemory(false) / 1048576.0:0} MB, {(System.Runtime.GCSettings.IsServerGC ? "server" : "workstation")} gc, {System.Runtime.GCSettings.LatencyMode}"));
        foreach (var (name, avg, peak) in sections)
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {name,-20} {avg,8:0.000} ms  peak {peak,7:0.0} ms"));
        Console.WriteLine($"{slow.Count} tick(s) over 20 ms" + (slow.Count > 0 ? ", the slowest:" : ""));
        foreach (var (ms, what) in slow.OrderByDescending(s => s.Ms).Take(6))
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {ms,6:0.0} ms: {what}"));
        return 0;
    }

    /// <summary>
    /// --bench-db: what a database write costs the thread that makes it (the world thread for the systems' stores, under the world lock):
    /// a small road batch (one transaction) alone, while the save writer stores characters, and while a backup (VACUUM INTO) reads the
    /// file; then a character save (the writer thread's work). A temporary database of <paramref name="characters"/> characters.
    /// </summary>
    public static int RunDb(int characters = 2000)
    {
        var dir = Path.Combine(Path.GetTempPath(), "albion-benchdb-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, "albionlocal.db");
        try
        {
            using var db = new AlbionLocal.Server.Persistence.SqliteCharacterRepository(path);
            var all = new List<Character>();
            var accounts = Enumerable.Range(0, characters / 10).Select(i => db.CreateAccount($"dbacc{i}", null, AlbionLocal.Server.Persistence.AccountLevel.Player)!.Id).ToList();
            for (var i = 0; i < characters; i++)
            {
                var c = StarterKit.Default.NewCharacter($"Db{i}");
                if (accounts.Count > 0) c.Account = accounts[i % accounts.Count]; // ten characters per account
                all.Add(c);
            }
            db.Import(all);
            Console.WriteLine($"bench db: {characters} characters, {new FileInfo(path).Length / 1048576.0:0.0} MB");
            var id = 0L;
            double Write()
            {
                var w = Stopwatch.StartNew();
                db.SaveRoads([new AlbionLocal.Server.Persistence.RoadLinkRow(++id, "1207", "a", "0202", "b", 0, 1, 2, 3, 4, 5)], [], [], []);
                return w.Elapsed.TotalMilliseconds;
            }
            string Stats(List<double> ms) => string.Create(CultureInfo.InvariantCulture,
                $"average {ms.Average():0.00} ms, median {ms.Order().ElementAt(ms.Count / 2):0.00} ms, p99 {ms.Order().ElementAt((int)(ms.Count * 0.99)):0.00} ms, max {ms.Max():0.0} ms ({ms.Count} writes)");
            for (var i = 0; i < 10; i++) Write(); // warm-up
            var alone = Enumerable.Range(0, 200).Select(_ => Write()).ToList();
            Console.WriteLine($"world-thread write (a road batch of 1 row), alone: {Stats(alone)}");
            // The Roads' first flush after a start: every exit's row (about 4900 on the official map), one batch on the world thread.
            var big = new List<double>();
            for (var round = 0; round < 5; round++)
            {
                var rows = Enumerable.Range(0, 4900).Select(i => new AlbionLocal.Server.Persistence.RoadSlotRow($"c{i / 8}", $"p{i % 8}", 1 + round % 2, "k", 1000 + round)).ToList();
                var w = Stopwatch.StartNew();
                db.SaveRoads([], [], rows, []);
                big.Add(w.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"the Roads' first flush (4900 spot rows in one SaveRoads): {string.Join(", ", big.Select(ms => ms.ToString("0.0", CultureInfo.InvariantCulture)))} ms"));

            var stop = false;
            var saves = 0;
            var writer = new Thread(() =>
            {
                var r = new Random(1);
                while (!Volatile.Read(ref stop))
                {
                    var c = all[r.Next(all.Count)];
                    c.Silver += 1;
                    db.Save(c);
                    saves++;
                }
            });
            writer.Start();
            var contended = new List<double>();
            for (var w = Stopwatch.StartNew(); w.Elapsed.TotalSeconds < 3;) contended.Add(Write()); // 3 s
            Volatile.Write(ref stop, true);
            writer.Join();
            Console.WriteLine($"world-thread write while the save writer stores characters ({saves} saves meanwhile): {Stats(contended)}");

            var save = Stopwatch.StartNew();
            for (var i = 0; i < 100; i++) db.Save(all[i]);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"character save (the writer thread): {save.Elapsed.TotalMilliseconds / 100:0.00} ms each"));

            var listing = Stopwatch.StartNew();
            for (var i = 0; i < 5; i++) _ = db.List();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"every character read (Characters.List(), the internal API's /factions and faction rankings, on the world thread): {listing.Elapsed.TotalMilliseconds / 5:0.0} ms for {characters}"));
            listing.Restart();
            for (var i = 0; i < 5; i++) _ = db.FactionRows();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"the faction fields only (FactionRows(), what those routes read now): {listing.Elapsed.TotalMilliseconds / 5:0.0} ms for {characters}"));
            // The admin panel's account pages (on the world thread before): every account's List(account).Count, and an account's List with a
            // Find per character (World.LoadCharacter of a character nobody plays), against the COUNT and the narrow Summaries now.
            listing.Restart();
            for (var i = 0; i < 5; i++)
                foreach (var a in db.Accounts()) _ = db.List(a.Id).Count;
            var oldAccounts = listing.Elapsed.TotalMilliseconds / 5;
            listing.Restart();
            for (var i = 0; i < 5; i++) _ = (db.Accounts(), db.CharacterCounts());
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"admin accounts page ({db.Accounts().Count} accounts): List(account).Count each {oldAccounts:0.0} ms, CharacterCounts() {listing.Elapsed.TotalMilliseconds / 5:0.00} ms"));
            var some = accounts.Count > 0 ? accounts[0] : db.Account.Id;
            listing.Restart();
            for (var i = 0; i < 20; i++) _ = db.List(some).Select(c => db.Find(c.Id)).ToList();
            var oldPage = listing.Elapsed.TotalMilliseconds / 20;
            listing.Restart();
            for (var i = 0; i < 20; i++) _ = db.Summaries(some);
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"admin account page ({db.List(some).Count} characters): List + Find each {oldPage:0.00} ms, Summaries() {listing.Elapsed.TotalMilliseconds / 20:0.00} ms"));
            var backup = new AlbionLocal.Server.Web.DbBackup(path, Path.Combine(dir, "backups"), new AlbionLocal.Server.Web.BackupOptions());
            var backupMs = 0.0;
            var running = new Thread(() =>
            {
                var w = Stopwatch.StartNew();
                for (var i = 0; i < 3; i++) backup.Run("bench");
                backupMs = w.Elapsed.TotalMilliseconds / 3;
            });
            var during = new List<double>();
            running.Start();
            while (running.IsAlive) during.Add(Write());
            running.Join();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"world-thread write while backups run ({backupMs:0} ms each): {Stats(during)}"));
            return 0;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentThread();

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern bool GetThreadTimes(IntPtr thread, out long creation, out long exit, out long kernel, out long user);

    /// <summary>The CPU time this thread has used (Windows; zero elsewhere).</summary>
    private static TimeSpan ThreadCpu() =>
        OperatingSystem.IsWindows() && GetThreadTimes(GetCurrentThread(), out _, out _, out var kernel, out var user) ? TimeSpan.FromTicks(kernel + user) : TimeSpan.Zero;
}
