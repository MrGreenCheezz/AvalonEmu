using System.Net;
using System.Text.Json;
using AlbionLocal.Server;
using AlbionLocal.Server.Content;
using AlbionLocal.Server.Network;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Protocol;
using static AlbionLocal.SelfTest.AlbionTests;

namespace AlbionLocal.SelfTest;

/// <summary>Backend-independent behavior; new providers must run these checks as well as their own integration tests.</summary>
public static class RepositoryContractTest
{
    private static void Check(bool condition, string message)
    {
        if (!condition) throw new Exception("check failed: " + message);
    }

    public static IEnumerable<(string, Action)> All =>
    [
        ("repository contract: SQLite accounts, snapshots and reopen", () => RoundTrip(new SqliteRepositoryFactory())),
        ("repository contract: SQLite joint saves and market batches roll back", () => AtomicWrites(new SqliteRepositoryFactory())),
        ("repository contract: SQLite narrow reads (CharacterCounts, Names, Summaries, FactionRows, Profiles) equal what List gives", () => NarrowReads(new SqliteRepositoryFactory())),
        ("repository composition: host uses the injected backend and releases it", HostBackend),
        ("repository composition: failed legacy import releases the backend", FailedImport),
    ];

    /// <summary>The admin panel's and the internal API's narrow queries against the interface's own derivations from the full characters.</summary>
    private static void NarrowReads(IGameRepositoryFactory factory)
    {
        var dir = NewDir();
        try
        {
            using var repository = factory.Open(new ServerConfig { SavesPath = dir });
            var accounts = new[] { repository.Account.Id, repository.CreateAccount("one", null, AccountLevel.Player)!.Id, repository.CreateAccount("two", null, AccountLevel.Player)!.Id };
            repository.CreateAccount("none", null, AccountLevel.Player);
            for (var i = 0; i < 7; i++)
            {
                var c = StarterKit.Default.NewCharacter($"Narrow{i}");
                (c.Account, c.Silver, c.Fame, c.Cluster, c.Faction) = (accounts[i % 3 == 2 ? 0 : i % 2 + 1], 1000 * i + 7, 50 * i, i % 2 == 0 ? "1207" : "0000", (byte)(i % 3));
                c.FactionPoints[1] = i;
                Check(repository.Create(c), $"character {i} created");
            }
            ICharacterRepository full = new ListOnly(repository);
            Check(repository.CharacterCounts().OrderBy(x => x.Key).SequenceEqual(full.CharacterCounts().OrderBy(x => x.Key)) && repository.CharacterCounts().Count == 3,
                  "CharacterCounts: one count per account with characters, as List grouped");
            Check(repository.Names().SequenceEqual(full.Names()) && repository.Names().Count == repository.List().Count, "Names: id, name and account as List, in creation order");
            foreach (var a in accounts.Append(Guid.NewGuid()))
                Check(repository.Summaries(a).SequenceEqual(full.Summaries(a)), $"Summaries({a}): as List(account), in creation order");
            Check(repository.FactionRows().Select(r => (r.Id, r.Name, r.Faction, string.Join(",", r.FactionStanding), string.Join(",", r.FactionPoints)))
                  .SequenceEqual(full.FactionRows().Select(r => (r.Id, r.Name, r.Faction, string.Join(",", r.FactionStanding), string.Join(",", r.FactionPoints)))),
                  "FactionRows: as List");
            var ids = repository.List().Select(c => c.Id).Append(Guid.NewGuid()).ToList();
            Check(repository.Profiles(ids).OrderBy(x => x.Key).SequenceEqual(full.Profiles(ids).OrderBy(x => x.Key)) && repository.Profiles(ids).Count == ids.Count - 1,
                  "Profiles: as Find, an id without a row left out");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (IOException) { }
        }
    }

    /// <summary>A repository that answers List and List(account) only, so the interface's default narrow reads derive from them.</summary>
    private sealed class ListOnly(IGameRepository inner) : ICharacterRepository
    {
        public Account Account => inner.Account;
        public Account? FindAccount(Guid id) => inner.FindAccount(id);
        public Account? FindAccount(string name) => inner.FindAccount(name);
        public IReadOnlyList<Account> Accounts() => inner.Accounts();
        public Account? CreateAccount(string name, string? passwordHash, AccountLevel level) => throw new NotSupportedException();
        public Account? ClaimLocalAccount(string name) => throw new NotSupportedException();
        public bool UpdateAccount(Account account) => throw new NotSupportedException();
        public bool SetAccountLevel(Guid id, AccountLevel level) => throw new NotSupportedException();
        public bool DeleteAccount(Guid id) => throw new NotSupportedException();
        public IReadOnlyList<AlbionLocal.Server.Game.Character> List() => inner.List();
        public IReadOnlyList<AlbionLocal.Server.Game.Character> List(Guid account) => inner.List(account);
        public AlbionLocal.Server.Game.Character? Find(Guid id) => inner.Find(id);
        public AlbionLocal.Server.Game.Character? Find(string name) => inner.Find(name);
        public bool Create(AlbionLocal.Server.Game.Character c) => throw new NotSupportedException();
        public int Import(IEnumerable<AlbionLocal.Server.Game.Character> characters) => throw new NotSupportedException();
        public bool Save(AlbionLocal.Server.Game.Character c) => throw new NotSupportedException();
        public int SaveMany(IReadOnlyList<AlbionLocal.Server.Game.Character> cs) => throw new NotSupportedException();
        public bool Delete(string name) => throw new NotSupportedException();
        public void Dispose() { }
    }

    private static void RoundTrip(IGameRepositoryFactory factory)
    {
        var dir = NewDir();
        try
        {
            var config = new ServerConfig { SavesPath = dir, LocalAccountLevel = AccountLevel.Player };
            Guid accountId, characterId;
            using (var repository = factory.Open(config))
            {
                Check(repository.Account is { Level: AccountLevel.Player } local && local.Id == Account.LocalId, "stable local identity and configured level");
                var account = repository.CreateAccount(" Student ", "synthetic-test-value", AccountLevel.Player)!;
                accountId = account.Id;
                Check(repository.FindAccount("STUDENT")?.Id == accountId && repository.CreateAccount("student", null, AccountLevel.Admin) is null,
                    "account keys are normalized and unique");
                var character = StarterKit.Default.NewCharacter("ContractHero");
                character.Account = accountId;
                character.PositionX = 12.5f;
                characterId = character.Id;
                Check(repository.Create(character), "character created in its account");
                Check(!repository.Create(StarterKit.Default.NewCharacter("CONTRACTHERO")), "character names unique ignoring case");
                character.PositionX = 999;
                var snapshot = repository.Find(characterId)!;
                Check(snapshot.PositionX == 12.5f, "writes copy caller-owned objects");
                snapshot.PositionX = -999;
                Check(repository.Find(characterId)!.PositionX == 12.5f, "reads return independent snapshots");
            }
            using (var repository = factory.Open(config))
            {
                Check(repository.List(accountId) is [{ PositionX: 12.5f }] && repository.FindAccount(accountId)?.Name == "student",
                    "account ownership and position survive reopen");
                var saved = repository.Find(characterId)!;
                Check(repository.DeleteAccount(accountId) && repository.Find(characterId) is null && !repository.Save(saved),
                    "deleting an account removes its character; stale saves cannot recreate it");
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void AtomicWrites(IGameRepositoryFactory factory)
    {
        var dir = NewDir();
        try
        {
            using var repository = factory.Open(new ServerConfig { SavesPath = dir });
            var a = StarterKit.Default.NewCharacter("AtomicA");
            var b = StarterKit.Default.NewCharacter("AtomicB");
            repository.Create(a);
            repository.Create(b);
            a.Silver = 10;
            b.Silver = 20;
            Check(repository.SaveMany([a, b]) == 2, "joint save persists both characters");
            var beforeA = JsonSerializer.Serialize(repository.Find(a.Id));
            var beforeB = JsonSerializer.Serialize(repository.Find(b.Id));
            a.Silver = 1000;
            // Invalid item after A's write: the whole batch, including A, must roll back.
            b.Inventory = [new(null!, 1)];
            var failed = false;
            try { repository.SaveMany([a, b]); }
            catch (Exception e) when (e is System.Data.Common.DbException or ArgumentException or InvalidDataException) { failed = true; }
            Check(failed && JsonSerializer.Serialize(repository.Find(a.Id)) == beforeA && JsonSerializer.Serialize(repository.Find(b.Id)) == beforeB,
                "failed joint save preserves both previous snapshots");
            try
            {
                repository.Batch(batch => { batch.Credit(a.Id, 77); throw new InvalidOperationException("synthetic rollback"); });
                Check(false, "market batch swallowed its failure");
            }
            catch (InvalidOperationException e) when (e.Message == "synthetic rollback") { }
            Check(repository.TakeCredits(a.Id) == 0, "failed market batch leaves no credit");
            repository.Batch(batch => batch.Credit(a.Id, 77));
            Check(repository.TakeCredits(a.Id) == 77 && repository.TakeCredits(a.Id) == 0, "successful credit can be collected once");
        }
        finally { Directory.Delete(dir, true); }
    }

    private static ServerConfig HostConfig(string dir) => new()
    {
        SavesPath = dir,
        ContentPath = Path.Combine(DataDir(), "..", "content"),
        LoginEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        GameEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        ChatEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
    };

    // Redirects storage to demonstrate that the host uses the supplied factory, not a hidden default connection.
    private sealed class RedirectedFactory(string folder) : IGameRepositoryFactory
    {
        public IGameRepository? Opened { get; private set; }
        public IGameRepository Open(ServerConfig config) => Opened = new SqliteRepositoryFactory().Open(config with { SavesPath = folder });
    }

    private static void HostBackend()
    {
        var dir = NewDir();
        try
        {
            var factory = new RedirectedFactory(Path.Combine(dir, "backend"));
            var config = HostConfig(dir);
            using (var host = new ServerHost(config, Client with { Clusters = null }, factory))
            {
                Check(ReferenceEquals(host.Characters, factory.Opened) && ReferenceEquals(host.World.Market, factory.Opened)
                    && ReferenceEquals(host.World.Mail, factory.Opened), "host and services share the injected backend");
                Check(host.Characters.List().Count == 0, "fresh host does not create claimable legacy characters");
                var peer = new FakePeer();
                new LoginSession(peer, host.Config, host.Characters, host.Starter).OnRequest(Request(TestLogin(), 1), false);
                Check(peer.Responses.Last().ReturnCode == LoginCodes.InvalidAccountNameOrPassword
                    && host.Characters.FindAccount("user") is null,
                    "fresh non-tutorial host refuses unknown login with auto-registration disabled");
                host.Characters.Create(StarterKit.Default.NewCharacter("BackendProbe"));
                Check(!File.Exists(config.DatabasePath), "host did not open the default database");
            }
            using (var reopened = new SqliteRepositoryFactory().Open(config with { SavesPath = Path.Combine(dir, "backend") }))
                Check(reopened.Find("BackendProbe") is not null, "injected database survives host disposal");
            using var exclusive = File.Open(Path.Combine(dir, "backend", "albionlocal.db"), FileMode.Open, FileAccess.Read, FileShare.None);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static void FailedImport()
    {
        var dir = NewDir();
        try
        {
            var config = HostConfig(dir);
            File.WriteAllText(config.JsonSavePath, "{ invalid JSON");
            var factory = new RedirectedFactory(Path.Combine(dir, "backend"));
            try
            {
                using var unexpected = new ServerHost(config, Client with { Clusters = null }, factory);
                Check(false, "invalid import accepted");
            }
            catch (JsonException) { }
            using (File.Open(Path.Combine(dir, "backend", "albionlocal.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
            File.Delete(config.JsonSavePath);
            using var retry = new ServerHost(config, Client with { Clusters = null }, factory);
            Check(retry.Characters.List().Count == 0 && retry.Characters.Accounts().Count == 1,
                "startup can retry after a failed import without creating a claimable character");
        }
        finally { Directory.Delete(dir, true); }
    }
}
