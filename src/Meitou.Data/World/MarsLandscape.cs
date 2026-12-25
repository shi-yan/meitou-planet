using System.Numerics;

namespace Meitou.Data.World;

/// <summary>
/// Shared inputs for a generated chart’s rendering and collision. Each zone uses the same tapered height samples for ground cover and roots.
/// Workers own their height readers and never touch the simulation's terrain cache or the home layout files.
/// </summary>
public sealed class MarsLandscape
{
    /// <summary>
    /// Chart addressed by this climate and heightmap.
    /// </summary>
    public PlanetFace Face { get; init; } = PlanetFace.PositiveX;

    /// <summary>
    /// Immutable climate inputs shared by the camera and the simulation.
    /// </summary>
    public MarsClimate Climate { get; }

    /// <summary>
    /// One immutable generated resource field shared by construction previews and production.
    /// </summary>
    public Gameplay.Construction.ResourceField Resources { get; }

    /// <summary>
    /// Only layers with building meshes are needed for picking. Keep each layer intact for its random sequence.
    /// </summary>
    readonly Lazy<FoliageCatalog> _rockLayers;

    /// <summary>
    /// The terrain reader opens this file independently on each worker.
    /// </summary>
    readonly string _path;

    /// <summary>
    /// Preserve heights on shared land edges in coordinated exports.
    /// </summary>
    public bool AuthoredCoast { get; init; }

    /// <summary>
    /// Biome index colours from the active mod list.
    /// </summary>
    readonly IReadOnlyDictionary<string, uint> _colours;

    /// <summary>
    /// Unpainted margin beyond the generated zone. There are no roads on this continent.
    /// </summary>
    static readonly byte[] Blank = new byte[FoliageOverlay.TilePixels * FoliageOverlay.TilePixels * 4];

    /// <summary>
    /// Number of zones across one generated material window.
    /// </summary>
    public const int WindowZones = 7;

    /// <summary>
    /// Share the same climate across cover, resources and weather without allocating more raster maps.
    /// </summary>
    public MarsLandscape(string path, MarsClimate climate, GameDatabase db) : this(path, climate, db, null) { }

    /// <summary>
    /// Use installed meshes for precise rock picks when the host supplies an asset locator.
    /// </summary>
    public MarsLandscape(string path, MarsClimate climate, GameDatabase db, Func<string, string?>? findMesh)
    {
        _path = path;
        Climate = climate;
        _colours = BiomeLand.ColoursOf(db);
        _rockLayers = new(() => RockLayers(db));
        var nodes = path.Length == 0 ? null : new Gameplay.Construction.FoliageResourceNodes(RockZone, db, findMesh);
        Resources = new(this, db, nodes);
    }

    /// <summary>
    /// Paint seven zones across. Retain overlapping paint tiles when moving the window.
    /// </summary>
    public GroundMaps Window(ZoneCoordinate centre, GroundMaps previous)
    {
        const int side = WindowZones, radius = side / 2;
        const int last = WorldLayout.ZoneCount - side;
        var start = new ZoneCoordinate(Math.Clamp(centre.X - radius, 0, last), Math.Clamp(centre.Y - radius, 0, last));
        var (x, z) = WorldLayout.ZoneOrigin(start);
        var corner = new Vector2((float)x, (float)z);
        var biomes = MapPatches.Empty(MapKind.Biome);
        foreach (var patch in Climate.Materials(null, corner, side * WorldLayout.ZoneSize, "Mars/"))
            biomes = biomes.With(patch);

        using var map = TerrainHeightmap.OpenUnrepaired(_path);
        var paint = MapPatches.Empty(MapKind.Paint);
        for (int j = 0; j < side; j++)
        for (int i = 0; i < side; i++)
        {
            var zone = new ZoneCoordinate(start.X + i, start.Y + j);
            var patch = previous.Paint.Find(Key(zone)) ?? Paint(zone, Read(map, zone));
            paint = paint.With(patch);
        }

        return new GroundMaps(paint, biomes, MapPatches.Empty(MapKind.Area));
    }

    /// <summary>
    /// The camera and foliage workers may reach the same zone in either order.
    /// </summary>
    static string Key(ZoneCoordinate zone) => $"Mars/{zone.X}/{zone.Y}";

    /// <summary>
    /// One zone, including the last row and column shared with its neighbours.
    /// </summary>
    HeightWindow Read(TerrainHeightmap map, ZoneCoordinate zone)
    {
        const int n = WorldLayout.SamplesPerZone;
        var window = map.ReadWindow(zone.X * n, zone.Y * n, n + 1, n + 1);
        if (PlanetTerrain.NeedsTaper(Face, AuthoredCoast)) PlanetTerrain.Taper(window);
        return window;
    }

    /// <summary>
    /// Generate the two grass channels and the exposed soil mask.
    /// </summary>
    MapPatch Paint(ZoneCoordinate zone, HeightWindow window)
    {
        var (x, z) = WorldLayout.ZoneOrigin(zone);
        return Climate.Paint(null, new((float)x, (float)z), Key(zone), window.Raw, window.Columns);
    }

    /// <summary>
    /// Place game and mod foliage on the new surface without reading level buildings, towns or precomputed home layouts.
    /// </summary>
    public GroupedFoliageZone Layout(ZoneCoordinate zone, FoliageCatalog catalog, bool farOnly, IReadOnlyList<FoliageTown> towns)
    {
        var input = Placement(zone, towns);
        return FoliageGrouping.Group(FoliageLayout.Place(input, catalog, farOnly), input.Ground);
    }

    /// <summary>
    /// Player clearings spare resource meshes. Generated charts have no fixed towns.
    /// </summary>
    FoliageZone RockZone(ZoneCoordinate zone) => FoliageLayout.Place(Placement(zone, []), _rockLayers.Value, false);

    /// <summary>
    /// Mesh layers seed independently, including when a child mesh supplies the building.
    /// </summary>
    static FoliageCatalog RockLayers(GameDatabase db)
    {
        var catalog = FoliageCatalog.Load(db);
        foreach (var layers in catalog.ByBiome.Values)
            layers.RemoveAll(layer => !layer.Meshes.Any(entry => HasRock(entry.Mesh)));

        return catalog;
    }

    /// <summary>
    /// Whether placing this mesh can place a building.
    /// </summary>
    static bool HasRock(FoliageMesh mesh) => mesh.BuildingType is not null || mesh.Children.Any(HasRock);

    /// <summary>
    /// Identical ground, biome edges and paint for rendering, collision and mining.
    /// </summary>
    FoliageZoneInput Placement(ZoneCoordinate zone, IReadOnlyList<FoliageTown> towns)
    {
        using var map = TerrainHeightmap.OpenUnrepaired(_path);
        var window = Read(map, zone);
        var ground = Ground(window);
        var paint = MapPatches.Empty(MapKind.Paint).With(Paint(zone, window));
        return new FoliageZoneInput
        {
            Zone = zone,
            Ground = ground,
            Overlay = new FoliageOverlay(zone, Blank, paint),
            Biomes = Biomes(ground),
            BiomeAt = Colour,
            DryLandOnly = true,
            NearestTown = (x, z) => FoliageWorld.NearestTown(towns, new(x, z)),
        };
    }

    /// <summary>
    /// The native placer's 36-unit lattice samples alternate heightmap rows and columns.
    /// </summary>
    static FoliageGround Ground(HeightWindow window)
    {
        const int size = FoliageGround.Size;
        var heights = new float[size * size];
        for (int z = 0; z < size; z++)
        for (int x = 0; x < size; x++)
            heights[z * size + x] = WorldLayout.RawToHeight(window.Raw[2 * (z * window.Columns + x)]);

        var (x0, z0) = window.WorldOf(0, 0);
        return new FoliageGround((float)x0, (float)z0, heights);
    }

    /// <summary>
    /// Water and unavailable records have no layers.
    /// </summary>
    uint Colour(float x, float z) => _colours.GetValueOrDefault(Climate.Biome(x, z));

    /// <summary>
    /// Include water in the set so the placement filter also runs along a shore with only one land biome.
    /// </summary>
    List<uint> Biomes(FoliageGround ground)
    {
        var result = new List<uint>();
        float step = MapPatch.SampleSize(MapKind.Biome);
        for (float z = step / 2; z < WorldLayout.ZoneSize; z += step)
        for (float x = step / 2; x < WorldLayout.ZoneSize; x += step)
        {
            uint colour = Colour(ground.X0 + x, ground.Z0 + z);
            if (!result.Contains(colour)) result.Add(colour);
        }

        return result;
    }
}
