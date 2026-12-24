"""Export Grub.blend from Blender's background mode. Run from the project root."""
import struct
import subprocess
from pathlib import Path

import bpy
import numpy as np
from mathutils import Matrix


OUT = Path("mods/Gallowmaw")
SCALE = 60
SCENE = bpy.context.scene
BODY = bpy.data.objects["Grub"]
RIG = bpy.data.objects["GrubRig"]
# Keep the game pivot at ground level. Move the bind mesh and the whole animated
# trunk together so the root sits at mid-length, just above the resting soles.
OFFSET = Matrix.Translation((0, -0.072, -0.020))


def support_chains():
    """Four pairs span the body within CharacterIkRig's eight-leg limit."""
    bpy.context.view_layer.objects.active = RIG
    bpy.ops.object.mode_set(mode="EDIT")
    bones = RIG.data.edit_bones

    def child(name, parent, y, z):
        bone = bones.new(name)
        bone.parent = parent
        bone.head = (parent.head.x, y, z)
        bone.tail = (parent.head.x, y + .02, z)
        return bone

    # Head is the ancestor of the entire spine. Keep the head socket on a
    # separate leaf so the IK solver doesn't discard every leg as a facial bone.
    head = bones["Head"]
    child("Bip01 Head", head, head.head.y, head.head.z)
    for pair in (0, 2, 5, 7):
        for side in ("L", "R"):
            suffix = f".{pair:02}.{side}"
            # The existing animated foot drives the bend. Start inside the
            # flank for enough terrain probe range and allow soft toes to sink.
            knee = bones["Foot" + suffix]
            y = knee.head.y
            hip = child("Haunch" + suffix, knee.parent, y - .031, .18)
            hip.head.x = hip.tail.x = knee.head.x
            knee.parent = hip
            child("Sole" + suffix, knee, y - .014, .023)
    bpy.ops.object.mode_set(mode="OBJECT")


support_chains()
BONES = list(RIG.data.bones)
HANDLES = {bone.name: i for i, bone in enumerate(BONES)}
BASIS = Matrix(((1, 0, 0, 0), (0, 0, 1, 0), (0, -1, 0, 0), (0, 0, 0, 1)))


def pack(fmt, *values):
    return struct.pack("<" + fmt, *values)


def chunk(tag, body, excluded=0):
    return pack("HI", tag, 6 + len(body) - excluded) + body


def line(name):
    return (name + "\n").encode()


def local(bone):
    if bone.parent:
        rest = bone.parent.matrix_local.inverted() @ bone.matrix_local
        return OFFSET @ rest if bone.parent.name == "Root" else rest
    return BASIS @ bone.matrix_local


def animation(action):
    RIG.animation_data.action = action
    bpy.context.view_layer.update()
    first, last = map(int, action.frame_range)
    tracks = [bytearray() for _ in BONES]
    previous = [None] * len(BONES)
    for frame in range(first, last + 1):
        SCENE.frame_set(frame)
        for i, bone in enumerate(BONES):
            pose = RIG.pose.bones[bone.name]
            q = pose.rotation_quaternion.copy()
            if previous[i] and q.dot(previous[i]) < 0:
                q.negate()
            previous[i] = q

            # Ogre translations are offsets in the parent's frame.
            delta = local(bone).to_3x3() @ pose.location * SCALE
            key = pack("8f", (frame - first) / SCENE.render.fps, q.x, q.y, q.z, q.w, *delta)
            tracks[i].extend(chunk(0x4110, key))

    header = line(action.name) + pack("f", (last - first) / SCENE.render.fps)
    return chunk(0x4000, header + b"".join(chunk(0x4100, pack("H", i) + track) for i, track in enumerate(tracks)))


def skeleton():
    data = bytearray(pack("H", 0x1000) + line("[Serializer_v1.80]") + chunk(0x1010, pack("H", 1)))
    for i, bone in enumerate(BONES):
        name = line({"Root": "Bip01", "Head": "Chest"}.get(bone.name, bone.name))
        m = local(bone)
        q = m.to_quaternion()
        rest = pack("H7f", i, *(m.translation * SCALE), q.x, q.y, q.z, q.w)
        data.extend(chunk(0x2000, name + rest, len(name)))

    for i, bone in enumerate(BONES):
        if bone.parent:
            data.extend(chunk(0x3000, pack("HH", i, HANDLES[bone.parent.name])))
    for action in bpy.data.actions:
        data.extend(animation(action))
    (OUT / "Gallowmaw.skeleton").write_bytes(data)


def mesh():
    source = BODY.data
    source.calc_loop_triangles()
    source.calc_tangents()
    uv = source.uv_layers.active.data
    vertices = {}
    indices = []
    payload = bytearray()
    weights = bytearray()
    positions = []
    for face in source.loop_triangles:
        for loop in face.loops:
            v = source.vertices[source.loops[loop].vertex_index]
            u, t = uv[loop].uv
            corner = source.loops[loop]
            key = (v.index, u, t, corner.bitangent_sign)
            if key not in vertices:
                index = len(vertices)
                vertices[key] = index
                pos = BASIS @ OFFSET @ v.co * SCALE
                positions.append(pos)
                payload.extend(pack("12f", *pos, *(BASIS @ v.normal), u, 1 - t, *(BASIS @ corner.tangent), corner.bitangent_sign))
                for group in v.groups:
                    name = BODY.vertex_groups[group.group].name
                    sole = name.replace("Foot.", "Sole.")
                    handle = HANDLES.get(sole, HANDLES[name])
                    weights.extend(chunk(0x4100, pack("IHf", index, handle, group.weight)))
            indices.append(vertices[key])

    elements = [(2, 1, 0), (2, 4, 12), (1, 7, 24), (3, 9, 32)]
    layout = b"".join(chunk(0x5110, pack("5H", 0, kind, semantic, offset, 0)) for kind, semantic, offset in elements)
    buffer = chunk(0x5200, pack("HH", 0, 48) + chunk(0x5210, payload))
    geometry = chunk(0x5000, pack("I", len(vertices)) + chunk(0x5100, layout) + buffer)
    part = line("Gallowmaw") + pack("?I?", False, len(indices), False) + pack(f"{len(indices)}H", *indices)
    data = pack("?", True) + chunk(0x4000, part + geometry + weights)
    data += chunk(0x6000, line("Gallowmaw.skeleton"))
    box = [fn(axis) for fn in (min, max) for axis in zip(*positions)]
    data += chunk(0x9000, pack("7f", *box, max(p.length for p in positions)))
    (OUT / "Gallowmaw.mesh").write_bytes(pack("H", 0x1000) + line("[MeshSerializer_v1.100]") + chunk(0x3000, data))


def surface_points(source, size):
    """Rasterize bind-space positions into the diffuse UV atlas in batches."""
    points = np.full((size, size, 3), np.nan, dtype=np.float32)
    uv = np.array([loop.uv for loop in source.uv_layers.active.data])
    uv[:, 1] = 1 - uv[:, 1]
    uv = uv * size - .5
    vertices = np.array([v.co for v in source.vertices])
    loops = np.array([loop.vertex_index for loop in source.loops])
    triangles = np.array([face.loops[:] for face in source.loop_triangles])

    for batch in np.array_split(triangles, 64):
        corners = uv[batch]
        low = np.maximum(0, np.ceil(corners.min(axis=1)).astype(int))
        high = np.minimum(size, np.floor(corners.max(axis=1)).astype(int) + 1)
        width, height = np.maximum(0, high - low).T
        counts = width * height
        ids = np.repeat(np.arange(len(batch)), counts)
        local = np.arange(len(ids)) - (np.cumsum(counts) - counts)[ids]
        x = low[ids, 0] + local % width[ids]
        y = low[ids, 1] + local // width[ids]

        a, b, c = corners[ids].transpose(1, 2, 0)
        dx, dy = np.array([x, y]) - a
        bx, by = b - a
        cx, cy = c - a
        det = bx * cy - by * cx
        det[abs(det) < 1.e-10] = np.nan
        u = (dx * cy - dy * cx) / det
        v = (dy * bx - dx * by) / det
        inside = (u >= 0) & (v >= 0) & (u + v <= 1)
        weights = np.stack([1 - u - v, u, v], axis=1)
        coords = vertices[loops[batch[ids[inside]]]]
        points[y[inside], x[inside]] = np.einsum("ij,ijk->ik", weights[inside], coords)
    return points


def mottling(points, frequency, rng):
    """Smooth 3D value noise follows the skin across UV seams."""
    grid = rng.uniform(-1, 1, (64, 64, 64))
    p = points * frequency
    cell = np.floor(p).astype(int)
    t = p - cell
    t = t * t * (3 - 2 * t)
    result = np.zeros(len(points))
    for corner in np.ndindex(2, 2, 2):
        blend = np.where(corner, t, 1 - t).prod(axis=1)
        result += blend * grid[tuple(((cell + corner) % 64).T)]
    return result


def gloss_map():
    size = 1024
    atlas = surface_points(BODY.data, size)
    mask = np.isfinite(atlas[:, :, 2])
    points = atlas[mask]
    rng = np.random.default_rng(314)
    patches = mottling(points, 18, rng)
    grain = mottling(points, 85, rng)
    back = np.clip((points[:, 2] - .095 + .016 * patches) / .16, 0, 1)
    back = back * back * (3 - 2 * back)

    raw = subprocess.check_output(["ffmpeg", "-loglevel", "error", "-i", "Worm/Grub_roughness.png",
                                   "-vf", "extractplanes=r", "-f", "rawvideo", "-"])
    original = 255 - np.frombuffer(raw, dtype=np.uint8).reshape(size, size)
    gloss = np.zeros_like(original)
    gloss[mask] = np.clip(original[mask] * (.105 + .35 * back) * (1 + .47 * patches + .28 * grain), 4, 105)
    print("Belly / back gloss:", gloss[mask][back == 0].mean(), gloss[mask][back == 1].mean())

    # Pad islands so filtering doesn't draw dark seams.
    for _ in range(6):
        pad = np.maximum.reduce([np.roll(gloss, step, axis) for axis in (0, 1) for step in (-1, 1)])
        gloss = np.where(gloss, gloss, pad)
    return np.repeat(gloss[:, :, None], 3, axis=2).tobytes()


# Meitou stores gloss in diffuse alpha and normal X in normal alpha.
def texture(kind, pixels=None):
    path = Path("Worm") / f"Grub_{kind}.png"
    source = ["-i", path] if pixels is None else ["-f", "rawvideo", "-pix_fmt", "rgb24", "-s", "1024x1024", "-i", "-"]
    filters = "[1:v]format=rgba,extractplanes=r[a];[0:v]format=rgb24[rgb];[rgb][a]alphamerge,format=rgba"
    subprocess.run([
        "ffmpeg", "-loglevel", "error", "-y", "-i", path, *source,
        "-filter_complex", filters, "-frames:v", "1", OUT / f"Gallowmaw_{kind}.png",
    ], input=pixels, check=True)


mesh()
skeleton()
texture("color", gloss_map())
texture("normal")
