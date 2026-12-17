using AlbionLocal.Server.Protocol;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Game;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The form a unit is in: the entry and sub-effect of its list that gave it, the item the spell came from (the shapeshifter's staff; null for a
/// polymorph) and that item's power, which the form's numbers grow by.
/// </summary>
public sealed record ShapeState(Shape Shape, ActiveSpell Entry, SubEffect Sub, Item? Source, double ItemPower)
{
    /// <summary>A polymorph (cceffect): the look, and the spells out of reach; the stats stay the unit's own.</summary>
    public bool Cc => Sub.CcType is not null;
}

/// <summary>
/// The shapeshifter's forms and the polymorphs (transformation; spell-check SPEC §2.29). Every client that knows the unit is told with
/// Transformation (547) and TransformationEnd (548), which alone change its look, its spell buttons and its character window. While a player is in a
/// full form (the client's a4i, cpz.d 0x180BDC340):
/// <list type="bullet">
/// <item>its health, energy, armour, resistances and bonuses are the form's at the staff's item power, plus the buffs in force; the worn items
/// give none (<see cref="Stats"/>, <see cref="Defense"/>, <see cref="Worn"/>);</item>
/// <item>it strikes with the form's auto-attack (<see cref="Weapon"/>);</item>
/// <item>the form's passives are on and the staff's off ("in human form", their texts); the other items' triggers stay [assume], their plain
/// buffs do not count, a carry load's excepted (<see cref="Passives"/>).</item>
/// </list>
/// In any form the spells of the equipment (slots 0-5) are out of reach and the form's own (<see cref="Shape.FirstSlot"/>+) in their place; the
/// potion and the food stay. The client keeps the form's slots filled from the staff in the hand, in the form or not (ct4.c 0x1809B0C90): so do
/// the cooldowns here (<see cref="Slots"/>). In a form no mounting (the client's cyk.u). Touched only under <see cref="World.Sync"/>.
/// </summary>
public static class Shapes
{
    private const int Slots0 = Shape.FirstSlot + Shape.SlotCount;

    /// <summary>The full form <paramref name="p"/> is in; null = its own body (a polymorph too: only the look changes).</summary>
    internal static ShapeState? Full(Player p) => p.Effects.Shape is { Shape.Full: true, Cc: false } s ? s : null;

    /// <summary>The form the staff in the hand of <paramref name="p"/> turns it into: the transformation of one of its three weapon spells.</summary>
    private static Shape? Held(Player p, int[] own)
    {
        if (p.World.Shapes is not { } shapes || p.World.Spells is not { } spells) return null;
        for (var i = 0; i < Math.Min(3, own.Length); i++)
            if (spells.Template(own[i]) is { } spell)
                foreach (var node in spell.Effects)
                    if (node.Name.LocalName == "transformation" && shapes.Find((string?)node.Attribute("type")) is { } shape) return shape;
        return null;
    }

    /// <summary>The spell ids of <paramref name="p"/> by CharacterSpellSlot: its equipment's (<see cref="Network.WorldSession.SpellSlots"/>), with the form's in the transformation slots when it has one.</summary>
    public static int[] Slots(Player p)
    {
        var own = p.Session.SpellSlots(p.Inventory);
        if ((p.Effects.Shape?.Shape ?? Held(p, own)) is not { } shape) return own;
        var slots = new int[Slots0];
        Array.Fill(slots, -1);
        own.CopyTo(slots, 0);
        for (var i = 0; i < Shape.SlotCount; i++)
            if (p.World.Spells?.Template(shape.Spells[i]) is { } spell) slots[Shape.FirstSlot + i] = spell.Id;
        return slots;
    }

    /// <summary>Whether <paramref name="p"/> can not use <paramref name="slot"/> in the body it has: the equipment's in a form, a form's out of it.</summary>
    internal static bool OutOfReach(Player p, int slot) =>
        p.Effects.Shape is null ? slot is >= Shape.FirstSlot and < Slots0 : slot is >= 0 and < Shape.SlotCount;

    /// <summary>The gear slots of <paramref name="slots"/> within reach now: the equipment's 0-5, or the form's.</summary>
    internal static IEnumerable<int> Usable(Player p, int[] slots) =>
        p.Effects.Shape is null ? Enumerable.Range(0, Shape.SlotCount) : Enumerable.Range(Shape.FirstSlot, Math.Max(0, slots.Length - Shape.FirstSlot));

    // ---- the numbers of a full form ----

    /// <summary>The bars of <paramref name="own"/> (the mount's kept) with the form's: its values at the item power, health and energy rounded as ever.</summary>
    internal static CharacterStats Stats(World world, ShapeState s, CharacterStats own)
    {
        var p = world.GameData?.Progressions.GetValueOrDefault(Shape.Section) ?? new ItemPowerProgression(1, 1);
        float At(string attribute, double progression, double fallback) => (float)s.Shape.At(attribute, progression, s.ItemPower, fallback);
        return own with
        {
            MaxHealth = MathF.Round(At("hitpointsmax", p.HitPoints, 1000), MidpointRounding.AwayFromZero), HealthRegen = At("hitpointsregeneration", p.HitPoints, 1),
            MaxEnergy = MathF.Round(At("energymax", p.Energy, 100), MidpointRounding.AwayFromZero), EnergyRegen = At("energyregeneration", p.Energy, 5),
        };
    }

    internal static DefenseStats Defense(World world, ShapeState s)
    {
        var p = world.GameData?.DefenseProgressions.GetValueOrDefault(Shape.Section) ?? DefenseProgression.Default;
        double At(string attribute, double progression) => s.Shape.At(attribute, progression, s.ItemPower);
        return new DefenseStats(At("physicalarmor", p.Armor), At("magicresistance", p.Armor), At("crowdcontrolresistance", p.Ccr),
            At("bonusdefensevsmobs", p.DefenseVsMobs), At("bonusdefensevsplayers", p.DefenseVsPlayers));
    }

    /// <summary>A bonus attribute of the form (physicalspelldamagebonus, bonusccdurationvsplayers, healbonus, threatbonus, …), in place of the worn items'.</summary>
    internal static double Worn(World world, ShapeState s, string attribute) =>
        s.Shape.At(attribute, world.GameData?.BonusProgressions.GetValueOrDefault(Shape.Section)?.GetValueOrDefault(attribute, 1) ?? 1, s.ItemPower);

    /// <summary>The form's auto-attack: its damage grows with the staff's item power by the transformation section.</summary>
    internal static Combat.Weapon Weapon(World world, ShapeState s) =>
        new(null, s.Shape.Number("attackdamagescaled"), s.Shape.Number("attackspeed", 1), s.Shape.Number("attackrange", 2), s.Shape.AttackType,
            s.Shape.Number("attackdamagetimefactor", 1), s.ItemPower, world.GameData?.CombatProgressions.GetValueOrDefault(Shape.Section))
        { Series = s.Shape.Attacks, ProjectileSpeed = s.Shape.ProjectileSpeed };

    // ---- taking on and losing one ----

    /// <summary>
    /// Brings <paramref name="unit"/>'s form in line with the transformation that is in force on it, the latest when there are more (a polymorph of a
    /// shapeshifter: its own form is back after it): TransformationEnd for the one that is over, Transformation for the new one, to every client that
    /// knows the unit. Called with each change of the list (<see cref="SpellEffects.Send"/>, <see cref="SpellEffects.Refresh"/>); the caller works the
    /// stats out again. A cast or channel of the form's own spells ends with it.
    /// </summary>
    internal static void Sync(World world, IUnit unit)
    {
        if (unit.Effects.Shape is null && unit.Effects.Count == 0 || world.Shapes is not { } shapes) return;
        var now = world.GameNow;
        ActiveSpell? entry = null;
        SubEffect? sub = null;
        foreach (var (s, x) in unit.Effects.On(now))
            if (x.Tag == "transformation" && shapes.Find((string?)x.Node.Attribute("type")) is not null) (entry, sub) = (s, x);
        var old = unit.Effects.Shape;
        if (old?.Entry == entry && old?.Sub == sub) return;
        if (old is not null)
        {
            unit.Effects.Shape = null;
            unit.SendAround(new TransformationEndEvent { ddn = unit.Id, d63 = old.Shape.Id });
        }
        if (entry is not null)
        {
            var source = unit is Player q && entry.Caster == q.Id && sub!.CcType is null ? q.Inventory.Equipment[0] : null;
            unit.Effects.Shape = new ShapeState(shapes.Find((string?)sub!.Node.Attribute("type"))!, entry, sub, source, source is null ? 0 : Combat.ItemPower((Player)unit, source));
            unit.SendAround(Event(unit)!);
        }
        Log.Debug("combat", $"#{unit.Id} form: {old?.Shape.Name ?? "its own"} -> {unit.Effects.Shape?.Shape.Name ?? "its own"}");
        if (unit is not Player p) return;
        p.Combat.LastCombo = 0; // another weapon's series
        if (p.Combat.Cast is { } cast && OutOfReach(p, cast.Slot)) SpellCasts.Cancel(p, cast, interrupted: true);
        if (p.Combat.Channel is { } channel && OutOfReach(p, channel.Slot)) SpellCasts.EndChannel(p, SpellCasts.ChannelEnd.Interrupted);
    }

    /// <summary>
    /// Transformation (547, a1z) {0 unit, 1 the form's id, 2 the item power, 3 whether an item gave it, 4 cceffect, 5 that item's EquipmentSlot}: what a
    /// client needs of <paramref name="unit"/>'s form, also one that has just got its NewCharacter; null without one.
    /// </summary>
    internal static TransformationEvent? Event(IUnit unit) => unit.Effects.Shape is not { } s ? null
        : new TransformationEvent { ddn = unit.Id, d64 = s.Shape.Id, d65 = (float)s.ItemPower, d66 = s.Source is not null, d67 = s.Cc };

    /// <summary>The staff a form came from has left the hand (bindtoitem): back to the own body.</summary>
    internal static void Unequipped(Player p)
    {
        if (p.Effects.Shape is not { Source: { } staff } shape || p.Inventory.Equipment[0]?.Id == staff.Id) return;
        if (!SpellEffects.Remove(p.World, p, s => s == shape.Entry)) return;
        SpellEffects.Send(p.World, p);
    }
}
