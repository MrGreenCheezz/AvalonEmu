using System.Numerics;
using AlbionLocal.Photon;
using AlbionLocal.Server.Data;
using AlbionLocal.Server.Entities;
using AlbionLocal.Server.Protocol;

namespace AlbionLocal.Server.Systems;

/// <summary>
/// The mobs.xml spells outside the &lt;AI&gt; rotation (stageN spells-bosses, audit item 11; analysis/work/stageN/spells-bosses/SPEC.md §2):
/// the &lt;SpawnSpells&gt; a mob casts on itself when it appears (MOB_IS_BOSS's marker, the traps' invincibility, the hounds' auras), the
/// &lt;DeathSpells&gt; it casts as it dies (the demons' death blasts, the elites' fame buff MOB_ELITE_FAME_BUFF_APPLY, the summoners' adds
/// removal) and the &lt;KillRewardBuff&gt; its threat list gets (the dragons' curse). They run only with World.MobSpells, as the rotation.
/// A cast here is instant: CastSpell {0 mob, 1 target (none for a ground spell), 2 the ground point, 3 spell, 4 = 5 now, 6 counter,
/// 7 0} to its observers, then its effects (<see cref="MobCasts.Execute"/>). Touched only under <see cref="World.Sync"/>.
/// </summary>
public static class MobEvents
{
    /// <summary>The spawn spells of <paramref name="mob"/>, once (the first world tick it has on a map with players).</summary>
    public static void Spawned(World world, Map map, Mob mob)
    {
        mob.SpawnSpellsCast = true;
        if (!world.MobSpells || world.Spells is not { } spells) return;
        foreach (var name in mob.Template.SpawnSpells)
        {
            if (spells.Template(name) is not { } spell)
            {
                Combat.LogOnce("spawnspell:" + name, $"spawn spell {name} of {mob.Template.Name} is not in spells.xml");
                continue;
            }
            var now = world.GameNow;
            MobCasts.Execute(new MobCasts.MobHit(mob, map, spell, 0, mob.Template.AbilityPower, mob, mob.Position, now) { Depth = 1 }, spell);
        }
    }

    /// <summary>
    /// <paramref name="mob"/> died by <paramref name="killer"/>'s hit (<see cref="Combat.Kill"/>, after its AI's death; null: by its own spell, not
    /// <paramref name="byDamage"/>, or by another mob's with nobody fighting it): its death spells at
    /// their targets (self: the mob, a ground spell at its feet; killer; anythreat: a random player of <paramref name="threat"/>, the
    /// threat list before the death cleared it; anyenemy: the nearest valid player; anyfriend: the nearest living mob of its side, <see cref="MobCasts.Kin"/>) that
    /// meet their conditions, then its kill reward buffs on every player of <paramref name="threat"/> still on the map.
    /// </summary>
    public static void Died(World world, Map map, Mob mob, Player? killer, IReadOnlyList<Player> threat, bool byDamage = true)
    {
        if (!world.MobSpells || world.Spells is not { } spells) return;
        var now = world.GameNow;
        foreach (var death in mob.Template.DeathSpells)
        {
            var (name, target) = death;
            if (death.OnlyByDamage && !byDamage) continue;
            if (spells.Template(name) is not { } spell)
            {
                Combat.LogOnce("deathspell:" + name, $"death spell {name} of {mob.Template.Name} is not in spells.xml");
                continue;
            }
            var instigator = death.KillerIsInstigator ? killer : null;
            bool Meets(IUnit u) => MobCasts.Meets(new MobCasts.MobHit(mob, map, spell, 0, mob.Template.AbilityPower, u, mob.Position, now) { Instigator = instigator, Posthumous = true }, death.Node, u);
            var valid = threat.Where(p => MobCasts.Valid(p, map, now) && Meets(p)).ToList();
            IUnit? unit = target switch
            {
                "killer" => killer is not null && MobCasts.Valid(killer, map, now) && Meets(killer) ? killer : null,
                "anythreat" => valid.Count == 0 ? null : valid[map.Random.Next(valid.Count)],
                "anyenemy" => map.Fighters.Where(p => MobCasts.FactsOf(mob, p, map, now).Hostile && Meets(p))
                    .OrderBy(p => Vector2.DistanceSquared(p.PositionAt(DateTime.UtcNow), mob.Position)).FirstOrDefault(),
                "anyfriend" => map.Objects.Values.OfType<Mob>().Where(m => m != mob && !m.Dead && !m.Removed && MobCasts.Kin(mob, m)
                        && Vector2.Distance(m.Position, mob.Position) <= Math.Max(spell.CastRange, 1) + m.Template.CollisionRadius)
                    .OrderBy(m => Vector2.DistanceSquared(m.Position, mob.Position)).FirstOrDefault(Meets),
                _ => Meets(mob) ? mob : null,
            };
            if (unit is null) continue;
            var at = unit is Player p ? p.PositionAt(DateTime.UtcNow) : unit is Mob m ? m.Position : mob.Position;
            if (death.GroundOffset > 0 && mob.Position - at is var back && back.LengthSquared() > 1e-4f) at += Vector2.Normalize(back) * death.GroundOffset; // short of it, on the mob's side [assume]
            MobCasts.Say(mob, death.SayText); // the stooge's last word
            CastNow(world, map, mob, spell, unit, at, instigator);
        }
        foreach (var (name, _) in mob.Template.KillRewardBuffs)
        {
            if (spells.Template(name) is not { } buff) continue;
            foreach (var p in threat.Where(p => p.Map == map && !p.Combat.Untouchable))
                MobCasts.Execute(new MobCasts.MobHit(mob, map, buff, 0, mob.Template.AbilityPower, p, p.PositionAt(DateTime.UtcNow), now) { Depth = 1 }, buff);
        }
    }

    /// <summary>
    /// An instant cast of <paramref name="spell"/> by <paramref name="mob"/> at <paramref name="target"/> (a ground spell: at <paramref name="point"/>): its hit
    /// comes hitdelay and its projectile's flight later (MOB_DEMON_HAZARD_LAVA 1 s, the priest's shadows 0.6 s and 30 m/s), the mob dead or not.
    /// <paramref name="instigator"/>: the killer of a killerisinstigator spell.
    /// </summary>
    public static void CastNow(World world, Map map, Mob mob, SpellTemplate spell, IUnit target, Vector2 point, Player? instigator = null)
    {
        var now = world.GameNow;
        var hit = now + SpellCasts.Seconds(spell.HitDelay + (spell.ProjectileSpeed is { } speed ? Vector2.Distance(mob.Position, point) / speed : 0));
        var counter = mob.NextCastCounter();
        var ground = spell.Target == "ground";
        mob.SendAround(new CastSpellEvent
        {
            ddn = mob.Id, bvw = ground ? 0 : target.Id, bvx = ground ? point : default, bvy = spell.Id, bvz = now, bv0 = hit,
            Extra = new() { [6] = counter, [7] = (short)0 },
        });
        Log.Debug("ai", $"{mob} casts {spell} #{counter} at its {(mob.Dead ? "death" : "spawn")}");
        void Land() => MobCasts.Execute(new MobCasts.MobHit(mob, map, spell, counter, mob.Template.AbilityPower, ground ? null : target,
            ground || target.Map != map ? point : SpellMovement.PositionOf(target, hit), hit) { Instigator = instigator, Posthumous = mob.Dead, Direction = point - mob.Position }, spell);
        if (hit <= now) Land();
        else SpellCasts.At(world, map, hit, () =>
        {
            if (target.Map == map || target == mob || ground) Land();
        });
    }
}
