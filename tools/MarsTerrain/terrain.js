// NASA PDS MOLA MEGDR topography, signed big-endian metres relative to the areoid.
function decode(bytes, ppd) {
    const width = (ppd === 16 ? 360 : 90) * ppd;
    const height = (ppd === 16 ? 180 : 44) * ppd;
    if (bytes.length !== width * height * 2) throw Error("Unexpected MOLA file size");
    const data = new Int16Array(width * height);
    for (let i = 0; i < data.length; i++) data[i] = bytes[2*i] * 256 + bytes[2*i+1];
    return { data, width, height, ppd, west: ppd === 16 ? 0 : 270, north: ppd === 16 ? 90 : 0 };
}

function geometry(source, settings) {
    const {lat, lon, span} = settings;
    const wide = span / Math.cos(lat * Math.PI / 180);
    const west = lon - wide/2;
    const north = lat + span/2;
    const {width, height, data, ppd} = source;
    if (Math.abs(lat) + span/2 > 90 || wide > 360) throw Error("Reduce the crop near the pole.");
    function sample(u, v) {
        let x = (west - source.west + wide*u)*ppd - .5;
        let y = (source.north - north + span*v)*ppd - .5;
        if (ppd === 16) x = (x + width) % width;
        else x = Math.max(0, Math.min(width-1, x));
        y = Math.max(0, Math.min(height-1, y));
        const col = Math.floor(x), row = Math.floor(y);
        const next = col+1 === width ? (ppd === 16 ? 0 : col) : col+1;
        const i = row*width, j = Math.min(row+1,height-1)*width;
        const a = x-col, b = y-row;
        return (data[i+col]*(1-a)+data[i+next]*a)*(1-b) + (data[j+col]*(1-a)+data[j+next]*a)*b;
    }
    return sample;
}

function chooseSource(maps, {lat, lon, span}) {
    const half = span/2 / Math.cos(lat * Math.PI / 180);
    return maps[1] && lat+span/2 <= 0 && lat-span/2 >= -44 && lon-half >= 270 && lon+half <= 360
        ? maps[1] : maps[0];
}

// Sea level maps to game Y=100. Compress the seabed into the available 100 units.
function surface(sample, {sea, gain, rim}) {
    return (u, v) => {
        const d = sample(u,v)-sea;
        let z = d > 0 ? Math.min(9800, 100 + gain*d) : Math.max(0,100+d/20);
        if (rim) {
            const t = Math.min(1, Math.min(u,v,1-u,1-v)*100/rim);
            z *= t*t*(3-2*t);
        }
        return z;
    };
}

function quantile(sample, fraction) {
    const vals = new Float32Array(256*256);
    for (let i=0; i<vals.length; i++) vals[i] = sample((i%256+.5)/256, (Math.floor(i/256)+.5)/256);
    return Math.round(vals.sort()[Math.floor(fraction*vals.length)]);
}

function render(sample, settings, n, mode) {
    const height = surface(sample, settings);
    const pixels = new Uint8ClampedArray(n*n*4);
    const palette = [[100,87,125,100],[430,146,159,108],[900,211,184,125],
        [1650,197,123,77],[2600,149,84,60],[4100,224,195,158],[6000,250,240,220]];
    let wet=0, steep=0, peak=0;
    const step = 18/294912;
    for (let y=0; y<n; y++) for (let x=0; x<n; x++) {
        const u=(x+.5)/n, v=(y+.5)/n;
        const z=height(u,v);
        peak=Math.max(peak,z);
        const dx=(height(u+step,v)-height(u-step,v))/36;
        const dy=(height(u,v+step)-height(u,v-step))/36;
        const slope=dx*dx+dy*dy;
        const cliff=slope > .70408819; // tan(40 degrees) squared, Meitou terrain threshold.
        if (z<=100) wet++;
        else if (cliff) steep++;
        const index=4*(y*n+x);
        pixels[index+3]=255;
        if (mode==="Height") {
            pixels[index]=pixels[index+1]=pixels[index+2]=255*z/9800;
        } else if (z<=100) {
            pixels[index]=12+.28*z;
            pixels[index+1]=39+.78*z;
            pixels[index+2]=57+.78*z;
        } else {
            let k=1;
            while (k<palette.length-1 && z>palette[k][0]) k++;
            const a=palette[k-1], b=palette[k];
            const t=Math.min(1,(z-a[0])/(b[0]-a[0]));
            const shade=.49+.74*(.56+1.6*(dx+dy))/Math.sqrt(1+8*slope);
            for (let c=0; c<3; c++) {
                const color=mode==="Slope" ? (cliff ? [255,79,57] : [133,167,139])[c] : a[c+1]*(1-t)+b[c+1]*t;
                pixels[index+c]=mode==="Slope" && cliff ? color : color*shade;
            }
        }
    }
    return {pixels, water:wet/(n*n), steep:steep/Math.max(1,n*n-wet), peak};
}

// Baseline little-endian unsigned, one uncompressed strip. The final row and column include the far edge.
function tiffHeader(n) {
    const header=new Uint8Array(160);
    const view=new DataView(header.buffer);
    const tags=[[256,n],[257,n],[258,16],[259,1],[262,1],[273,160],[274,1],[277,1],[278,n],[279,n*n*2],[339,1]];
    header.set([73,73,42,0,8,0,0,0,tags.length,0]);
    tags.forEach(([tag,value],i)=>{
        const p=10+i*12;
        view.setUint16(p,tag,true);
        view.setUint16(p+2,[256,257,273,278,279].includes(tag)?4:3,true);
        view.setUint32(p+4,1,true);
        view.setUint32(p+8,value,true);
    });
    return header;
}

function rows(height,n,start,end) {
    const bytes=new Uint8Array((end-start)*n*2);
    const view=new DataView(bytes.buffer);
    let p=0;
    for (let y=start;y<end;y++) for (let x=0;x<n;x++) {
        view.setUint16(p,Math.round(height(x/(n-1),y/(n-1))*65535/9800),true);
        p+=2;
    }
    return bytes;
}
if (typeof module !== "undefined") module.exports={decode,chooseSource,geometry,quantile,surface,rows,tiffHeader,render};
