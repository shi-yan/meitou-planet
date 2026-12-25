// Blender writes each embedded PNG in a Content node after its relative filename.
const fs = require('node:fs');
const path = require('node:path');
const fbx = fs.readFileSync('Stegodigrade/Stegodigrade.fbx');
const signature = Buffer.from('89504e470d0a1a0a', 'hex');
const needed = new Set(['color', 'normal', 'roughness']);

for (let pos = fbx.indexOf('ContentR'); pos >= 0; pos = fbx.indexOf('ContentR', pos + 8)) {
    const header = fbx.subarray(Math.max(0, pos - 128), pos).toString('latin1');
    const match = header.match(/texture_pbr_[0-9]+(?:_(normal|roughness))?\.png/);
    if (!match) continue;

    const channel = match[1] || 'color';
    if (!needed.delete(channel)) throw new Error('Duplicate Stegodigrade texture ' + channel);

    const start = pos + 12;
    const end = start + fbx.readUInt32LE(start - 4);
    const png = fbx.subarray(start, end);
    if (end > fbx.length || !png.subarray(0, signature.length).equals(signature)) {
        throw new Error('Expected an embedded PNG for ' + match[0]);
    }
    fs.writeFileSync(path.join(process.argv[2], channel + '.png'), png);
}
if (needed.size) throw new Error('Missing Stegodigrade textures: ' + [...needed].join(', '));
