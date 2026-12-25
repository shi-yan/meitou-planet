using System;
using System.Numerics;
using Meitou.Simulation;
using Meitou.Simulation.Bodies;
using Meitou.Simulation.Population;
using HarmonyLib;

namespace Zeppelin;

/// <summary>
/// Release survivors onto nearby open ground. A roof impact never makes that roof a boarding site.
/// </summary>
internal static class Impact
{
    /// <summary>
    /// Resolve character stats and body options with the host's external injury helper.
    /// </summary>
    delegate (MedicalState, MedicalContext)? Resolve(World world, PopulationData data, CharacterId id);

    /// <summary>
    /// Same simulation assembly as MedicalState.
    /// </summary>
    static readonly Type Medical = typeof(MedicalState).Assembly.GetType("Meitou.Simulation.Bodies.MedicalBody", true)!;

    /// <summary>
    /// Use the same context as other effects outside the medical tick.
    /// </summary>
    static readonly Resolve Body = AccessTools.Method(Medical, "Of").CreateDelegate<Resolve>();

    /// <summary>
    /// Prefer local exits around the wreck. Check the launch area as a fallback if enclosed by buildings.
    /// </summary>
    internal static bool Recover(World world, Crew crew, Vector3 wreck, Vector3 launch, float yaw)
    {
        return Search(wreck) || Search(launch);

        bool Search(Vector3 centre)
        {
            for (int ring = 0; ring <= 8; ring++)
            {
                for (int i = 0; i < (ring == 0 ? 1 : 16); i++)
                {
                    float angle = i * MathF.PI / 8;
                    var at = centre + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)) * (ring * 25);
                    if (world.Planet is null && world.Walkability.AwaitsMesh(at.X, at.Z)) continue;

                    at.Y = crew.Sites.Ground(world, at.X, at.Z);
                    if (!float.IsFinite(at.Y)) continue;
                    if (crew.TryLeave(world, at, yaw)) return true;
                }
            }

            return false;
        }
    }

    /// <summary>
    /// Apply a single blunt impact through the game's medical system, even to an unconscious occupant.
    /// </summary>
    internal static void Injure(World world, PopulationData data, CharacterId id, float force)
    {
        if (Body(world, data, id) is not var (body, context) || body.Dead) return;

        int part = body.ChoosePart(context);
        if (part >= 0) body.ApplyHit(part, new HitDamage(0, force, 0), context);
    }
}
