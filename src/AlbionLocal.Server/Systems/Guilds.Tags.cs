using AlbionLocal.Photon;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The access tags of a guild (analysis/work/guild-vault/SPEC.md §3, the guild window's roles page): made (324), changed (333, 326, 332), deleted
/// (325), their GuildPermission bits switched (327), who may give and change them (330) and given to members beside their role (328/329).
/// The client checks every right itself first and shows its own error; a refusal here changes nothing. After each change every member gets the
/// whole table (349) and the guild is saved.
/// </summary>
public sealed partial class Guilds
{
    /// <summary>The longest name and icon of a tag [assume: the client's input limits are not traced].</summary>
    public const int TagNameLength = 32, TagIconLength = 64;

    /// <summary>A name a tag may have: 1-32 characters without the client's own marks ('@' localises, ';' splits a log row, '|' an access right's text).</summary>
    public static bool ValidTagName(string name) =>
        name.Length is > 0 and <= TagNameLength && name[0] != '@' && !name.Any(ch => char.IsControl(ch) || ch is ';' or '|');

    private static bool NameFree(Guild g, string name, GuildTag? own = null) =>
        !g.AccessTags.Any(t => t != own && string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The guild, member and tag of an edit; <c>Why</c> = the refusal (no guild, no such tag, not an editor of it).</summary>
    private (Guild G, GuildMember Me, GuildTag Tag, string? Why) Editable(Player p, Guid id)
    {
        if (Of(p.Character.Id) is not { } g || g.Find(p.Character.Id) is not { } me) return (null!, null!, null!, "in no guild");
        if (g.Tag(id) is not { } tag) return (g, me, null!, $"guild '{g.Name}' has no tag {id}");
        return (g, me, tag, g.MayEdit(me, tag) ? null : $"no right to edit '{tag.Name}'");
    }

    private void TagsChanged(Guild g, string what)
    {
        SendTo(g, Tags(g));
        Save(g);
        world.GuildVaults.RightsChanged();
        Log.Info("guild", $"guild '{g.Name}': {what}");
    }

    /// <summary>
    /// CreateGuildAccessTag (324 {0 name, 1 icon, 2 colour, 3 public}): needs CREATE_ACCESSTAGS, a free valid name and room (20 tags, the role
    /// tags included). It starts without a right; the maker's tags with CREATE_ACCESSTAGS may edit and give it [choice: else only the guild
    /// master could use what another member made]. Returns the refusal, null = made.
    /// </summary>
    public string? CreateTag(Player p, string? name, string? icon, int colour, bool isPublic)
    {
        if (Of(p.Character.Id) is not { } g || g.Find(p.Character.Id) is not { } me) return "in no guild";
        if (!g.Has(me, GuildRoles.CreateTags)) return "no CREATE_ACCESSTAGS right";
        if (g.AccessTags.Count >= GuildRoles.MaxTags) return $"{GuildRoles.MaxTags} tags already";
        var clean = (name ?? "").Trim();
        if (!ValidTagName(clean) || !NameFree(g, clean)) return $"the name '{clean}' is not allowed or taken";
        var makers = g.Held(me).Where(t => t.Id != g.MasterTag && (t.Mask & GuildRoles.CreateTags) != 0).Select(t => t.Id).ToList();
        g.AccessTags.Add(new GuildTag
        {
            Id = Guid.NewGuid(), Name = clean, Icon = Cut(icon, TagIconLength), Colour = colour, Public = isPublic, Editors = makers, Assigners = [.. makers],
        });
        TagsChanged(g, $"'{me.Name}' makes the access tag '{clean}'");
        return null;
    }

    /// <summary>
    /// UpdateGuildAccessTag (333 {0 tag, 1 name, 2 icon, 3 colour, 4 public}) and RenameGuildAccessTag (326, the name only: the others null) by an
    /// editor of the tag. An unchanged name always stands (a role's localisation key); the GUILDMASTER tag keeps its name.
    /// </summary>
    public string? UpdateTag(Player p, Guid id, string? name, string? icon = null, int? colour = null, bool? isPublic = null)
    {
        var (g, me, tag, why) = Editable(p, id);
        if (why is not null) return why;
        var clean = (name ?? "").Trim();
        if (clean != tag.Name && (tag.Id == g.MasterTag || !ValidTagName(clean) || !NameFree(g, clean, tag))) return $"the name '{clean}' is not allowed or taken";
        (tag.Name, tag.Icon, tag.Colour, tag.Public) = (clean, icon is null ? tag.Icon : Cut(icon, TagIconLength), colour ?? tag.Colour, isPublic ?? tag.Public);
        TagsChanged(g, $"'{me.Name}' changes the access tag '{clean}'");
        return null;
    }

    /// <summary>ChangeAccessTagPublicFlag (332 {0 tag, 1 public}) by an editor of the tag.</summary>
    public string? SetTagPublic(Player p, Guid id, bool isPublic)
    {
        var (g, me, tag, why) = Editable(p, id);
        if (why is not null) return why;
        tag.Public = isPublic;
        TagsChanged(g, $"'{me.Name}' makes the access tag '{tag.Name}' {(isPublic ? "public" : "hidden")}");
        return null;
    }

    /// <summary>
    /// DeleteGuildAccessTag (325 {0 tag}) by an editor of it, never the GUILDMASTER's. Its holders lose it; a deleted role tag makes the members
    /// of that role RECRUITs (104 kind 4) and the role can no longer be given.
    /// </summary>
    public string? DeleteTag(Player p, Guid id)
    {
        var (g, me, tag, why) = Editable(p, id);
        if (why is not null) return why;
        if (tag.Id == g.MasterTag) return "the guild master's tag stays";
        g.AccessTags.Remove(tag);
        foreach (var t in g.AccessTags)
        {
            t.Assigners.Remove(id);
            t.Editors.Remove(id);
        }
        foreach (var m in g.Members) m.OwnTags.Remove(id);
        if (Array.IndexOf(g.Tags, id) is >= 0 and var index)
            foreach (var m in g.Members.Where(m => m.Role == GuildRoles.TagRoles[index] && m.Role != GuildRole.Recruit).ToList())
            {
                m.Role = GuildRole.Recruit;
                SendTo(g, PlayerUpdate(m, KindRole));
            }
        TagsChanged(g, $"'{me.Name}' deletes the access tag '{tag.Name}'");
        return null;
    }

    /// <summary>
    /// FlagGuildAccessTagGuildPermission (327 {0 tag, 1 the permission bit, 2 on, 3 true = the right itself (349 key 5), false = passing it on
    /// (key 6)}): by an editor of the tag who may pass that right on (TagEditMatrixButton 0x180f20fc0). The GUILDMASTER tag always has all.
    /// </summary>
    public string? SetTagPermission(Player p, Guid id, long permission, bool on, bool right)
    {
        var (g, me, tag, why) = Editable(p, id);
        if (why is not null) return why;
        if (tag.Id == g.MasterTag) return "the guild master's tag keeps every right";
        if (permission <= 0 || (permission & GuildRoles.All) != permission || !long.IsPow2(permission)) return $"no permission {permission}";
        if ((g.PassOn(me) & permission) == 0) return $"may not pass on the permission {permission}";
        if (right) tag.Mask = on ? tag.Mask | permission : tag.Mask & ~permission;
        else tag.Second = on ? tag.Second | permission : tag.Second & ~permission;
        TagsChanged(g, $"'{me.Name}' switches the permission {permission} {(right ? "" : "to pass on ")}of '{tag.Name}' {(on ? "on" : "off")}");
        return null;
    }

    /// <summary>ModifyGuildAccessTagEditors (330 {0 tag, 1 the editor tags, 2 the assigner tags}) by an editor of the tag; unknown tags are left out.</summary>
    public string? SetTagEditors(Player p, Guid id, Guid[]? editors, Guid[]? assigners, out GuildTag? changed)
    {
        changed = null;
        var (g, me, tag, why) = Editable(p, id);
        if (why is not null) return why;
        if (tag.Id == g.MasterTag) return "only the guild master hands the guild over";
        List<Guid> Known(Guid[]? ids) => [.. (ids ?? []).Distinct().Where(i => i != g.MasterTag && g.Tag(i) is not null)];
        (tag.Editors, tag.Assigners) = (Known(editors), Known(assigners));
        changed = tag;
        TagsChanged(g, $"'{me.Name}' sets who edits ({tag.Editors.Count} tag(s)) and gives ({tag.Assigners.Count} tag(s)) '{tag.Name}'");
        return null;
    }

    /// <summary>RequestPublicAccessTags (331 {0 guild name}): the public tags of any guild, for the access rights of the asker's own things; null = no such guild.</summary>
    public List<GuildTag>? PublicTags(string? guild) => Enabled && Find(guild) is { } g ? [.. g.AccessTags.Where(t => t.Public)] : null;

    /// <summary>One of the guild's own tags given to <paramref name="target"/> (328) or taken (329) by <paramref name="by"/> (<see cref="Guild.CanAssign"/>); its role stays.</summary>
    private bool GiveTag(Guild g, GuildMember by, GuildMember target, GuildTag tag, bool give)
    {
        if (!g.CanAssign(by, tag, target)) return false;
        if (give == target.OwnTags.Contains(tag.Id)) return give; // held already; or nothing to take
        if (give) target.OwnTags.Add(tag.Id);
        else target.OwnTags.Remove(tag.Id);
        if (give) AddLog(g, GuildLogType.Event, GuildLogReason.AssignedRole, by.Name, $"{target.Name};{tag.Name}");
        TagsChanged(g, $"'{by.Name}' {(give ? "gives" : "takes")} '{target.Name}' the access tag '{tag.Name}'");
        return true;
    }
}
