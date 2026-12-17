using System.Net;
using System.Text;
using System.Text.Json;
using AlbionLocal.Server;
using AlbionLocal.Server.Persistence;
using AlbionLocal.Server.Web;
using static AlbionLocal.SelfTest.AlbionTests;

namespace AlbionLocal.SelfTest;

/// <summary>The website's loopback JSON API over real HTTP.</summary>
public static class InternalApiTest
{
    private const string Token = "test-internal-api-token-0123456789abcdef";

    public static IEnumerable<(string, Action)> All =>
    [
        ("internal API: token, account lifecycle, status, faction summary", Lifecycle),
        ("internal API: admin account hierarchy, strict bans, unbans and character details", AdminManagement),
    ];

    private static (ServerHost Host, InternalApi Api, HttpClient Http, string Dir) Start()
    {
        var dir = NewDir();
        var host = Host(dir);
        var api = new InternalApi(host.World, new WebOptions
        {
            ApiEnabled = true,
            ApiPort = 0,
            ApiToken = Token,
        }, "test-client");
        var http = new HttpClient
        {
            BaseAddress = new Uri($"http://127.0.0.1:{api.EndPoint.Port}/"),
            Timeout = TimeSpan.FromSeconds(15),
        };
        http.DefaultRequestHeaders.TryAddWithoutValidation("X-Internal-Token", Token);
        return (host, api, http, dir);
    }

    private static void Stop((ServerHost Host, InternalApi Api, HttpClient Http, string Dir) s)
    {
        s.Http.Dispose();
        s.Api.Dispose();
        s.Host.Dispose();
        try { Directory.Delete(s.Dir, true); } catch (IOException) { }
    }

    private static HttpResponseMessage Post(HttpClient http, string path, object body)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json"),
        };
        return http.Send(req);
    }

    private static JsonElement Json(HttpResponseMessage response)
    {
        var text = response.Content.ReadAsStringAsync().Result;
        return JsonDocument.Parse(text).RootElement.Clone();
    }

    private static void Check(bool condition, string what) => AlbionTests.Check(condition, what);

    private static Account NewAccount((ServerHost Host, InternalApi Api, HttpClient Http, string Dir) s, string name, string character,
        AccountLevel level)
    {
        var account = s.Host.Characters.CreateAccount(name, Passwords.Hash("test password"), level)!;
        var hero = s.Host.Starter.NewCharacter(character);
        hero.Account = account.Id;
        s.Host.Characters.Create(hero);
        return account;
    }

    private static string ErrorCode(HttpResponseMessage response) =>
        Json(response).GetProperty("error").GetProperty("code").GetString() ?? "";

    private static void Lifecycle()
    {
        var s = Start();
        try
        {
            using (var bare = new HttpClient { BaseAddress = s.Http.BaseAddress, Timeout = TimeSpan.FromSeconds(15) })
            {
                var refused = bare.GetAsync("internal/v1/status").Result;
                Check(refused.StatusCode == HttpStatusCode.Unauthorized, "missing token: 401");
                bare.DefaultRequestHeaders.TryAddWithoutValidation("X-Internal-Token", "wrong-token-wrong-token-wrong-token");
                Check(bare.GetAsync("internal/v1/status").Result.StatusCode == HttpStatusCode.Unauthorized, "wrong token: 401");
            }

            var registered = Post(s.Http, "internal/v1/accounts", new { name = "WebApiUser", password = "web secret 1" });
            var registeredJson = Json(registered);
            var accountIdText = registeredJson.GetProperty("data").GetProperty("accountId").GetString();
            Check(registered.StatusCode == HttpStatusCode.OK && registeredJson.GetProperty("ok").GetBoolean()
                  && Guid.TryParse(accountIdText, out _),
                  "register: account id returned");
            var accountId = Guid.Parse(accountIdText!);
            Check(Post(s.Http, "internal/v1/accounts", new { name = "webapiuser", password = "web secret 1" }).StatusCode == HttpStatusCode.Conflict,
                  "duplicate normalized name: 409");

            var hero = s.Host.Starter.NewCharacter("WebApiHero");
            hero.Account = accountId;
            s.Host.Characters.Create(hero);
            var login = Post(s.Http, "internal/v1/auth/login", new { name = "webapiuser", password = "web secret 1" });
            var loginJson = Json(login);
            Check(login.StatusCode == HttpStatusCode.OK
                  && loginJson.GetProperty("data").GetProperty("characters").GetArrayLength() == 1,
                  "login returns the account's character");
            var characterJson = loginJson.GetProperty("data").GetProperty("characters")[0];
            Check(characterJson.GetProperty("avatar").GetInt32() == hero.Template
                  && characterJson.GetProperty("avatarRing").GetInt32() == hero.AvatarRing
                  && characterJson.GetProperty("appearance").GetInt32() == hero.Appearance,
                  "character data includes avatar, avatar ring and appearance");
            Check(Post(s.Http, "internal/v1/auth/login", new { name = "webapiuser", password = "wrong pass" }).StatusCode == HttpStatusCode.Unauthorized,
                  "wrong password: 401");

            var changed = Post(s.Http, $"internal/v1/accounts/{accountId}/password/change",
                new { currentPassword = "web secret 1", newPassword = "web secret 2" });
            Check(changed.StatusCode == HttpStatusCode.OK, "change password: 200");
            Check(Post(s.Http, "internal/v1/auth/login", new { name = "webapiuser", password = "web secret 1" }).StatusCode == HttpStatusCode.Unauthorized,
                  "old password refused after change");
            Check(Post(s.Http, "internal/v1/auth/login", new { name = "webapiuser", password = "web secret 2" }).StatusCode == HttpStatusCode.OK,
                  "new password accepted");

            Check(Post(s.Http, $"internal/v1/accounts/{accountId}/password/reset", new { newPassword = "web secret 3" }).StatusCode == HttpStatusCode.OK,
                  "reset password: 200");
            Check(Post(s.Http, "internal/v1/auth/login", new { name = "webapiuser", password = "web secret 3" }).StatusCode == HttpStatusCode.OK,
                  "reset password can log in");
            Check(Post(s.Http, $"internal/v1/accounts/{accountId}/sessions/revoke", new { }).StatusCode == HttpStatusCode.OK,
                  "revoke sessions: 200");

            var status = s.Http.GetAsync("internal/v1/status").Result;
            var statusJson = Json(status);
            Check(status.StatusCode == HttpStatusCode.OK
                  && statusJson.GetProperty("data").GetProperty("playersOnline").GetInt32() == 0
                  && statusJson.GetProperty("data").GetProperty("registrationOpen").GetBoolean(),
                  "status reports zero online players and registration open");

            var factions = s.Http.GetAsync("internal/v1/factions").Result;
            var factionJson = Json(factions);
            Check(factions.StatusCode == HttpStatusCode.OK
                  && factionJson.GetProperty("data").GetProperty("factions").GetArrayLength() == 6,
                  "faction summary always has six rows");
            Check(s.Http.GetAsync("internal/v1/guilds").Result.StatusCode == HttpStatusCode.OK, "guild directory: 200");
            Check(s.Http.GetAsync("internal/v1/online?page=1&limit=10").Result.StatusCode == HttpStatusCode.OK, "online players: 200");
        }
        finally { Stop(s); }
    }

    private static void AdminManagement()
    {
        var s = Start();
        try
        {
            var admin = NewAccount(s, "apiadmin", "ApiAdmin", AccountLevel.Admin);
            var gm = NewAccount(s, "apigm", "ApiGameMaster", AccountLevel.GameMaster);
            var otherGm = NewAccount(s, "apigm2", "ApiGameMasterTwo", AccountLevel.GameMaster);
            var player = NewAccount(s, "apiplayer", "ApiPlayer", AccountLevel.Player);

            var playerList = s.Http.GetAsync($"internal/v1/admin/accounts?actorId={player.Id}").Result;
            Check(playerList.StatusCode == HttpStatusCode.Forbidden && ErrorCode(playerList) == "STAFF_REQUIRED",
                "a Player account cannot list the account administration data");

            var list = s.Http.GetAsync($"internal/v1/admin/accounts?actorId={admin.Id}&q=apiplayer&limit=10").Result;
            var listJson = Json(list);
            Check(list.StatusCode == HttpStatusCode.OK && listJson.GetProperty("data").GetProperty("total").GetInt32() == 1
                  && listJson.GetProperty("data").GetProperty("accounts")[0].GetProperty("characters")[0].GetProperty("name").GetString() == "ApiPlayer",
                "search finds an account by its character name");

            var self = Post(s.Http, $"internal/v1/admin/accounts/{admin.Id}/ban",
                new { actorId = admin.Id, durationMinutes = 60, permanent = false });
            Check(self.StatusCode == HttpStatusCode.Forbidden && ErrorCode(self) == "ADMIN_HIERARCHY",
                "an administrator cannot manage their own account");

            var local = Post(s.Http, $"internal/v1/admin/accounts/{Account.LocalId}/ban",
                new { actorId = admin.Id, durationMinutes = 60, permanent = false });
            Check(local.StatusCode == HttpStatusCode.Forbidden && ErrorCode(local) == "ADMIN_HIERARCHY",
                "the local account cannot be managed through the admin API");

            var gmPeer = Post(s.Http, $"internal/v1/admin/accounts/{otherGm.Id}/ban",
                new { actorId = gm.Id, durationMinutes = 60, permanent = false });
            Check(gmPeer.StatusCode == HttpStatusCode.Forbidden && ErrorCode(gmPeer) == "ADMIN_HIERARCHY",
                "a GameMaster cannot manage another GameMaster");

            var otherAdmin = NewAccount(s, "apiadmin2", "ApiAdminTwo", AccountLevel.Admin);
            var adminPeer = Post(s.Http, $"internal/v1/admin/accounts/{otherAdmin.Id}/ban", new { actorId = admin.Id, durationMinutes = 60 });
            Check(adminPeer.StatusCode == HttpStatusCode.Forbidden && ErrorCode(adminPeer) == "ADMIN_HIERARCHY", "an Admin cannot manage another Admin");

            var missingDuration = Post(s.Http, $"internal/v1/admin/accounts/{gm.Id}/ban", new { actorId = admin.Id });
            Check(missingDuration.StatusCode == HttpStatusCode.BadRequest && ErrorCode(missingDuration) == "BAN_DURATION_REQUIRED",
                "a ban without durationMinutes or permanent is refused");
            var conflict = Post(s.Http, $"internal/v1/admin/accounts/{gm.Id}/ban",
                new { actorId = admin.Id, durationMinutes = 60, permanent = true });
            Check(conflict.StatusCode == HttpStatusCode.BadRequest && ErrorCode(conflict) == "BAN_DURATION_CONFLICT",
                "a timed permanent ban is refused");
            var invalid = Post(s.Http, $"internal/v1/admin/accounts/{gm.Id}/ban",
                new { actorId = admin.Id, durationMinutes = 0, permanent = false });
            Check(invalid.StatusCode == HttpStatusCode.BadRequest && ErrorCode(invalid) == "INVALID_BAN_DURATION",
                "a zero-minute ban is refused");

            var banned = Post(s.Http, $"internal/v1/admin/accounts/{gm.Id}/ban",
                new { actorId = admin.Id, durationMinutes = 60, permanent = false, reason = "api test ban" });
            var bannedJson = Json(banned);
            Check(banned.StatusCode == HttpStatusCode.OK
                  && bannedJson.GetProperty("data").GetProperty("permanent").GetBoolean() == false
                  && bannedJson.GetProperty("data").GetProperty("bannedUntil").ValueKind == JsonValueKind.String
                  && s.Host.Characters.FindAccount(gm.Id) is { BanReason: "api test ban", BannedUntil: not null },
                "an Admin can ban a GameMaster for a limited time with a reason");
            var inactive = s.Http.GetAsync($"internal/v1/admin/accounts?actorId={gm.Id}").Result;
            Check(inactive.StatusCode == HttpStatusCode.Forbidden && ErrorCode(inactive) == "STAFF_INACTIVE",
                "a banned staff actor cannot use the admin API");

            var unbanned = Post(s.Http, $"internal/v1/admin/accounts/{gm.Id}/unban", new { actorId = admin.Id });
            Check(unbanned.StatusCode == HttpStatusCode.OK
                  && s.Host.Characters.FindAccount(gm.Id) is { BannedUntil: null, BanReason: "", LockedUntil: null, FailedLogins: 0 },
                "unban clears the ban and login lock state");

            var locked = s.Host.Characters.FindAccount(gm.Id)! with { LockedUntil = DateTime.UtcNow.AddMinutes(5), FailedLogins = 3 };
            s.Host.Characters.UpdateAccount(locked);
            var lockedActor = s.Http.GetAsync($"internal/v1/admin/accounts?actorId={gm.Id}").Result;
            Check(lockedActor.StatusCode == HttpStatusCode.Forbidden && ErrorCode(lockedActor) == "STAFF_INACTIVE",
                "a locked staff actor cannot use the admin API");
            s.Host.Characters.UpdateAccount(locked with { LockedUntil = null, FailedLogins = 0 });

            var permanent = Post(s.Http, $"internal/v1/admin/accounts/{player.Id}/ban",
                new { actorId = admin.Id, permanent = true, reason = "permanent api test" });
            Check(permanent.StatusCode == HttpStatusCode.OK
                  && Json(permanent).GetProperty("data").GetProperty("permanent").GetBoolean()
                  && Json(permanent).GetProperty("data").GetProperty("bannedUntil").ValueKind == JsonValueKind.Null
                  && s.Host.Characters.FindAccount(player.Id)?.BannedUntil == DateTime.MaxValue,
                "permanent ban requires permanent=true and stores DateTime.MaxValue");
            Check(Post(s.Http, $"internal/v1/admin/accounts/{player.Id}/unban", new { actorId = admin.Id }).StatusCode == HttpStatusCode.OK,
                "the permanent test ban is removed");

            var characterId = s.Host.Characters.FindAccount("apiplayer") is { } found
                ? s.Host.Characters.List(found.Id).Single().Id : Guid.Empty;
            var details = s.Http.GetAsync($"internal/v1/admin/characters/{characterId}?actorId={admin.Id}").Result;
            Check(details.StatusCode == HttpStatusCode.OK
                  && Json(details).GetProperty("data").GetProperty("accountLevel").GetString() == "Player"
                  && Json(details).GetProperty("data").GetProperty("character").GetProperty("name").GetString() == "ApiPlayer",
                "an Admin can read a character's account and game details");
        }
        finally { Stop(s); }
    }
}
