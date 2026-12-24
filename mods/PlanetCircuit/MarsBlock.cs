using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using Meitou.Data.World;

namespace PlanetCircuit;

/// <summary>
/// A permanent landing or a single additional zone, with stable names for every layer.
/// </summary>
internal readonly record struct MarsBlock(PlanetRegion Region, ZoneCoordinate Zone)
{
    /// <summary>
    /// Extension tiles carry the source anchor in their id, so a save or replica can reconstruct ownership.
    /// </summary>
    internal const string Extension = "PlanetCircuit/tile/";

    /// <summary>
    /// The initial landing remains a single three-zone patch.
    /// </summary>
    internal int Radius => Region.Centre == Zone ? PlanetRegion.Radius : Crossing.Radius;

    /// <summary>
    /// Native north-west corner shared by paint and biome rasters.
    /// </summary>
    internal Vector2 Corner
    {
        get
        {
            var (x, z) = WorldLayout.ZoneOrigin(Zone);
            return new Vector2((float)x, (float)z) + new Vector2(Crossing.Radius - Radius);
        }
    }

    /// <summary>
    /// Namespace for removal of just this block's layers.
    /// </summary>
    internal string Prefix => Region.Centre == Zone ? Hybrid.Key(Region, "") : $"{Extension}{Region.Centre}/{Zone}/";

    /// <summary>
    /// Name of the untapered ground. Old fixed-patch saves keep their original edges and do not stream.
    /// </summary>
    internal string TerrainId => Prefix + "surface";

    /// <summary>
    /// Restore the legacy names when a foliage worker sees an older landing.
    /// </summary>
    internal string LegacyId => Prefix + "crossing";

    /// <summary>
    /// Native grass and dirt overlay.
    /// </summary>
    internal string PaintId => Prefix + "vegetation";
}

/// <summary>
/// Immutable routing for one terrain publication. Render and simulation may read different revisions concurrently.
/// </summary>
internal sealed class MarsLayout
{
    /// <summary>
    /// Each immutable list has one index, released with its last reader.
    /// </summary>
    static readonly ConditionalWeakTable<IReadOnlyList<TerrainPatch>, MarsLayout> Layouts = new();

    /// <summary>
    /// The core plus every currently installed extension.
    /// </summary>
    internal readonly PlanetAtlas Atlas;

    /// <summary>
    /// Only the extensions are eligible for eviction.
    /// </summary>
    internal readonly List<PlanetTile> Tiles = [];

    /// <summary>
    /// Index from the same patches that provide height, including after a reload.
    /// </summary>
    internal static MarsLayout For(IReadOnlyList<TerrainPatch> patches) => Layouts.GetValue(patches, list => new MarsLayout(list));

    /// <summary>
    /// Recover the native zone from the sample rectangle and verify the owner against its full patch id.
    /// </summary>
    MarsLayout(IReadOnlyList<TerrainPatch> patches)
    {
        foreach (var patch in patches)
        {
            if (!patch.Id.StartsWith(MarsBlock.Extension, StringComparison.Ordinal)) continue;

            var zone = new ZoneCoordinate(patch.Column0 / WorldLayout.SamplesPerZone, patch.Row0 / WorldLayout.SamplesPerZone);
            foreach (var region in Hybrid.Atlas.Regions)
            {
                if (new MarsBlock(region, zone).TerrainId != patch.Id) continue;

                Tiles.Add(new PlanetTile(region, zone));
                break;
            }
        }

        Atlas = Tiles.Count == 0 ? Hybrid.Atlas : Hybrid.Atlas.WithTiles(Tiles);
    }
}
