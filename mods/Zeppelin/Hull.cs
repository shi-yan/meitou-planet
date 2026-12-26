using Meitou.Data.World;
using System;
using System.Collections;
using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Meitou.Simulation;
using Meitou.Simulation.Combat;
using Meitou.Simulation.Carriers;
using Meitou.Simulation.Planet;

namespace Zeppelin;

/// <summary>
/// One damageable scout per world. Clip native bolt steps to the first hull surface before the engine tests bodies and scenery.
/// </summary>
internal sealed class Hull
{
    /// <summary>
    /// Only redirect shots against occupants of this mod's carrier.
    /// </summary>
    static CarrierId s_scout;

    /// <summary>
    /// World lifetime follows the simulation, including across new games.
    /// </summary>
    static readonly ConditionalWeakTable<World, Hull> Active = new();

    /// <summary>
    /// Native segment against a box whose origin is at bottom centre.
    /// </summary>
    delegate bool Box(Vector3 from, Vector3 segment, Vector3 feet, Vector3 half, out float fraction);

    /// <summary>
    /// Reuse the engine's slab test in local coordinates.
    /// </summary>
    static readonly Box HitBox = AccessTools.Method(typeof(CombatSystem), "HitHull").CreateDelegate<Box>();

    /// <summary>
    /// Use the same local slab test for the canvas packs, with world distances for the host's depth comparison.
    /// </summary>
    internal static float BagDistance(Vector3 origin, Vector3 direction, Vector3 centre)
    {
        const float reach = 10000;
        return HitBox(origin, direction * reach, centre - Vector3.UnitY * 5, new(6, 5, 3.6f), out float hit)
            ? hit * reach : float.PositiveInfinity;
    }

    /// <summary>
    /// Internal projectile data on the host's simulation assembly.
    /// </summary>
    static readonly Type Bolt = typeof(CombatSystem).Assembly.GetType("Meitou.Simulation.Combat.Projectile", true)!;

    /// <summary>
    /// Position before the step.
    /// </summary>
    static readonly FieldInfo PositionField = Bolt.GetField("Position")!;

    /// <summary>
    /// Rolled pierce damage.
    /// </summary>
    static readonly FieldInfo DamageField = Bolt.GetField("Damage")!;

    /// <summary>
    /// Current integrity.
    /// </summary>
    internal float Hp { get; private set; } = 300;

    /// <summary>
    /// Local origin and heading from the last completed tick.
    /// </summary>
    Vector3 _origin;

    /// <summary>
    /// Current chart of the moving hull.
    /// </summary>
    PlanetFace _face;

    /// <summary>
    /// Planetary launch frame carried by the projectile.
    /// </summary>
    static readonly FieldInfo LaunchField = Bolt.GetField("Origin")!;

    /// <summary>
    /// Rotation from world to craft.
    /// </summary>
    Matrix4x4 _inverse;

    /// <summary>
    /// Register once with the mod's Harmony instance.
    /// </summary>
    internal static void Install(Harmony harmony, CarrierId scout)
    {
        s_scout = scout;
        harmony.Patch(AccessTools.Method(typeof(CombatSystem), "AimPoint"), postfix: new HarmonyMethod(typeof(Hull), nameof(Aim)));
        var flight = Bolt.Assembly.GetType("Meitou.Simulation.Combat.ProjectileFlight", true)!;
        harmony.Patch(AccessTools.Method(flight, "Step"), new HarmonyMethod(typeof(Hull), nameof(Clip)), new HarmonyMethod(typeof(Hull), nameof(Resolve)));
    }

    /// <summary>
    /// Keep native hostility, lead, range and shot timing. From below, aim at the ironwork under the targeted passenger.
    /// </summary>
#pragma warning disable IDE1006 // Harmony binds the special arguments by name.
    static void Aim(Vector3 barrel, CharacterCold? cold, in CharacterHot target, ref Vector3 __result)
#pragma warning restore IDE1006
    {
        if (cold?.ModHold?.By != s_scout || barrel.Y >= target.Position.Y) return;

        __result.Y = target.Position.Y + 3;
    }

    /// <summary>
    /// Track the pose used by the next projectile phase.
    /// </summary>
    internal void Sync(World world, Vector3 at, float yaw, PlanetFace face)
    {
        _face = face;
        _origin = at;
        _inverse = Matrix4x4.CreateRotationY(-yaw);
        if (!Active.TryGetValue(world, out _)) Active.Add(world, this);
    }

    /// <summary>
    /// Restore the craft at a landing site.
    /// </summary>
    internal void Repair() => Hp = 300;

    /// <summary>
    /// Deplete the shared hull and envelope integrity.
    /// </summary>
    internal void Damage(float amount)
    {
        if (float.IsFinite(amount) && amount > 0) Hp = Math.Max(0, Hp - amount);
    }

    /// <summary>
    /// Approximate the iron basket and tapered envelope separately, leaving the open crew stations exposed.
    /// </summary>
    float Intersect(Vector3 from, Vector3 seg, SurfacePosition? launch)
    {
        var centre = _origin;
        if (launch is { } origin)
        {
            var craft = new SurfacePosition(_face, centre.X, centre.Z, centre.Y);
            centre = SurfaceRay.Project(origin, craft);

            // Bring the segment into the hull's tangent frame before undoing the craft's heading.
            var source = PlanetSurface.Frame(origin);
            var target = PlanetSurface.Frame(craft);
            from = Local(from - centre);
            seg = Local(seg);

            Vector3 Local(Vector3 value) => target.Local(source.Global(new(value.X, value.Y, value.Z))).ToVector3();
        }
        else from -= centre;

        from = Vector3.TransformNormal(from, _inverse);
        seg = Vector3.TransformNormal(seg, _inverse);
        float best = 2;
        Test(-6, 5, 47, 5, 11);
        Test(-7, 37, 48, 26, 26);
        Test(-65, 47, 10, 16, 16);
        Test(53, 50, 12, 13, 13);
        return best;

        void Test(float x, float y, float length, float height, float width)
        {
            if (HitBox(from, seg, new(x, y, 0), new(length, height, width), out float hit)) best = Math.Min(best, hit);
        }
    }

    /// <summary>
    /// Shorten only the collision query. The engine still owns obstructions, friendly passes and its own projectile list.
    /// </summary>
#pragma warning disable IDE1006 // Harmony binds the special arguments by name.
    static void Clip(World world, IList ____projectiles, int k, ref Vector3 seg, out Hull? __state)
#pragma warning restore IDE1006
    {
        __state = null;
        if (!Active.TryGetValue(world, out var hull) || hull.Hp <= 0) return;

        var launch = LaunchField.GetValue(____projectiles[k]) as SurfacePosition?;
        if (world.Planet is not null && launch is null) return;

        var from = (Vector3)PositionField.GetValue(____projectiles[k])!;
        float fraction = hull.Intersect(from, seg, launch);
        if (fraction > 1) return;

        seg *= fraction;
        __state = hull;
    }

    /// <summary>
    /// A nearer native hit has already consumed the bolt. Otherwise consume it here, following Fly's index convention.
    /// </summary>
#pragma warning disable IDE1006 // Harmony binds the special arguments by name.
    static void Resolve(IList ____projectiles, ref int k, Hull? __state, ref bool __result)
#pragma warning restore IDE1006
    {
        if (__state is null || __result) return;

        __state.Damage((float)DamageField.GetValue(____projectiles[k])!);
        ____projectiles.RemoveAt(k--);
        __result = true;
    }
}
