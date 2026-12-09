using AlbionLocal.Server.Network;
using AlbionLocal.Server.Protocol;
using AlbionLocal.Server.Systems;
using static AlbionLocal.SelfTest.AlbionTests;
using static AlbionLocal.SelfTest.CombatTest;
using UnlockType = AlbionLocal.Server.Data.VanityCatalog.UnlockType;

namespace AlbionLocal.SelfTest;

/// <summary>Public issue #22: changing the portrait avatar / ring (ChangeAvatar 148) and the body (ChangeCustomization 388), in Thetford with two players.</summary>
public static class AvatarTest
{
    public static IEnumerable<(string, Action)> All =>
    [
        ("avatar change: free avatar + owned ring applied (148 response, 160 to both), saved (v46), Join keys 3/4 after a rejoin; a locked avatar refused (5922) unchanged", Avatar),
        ("customization change: female look applied (410 to both), saved, Join keys 5-7 after a rejoin; an unowned Buyable hair refused unchanged", Customization),
    ];

    private static void Check(bool cond, string what) => AlbionTests.Check(cond, what);

    private static (FakePeer P, JoinResponse R) Rejoin(QolTest.Zone z, Guid id)
    {
        lock (z.World.Sync) z.A.P.Disconnect();
        var peer = new FakePeer();
        var s = new WorldSession(peer, z.World);
        peer.Disconnected = s.OnDisconnected;
        lock (z.World.Sync) s.OnRequest(Request(new JoinRequest { ss = id }, 1), encrypted: false);
        var r = new JoinResponse();
        AlbionSerializer.FillFields(r, peer.Responses[0].Parameters);
        return (peer, r);
    }

    private static void Avatar()
    {
        using var z = new QolTest.Zone();
        var v = z.World.Vanity;
        var a = z.A.S.Player!;
        var avatar = v.Catalog.Avatars.First(e => e.Name == "AVATAR_05").Number;
        var ring = v.Catalog.Rings.First(e => e.Name == "AVATARRING_TELLAFRIEND");
        var locked = v.Catalog.Avatars.First(e => e.Name == "AVATAR_FAMERANK_01").Number;
        Check(avatar == 4 && ring.Number > 0 && ring.AccountUnlock == ring.Name, $"avatars.xml numbers: AVATAR_05 = 4, {ring.Name} = ring {ring.Number} (needs its vanity unlock)");
        lock (z.World.Sync) v.Grant(a, v.Catalog.All.First(u => u.Type == UnlockType.AvatarRing && u.Name == ring.Name), "test");
        Check(z.World.Social.Invite(a, "Bob").ReturnCode == 0 && z.World.Social.Answer(z.B.S.Player!, a.Character.Id, true).arm,
              "Ann and Bob are friends before Ann changes her portrait");

        int am = z.A.P.Events.Count, bm = z.B.P.Events.Count;
        var r = z.Send(z.A, new ChangeAvatarRequest { d7 = avatar, d8 = ring.Number });
        static bool Is(Dictionary<byte, object?> p, long id, int av, int rg) => L(p, 0) == id && L(p, 1) == av && L(p, 2) == rg;
        Check(r is { ReturnCode: 0 } && L(r.Parameters, 0) == avatar && L(r.Parameters, 1) == ring.Number
              && a.Character is { Template: 4 } c && c.AvatarRing == ring.Number
              && Since(z.A.P, am).Any(e => e.Code == EventCodes.ChangeAvatar && Is(e.P, a.Id, avatar, ring.Number))
              && Since(z.B.P, bm).Any(e => e.Code == EventCodes.ChangeAvatar && Is(e.P, a.Id, avatar, ring.Number))
              && Since(z.B.P, bm).Any(e => e.Code == EventCodes.FriendUpdated && e.P.GetValueOrDefault((byte)0) is byte[] changedId
                  && new Guid(changedId) == a.Character.Id
                  && Convert.ToInt16(e.P.GetValueOrDefault((byte)3)) == avatar
                  && Convert.ToInt16(e.P.GetValueOrDefault((byte)4)) == ring.Number
                  && Convert.ToByte(e.P.GetValueOrDefault((byte)6)) == a.Character.Appearance)
              && a.BuildCreate(DateTime.UtcNow) is { cvz: 4 } nc && nc.cv0 == ring.Number,
              "ChangeAvatar: RC 0 with the values, 160 and FriendUpdated reach Bob, NewCharacter keys 2/3 carry them");
        var stats = z.World.KillHistory.StatsEvents(a, a.Character.Name).OfType<CharacterStatsEvent>().Single();
        Check(stats.dn0 == v.Catalog.Avatars[avatar].Name && stats.don == avatar
              && stats.dop == a.Character.Faction && stats.doq == a.Character.Appearance,
              $"Ann's character stats portrait is the selected {stats.dn0} (avatar {stats.don}, body {stats.doq}, faction {stats.dop})");

        am = z.A.P.Events.Count;
        r = z.Send(z.A, new ChangeAvatarRequest { d7 = locked, d8 = ring.Number });
        Check(r is { ReturnCode: Vanity.AvatarLocked } && L(r.Parameters, 0) == avatar && a.Character.Template == avatar
              && !Since(z.A.P, am).Any(e => e.Code == EventCodes.ChangeAvatar),
              "a locked avatar (AVATAR_FAMERANK_01): RC 5922 with the avatar in force, no event, unchanged");

        lock (z.World.Sync) z.Characters.Save(a.Character.Clone());
        Check(z.Characters.Find(a.Character.Id) is { Template: 4 } saved && saved.AvatarRing == ring.Number, "saved with the character (avatar_ring, schema v46)");
        var (_, join) = Rejoin(z, a.Character.Id);
        Check(join.a8d == avatar && join.a8e == ring.Number, $"after a rejoin Join keys 3/4 are the avatar and ring (got {join.a8d}/{join.a8e})");
    }

    private static void Customization()
    {
        using var z = new QolTest.Zone();
        var a = z.A.S.Player!;
        var female = z.World.GameData!.Looks.Items[1];
        int hair = female.ToList().FindIndex(i => i.Name == "HAIR");
        var buyable = Enumerable.Range(0, female[hair].Meshes.Length).First(m => !female[hair].FreeMeshes.Contains(m));
        int[] meshes = [1, 0, 20, 5], colors = [0, 4, 14, 3];
        Check(female.Count == 4 && hair == 2 && female[hair].FreeMeshes.Contains(20), "HUMAN_FEMALE: FACE, SKIN, HAIR, UNDERWEAR; hair 20 is free");
        Check(z.World.Social.Invite(a, "Bob").ReturnCode == 0 && z.World.Social.Answer(z.B.S.Player!, a.Character.Id, true).arm,
              "Ann and Bob are friends before Ann changes her body");

        int am = z.A.P.Events.Count, bm = z.B.P.Events.Count;
        static bool Is(Dictionary<byte, object?> p, long id, int[] m, int[] c) =>
            L(p, 0) == id && L(p, 1) == 1 && p[2] is int[] gm && gm.SequenceEqual(m) && p[3] is int[] gc && gc.SequenceEqual(c);
        static string Show(object? value) => value is byte[] bytes ? Convert.ToHexString(bytes) : value?.ToString() ?? "null";
        var answer = z.Send(z.A, new ChangeCustomizationRequest { ek = 1, el = meshes, em = colors, en = true });
        Check(answer is { ReturnCode: 0 }, "ChangeCustomization returns RC 0");
        Check(a.Character is { Appearance: 1 } changed
              && changed.Customization.SequenceEqual(meshes) && changed.Clothes.SequenceEqual(colors),
              "ChangeCustomization stores the female body and both arrays");
        Check(Since(z.A.P, am).Any(e => e.Code == EventCodes.CustomizationChanged && Is(e.P, a.Id, meshes, colors)),
              "ChangeCustomization sends 410 to the changed player");
        Check(Since(z.B.P, bm).Any(e => e.Code == EventCodes.CustomizationChanged && Is(e.P, a.Id, meshes, colors)),
              "ChangeCustomization sends 410 to observers");
        var friendUpdates = Since(z.B.P, bm).Where(e => e.Code == EventCodes.FriendUpdated).ToList();
        Check(friendUpdates.Any(e => e.Code == EventCodes.FriendUpdated
                  && e.P.GetValueOrDefault((byte)0) is byte[] changedId
                  && new Guid(changedId) == a.Character.Id
                  && Convert.ToByte(e.P.GetValueOrDefault((byte)6)) == 1),
              $"ChangeCustomization sends FriendUpdated for the female body to observers (got {string.Join("; ",
                  friendUpdates.Select(e => $"id={Show(e.P.GetValueOrDefault((byte)0))}, appearance={Show(e.P.GetValueOrDefault((byte)6))}"))})");
        var rebuilt = a.BuildCreate(DateTime.UtcNow);
        Check(rebuilt is { cv1: 1 } rebuiltBody
              && rebuiltBody.cv2!.SequenceEqual(meshes) && rebuiltBody.cv3!.SequenceEqual(colors),
              "ChangeCustomization NewCharacter keys 4-6 carry the female body");

        am = z.A.P.Events.Count;
        Check(z.Send(z.A, new ChangeCustomizationRequest { ek = 1, el = [1, 0, buyable, 5], em = colors, en = true }) is { ReturnCode: Vanity.Refused }
              && z.Send(z.A, new ChangeCustomizationRequest { ek = 0, el = meshes, em = colors, en = true }) is { ReturnCode: Vanity.Refused }
              && a.Character.Customization.SequenceEqual(meshes) && a.Character.Appearance == 1
              && !Since(z.A.P, am).Any(e => e.Code == EventCodes.CustomizationChanged),
              $"an unowned Buyable hair ({female[hair].Meshes[buyable]}) and male with the 4 female entries: refused, no event, unchanged");

        lock (z.World.Sync) z.Characters.Save(a.Character.Clone());
        var (_, join) = Rejoin(z, a.Character.Id);
        Check(join.a8f == 1 && join.a8g!.SequenceEqual(meshes) && join.a8h!.SequenceEqual(colors), "after a rejoin Join keys 5/6/7 carry the new look");
    }
}
