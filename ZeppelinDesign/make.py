"""Blender 5.3: run in background with --factory-startup -P make.py."""
import bpy
from math import pi, sin, cos
from mathutils import Vector
from pathlib import Path

import sys
from random import Random

source = Path(__file__).resolve().parent
sys.path.insert(0,str(source))
sys.dont_write_bytecode = True
from scout_assets import atlas, map_faces, export_parts

out = source/'Scout'
out.mkdir(exist_ok=True)
scene = bpy.context.scene
bpy.ops.object.select_all(action='SELECT')
bpy.ops.object.delete()
palette = dict(canvas='aa987d', linen='948673', rust='884434', iron='393536',
               oak='635045', cedar='806855', brass='89694a', rope='59493d', hide='443831',
               tin='83817c', oxide='825441', zinc='686e70', green='62675a', soot='494849',
               sack='746453', chalk='b5a78b')
rng = Random(472)
material = atlas(out,palette)

def part(name, pivot):
    global origin, vertices, faces, colors, label, segments
    label, origin = name, Vector(pivot)
    vertices, faces, colors = [], [], []
    segments = {}

def surface(points, polygons, color):
    start = len(vertices)
    vertices.extend(Vector(p)-origin for p in points)
    for f in polygons:
        faces.append(tuple(start+i for i in f))
        colors.append(color)

def finish():
    mesh = bpy.data.meshes.new(label)
    mesh.from_pydata(vertices, [], faces)
    assert not mesh.validate()
    obj = bpy.data.objects.new(label, mesh)
    scene.collection.objects.link(obj)
    obj.location = origin
    mesh.update()
    map_faces(mesh,colors,palette,material,segments)
    return obj

def rod(a,b,r,c,n=8,end=None):
    d = Vector(b)-Vector(a)
    q = d.to_track_quat('Z','Y')
    points = [Vector(p)+q @ Vector((w*cos(i*2*pi/n),w*sin(i*2*pi/n),0))
              for p,w in [(a,r),(b,end if end is not None else r)] for i in range(n)]
    polys = [(i,(i+1)%n,n+(i+1)%n,i+n) for i in range(n)]
    surface(points, polys+[range(n-1,-1,-1),range(n,n*2)],c)

def box(x,y,z,l,w,h,c):
    surface([(x+i*l/2,y+j*w/2,z+k*h/2) for k in (-1,1) for j in (-1,1) for i in (-1,1)],
            [(0,2,3,1),(4,5,7,6),(0,1,5,4),(2,6,7,3),(0,4,6,2),(1,3,7,5)],c)

part('Envelope',(0,0,6.35))
profile = [(-8,.16),(-7.8,.79),(-7.25,1.51),(-6.8,1.89),(-6.36,2.16),(-5.9,2.38),
           (-5.42,2.56),(-4,2.88),(-2,3),(0,2.96),(2,2.74),(4,2.25),(5.6,1.54),(6.8,.84),(7.7,.41),(8,.09)]
def point(x,r,t):
    return Vector((x,r*cos(t),6.35+r*sin(t)))

def strip(x,r,u,s,c=None):
    for i in range(40):
        a,b = i*pi/20,(i+1)*pi/20
        surface([point(x,r,a),point(x,r,b),point(u,s,b),point(u,s,a)],[(0,1,2,3)],
                c or rng.choice(['linen','canvas','canvas','linen','sack'] if i%4<2 else ['canvas','linen','canvas']))

for i,((x,r),(u,s)) in enumerate(zip(profile,profile[1:])):
    strip(x,r,u,s,'rust' if i in (3,5) else None)
    for j in range(10):
        rod(point(x,r,j*pi/5),point(u,s,j*pi/5),.014,'rope',5)
# Repairs follow the conical panels. Leave clearance above the canvas.
def repair(i, angle, span, shade):
    x,r = profile[i]
    u,s = profile[i+1]
    def patch_point(f,t):
        return point(x+(u-x)*f,r+(s-r)*f+.09*a+.025,angle+span*t)
    for k in range(6):
        a,b = k/6,(k+1)/6
        segments[len(faces)] = k
        surface([patch_point(.22+.09*a,a),patch_point(.22+.09*b,b),patch_point(.72+.09*b,b),patch_point(.72+.09*a,a)],[(0,1,2,3)],shade)
        for f in (.22,.72):
            rod(patch_point(f+.09*a-.025,a),patch_point(f+.09*a+.025,a),.012,'rope',4)
        for t in (0,1):
            f = .22+a*.5
            rod(patch_point(f+.09*t,t-.057),patch_point(f+.09*t,t+.057),.012,'rope',4)

for i,angle,span in [(7,3,.26),(9,3.38,.18),(10,2.75,.26),(8,-.22,.25),(11,.1,.29),
                     (8,3.35,.37),(6,2.52,.32),(7,-.52,.33),(10,-.15,.47),(11,3.1,.45),(9,2.25,.35)]:
    repair(i,angle,span,'sack' if i%2 else 'chalk')
for i in (7,8,9,10,11,13):
    x,r = profile[i]
    slope = (profile[i+1][1]-profile[i-1][1])/(profile[i+1][0]-profile[i-1][0])
    strip(x-.105,r+.026-.105*slope,x+.105,r+.026+.105*slope,'hide')
    for sign in (-1,1):
        if i==13: continue
        a = Vector((x,sign*r*.8,6.35-r*.6))
        rod(a,(x,sign*(r*.8+.10),a.z),.15,'brass',10)
        for dx in (-.13,.13):
            rod(a,(x*.81+dx,sign*1.02,1.55),.031,'rope',6)
rod((-8.13,0,6.35),(-7.97,0,6.35),.09,'iron',16,.26)
rod((7.95,0,6.35),(8.1,0,6.35),.21,'iron',12,.04)
for j in range(4):
    t = j*pi/2
    corners = [point(x,r,t) for x,r in [(5.8,.45),(7.96,.06),(8.18,2.37),(7.49,2.26)]]
    offset = Vector((0,-sin(t),cos(t)))*.045
    surface([p+offset*s for s in (-1,1) for p in corners],
            [(3,2,1,0),(4,5,6,7)]+[(i,(i+1)%4,(i+1)%4+4,i+4) for i in range(4)],'linen')
    for a,b in zip(corners,corners[1:]+corners[:1]):
        rod(a,b,.065,'hide')
finish()
def plate(a,b,base,top,depth,sign,color,folds=3,end=False):
    # Slightly skewed cut edges and a bent lower lip. Close the edges for views from the deck.
    def vertex(u,v,z):
        return (v*sign,u,z) if end else (u,v*sign,z)
    tilt = rng.uniform(-.09,.09)
    skew = rng.uniform(-.07,.07)
    points = []
    polys = []
    for i in range(folds+1):
        f = i/folds
        u = a+(b-a)*f
        v = depth+(.035*(i%2) if folds>4 else rng.uniform(-.024,.024))
        low = base+skew*f+rng.uniform(-.02,.02)
        high = top-skew*f+rng.uniform(-.015,.015)
        for d in (v,v-.025):
            points.extend([vertex(u,d+.035,low),vertex(u+tilt*.2,d,low+.18*(high-low)),vertex(u+tilt,d,high)])
        k = i*6
        if i==0:
            polys.extend([(0,1,4,3),(1,2,5,4)])
            continue
        for m,j in [(0,1),(1,2),(5,4),(4,3),(2,5),(3,0)]:
            polys.append((k-6+m,k+m,k+j,k-6+j))
    polys.extend([(k+3,k+4,k+1,k),(k+4,k+5,k+2,k+1)])
    if (sign>0) != end:
        polys = [face[::-1] for face in polys]
    surface(points,polys,color)

part('Gondola',(0,0,0))
# A half-ellipse at deck height, raked forward above a narrower keel.
def bow(t,h,offset=0):
    # Cut the centre of the upper rail down for depressed shots over the stem.
    flare = cos(t)**2
    return (-3.24-(1.54+.63*h+offset)*cos(t),
            (1.02+.06*h+offset)*sin(t),.49+1.06*h+(.15*h-.04)*flare-.37*h*flare**6)

# Reinforced socket at the forward deck edge. The removable turret supplies its own post.
socket = (bow(0,.2)[0]+.09,0,.955)
sx,_,sz = socket
rod((sx+.055,0,.69),(sx,0,sz-.05),.255,'iron',12,.225)
rod((sx,0,sz-.05),socket,.29,'oxide',12)
for side in (-1,1):
    rod((sx+.34,side*.32,.705),(sx,side*.17,sz-.05),.042,'iron',6)
    rod((sx+.12,side*.21,sz),(sx+.12,side*.21,sz+.025),.035,'iron',6)

for j in range(11):
    box(.35,(j-5)*.18,.63,7.18,.176,.15,'oak' if j%2 else 'cedar')

for i in range(16):
    a,b = (i-8)*pi/16,(i-7)*pi/16
    # Deck and underside meet the straight planks at the spring of the bow.
    for h,z,face in [(.2,.705,(0,2,1)),(0,.49,(0,1,2))]:
        surface([(-3.24,0,z),(*bow(a,h)[:2],z),(*bow(b,h)[:2],z)],[face],'oak' if h else 'iron')
    for low,high,c in [(0,.27,'iron'),(.27,1,'soot')]:
        surface([bow(a,low),bow(b,low),bow(b,high),bow(a,high)],[(0,1,2,3)],c)
    for h,r in [(0,.082),(1,.062)]:
        rod(bow(a,h,.04),bow(b,h,.04),r,'iron')
    if i%2==0:
        rod(bow(a,0,.085),bow(a,1,.085),.056,'iron',6)
        for h in (.18,.88):
            rod(bow(a,h,.08),bow(a,h,.16),.034,'brass',6)
    for low,high,c,d in [(0,.37,'oxide' if i//3%2 else 'soot',.08),
                         (.31,1,['tin','green','zinc','tin','oxide','zinc','green','tin'][i//2],.045)]:
        depth = d+.028*(i//2%2)
        surface([bow(t,h,o) for o in (depth,depth-.03) for t,h in
                 [(a,low),(b,low),(b,high),(a,high)]],
                [(3,2,1,0),(4,5,6,7),(0,1,5,4),(1,2,6,5),(2,3,7,6),(3,0,4,7)],c)

for s in (-1,1):
    y = s*1.02
    for x,l in [(-1.42,3.64),(2.8,2.4)] if s==-1 else [(.38,7.24)]:
        box(x,y,1.07,l,.065,.81,'soot')
        box(x,y,.62,l,.17,.14,'iron')
        rod((x-l/2,y,1.55),(x+l/2,y,1.55),.047,'iron')
    cuts = [-4,-3.2,-2.04,-1.38,-.24,.36,1.66,2.31,3.39,4]
    for i,(a,b) in enumerate(zip(cuts,cuts[1:])):
        if i==0 or (s<0 and i==5): continue
        plate(a-(.10 if i not in (0,6) else 0),b,rng.uniform(.45,.64),rng.uniform(1.42,1.64),
              1.09+.055*(i%2),s,['zinc','green','oxide','tin','zinc','tin','tin','soot','green'][i],
              16 if i in (1,6) else 3)
    for a,b,low,high,c in [(-2.5,-1.58,.54,.85,'soot'),
                           (-1.17,-.42,1.03,1.54,'green'),(-.54,.27,.65,.96,'oxide'),
                           (2.19,3.18,.86,1.28,'zinc'),(3.16,3.83,.54,.93,'tin')]:
        plate(a,b,low,high,1.205,s,c)
        for u in (a+.09,b-.09):
            rod((u,s*1.16,high-.095),(u,s*1.25,high-.095),.031,'iron',6)
    for x in (-3.24,-1.62,0,1.62,3.24):
        box(x,s*1.19,1.1,.095,.105,rng.uniform(1.1,1.35),'iron')
        for z in (.69,1.47):
            rod((x,y,z),(x,s*1.27,z),.04,'brass',6)
    for a,b in [(-3.24,-2.38),(0,-.91),(3.24,3.97)]:
        rod((a,s*1.25,.67),(b,s*1.25,1.48),.057,'iron',4)
    if s==1:
        for i,c in enumerate(['green','tin','zinc']):
            plate(-1.07+.69*i,-.28+.69*i,.51,1.42,4.04+.055*(i%2),s,c,12 if i==1 else 3,True)
        rod((s*4.16,-1.08,.71),(s*4.16,1.08,.68),.064,'iron')
    if s<0:
        box(1,-1.19,.36,1.14,.32,.07,'oak')
        for x in (.51,1.49):
            box(x,-1.06,.51,.07,.09,.36,'iron')
    y = s*.81
    rod((-3.9,y,.08),(3.9,y,.08),.08,'iron')
    for side in (-1,1):
        rod((side*3.9,y,.08),(side*4.27,y,.27),.08,'iron')
        rod((side*2.7,y,.08),(side*2.47,y,.63),.11,'iron')
        if s == side == 1: box(side*3.97,0,1.11,.14,2,.95,'soot')
        if s == side == 1: box(side*3.97,0,1.59,.18,2.16,.13,'iron')
    rod((3.9,y,1.3),(4.84,0,1.94),.083,'iron')
def pannier(x,sign,name,cloth):
    # Full, pinched canvas body, with a folded top and two straps hooked over the gunwale.
    def p(u,d,h):
        return (x+u,sign*(1.54+d),1.02+h)
    marker = bpy.data.objects.new(name,None)
    marker.location = p(0,0,0)
    scene.collection.objects.link(marker)
    rings = [(-.5,.43,.145),(-.43,.56,.23),(-.12,.60,.275),(.22,.56,.24),(.34,.51,.17),(.39,.45,.11)]
    points = []
    polys = []
    for j,(z,w,d) in enumerate(rings):
        for k in range(16):
            t = sign*k*pi/8
            u,v = cos(t),sin(t)
            points.append(p(w*u/(abs(u)+.0001)**.5,d*v/(abs(v)+.0001)**.5,z+.018*sin(t*3+j)))
            i = j*16+k
            n = j*16+(k+1)%16
            if j: polys.append((i-16,n-16,n,i))
    surface(points,polys+[range(15,-1,-1),range(80,96)],cloth)
    rod(p(-.59,.025,.34),p(.59,.025,.34),.122,'linen',12)
    rod(p(-.57,.20,.235),p(.57,.20,.235),.052,'hide')
    for u in (-.34,.34):
        path = [(-.51,.57),(-.26,.47),(.04,.46),(.15,.39),(.25,.23),(.29,-.12),(.245,-.43),(.12,-.51),(-.20,-.47),(-.25,.28)]
        for (d,h),(e,k) in zip(path,path[1:]):
            rod(p(u,d,h),p(u,e,k),.052,'hide',4)
        box(*p(u,.29,.065),.15,.048,.115,'brass')
        box(*p(u,.32,.065),.083,.018,.061,'hide')
        rod(p(u,-.52,.55),p(u,-.52,.66),.06,'iron')
    box(*p(0,.277,-.195),.41,.078,.30,'sack')
    box(*p(0,.322,-.105),.43,.04,.10,'hide')
    rod(p(0,.34,-.13),p(0,.36,-.13),.031,'brass')

for sign,side in [(-1,'Port'),(1,'Starboard')]:
    pannier(-1.00,sign,side+'Forward','linen')
    pannier(2.47,sign,side+'Aft','sack')

box(3.5,0,1.38,.8,1,.99,'hide')
for i in range(7):
    box(3.17+i*.11,0,1.85,.041,1.04,.16,'iron')
for sign in (-1,1):
    rod((3.42,.42*sign,1.45),(3.42,.64*sign,1.45),.21,'brass',12)
    rod((3.42,.64*sign,1.45),(3.42,.64*sign,2.21),.09,'iron')
    rod((3.42,.64*sign,2.21),(3.65,.64*sign,2.28),.1,'iron')
rod((3.47,0,1.94),(5,0,1.94),.13,'iron')
box(1.62,0,1.43,.22,.32,1.48,'oak')
rod((1.52,0,2),(1.98,0,2),.13,'brass')
def wheel(t,r):
    return (1.91,r*cos(t),2+r*sin(t))
for i in range(24):
    rod(wheel(i*pi/12,.43),wheel((i+1)*pi/12,.43),.045,'cedar')
    if i%3==0: rod(wheel(0,0),wheel(i*pi/12,.54),.029,'oak')
finish()
part('Hatch',(.4,-1.12,.7))
for z in (.8,1.38):
    rod((.4,-1.12,z),(.4,-1.12,z+.15),.056,'brass')
box(1,-1.02,1.13,1.14,.07,.83,'soot')
plate(.44,1.53,.66,1.55,1.076,-1,'zinc',18)
plate(.86,1.5,.81,1.19,1.15,-1,'oxide')
for z in (.77,1.52):
    box(1,-1.1,z,1.17,.06,.1,'iron')
rod((.45,-1.2,.8),(1.55,-1.2,1.51),.055,'hide',4)
box(1.48,-1.22,1.28,.22,.08,.07,'brass')
finish()
part('Propeller',(5,0,1.94))
for s in (-1,1):
    rod((5,0,1.94),(5,.56*s,1.94+1.38*s),.085,'cedar',10,.18)
    rod((5,.56*s,1.94+1.38*s),(5,.64*s,1.94+1.58*s),.18,'cedar',10,.05)
rod((4.83,0,1.94),(5.19,0,1.94),.23,'iron',12)
rod((5.19,0,1.94),(5.28,0,1.94),.125,'brass')
finish()
mount = bpy.data.objects.new('BowMount',None)
mount.location = socket
scene.collection.objects.link(mount)
for name,x in [('Gunner',sx+1.29),('Pilot',2.54)]:
    marker = bpy.data.objects.new(name,None)
    marker.location = (x,0,.705)
    scene.collection.objects.link(marker)
scene.render.engine = 'CYCLES'
scene.cycles.samples = 12
scene.cycles.use_denoising = True
scene.cycles.max_bounces = 2
export_parts(out,scene.objects)
scene.world.node_tree.nodes.get('Background').inputs[0].default_value = (.83,.79,.74,1)
bpy.ops.object.light_add(type='SUN',location=(-5,-6,10))
sun = bpy.context.object
sun.rotation_euler = (.46,-.55,-.2)
sun.data.energy = 2.6
bpy.ops.object.camera_add()
camera = bpy.context.object
scene.camera = camera
camera.data.type = 'ORTHO'
scene.render.resolution_percentage = 100
scene.render.resolution_x = 1536
scene.render.resolution_y = 1024
bpy.context.preferences.filepaths.save_version = 0
for name, direction, size in [('quarter',(-.66,-1,.25),18),('side',(0,-1,0),18),('front',(-1,0,0),16),('deck',(0,0,1),13)]:
    deck = name=='deck'
    bpy.data.objects['Envelope'].hide_render = deck
    target = Vector((-.4 if deck else 0,0,1 if deck else 4.7))
    camera.location = target + Vector(direction)*32
    camera.rotation_euler = (-Vector(direction)).to_track_quat('-Z','Y').to_euler()
    if deck: camera.rotation_euler = (0,0,0)
    camera.data.ortho_scale = size
    scene.render.filepath = '//'+name+'.png'
    if name=='quarter':
        bpy.ops.wm.save_as_mainfile(filepath=str(out/'Zeppelin.blend'))
    bpy.ops.render.render(write_still=True)
