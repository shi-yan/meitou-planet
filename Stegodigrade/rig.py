"""Run from the repository root with Blender 5 in background mode."""
from math import atan2, cos, pi, sin, tau
from pathlib import Path

import bpy
import numpy as np
from mathutils import Euler, Matrix, Vector

OUT = Path("Stegodigrade").resolve()
SOURCE = OUT.parent / "20261225082806_b90ef771.fbx"
CLIPS = dict(idle1=120, walk=36, run=20, attack1=36, gotosleep=78, sleep=60)
# Lateral offset, shoulder, ankle and lateral inner edge at the leg socket.
LEGS = [(.095, -.248, -.305, .055), (.141, -.020, -.056, .102),
        (.177, .169, .145, .132), (.148, .372, .383, .093)]
SPINE = {"Rump": .37, "Belly": .16, "Chest": -.02, "Neck": -.245, "Bip01 Head": -.388}
C = bpy.context
D = bpy.data


def smooth(x):
    x = min(1, max(0, x))
    return x * x * (3 - 2 * x)


def ray(x, z):
    return 'Ray.%02d' % (round(atan2(z - .256, x) * 12 / tau) % 12)


def suffix(i, side):
    return '.%02d.%s' % (i, 'L' if side > 0 else 'R')


def armature(scene):
    rig = D.objects.new('StegodigradeRig', D.armatures.new('Stegodigrade'))
    scene.collection.objects.link(rig)
    C.view_layer.objects.active = rig
    rig.select_set(True)
    bpy.ops.object.mode_set(mode='EDIT')
    bones = rig.data.edit_bones

    def bone(name, point, parent=None, length=.04):
        b = bones.new(name)
        b.head = point
        b.tail = b.head + Vector((0, length, 0))
        if parent:
            b.parent = bones[parent]

    bone('Bip01', (0, 0, 0))
    bone('Chest', (0, -.02, .264), 'Bip01', .18)
    bone('Belly', (0, .16, .264), 'Chest', .21)
    bone('Rump', (0, .37, .264), 'Belly', .13)
    bone('Neck', (0, -.245, .264), 'Chest', .225)
    bone('Bip01 Head', (0, -.388, .264), 'Neck', .143)
    bone('Snout', (0, -.49, .256), 'Bip01 Head', .102)
    for k in range(12):
        angle = k * tau / 12
        bone('Ray.%02d' % k, (.018*cos(angle), -.565, .256+.018*sin(angle)), 'Snout', .025)
    for i, (x, y, foot, _) in enumerate(LEGS):
        for side in (-1, 1):
            tag = suffix(i, side)
            bone('Haunch'+tag, (side*x, y, .21), ('Neck', 'Chest', 'Belly', 'Rump')[i])
            bone('Foot'+tag, (side*x, foot, .093), 'Haunch'+tag)
            bone('Sole'+tag, (side*x, foot, .018), 'Foot'+tag)
    bpy.ops.object.mode_set(mode='OBJECT')
    rig.data.display_type = 'STICK'
    return rig


def weights(x, y, z):
    if y < -.49:
        flex = smooth((-.55-y)/.017) * smooth(((x*x+(z-.256)**2)**.5-.019)/.039)
        nose = smooth((-.49-y)/.054)
        return {'Bip01 Head': 1-nose, 'Snout': nose-flex, ray(x,z): flex}

    trunk = {}
    for name, center in SPINE.items():
        if y >= center or name == 'Bip01 Head':
            if trunk:
                t = smooth((y-center)/(previous-center))
                trunk[key] = t
                trunk[name] = 1-t
            else:
                trunk[name] = 1
            break
        key, previous = name, center
        trunk[name] = 0

    if z >= .213:
        return trunk
    i = min(range(4), key=lambda j: abs(y - LEGS[j][2]))
    _, hip, _, edge = LEGS[i]
    tag = suffix(i, 1 if x > 0 else -1)
    outer = smooth((abs(x)-edge+.026)/.052) * smooth((.124-abs(y-hip))/.045)
    leg = smooth((.105-z)/.032)
    leg += (1-leg)*outer*smooth((.213-z)/.098)
    sole = smooth((.095-z)/.042)
    thigh = smooth((z-.094)/.068)
    result = {k: v*(1-leg) for k,v in trunk.items()}
    result.update({'Haunch'+tag: leg*thigh, 'Foot'+tag: leg*(1-thigh-sole), 'Sole'+tag: leg*sole})
    return result


def bind(mesh, rig):
    mesh.data.transform(mesh.matrix_world)
    mesh.matrix_world = Matrix.Identity(4)
    mesh.name = 'Stegodigrade'
    for p in mesh.data.polygons:
        p.use_smooth = True
    groups = [mesh.vertex_groups.new(name=b.name) for b in rig.data.bones]
    w = np.zeros((len(mesh.data.vertices),len(groups)))
    for v in mesh.data.vertices:
        for key, value in weights(*v.co).items():
            w[v.index, mesh.vertex_groups[key].index] = value

    # Blend across connected shoulder loops only, preserving the claws and separate feelers.
    edges = np.array([e.vertices[:] for e in mesh.data.edges])
    a,b = np.concatenate([edges, edges[:,::-1]]).T
    mask = np.array([.055 < v.co.z < .235 and v.co.y > -.45 for v in mesh.data.vertices])
    for _ in range(3):
        neighbors = np.zeros_like(w)
        np.add.at(neighbors, a, w[b])
        w[mask] = .5*(w[mask]+neighbors[mask]/np.bincount(a, minlength=len(w))[mask,None])
    for i,row in enumerate(w):
        keep = row.argsort()[-4:]
        total = row[keep].sum()
        for j in keep:
            if row[j] > 0:
                groups[j].add([i], float(row[j]/total), 'REPLACE')
    mesh.parent = rig
    mesh.modifiers.new('Skin','ARMATURE').object = rig


def step(phase, running):
    stance = .54 if running else .68
    stride = .184 if running else .136
    u = max(0, (phase-stance)/(1-stance))
    lift = sin(pi*u)**2
    return stride*(phase-.5*stance-smooth(u)), lift*(.068 if running else .043), .28*sin(tau*u)*lift


def pose(rig, clip, t):
    # All rest axes coincide. Set world-space targets for the planted feet.
    transforms = {}

    def move(key, delta=(0,0,0), angles=(0,0,0), absolute=False):
        p = rig.pose.bones[key]
        pivot = p.bone.head_local
        m = Matrix.Translation(Vector(delta)+pivot) @ Euler(angles).to_matrix().to_4x4() @ Matrix.Translation(-pivot)
        parent = transforms[p.parent.name] if p.parent else Matrix.Identity(4)
        transforms[key] = m if absolute else parent @ m
        local = parent.inverted() @ transforms[key]
        p.location = local @ pivot - pivot
        p.rotation_quaternion = local.to_quaternion()

    phase = tau*t
    run = clip == 'run'
    gait = float(run or clip == 'walk')
    rest = smooth(t) if clip == 'gotosleep' else float(clip == 'sleep')
    breath = sin(phase) * (1-gait)
    brace = hit = 0
    if clip == 'attack1':
        brace = smooth(t/.42)-smooth((t-.42)/.2)
        hit = smooth((t-.42)/.245)-smooth((t-.665)/.335)

    sway = gait*sin(phase)
    bob = gait*(.014 if run else .007)*sin(2*phase)
    drop = -.077*rest + .005*breath + bob - .024*brace + .013*hit
    shift = .042*brace-.077*hit
    move('Bip01')
    move('Chest', (.012*sway,shift,drop), (.024*sway+.08*hit, .046*sway, .026*sway))
    move('Belly', angles=(.012*breath,.009*sway,-.04*sway))
    move('Rump', angles=(-.018*breath,-.024*sway,-.043*sway))
    move('Neck', angles=(.20*rest-.16*brace+.053*hit+.025*sway,0,.036*sway))
    scan = sin(phase)*(1-gait)*(1-rest)
    move('Bip01 Head', angles=(.15*rest+.085*scan+.024*breath, .048*scan, .17*scan))
    move('Snout', (0,-.018*hit,0), (.055*sin(phase*2)*(1-rest),0,.055*scan))
    for k in range(12):
        angle = tau*k/12
        curl = (.18*sin(phase*3+angle)+.09*sin(phase*5-angle))*(1-.87*rest)+.32*hit-.25*rest
        move('Ray.%02d'%k, angles=(curl*sin(angle),0,-curl*cos(angle)))

    for i,(x,y,ankle,_) in enumerate(LEGS):
        for side in (-1,1):
            tag = suffix(i,side)
            f = (t + (side < 0)*.5 + i*(.32 if run else .375)) % 1
            dy, dz, pitch = step(f,run) if gait else (0,0,0)
            spread = side*(.028*rest+.19*dz)
            move('Haunch'+tag, angles=(dy*2.8-shift*2, -spread*3,0))
            move('Foot'+tag, (.8*spread,.72*dy+.23*shift,.65*dz+.38*drop), (pitch*.6,0,0), True)
            move('Sole'+tag, (spread,dy,dz+.0011), (pitch,0,0), True)


def animate(scene, rig):
    scene.render.fps = 30
    rig.animation_data_create()
    for name, duration in CLIPS.items():
        action = D.actions.new(name)
        action.use_fake_user = True
        rig.animation_data.action = action
        for frame in range(duration+1):
            pose(rig, name, frame/duration)
            for p in rig.pose.bones:
                for channel in ('location','rotation_quaternion'):
                    p.keyframe_insert(data_path=channel,frame=frame+1,group=p.name)
    rig.animation_data.action = D.actions['idle1']
    scene.frame_end = CLIPS['idle1']+1
    scene.frame_set(1)


def save():
    for area in C.screen.areas:
        if area.type == 'VIEW_3D':
            space = area.spaces.active
            space.region_3d.view_distance = 1.72
            space.region_3d.view_location = (0,0,.34)
            space.region_3d.view_rotation = Euler((1.35,0,1.13)).to_quaternion()
            space.shading.color_type = 'TEXTURE'
            space.overlay.show_overlays = False
    bpy.ops.wm.save_as_mainfile(filepath=str(OUT/'Stegodigrade.blend'))
    # Match the unprefixed clip names used by the game.
    from io_scene_fbx import export_fbx_bin as exporter
    original = exporter.get_blenderID_name

    def clip_name(ref, *args, **kwargs):
        name = original(ref, *args, **kwargs)
        prefix, _, clip = name.partition('|')
        return clip if prefix == 'StegodigradeRig' and clip in CLIPS else name

    exporter.get_blenderID_name = clip_name
    try:
        export_fbx()
    finally:
        exporter.get_blenderID_name = original


def export_fbx():
    bpy.ops.export_scene.fbx(filepath=str(OUT/'Stegodigrade.fbx'), add_leaf_bones=False,
                             bake_anim_use_nla_strips=False, bake_anim_use_all_actions=True,
                             bake_anim_simplify_factor=0, path_mode='COPY', embed_textures=True)


bpy.ops.wm.read_factory_settings(use_empty=True)
bpy.ops.import_scene.fbx(filepath=str(SOURCE))
body = C.scene.objects[0]
skeleton = armature(C.scene)
bind(body, skeleton)
animate(C.scene, skeleton)
save()
