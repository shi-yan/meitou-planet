using Meitou.Data.World;

namespace Meitou.Simulation.Planet;

/// <summary>
/// Index sea-level points in planet-centred cells. An arc is at least as long as its chord, so the search cube also covers seams and corners.
/// </summary>
internal sealed class SurfaceIndex<T>(double cellSize) where T : notnull
{
    /// <summary>
    /// Entries by spatial bucket, retaining the last scheduled address independently of movement during this tick.
    /// </summary>
    readonly Dictionary<(int X, int Y, int Z), List<T>> _cells = [];

    /// <summary>
    /// Addresses for the exact arc test, keyed by native slot or tool traveller.
    /// </summary>
    readonly Dictionary<T, (SurfacePosition Point, Vector3d Direction)> _positions = [];

    /// <summary>
    /// Empty buckets reused on rebuild.
    /// </summary>
    readonly Stack<List<T>> _free = [];

    /// <summary>
    /// Begin a new read-only query phase.
    /// </summary>
    public void Clear()
    {
        foreach (var list in _cells.Values)
        {
            list.Clear();
            _free.Push(list);
        }

        _cells.Clear();
        _positions.Clear();
    }

    /// <summary>
    /// Index an actor once, moving its membership only on a cell crossing.
    /// </summary>
    public void Set(T id, SurfacePosition position)
    {
        var direction = PlanetSurface.Direction(position);
        var next = Cell(direction);
        if (_positions.TryGetValue(id, out var old))
        {
            _positions[id] = (position, direction);
            var previous = Cell(old.Direction);
            if (previous == next) return;

            var bucket = _cells[previous];
            bucket.Remove(id);
            if (bucket.Count == 0)
            {
                _cells.Remove(previous);
                _free.Push(bucket);
            }
        }
        else _positions.Add(id, (position, direction));

        if (!_cells.TryGetValue(next, out var list)) _cells.Add(next, list = _free.TryPop(out var spare) ? spare : []);
        list.Add(id);
    }

    /// <summary>
    /// Exact surface distance ignores elevation. Long-range searches scan occupants instead of an unbounded cube.
    /// </summary>
    public List<T> Nearby(SurfacePosition centre, double radius)
    {
        if (!(radius >= 0) || !double.IsFinite(radius)) throw new ArgumentOutOfRangeException(nameof(radius));

        var direction = PlanetSurface.Direction(centre);
        var cell = Cell(direction);
        double chord = PlanetWall.Arc.UnitChord(Math.Min(radius, PlanetSurface.HalfCircumference));
        var found = new List<T>();
        double reach = Math.Ceiling(radius / cellSize);
        double side = 2 * reach + 1;
        if (side * side * side > _positions.Count)
        {
            foreach (var id in _positions.Keys) Include(id);
        }
        else
        {
            int n = (int)reach;
            for (int x = cell.X - n; x <= cell.X + n; x++)
            for (int y = cell.Y - n; y <= cell.Y + n; y++)
            for (int z = cell.Z - n; z <= cell.Z + n; z++)
            {
                if (!_cells.TryGetValue((x, y, z), out var bucket)) continue;

                foreach (var id in bucket) Include(id);
            }
        }

        return found;

        void Include(T id)
        {
            var (point, other) = _positions[id];

            // Chord length increases up to the antipode. Keep the exact arc comparison within roundoff of the inclusive boundary.
            double difference = (direction - other).Length - chord;
            const double tolerance = 1e-12;
            if (difference < -tolerance || difference <= tolerance && PlanetSurface.Distance(centre, point) <= radius) found.Add(id);
        }
    }

    /// <summary>
    /// One key for each point regardless of which chart supplied it.
    /// </summary>
    (int X, int Y, int Z) Cell(Vector3d direction)
    {
        var p = direction * (PlanetSurface.Radius / cellSize);

        return ((int)Math.Floor(p.X), (int)Math.Floor(p.Y), (int)Math.Floor(p.Z));
    }
}
