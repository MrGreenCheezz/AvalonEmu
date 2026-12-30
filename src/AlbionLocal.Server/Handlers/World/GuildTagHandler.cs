using AlbionLocal.Photon;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Network;

/// <summary>
/// The guild window's roles page (analysis/work/guild-vault/SPEC.md §3; the rules in Systems/Guilds.Tags.cs): the requests without a response
/// class get no answer, the new table (GuildFullAccessTagsUpdated 349) goes to every member. A refused change sends the asker the table as it
/// is, so what its client changed ahead goes back.
/// </summary>
public sealed partial class WorldSession
{
    private AlbionResponse? TagChange(OperationCodes op, Func<Entities.Player, string?> change)
    {
        if (Player is not { } player || change(player) is not { } why) return null;
        Log.Info(Name, $"'{player.Character.Name}' {op} refused: {why}");
        if (world.Guilds.Of(player.Character.Id) is { } g) SendEvent(Systems.Guilds.Tags(g));
        return null;
    }

    /// <summary>CreateGuildAccessTag (op 324, rl {0 name, 1 icon, 2 colour, 3 public}).</summary>
    [Handles(OperationCodes.CreateGuildAccessTag, Status = SessionStatus.InWorld)]
    private AlbionResponse? CreateGuildAccessTag(CreateGuildAccessTagRequest req) =>
        TagChange(OperationCodes.CreateGuildAccessTag, p => world.Guilds.CreateTag(p, req.iy, req.iz, req.i0, req.i1));

    /// <summary>DeleteGuildAccessTag (op 325, rt {0 tag}).</summary>
    [Handles(OperationCodes.DeleteGuildAccessTag, Status = SessionStatus.InWorld)]
    private AlbionResponse? DeleteGuildAccessTag(DeleteGuildAccessTagRequest req) =>
        TagChange(OperationCodes.DeleteGuildAccessTag, p => world.Guilds.DeleteTag(p, req.jh));

    /// <summary>RenameGuildAccessTag (op 326, zx {0 Guid, 1 Guid, 2 name}): the guild and the tag, in either place [infer: the window does not send it].</summary>
    [Handles(OperationCodes.RenameGuildAccessTag, Status = SessionStatus.InWorld)]
    private AlbionResponse? RenameGuildAccessTag(RenameGuildAccessTagRequest req) =>
        TagChange(OperationCodes.RenameGuildAccessTag, p => world.Guilds.UpdateTag(p, world.Guilds.Of(p.Character.Id)?.Tag(req.zk) is null ? req.zl : req.zk, req.zm));

    /// <summary>FlagGuildAccessTagGuildPermission (op 327, s2 {0 tag, 1 permission, 2 on, 3 the right itself or passing it on}).</summary>
    [Handles(OperationCodes.FlagGuildAccessTagGuildPermission, Status = SessionStatus.InWorld)]
    private AlbionResponse? FlagGuildAccessTagGuildPermission(FlagGuildAccessTagGuildPermissionRequest req) =>
        TagChange(OperationCodes.FlagGuildAccessTagGuildPermission, p => world.Guilds.SetTagPermission(p, req.lt, req.lu, req.lv, req.lw));

    /// <summary>
    /// ModifyGuildAccessTagEditors (op 330, xx {0 tag, 1 editors, 2 assigners}): afi {0 Guids, 1 names, 2 masks} of the tag's editors [infer: what
    /// the client reads of it is not traced; the table carries the change]; refused: rc 1 with empty arrays.
    /// </summary>
    [Handles(OperationCodes.ModifyGuildAccessTagEditors, Status = SessionStatus.InWorld)]
    private AlbionResponse? ModifyGuildAccessTagEditors(ModifyGuildAccessTagEditorsRequest req)
    {
        Game.GuildTag? tag = null;
        TagChange(OperationCodes.ModifyGuildAccessTagEditors, p => world.Guilds.SetTagEditors(p, req.vz, req.v0, req.v1, out tag));
        if (tag is null || world.Guilds.Of(Player!.Character.Id) is not { } g) return new ModifyGuildAccessTagEditorsResponse { ReturnCode = Systems.Guilds.Refused }.FillEmpty();
        var editors = tag.Editors.Select(g.Tag).OfType<Game.GuildTag>().ToList();
        return new ModifyGuildAccessTagEditorsResponse { aw6 = [.. editors.Select(t => t.Id)], aw7 = [.. editors.Select(t => t.Name)], aw8 = [.. editors.Select(t => t.Mask)] };
    }

    /// <summary>RequestPublicAccessTags (op 331, aab {0 guild name}): ait {0 Guids, 1 names, 2 icons, 3 colours}; an unknown guild rc 1 with empty arrays.</summary>
    [Handles(OperationCodes.RequestPublicAccessTags, Status = SessionStatus.InWorld)]
    private AlbionResponse? RequestPublicAccessTags(RequestPublicAccessTagsRequest req) =>
        world.Guilds.PublicTags(req.aam) is { } tags
            ? new RequestPublicAccessTagsResponse
            {
                bla = [.. tags.Select(t => t.Id)], blb = [.. tags.Select(t => t.Name)], blc = [.. tags.Select(t => t.Icon)], bld = [.. tags.Select(t => t.Colour)],
            }
            : new RequestPublicAccessTagsResponse { ReturnCode = Systems.Guilds.Refused }.FillEmpty();

    /// <summary>ChangeAccessTagPublicFlag (op 332, p7 {0 tag, 1 public}).</summary>
    [Handles(OperationCodes.ChangeAccessTagPublicFlag, Status = SessionStatus.InWorld)]
    private AlbionResponse? ChangeAccessTagPublicFlag(ChangeAccessTagPublicFlagRequest req) =>
        TagChange(OperationCodes.ChangeAccessTagPublicFlag, p => world.Guilds.SetTagPublic(p, req.d5, req.d6));

    /// <summary>UpdateGuildAccessTag (op 333, ab6 {0 tag, 1 name, 2 icon, 3 colour, 4 public}).</summary>
    [Handles(OperationCodes.UpdateGuildAccessTag, Status = SessionStatus.InWorld)]
    private AlbionResponse? UpdateGuildAccessTag(UpdateGuildAccessTagRequest req) =>
        TagChange(OperationCodes.UpdateGuildAccessTag, p => world.Guilds.UpdateTag(p, req.ahe, req.ahf, req.ahg ?? "", req.ahh, req.ahi));
}
