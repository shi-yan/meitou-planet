using System.Numerics;
using Meitou.Data.Textures;
using Meitou.Data.Ui;
using Meitou.Data.World;
using Meitou.Game.Rendering.Ui;

namespace Meitou.Game.Ui;

/// <summary>
/// An orthographic trackball. The same basis projects markers, unprojects clicks and casts the map's pixel rays.
/// </summary>
internal sealed class GlobeMap(Task<GlobeAtlas> atlas)
{
    #region Navigation

    /// <summary>
    /// Screen right, down and toward the observer in planet space.
    /// </summary>
    Vector3 _right = Vector3.UnitX, _down = Vector3.UnitZ, _front = Vector3.UnitY;

    /// <summary>
    /// At one the entire disc fits inside the map frame.
    /// </summary>
    internal float Zoom { get; private set; } = 1;

    /// <summary>
    /// Centre of the globe in the overview.
    /// </summary>
    static Vector2 Centre(UiRect r) => new(r.X + r.Width / 2, r.Y + r.Height / 2);

    /// <summary>
    /// Leave room for the atmosphere at the minimum scale.
    /// </summary>
    float Radius(UiRect r) => .455f * Math.Min(r.Width, r.Height) * Zoom;

    /// <summary>
    /// Keep Kenshi map north (−Z) up, falling back to the chart axes at the poles.
    /// </summary>
    internal void Focus(PlanetFace face, Vector3 position)
    {
        var axes = PlanetSurface.Frame(Address(face, position));
        _front = axes.Up.ToVector3();
        var east = Vector3.Cross(_front, Vector3.UnitZ);
        _right = east.LengthSquared() < 1e-8f ? axes.X.ToVector3() : Vector3.Normalize(east);
        _down = Vector3.Cross(_right, _front);
    }

    /// <summary>
    /// A camera may overhang the edge of its current chart.
    /// </summary>
    static SurfacePosition Address(PlanetFace face, Vector3 point)
    {
        const float limit = WorldLayout.WorldSize - 1;
        return PlanetSurface.Resolve(face, Math.Clamp(point.X, -limit, limit), Math.Clamp(point.Z, -limit, limit));
    }

    /// <summary>
    /// Hide the back hemisphere instead of mirroring it onto the near one.
    /// </summary>
    internal Vector2? Project(UiRect viewport, PlanetFace face, Vector3 position)
    {
        var ray = PlanetSurface.Direction(Address(face, position)).ToVector3();
        if (Vector3.Dot(ray, _front) <= 0) return null;

        return Centre(viewport) + Radius(viewport) * new Vector2(Vector3.Dot(ray, _right), Vector3.Dot(ray, _down));
    }

    /// <summary>
    /// Empty space outside the limb has no address.
    /// </summary>
    internal SurfacePosition? Pick(UiRect viewport, Vector2 screen)
    {
        if (!viewport.Contains(screen.X, screen.Y)) return null;
        var p = (screen - Centre(viewport)) / Radius(viewport);
        if (p.LengthSquared() > 1) return null;

        var ray = Direction(p);
        return PlanetSurface.FromCartesian(new Vector3d(ray.X, ray.Y, ray.Z) * PlanetSurface.Radius);
    }

    /// <summary>
    /// Unit direction on the front hemisphere.
    /// </summary>
    Vector3 Direction(Vector2 p) => _right * p.X + _down * p.Y + _front * MathF.Sqrt(MathF.Max(0, 1 - p.LengthSquared()));

    /// <summary>
    /// Follow the pointer on the sphere. Outside the limb keep rotating at the centre's angular speed.
    /// </summary>
    internal void Drag(UiRect viewport, Vector2 from, Vector2 to)
    {
        float radius = Radius(viewport);
        if (radius <= 0) return;

        var a = (from - Centre(viewport)) / radius;
        var b = (to - Centre(viewport)) / radius;
        if (a.LengthSquared() > 1 || b.LengthSquared() > 1)
        {
            b = (to - from) / radius;
            a = default;
            if (b.LengthSquared() > 1) b = Vector2.Normalize(b);
        }

        Rotate(Direction(b), Direction(a));
    }

    /// <summary>
    /// Rotate the projected disc clockwise without moving the address at the centre or changing the zoom.
    /// </summary>
    internal void Roll(float radians)
    {
        var (sin, cos) = MathF.SinCos(radians);
        _right = Vector3.Normalize(cos * _right - sin * _down);
        _down = Vector3.Cross(_right, _front);
    }

    /// <summary>
    /// Keep the terrain under the cursor fixed while zooming whenever it remains inside the disc.
    /// </summary>
    internal void Magnify(UiRect viewport, Vector2 cursor, float steps)
    {
        if (Radius(viewport) <= 0) return;
        var before = (cursor - Centre(viewport)) / Radius(viewport);
        Zoom = Math.Clamp(Zoom * MathF.Pow(1.24f, steps), 1, 24);
        var after = (cursor - Centre(viewport)) / Radius(viewport);
        if (before.LengthSquared() <= 1 && after.LengthSquared() <= 1) Rotate(Direction(after), Direction(before));
    }

    /// <summary>
    /// Rotate the viewing frame along the shortest arc and remove accumulated numerical drift.
    /// </summary>
    void Rotate(Vector3 from, Vector3 to)
    {
        var axis = Vector3.Cross(from, to);
        if (axis.LengthSquared() < 1e-14f) return;

        var rotation = Quaternion.Normalize(new(axis, 1 + Vector3.Dot(from, to)));
        _front = Vector3.Normalize(Vector3.Transform(_front, rotation));
        _right = Vector3.Normalize(Vector3.Cross(_front, Vector3.Transform(_down, rotation)));
        _down = Vector3.Cross(_right, _front);
    }

    #endregion

    #region Disc

    /// <summary>
    /// Shared texture for the MyGUI ImageBox and the native overview.
    /// </summary>
    internal const string Texture = "meitou:planet:globe";

    /// <summary>
    /// Reuse the frame and its upload while the map is stationary.
    /// </summary>
    RgbaImage? _image;

    /// <summary>
    /// State of the last completed projection, including the transition from loading to painted relief.
    /// </summary>
    (Vector3 Right, Vector3 Down, float Zoom, float Aspect, bool Ready) _last;

    /// <summary>
    /// Render only when the orientation, zoom, texture residency or viewport changes.
    /// </summary>
    internal void Draw(UiTextureStore textures, UiRect viewport)
    {
        float aspect = viewport.Width / viewport.Height;
        var key = (_right, _down, Zoom, aspect, atlas.IsCompleted);
        int width = Math.Clamp((int)MathF.Ceiling(viewport.Width), 1, 1440);
        int height = Math.Clamp((int)MathF.Round(width / aspect), 1, 1440);
        if (_image is null || _image.Width != width || _image.Height != height) _image = new(width, height);
        else if (key == _last && textures.HasTexture(Texture)) return;

        var art = key.IsCompleted ? atlas.GetAwaiter().GetResult() : null;
        float radius = Radius(viewport);
        float scale = 1 / radius;
        Parallel.For(0, height, y =>
        {
            float v = ((y + .5f) / height - .5f) * viewport.Height * scale;
            for (int x = 0; x < width; x++)
            {
                float u = ((x + .5f) / width - .5f) * viewport.Width * scale;
                var colour = Shade(art, new(u, v), x, y, radius);
                GlobeAtlas.Write(_image.Pixels, (y * width + x) * 4, colour);
            }
        });

        textures.UpdateMapImage(Texture, _image);
        _last = key;
    }

    /// <summary>
    /// A soft upper-left light, a thin atmospheric limb and sparse fixed stars behind the atlas.
    /// </summary>
    Vector3 Shade(GlobeAtlas? art, Vector2 p, int x, int y, float radius)
    {
        float r2 = p.LengthSquared();
        if (r2 > 1)
        {
            uint hash = unchecked((uint)(x * 73856093 ^ y * 19349663));
            hash = unchecked((hash ^ (hash >> 13)) * 2654435761u);
            float star = hash < 5000000 ? 38 + hash % 90 : 0;
            float haze = 1 / (1 + 42 * (r2 - 1));
            return new Vector3(10, 15, 20) + new Vector3(52, 83, 91) * haze + new Vector3(star);
        }

        float z = MathF.Sqrt(1 - r2);
        var ray = _right * p.X + _down * p.Y + _front * z;
        var ink = art?.Sample(ray, radius) ?? new Vector3(95, 114, 118);
        float light = .57f + .54f * z - .14f * p.X - .18f * p.Y;
        float rim = 1 - z;
        return ink * light + new Vector3(113, 164, 184) * (rim * rim * rim * rim);
    }

    #endregion
}
