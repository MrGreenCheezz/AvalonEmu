using System.Xml.Linq;

namespace AlbionLocal.Server.Data;

/// <summary>One swing of a series: factors on the attack's damage, on the attackspeed until the next swing and on the attackdamagetime.</summary>
public readonly record struct AttackStep(double Damage, double Speed, double DamageTime);

/// <summary>
/// &lt;attackvariations attackchaintime&gt; of a weapon (items.xml, 300 weapons) or &lt;AttackVariations&gt; of a mob (mobs.xml, 15 mobs): the
/// swings that follow one another (AttackStart key 2 and Attack key 6 = the index), client-gaps SPEC §4. Read as the client does
/// (btt.c 0x180782AD0, btt.a.h 0x180771050: every factor 1 and a chain time of 1 s when missing). The recording 002835 fits the one-handed
/// staffs' 0.8 / 0.8 / 1.8 in all three: damage 26, 26, 58; the next swing 625, 624 and 1237 ms later (1.35/s × 1.2, 1.2, 0.6); the hit
/// 0.36 s × 0.556 = 200 ms after the swing's start.
/// </summary>
public sealed record AttackSeries(double ChainSeconds, IReadOnlyList<AttackStep> Steps)
{
    public static readonly AttackStep Plain = new(1, 1, 1);

    /// <summary>The swing at <paramref name="combo"/>; <see cref="Plain"/> outside the series.</summary>
    public AttackStep this[int combo] => combo >= 0 && combo < Steps.Count ? Steps[combo] : Plain;

    /// <summary>The series of an item or mob element; null without one.</summary>
    internal static AttackSeries? Read(XElement owner, NumberReader numbers, string name)
    {
        if (Child(owner, "attackvariations") is not { } list) return null;
        double N(XElement e, string key) => numbers.Num((string?)e.Attribute(key), key, name, 1);
        AttackStep[] steps = [.. list.Elements().Where(e => Is(e, "attack")).Select(a => new AttackStep(N(a, "attackdamagefactor"), N(a, "attackspeedfactor"), N(a, "attackdamagetimefactor")))];
        return steps.Length == 0 ? null : new AttackSeries(N(list, "attackchaintime"), steps);
    }

    /// <summary>&lt;projectile flyspeed&gt; (m/s) of an item or mob element: 20 without the attribute, as the client reads it (bhm.m 0x1806AB230); null without a projectile.</summary>
    internal static float? ProjectileSpeed(XElement owner, NumberReader numbers, string name) =>
        Child(owner, "projectile") is { } p && (float)numbers.Num((string?)p.Attribute("flyspeed"), "flyspeed", name, 20) is > 0 and var speed ? speed : null;

    private static bool Is(XElement e, string name) => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase);

    private static XElement? Child(XElement owner, string name) => owner.Elements().FirstOrDefault(e => Is(e, name));
}
