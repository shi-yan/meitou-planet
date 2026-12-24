"""Sweep capped tubes along rope paths and write an Ogre 1.100 mesh."""
from math import cos, sin, tau, hypot, copysign
from pathlib import Path
from struct import pack
from sys import argv


def chunk(kind, *parts):
    body = b"".join(parts)
    return pack("<HI", kind, len(body) + 6) + body


def coil(worn, band=None):
    sides, steps = (8, 72) if worn else (12, 192)
    vertices, indices = [], []
    tube = .081 if worn else .195
    repeats = 17 if worn else 24
    turns = 3 if worn else 4
    if band:
        level, depth, width, thickness, turns, slope = band
        steps = 40 * turns
        tube = .105
        repeats = turns * 10
    for i in range(steps + 1):
        t = i / steps
        a = tau * turns * t
        if band:
            # A rounded rectangle keeps the strands over both limbs across the full width.
            u = copysign(abs(cos(a)) ** .65, cos(a))
            v = copysign(abs(sin(a)) ** .65, sin(a))
            phase = 1.7 * level
            drift = .08 * sin(2 * a + phase + 5 * t) + .04 * cos(3 * a - 7 * t)
            # Ease the last turn up over the bundle, then run it back across earlier turns.
            last = max(0, min(1, turns * (t - 1) + 1.25))
            lift = .12 * last + .025 * sin(a + phase + 9 * t)
            y = level + slope * u + drift + .238 * turns * (t - .5)
            if turns > 1:
                y -= last * (.21 + .45 * u * copysign(1, slope))
            x, z = (width + lift) * u, (thickness + lift) * v + depth
            power = 2 / .65 - 2
            nx, nz = u * abs(u) ** power / width, v * abs(v) ** power / thickness
            length = hypot(nx, nz)
            nx, nz = nx / length, nz / length
        else:
            # The lower end of the loose coil peels away and rests on the ground.
            end = max(0, 1 - 16 * t)
            radius = .48 if worn else 1.1 + .6 * end**2
            y = .48 * (t - .5) if worn else .2 + 1.5 * t
            if worn:
                y += .07 * sin(a + 3 * t) + .026 * cos(2 * a)
            nx, nz = cos(a), sin(a)
            x, z = radius * nx, radius * nz
        for j in range(sides + 1):
            b = tau * j / sides
            normal = (nx * cos(b), sin(b), nz * cos(b))
            p = tuple(c + tube * n for c, n in zip((x, y, z), normal))
            vertices.append((*p, *normal, t * repeats, j / sides))
            if i and j:
                k = len(vertices) - 1
                h = k - sides - 1
                indices.extend((h - 1, h, k, h - 1, k, k - 1))

    for start, sign in ((0, -1), (steps * (sides + 1), 1)):
        base = len(vertices)
        for j in range(sides):
            b = tau * j / sides
            vertices.append((*vertices[start + j][:3], 0, 0, sign, .5 + .5 * cos(b), .5 + .5 * sin(b)))
        for j in range(1, sides - 1):
            indices.extend((base, base + j, base + j + 1)[::sign])
    return vertices, indices


def torso(extra, carried):
    """The carried pose leaves the arms hanging outside the chest wraps."""
    width = (1.54 if carried else 2.48) + extra
    depth = -.14
    height = (1.21 if carried else 1.36) + extra
    return [
        (3.2, -.04 if carried else depth, width, height, 4, .24),
        (1.08, depth, width - .14, height - .02, 3, -.23),
        (2.06, depth, width + .06, height + .07, 1, 1.22),
        (2.36, depth, width + .10, height + .16, 1, -.96),
    ]


def bundle(bands):
    vertices, indices = [], []
    for band in bands:
        points, faces = coil(True, band)
        indices.extend(len(vertices) + k for k in faces)
        vertices.extend(points)
    return vertices, indices


def kneeling(extra):
    """Match BoundPose.Kneel: thighs forward, shins horizontal behind the knee."""
    vertices, indices = bundle(torso(extra, False))
    for angle, y0, z0, band in (
        (-.43, 0, 0, (-2.68, .02, 2.01 + extra, 1.29 + extra, 3, -.29)),
        (tau / 4, -4.13, 1.85, (-3.55, 0, 1.09 + extra, .70 + extra, 3, .14)),
    ):
        points, faces = coil(True, band)
        indices.extend(len(vertices) + k for k in faces)
        c, s = cos(angle), sin(angle)
        for x, y, z, nx, ny, nz, u, v in points:
            vertices.append((x, y0 + c*y - s*z, z0 + s*y + c*z, nx, c*ny - s*nz, s*ny + c*nz, u, v))
    return vertices, indices


def mesh(vertices, indices):
    fields = ((2, 1, 0), (2, 4, 12), (1, 7, 24))
    decl = chunk(0x5100, *(chunk(0x5110, pack("<5H", 0, kind, semantic, offset, 0)) for kind, semantic, offset in fields))
    data = chunk(0x5210, *(pack("<8f", *v) for v in vertices))
    geometry = chunk(0x5000, pack("<I", len(vertices)), decl, chunk(0x5200, pack("<HH", 0, 32), data))
    sub = chunk(0x4000, b"RopeHemp\n", pack("<?I?", False, len(indices), False), pack(f"<{len(indices)}H", *indices), geometry)
    limits = [fn(v[k] for v in vertices) for fn in (min, max) for k in range(3)]
    bounds = chunk(0x9000, pack("<7f", *limits, max(hypot(*v[:3]) for v in vertices)))
    return b"\x00\x10[MeshSerializer_v1.100]\n" + chunk(0x3000, b"\0", sub, bounds)


if __name__ == "__main__":
    for name, worn in (("RopeCoil.mesh", False), ("RopeWrap.mesh", True)):
        (Path(argv[1]) / name).write_bytes(mesh(*coil(worn)))
    for name, extra in (("Body", 0), ("Broad", .26)):
        legs = [(-3.35, -.13, 1.95 + extra, 1.18 + extra, 3, -.39),
                (-7.8, 0, 1.04 + extra * .6, .61 + extra * .6, 3, .12)]
        (Path(argv[1]) / f"Rope{name}.mesh").write_bytes(mesh(*bundle(torso(extra, False) + legs)))
        (Path(argv[1]) / f"Carry{name}.mesh").write_bytes(mesh(*bundle(torso(extra, True))))
        (Path(argv[1]) / f"Kneel{name}.mesh").write_bytes(mesh(*kneeling(extra)))
