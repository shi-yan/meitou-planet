"""Blender 5 scout materials and rigid OGRE export."""
from math import sqrt
from struct import pack
import json
import bpy
import numpy as np


def noise(rng, rows, columns):
    """Smooth irregular stains, interpolated on a rectangular grid."""
    grid = rng.normal(size=(rows+1, columns+1))
    x, y = np.meshgrid(np.arange(512)*columns/512, np.arange(512)*rows/512)
    i, j = x.astype(int), y.astype(int)
    u, v = x-i, y-j
    return ((1-v)*((1-u)*grid[j,i]+u*grid[j,i+1]) +
            v*((1-u)*grid[j+1,i]+u*grid[j+1,i+1]))


sheet = ('tin','oxide','zinc','green','soot')

def swatch(name, value, rng):
    base = np.array(list(bytes.fromhex(value)))
    y, x = np.indices((512,512))
    fine = rng.normal(size=x.shape)
    patch = noise(rng,7,9)+noise(rng,32,32)*.55+noise(rng,90,95)*.35
    tone = 1+.08*patch+.07*fine
    if name in ('oak','cedar'):
        grain = y*.85 + 3*noise(rng,6,4) + .65*noise(rng,38,9)
        tone += .18*noise(rng,210,6) - .24*np.maximum(0,np.sin(grain))**5
    if name in ('canvas','linen','rust','sack','chalk'):
        tone += .105*patch-.1*np.abs(noise(rng,35,7))+.045*(np.cos(x*2)+np.sin(y*2))-.09*np.abs(noise(rng,10,5))
    rgb = base*tone[:,:,None]
    if name in ('iron','brass','hide'):
        corrosion = np.clip(patch+.42*fine-1,0,1)[:,:,None]
        rgb += corrosion*np.array([64,27,6])
    if name in sheet:
        runs = noise(rng,4,95)
        edge = np.minimum.reduce([x,y,511-x,511-y])
        pits = .65*patch+.33*fine+.25*runs+1.6*np.exp(-edge/42)
        rust = np.clip((pits-.62)*1.8,0,1)[:,:,None]
        rgb += (11*patch+12*runs+9*fine)[:,:,None]
        rgb = rgb*(1-rust)+rust*([110,65,42]+(17*fine-22*pits)[:,:,None])
    if name=='rust':
        rgb += np.clip(.8*patch+.45*fine-1.25,0,1)[:,:,None]*[70,100,78]
    return np.clip(rgb/255,0,1)


def atlas(folder, palette):
    rng = np.random.default_rng(9231)
    rgba = np.ones((2048,2048,4),dtype=np.float32)
    for i,(name,value) in enumerate(palette.items()):
        row, col = divmod(i,4)
        tile = rgba[row*512:(row+1)*512,col*512:(col+1)*512]
        tile[:,:,:3] = swatch(name,value,rng)
        # Meitou uses opaque diffuse alpha as gloss. Rust breaks up the sheen on sheet metal.
        if name in sheet:
            red, green, blue = tile[:,:,:3].transpose(2,0,1)
            tile[:,:,3] = np.clip(.08+.23*green-.4*np.maximum(red-blue,0),.035,.22)
        else:
            tile[:,:,3] = {'iron':.16, 'brass':.25, 'hide':.10, 'oak':.07, 'cedar':.07}.get(name,.035)
    image = bpy.data.images.new('Scout atlas',width=2048,height=2048,alpha=True)
    image.alpha_mode = 'CHANNEL_PACKED'
    image.pixels.foreach_set(rgba.ravel())
    image.filepath_raw = str(folder/'MeitouScout.png')
    image.file_format = 'PNG'
    image.save()
    image.pack()
    mat = bpy.data.materials.new('MeitouScout')
    nodes = mat.node_tree.nodes
    tex = nodes.new('ShaderNodeTexImage')
    tex.location = (-560,260)
    tex.image = image
    shader = nodes.get('Principled BSDF')
    roughness = nodes.new('ShaderNodeMath')
    roughness.operation = 'SUBTRACT'
    roughness.location = (-270,-160)
    roughness.inputs[0].default_value = 1
    mat.node_tree.links.new(tex.outputs['Alpha'],roughness.inputs[1])
    mat.node_tree.links.new(roughness.outputs[0],shader.inputs['Roughness'])
    mat.node_tree.links.new(tex.outputs[0],shader.inputs['Base Color'])
    return mat


def map_faces(mesh, colors, palette, mat, segments):
    """Reuse padded swatches, aligning wood grain to the longest face edge."""
    mesh.materials.append(mat)
    uv = mesh.uv_layers.new(name='Scout').data
    for face, key in zip(mesh.polygons,colors):
        row, col = divmod(list(palette).index(key),4)
        points = [mesh.vertices[i].co for i in face.vertices]
        axis = max((p-q for p,q in zip(points,points[1:]+points[:1])),key=lambda e:e.length)
        axis.normalize()
        across = face.normal.cross(axis)
        coords = [(p.dot(axis),p.dot(across)) for p in points]
        left, bottom = map(min,zip(*coords))
        right, top = map(max,zip(*coords))
        width, height = max(1,right-left),max(.8,top-bottom)
        if key in sheet:
            # Keep vertical rain tracks continuous across corrugations.
            for loop,p in zip(face.loop_indices,points):
                u = p.y if abs(p.x)>4.01 else p.x
                uv[loop].uv = ((col+.06+.88*((u+4.22)/8.44)) / 4,
                               (row+.06+.88*((p.z+.7 if mesh.name=='Hatch' else p.z)-.34)/1.44) / 4)
            continue
        if face.index in segments:
            segment = segments[face.index]
            for loop,(u,v) in zip(face.loop_indices,[(0,0),(0,1),(1,1),(1,0)]):
                uv[loop].uv = ((col+.06+.88*u)/4,(row+.06+.88*(segment+v)/6)/4)
            continue
        for loop,(u,v) in zip(face.loop_indices,coords):
            uv[loop].uv = ((col+.06+.88*(u-left)/width)/4,(row+.06+.88*(v-bottom)/height)/4)


def game(v, scale=10):
    return (scale*v.x,scale*v.z,-scale*v.y)


def chunk(tag,data):
    return pack('<HI',tag,len(data)+6)+data


def export_mesh(mesh, path):
    mesh.calc_loop_triangles()
    uv = mesh.uv_layers.active.data
    records, indices = {}, []
    for tri in mesh.loop_triangles:
        for i in tri.loops:
            p = mesh.vertices[mesh.loops[i].vertex_index].co
            normal = mesh.corner_normals[i].vector
            u,v = uv[i].uv
            record = pack('<8f',*game(p),*game(normal,1),u,1-v)
            indices.append(records.setdefault(record,len(records)))
    declaration = b''.join(chunk(0x5110,pack('<5H',0,t,s,offset,0))
                           for t,s,offset in [(2,1,0),(2,4,12),(1,7,24)])
    buffer = pack('<HH',0,32)+chunk(0x5210,b''.join(records))
    geometry = pack('<I',len(records))+chunk(0x5100,declaration)+chunk(0x5200,buffer)
    sub = b'MeitouScout\n'+pack('<?I?',False,len(indices),False)
    sub += pack('<%dH'%len(indices),*indices)+chunk(0x5000,geometry)
    xyz = [game(v.co) for v in mesh.vertices]
    radius = sqrt(max(sum(c*c for c in p) for p in xyz))
    bounds = pack('<7f',*map(min,zip(*xyz)),*map(max,zip(*xyz)),radius)
    payload = bytes(1)+chunk(0x4000,sub)+chunk(0x9000,bounds)
    path.write_bytes(pack('<H',0x1000)+b'[MeshSerializer_v1.100]\n'+chunk(0x3000,payload))


def export_parts(folder, objects):
    offsets = {}
    for obj in objects:
        if obj.type not in ('EMPTY','MESH'): continue
        offsets[obj.name] = [round(c,4) for c in game(obj.location)]
        if obj.type=='MESH':
            export_mesh(obj.data,folder/('Scout_'+obj.name+'.mesh'))
    (folder/'pivots.json').write_text(json.dumps(offsets,indent=2)+'\n')
    (folder/'MeitouScout.material').write_text("""material MeitouScout
{
    technique
    {
        pass
        {
            texture_unit diffuse
            {
                texture MeitouScout.png
            }
        }
    }
}
""")
