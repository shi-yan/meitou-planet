using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Meitou.Data.Fcs;
using Meitou.Data.World;
using Meitou.Simulation;
using Meitou.Simulation.Ground;

namespace PlanetCircuit;

/// <summary>
/// Install all reservations in the authoritative world before play. Meitou owns all movement, path requests, NPC decisions and character state.
/// </summary>
internal sealed class CrossingSystem(SystemBuildContext context) : IWorldReady, IStateHashed
{
    /// <summary>
    /// Stream from the simulation's complete player list, including off-camera parties.
    /// </summary>
    readonly MarsStream _stream = new();

    /// <summary>
    /// Each patrol waits for its own ground to become navigable, independently of the camera.
    /// </summary>
    readonly List<(Vector2 At, float Height)> _pending = [];

    /// <summary>
    /// The spawn decisions affect future ticks.
    /// </summary>
    public void Hash(ref StateHasher hasher)
    {
        hasher.Add(_pending.Count);
        foreach (var patrol in _pending)
        {
            hasher.Add(patrol.At.X);
            hasher.Add(patrol.At.Y);
            hasher.Add(patrol.Height);
        }
    }

    /// <summary>
    /// Sample the installed patch at an aligned spawn position.
    /// </summary>
    static float Elevation(TerrainPatch patch, Vector2 position)
    {
        var (col, row) = WorldLayout.ToSample(position.X, position.Y);
        if (!patch.TryGet((int)col, (int)row, out ushort raw)) throw new InvalidOperationException("Spawn outside terrain patch.");

        return WorldLayout.RawToHeight(raw);
    }

    /// <summary>
    /// Install the terrain and set the initial position before the camera takes the squad's location.
    /// </summary>
    public void Ready(World world, bool fromSave)
    {
        if (fromSave || world.Start.Kind != WorldStartKind.NewGame) return;

        if (Hybrid.Enabled)
        {
            foreach (var region in Hybrid.Atlas.Regions)
            {
                var patch = MarsStream.Install(world, new MarsBlock(region, region.Centre));
                PrepareSpawn(world, patch, region.Origin + new Vector2(144, 0), region.Centre);
            }

            return;
        }

        var seam = Crossing.Build(Crossing.Centre, "PlanetCircuit/crossing");
        world.Commands.Enqueue(new SetTerrainPatch(seam) { Tick = world.Tick });
        PrepareSpawn(world, seam, Crossing.Local(new SurfacePosition(PlanetFace.PositiveX, -147290, 73669)), Crossing.Centre);
    }

    /// <summary>
    /// Ground the starting party only in its own zone. Leave unrelated factions and distant players where they are.
    /// </summary>
    void PrepareSpawn(World world, TerrainPatch patch, Vector2 patrol, ZoneCoordinate centre)
    {
        _pending.Add((patrol, Elevation(patch, patrol)));

        if (centre != Crossing.Centre) return;

        var start = Crossing.Start;
        float height = Elevation(patch, start);
        var table = world.Characters;
        for (int slot = 0; slot < table.HighWater; slot++)
        {
            var current = table.Previous[slot];
            if (!current.Alive || table.Cold(slot)?.IsPlayer != true) continue;
            if (WorldLayout.ZoneOf(current.Position.X, current.Position.Z) != centre) continue;

            table.Place(slot, new Vector3(start.X, height, start.Y), MathF.PI / 2);
        }
    }

    /// <summary>
    /// Wait for navigable ground, then leave the characters entirely to the native systems.
    /// </summary>
    public void SlowWorld(World world)
    {
        if (Hybrid.Enabled) _stream.Update(world);

        for (int i = _pending.Count - 1; i >= 0; i--)
        {
            var (at, height) = _pending[i];
            var walk = world.Walkability;
            if (Math.Abs(walk.GroundHeight(at.X, at.Y) - height) > 1 || !walk.IsWalkable(at.X, at.Y)) continue;

            var records = context.Data.Db.OfType(FcsRecordType.Character);
            var npc = records.First(r => r.BaseName.Equals("Drifter", StringComparison.OrdinalIgnoreCase));
            world.Commands.Enqueue(new DebugSpawnSquad(npc.StringId, at, "Tech Hunters", 2) { Tick = world.Tick + 1 });
            _pending.RemoveAt(i);
            Console.WriteLine($"Crossing patrol tick {world.Tick} {at} on {PlanetFace.PositiveX}");
        }
    }
}
