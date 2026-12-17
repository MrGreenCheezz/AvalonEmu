using System.Xml.Linq;

namespace AlbionLocal.Server.Data;

/// <summary>
/// One form of transformations.xml (spell-check SPEC §2.29): a &lt;transformation&gt; (<see cref="Full"/>: the eight shapeshifter forms, with
/// their own stats, auto-attack, spells and passives) or a &lt;passivetransformation&gt; (the polymorphs: the look alone, and whatever spells it
/// names). Each number has a plain attribute, as it stands, and a "…scaled" one that grows with the item power (gamedata's ItemPowerProgression
/// section "transformation"); the client adds the two up (bft.mw 0x180666FB0, a4i).
/// </summary>
public sealed class Shape
{
    /// <summary>The first CharacterSpellSlot of a form's spells: TransformationMainHand1; up to TransformationShoes, 20.</summary>
    public const byte FirstSlot = 15;

    public const int SlotCount = 6;

    /// <summary>The ItemPowerProgression section the "…scaled" attributes grow by.</summary>
    public const string Section = "transformation";

    public required string Name { get; init; }

    /// <summary>The number the messages use (TransformationEvent key 1): the two characters come before, the mobs after (<see cref="MobTemplate.FirstId"/>).</summary>
    public required short Id { get; init; }

    public required bool Full { get; init; }

    /// <summary>The spells by slot, the first in CharacterSpellSlot <see cref="FirstSlot"/>; null = none there.</summary>
    public required IReadOnlyList<string?> Spells { get; init; }

    public required IReadOnlyList<string> Passives { get; init; }

    public required IReadOnlyDictionary<string, double> Attrs { get; init; }

    public string AttackType { get; init; } = "melee";

    public AttackSeries? Attacks { get; init; }

    public float? ProjectileSpeed { get; init; }

    public double Number(string attribute, double fallback = 0) => Attrs.GetValueOrDefault(attribute, fallback);

    /// <summary><paramref name="attribute"/> at item power <paramref name="ip"/>: the plain value + the scaled one × <paramref name="progression"/>^(IP / 100).</summary>
    public double At(string attribute, double progression, double ip, double fallback = 0) =>
        Number(attribute, fallback) + (Attrs.TryGetValue(attribute + "scaled", out var scaled) ? scaled * Math.Pow(progression, ip / 100) : 0);

    public override string ToString() => Name;
}

/// <summary>transformations.xml (transformations.bin): the forms by name and by the id the messages use. Immutable.</summary>
public sealed class ShapeStore
{
    /// <summary>The ids before the forms: the two &lt;Character&gt; elements share the client's counter with them and the mobs.</summary>
    public const short FirstId = 2;

    private static readonly string[] SlotNames = ["mainhand1", "mainhand2", "offhandormainhand3", "armor", "head", "shoes"];

    private readonly Dictionary<string, Shape> _byName;

    private ShapeStore(IReadOnlyList<Shape> all)
    {
        All = all;
        _byName = all.ToDictionary(s => s.Name, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<Shape> All { get; }

    public Shape? Find(string? name) => name is null ? null : _byName.GetValueOrDefault(name);

    public static ShapeStore Load(GameDataFile file) => Load(file.Root());

    public static ShapeStore Load(XElement root)
    {
        NumberReader numbers = new("transformations.xml");
        var all = new List<Shape>();
        foreach (var e in root.Elements().Where(e => e.Name.LocalName is "transformation" or "passivetransformation"))
        {
            var name = (string?)e.Attribute("uniquename") ?? "";
            var spells = new string?[Shape.SlotCount];
            foreach (var s in e.Element("spells")?.Elements("spell") ?? [])
                if (Array.IndexOf(SlotNames, (string?)s.Attribute("slot")) is >= 0 and var i) spells[i] = (string?)s.Attribute("uniquename");
            all.Add(new Shape
            {
                Name = name, Id = (short)(FirstId + all.Count), Full = e.Name.LocalName == "transformation", Spells = spells,
                Passives = [.. (e.Element("passivespells")?.Elements("passivespell") ?? []).Select(p => (string?)p.Attribute("uniquename")).OfType<string>()],
                Attrs = e.Attributes().Where(a => a.Value.Length > 0 && (char.IsDigit(a.Value[0]) || a.Value[0] == '-'))
                    .ToDictionary(a => a.Name.LocalName, a => numbers.Num(a.Value, a.Name.LocalName, name)),
                AttackType = (string?)e.Attribute("attacktype") ?? "melee",
                Attacks = AttackSeries.Read(e, numbers, name), ProjectileSpeed = AttackSeries.ProjectileSpeed(e, numbers, name),
            });
        }
        return new ShapeStore(all);
    }
}
