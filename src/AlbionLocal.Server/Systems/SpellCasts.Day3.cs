using System.Globalization;
using System.Numerics;
using System.Xml.Linq;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;

namespace AlbionLocal.Server.Systems;

public static partial class SpellCasts
{
    /// <summary>
    /// Day 3's carried-object and decorative-money effects: dropcarriableobject drops what the caster carries, setcarriable takes a
    /// carriables.xml type and rarity (the TEST_SET_CARRIABLE spell), and silverspawn places the vanity armours' silver piles.
    /// </summary>
    private static void Carried(SpellContext c, SpellTemplate spell, XElement node)
    {
        if (c.Caster is not Player p || p.Map is not { } map) return;
        switch (node.Name.LocalName)
        {
            case "dropcarriableobject":
                p.World.Carriables.Lose(p, $"the {spell.Name} effect");
                break;
            case "setcarriable":
                var type = p.World.Smugglers.Data?.Carriable((string?)node.Attribute("type") ?? "");
                if (type is null) return;
                var maxRarity = type.Rarities.Count == 0 ? 0 : type.Rarities.Keys.Max();
                var rarity = Math.Clamp(AttributeInt(node, "rarity"), 0, maxRarity);
                p.World.Carriables.Take(p, type, (byte)rarity);
                break;
            case "silverspawn":
                Silver(c, spell, node, map);
                break;
        }
    }

    private static void Silver(SpellContext c, SpellTemplate spell, XElement node, Map map)
    {
        if (c.Caster is not Player p) return;
        var amount = Math.Max(0, AttributeInt(node, "amount"));
        if (amount == 0) return;
        var piles = Math.Clamp(AttributeInt(node, "numberofpiles", 1), 1, 20);
        var minimum = Math.Max(1, AttributeInt(node, "minsilverperpile", 1));
        var each = Math.Max(minimum, (int)Math.Ceiling(amount / (double)piles));
        var radius = Math.Max(0, SpellTemplate.Float(node, "effectradius"));
        var origin = c.Point;
        for (var i = 0; i < piles; i++)
        {
            var angle = 2 * Math.PI * i / piles;
            var at = origin + new Vector2((float)Math.Sin(angle) * radius, (float)Math.Cos(angle) * radius);
            var spawn = SmugglerSpawn.At(map.Cluster, map.CustomSpawns++, "", at, 0, "silver");
            var pile = new SilverPile(p.World.ObjectIds.Next(), spawn, at, p.Id, spell.Name, each, 1, p.Character.Id,
                p.World.GameNow, 0, SilverPile.FromPlayer);
            map.AddObject(pile);
        }
        Log.Info("world", string.Create(CultureInfo.InvariantCulture,
            $"'{p.Character.Name}' scatters {piles} silver pile(s) of {each} by {spell.Name} at {origin}"));
    }

    private static int AttributeInt(XElement node, string name, int fallback = 0) =>
        int.TryParse((string?)node.Attribute(name), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
