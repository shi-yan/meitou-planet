namespace Meitou.Data.World;

/// <summary>
/// Six charts with independent edits. The caller keeps the source maps open for the lifetime of the cache.
/// </summary>
public sealed class PlanetTerrain
{
    /// <summary>
    /// Apply the same coast to rendered windows and the foliage used for collision.
    /// </summary>
    public static void Taper(HeightWindow window)
    {
        const int margin = PlanetTerrain.CoastWidth / WorldLayout.SampleSpacing;
        const int last = WorldLayout.HeightmapSize - 1 - margin;
        if (window.Column0 >= margin && window.Row0 >= margin && window.Column0 + (window.Columns - 1) * window.Step <= last
            && window.Row0 + (window.Rows - 1) * window.Step <= last) return;

        for (int j = 0; j < window.Rows; j++)
        for (int i = 0; i < window.Columns; i++)
        {
            var (x, z) = window.WorldOf(i, j);
            int index = j * window.Columns + i;
            window.Raw[index] = (ushort)Math.Round(window.Raw[index] * PlanetTerrain.CoastWeight(x, z));
        }
    }
    /// <summary>
    /// Immutable source selection for each chart. A null entry is open sea with a zero-height bed.
    /// </summary>
    readonly TerrainHeightmap?[] _maps;

    /// <summary>
    /// Repeat one source across all six charts.
    /// </summary>
    public PlanetTerrain(TerrainHeightmap source) : this(_ => source)
    {
    }

    /// <summary>
    /// Original level on +Y, second continent on +X and four ocean charts.
    /// </summary>
    public PlanetTerrain(TerrainHeightmap home, TerrainHeightmap mars) : this(face => face switch
    {
        PlanetFace.PositiveY => home,
        PlanetFace.PositiveX => mars,
        _ => null
    })
    {
    }

    /// <summary>
    /// Resolve each chart once before loading any tiles.
    /// </summary>
    public PlanetTerrain(Func<PlanetFace, TerrainHeightmap?> select)
    {
        _maps = Enum.GetValues<PlanetFace>().Select(select).ToArray();
    }

    /// <summary>
    /// One camera block of source zones. Each includes the far row and column for interpolation on shared edges.
    /// </summary>
    public const int TileLimit = 9;

    /// <summary>
    /// Share the read-only sources but give a replacement world independent tiles and edit snapshots.
    /// </summary>
    public PlanetTerrain Fresh() => new(face => _maps[(int)face]) { AuthoredCoasts = AuthoredCoasts };

    /// <summary>
    /// Generated charts already include the ocean perimeter. The home map retains its original taper.
    /// </summary>
    public bool AuthoredCoasts { get; init; }

    /// <summary>
    /// Home always needs its original coastal band. A coordinated export already includes the entire generated coastline.
    /// </summary>
    public static bool NeedsTaper(PlanetFace face, bool authoredCoasts) => !authoredCoasts || face == PlanetFace.PositiveY;

    /// <summary>
    /// Shared land edges must retain their source heights in both movement and picking.
    /// </summary>
    double Weight(SurfacePosition point) =>
        NeedsTaper(point.Face, AuthoredCoasts) ? CoastWeight(point.X, point.Z) : 1;

    /// <summary>
    /// Most recently used first. Read and edit on the owning thread.
    /// </summary>
    readonly LinkedList<(PlanetZone Zone, HeightWindow Heights)> _tiles = [];

    /// <summary>
    /// Occupied zones are outside the eviction queue. The tick thread publishes a new dictionary on changes so rays can read the previous one.
    /// </summary>
    volatile Dictionary<PlanetZone, HeightWindow> _occupied = [];

    /// <summary>
    /// Keep each active actor's source tile resident. Return vacated tiles to the bounded cache.
    /// </summary>
    public void Stream(IReadOnlySet<PlanetZone> active)
    {
        var current = _occupied;
        Dictionary<PlanetZone, HeightWindow>? changed = null;
        foreach (var zone in current.Keys)
        {
            if (active.Contains(zone)) continue;

            changed ??= new(current);
            Remember(zone, current[zone]);
            changed.Remove(zone);
        }

        foreach (var zone in active)
        {
            if (current.ContainsKey(zone)) continue;
            if (_maps[(int)zone.Face] is not { Size: WorldLayout.HeightmapSize } source) continue;

            var patches = Patches(zone.Face);
            var window = Tile(source, zone, patches);
            _tiles.RemoveFirst();
            changed ??= new(current);
            changed.Add(zone, window);
        }

        if (changed is not null) _occupied = changed;
    }

    /// <summary>
    /// Whether this chart has relief above the common seabed.
    /// </summary>
    public bool HasTerrain(PlanetFace face) => _maps[(int)face] is not null;

    /// <summary>
    /// Resident height tiles, excluding any terrain already submitted to the game.
    /// </summary>
    public int ResidentTiles => _tiles.Count + _occupied.Count;

    /// <summary>
    /// Cumulative cache misses for diagnostics.
    /// </summary>
    public int TileReads { get; private set; }

    /// <summary>
    /// Face-local edit snapshots, initially sharing only immutable base terrain.
    /// </summary>
    readonly Dictionary<PlanetFace, TerrainPatches> _patches = [];

    /// <summary>
    /// Immutable edits for a face's terrain and navigation workers.
    /// </summary>
    public TerrainPatches Patches(PlanetFace face) => _patches.GetValueOrDefault(face, TerrainPatches.Empty);

    /// <summary>
    /// Revision for collision meshes whose samples may extend into neighbouring charts.
    /// </summary>
    public int GroundGeneration { get; private set; }

    /// <summary>
    /// Replace the edits for one continent.
    /// </summary>
    public void SetPatches(PlanetFace face, TerrainPatches patches)
    {
        ArgumentNullException.ThrowIfNull(patches);
        if (ReferenceEquals(Patches(face), patches)) return;

        _patches[face] = patches;
        GroundGeneration++;
        _occupied = _occupied.Where(pair => pair.Key.Face != face).ToDictionary();

        var node = _tiles.First;
        while (node is not null)
        {
            var next = node.Next;
            if (node.Value.Zone.Face == face) _tiles.Remove(node);

            node = next;
        }
    }

    /// <summary>
    /// Load just the requested chart tile. Repeated samples on either side of a seam keep both tiles hot.
    /// </summary>
    HeightWindow Tile(TerrainHeightmap source, PlanetZone zone, TerrainPatches patches)
    {
        if (_occupied.TryGetValue(zone, out var resident)) return resident;

        for (var node = _tiles.First; node is not null; node = node.Next)
        {
            if (node.Value.Zone != zone) continue;
            if (node != _tiles.First)
            {
                _tiles.Remove(node);
                _tiles.AddFirst(node);
            }

            return node.Value.Heights;
        }

        const int cells = WorldLayout.SamplesPerZone;
        var window = source.ReadWindow(zone.Local.X * cells, zone.Local.Y * cells, cells + 1, cells + 1, 1, patches);
        Remember(zone, window);
        TileReads++;
        return window;
    }

    /// <summary>
    /// Keep only the most recent unoccupied tiles.
    /// </summary>
    void Remember(PlanetZone zone, HeightWindow window)
    {
        if (_tiles.Count == TileLimit) _tiles.RemoveLast();

        _tiles.AddFirst((zone, window));
    }

    /// <summary>
    /// Width of the coastal band where native map geometry no longer coincides with the planetary terrain.
    /// </summary>
    public const int CoastWidth = WorldLayout.ZoneSize / 2;

    /// <summary>
    /// Shared by simulation heights and renderer windows at every resolution.
    /// </summary>
    public static double CoastWeight(double x, double z) =>
        Math.Clamp((WorldLayout.HalfWorldSize - Math.Max(Math.Abs(x), Math.Abs(z))) / CoastWidth, 0, 1);

    /// <summary>
    /// Match the globe prototype's half-zone coastal taper to a common seabed.
    /// </summary>
    public double Ground(SurfacePosition point)
    {
        point.Validate();
        var source = _maps[(int)point.Face];
        if (source is null) return 0;

        double weight = Weight(point);
        var patches = Patches(point.Face);

        // A reduced heightmap has different sample spacing. At a rounded zone boundary the point can lie just outside its tile.
        if (source.Size == WorldLayout.HeightmapSize && Tile(source, point.Zone, patches).TryHeightAt(point.X, point.Z, out float height))
            return weight * height;

        return weight * source.HeightAt(point.X, point.Z, patches);
    }

    /// <summary>
    /// Height for a surface traveller on land or afloat.
    /// </summary>
    public double TravelHeight(SurfacePosition point) => Math.Max(Ground(point), WorldWater.Height);

    /// <summary>
    /// Read the occupied snapshot without changing residency. Unoccupied points use the source map.
    /// </summary>
    public double RayHeight(SurfacePosition point)
    {
        point.Validate();
        var source = _maps[(int)point.Face];
        if (source is null) return 0;

        _occupied.TryGetValue(point.Zone, out var window);
        return Weight(point) * source.HeightAt(point.X, point.Z, Patches(point.Face), window);
    }
}
