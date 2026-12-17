using System.Xml.Linq;
using AlbionLocal.Server.Data;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// How many units an effect reaches at once: those a node's effectarearadius catches, or those that stand in the area that applies the
/// effect (at most its maxeffectareatargets). <paramref name="Min"/> / <paramref name="Max"/>: the area's own targetcountthresholds (0 = the
/// node's, else gamedata's). The default (0 units) is a single-target effect.
/// </summary>
public readonly record struct TargetCount(int Units, int Min = 0, int Max = 0);

/// <summary>
/// AoE escalation (client-gaps SPEC §3): an effect with targetcountvaluebonusfactor (0.08 on 260 damage nodes) is stronger, one with
/// targetcountdurationbonusfactor (stuns, roots, silences, slows) longer, the more units it reaches: × (1 + factor × steps). gamedata
/// &lt;AoeEscalation defaulttargetcountthresholdmin="1" defaulttargetcountthresholdmax="7"&gt;. The client only parses these numbers, the rule
/// is the server's: [infer] steps = the other units beyond min, up to max, so the bonus starts at the third unit (2 targets took the same
/// 312 as one in capture 002835, and their FIREWALL ticks the same 64) and ends at the eighth with + 6 × 0.08 = 48 %.
/// content/combat.json AoeEscalation switches it off.
/// </summary>
public static class AoeEscalation
{
    public const string Value = "targetcountvaluebonusfactor", Duration = "targetcountdurationbonusfactor";

    /// <summary>The factor of <paramref name="node"/>'s value or duration (<paramref name="attribute"/>) on an effect that reaches <paramref name="count"/>; 1 = none.</summary>
    public static double Factor(World world, XElement node, string attribute, TargetCount count)
    {
        if (count.Units < 2 || !world.Combat.AoeEscalation) return 1;
        var bonus = SpellTemplate.Float(node, attribute);
        if (bonus == 0) return 1;
        var (defaultMin, defaultMax) = world.GameData?.AoeEscalation ?? (1, 7);
        int Threshold(string name, int area, int def) => (int)SpellTemplate.Float(node, name) is > 0 and var own ? own : area > 0 ? area : def;
        var min = Threshold("targetcountthresholdmin", count.Min, defaultMin);
        var max = Threshold("targetcountthresholdmax", count.Max, defaultMax);
        return 1 + bonus * Math.Max(0, Math.Min(count.Units - 1, max) - min);
    }

    /// <summary>What an area reaches when it applies its effect: the <paramref name="inside"/> units, with its maxeffectareatargets and thresholds.</summary>
    public static TargetCount OfArea(XElement area, int inside)
    {
        var most = (int)SpellTemplate.Float(area, "maxeffectareatargets");
        return new TargetCount(most > 0 ? Math.Min(inside, most) : inside, (int)SpellTemplate.Float(area, "targetcountthresholdmin"),
            (int)SpellTemplate.Float(area, "targetcountthresholdmax"));
    }
}
