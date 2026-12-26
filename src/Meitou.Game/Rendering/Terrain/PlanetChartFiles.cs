using System.Security.Cryptography;
using Meitou.Data;
using Meitou.Data.World;

namespace Meitou.Game.Rendering.Terrain;

/// <summary>
/// A legacy +X crop or a directory of coordinated charts. Each worker owns its readers, never the home reader.
/// </summary>
internal sealed class PlanetChartFiles(TerrainHeightmap home, string path) : IDisposable
{
    /// <summary>
    /// The remaining two faces are home (+Y) and polar sea (+Z).
    /// </summary>
    static readonly Dictionary<PlanetFace, string> Names = new()
    {
        [PlanetFace.PositiveX] = "+X",
        [PlanetFace.NegativeZ] = "-Z",
        [PlanetFace.NegativeX] = "-X",
        [PlanetFace.NegativeY] = "-Y"
    };

    /// <summary>
    /// Compare content in fixed chart order, independent of installation paths. Each component contributes a fixed-width digest.
    /// </summary>
    internal static string Fingerprint(string homeFile, string maps, string? climate)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        bool folder = Directory.Exists(maps);
        hash.AppendData(new byte[] { (byte)(folder ? 1 : 0), (byte)(string.IsNullOrEmpty(climate) ? 0 : 1) });
        Add(homeFile);
        foreach (var (face, name) in Names.OrderBy(entry => entry.Key))
        {
            if (!folder && face != PlanetFace.PositiveX) continue;

            Add(folder ? Path.Combine(maps, name + ".tif") : maps);
            if (string.IsNullOrEmpty(climate)) continue;

            string grid = folder ? Path.Combine(climate, name + ".raw") : climate;
            Add(grid);
            Add(grid + ".wet");
        }

        return Convert.ToHexStringLower(hash.GetHashAndReset());

        void Add(string file)
        {
            using var stream = File.OpenRead(file);
            hash.AppendData(SHA256.HashData(stream));
        }
    }

    /// <summary>
    /// Files opened by the owning thread.
    /// </summary>
    readonly Dictionary<PlanetFace, TerrainHeightmap> _readers = [];

    /// <summary>
    /// Coordinated exports include their own coast and shared land edges.
    /// </summary>
    internal bool Coordinated { get; } = Directory.Exists(path);

    /// <summary>
    /// Resolve a file independently of the active reader for speculative loads.
    /// </summary>
    internal string FileFor(PlanetFace face) => Coordinated ? Path.Combine(path, Names[face] + ".tif") : path;

    /// <summary>
    /// The original home reader carries terrain edits. Generated charts are stored at final height.
    /// </summary>
    internal TerrainHeightmap? Source(PlanetFace face)
    {
        if (face == PlanetFace.PositiveY) return home;
        if (!Names.ContainsKey(face) || (!Coordinated && face != PlanetFace.PositiveX)) return null;
        if (_readers.TryGetValue(face, out var existing)) return existing;

        var map = TerrainHeightmap.OpenUnrepaired(FileFor(face));
        if (map.Size == WorldLayout.HeightmapSize && map.Image.Height == map.Size) return _readers[face] = map;

        map.Dispose();
        throw new InvalidDataException("Expected a 16385 × 16385 planetary heightmap at " + FileFor(face));
    }

    /// <summary>
    /// Each generated chart has independent climate and runoff files written by planet.sh.
    /// </summary>
    internal Dictionary<PlanetFace, MarsLandscape> Landscapes(GameDatabase? db, string? climate, Func<string, string?>? findMesh = null)
    {
        var result = new Dictionary<PlanetFace, MarsLandscape>();
        if (db is null || string.IsNullOrEmpty(climate)) return result;

        foreach (var face in _readers.Keys)
        {
            var file = Coordinated ? Path.Combine(climate, Names[face] + ".raw") : climate;
            result[face] = new(FileFor(face), new MarsClimate(file), db, findMesh) { Face = face, AuthoredCoast = Coordinated };
        }

        return result;
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        foreach (var map in _readers.Values) map.Dispose();
        _readers.Clear();
    }
}
