// NASA PDS MOLA MEGDR topography, signed big-endian metres relative to the areoid.
function decode(bytes, ppd) {
    const width = (ppd === 16 ? 360 : 90) * ppd;
    const height = (ppd === 16 ? 180 : 44) * ppd;
    if (bytes.length !== width * height * 2) throw Error("Unexpected MOLA file size");
    const data = new Int16Array(width * height);
    for (let i = 0; i < data.length; i++) data[i] = bytes[2*i] * 256 + bytes[2*i+1];
    return {data,width,height,ppd};
}

const continent={lon:268,lat:-21,span:40,faces:3,sea:1600,gain:.5,rim:22,shape:"natural",seed:17};
const island={lon:150,lat:23,span:44,faces:1,sea:-3601,gain:.35,rim:18,shape:"natural",seed:12};
const layouts=[[],["+X"],["+X","-Y"],["+X","-Y","-X"]];
const tileWidth=90*128, tileHeight=44*128;

function tileName(index) {
    const band=["88n","44n","00n","44s"][Math.floor(index/4)];
    return "megt"+band+String(index%4*90).padStart(3,"0")+"hb.img";
}

function bounds({lat,lon,span,faces=1}) {
    const wide=span*faces/Math.cos(lat*Math.PI/180);
    return {wide,west:lon-wide/2,north:lat+span/2};
}

// Include the neighbouring sample on either side of a bilinear footprint.
function neededTiles(settings) {
    const {wide,west,north}=bounds(settings);
    const first=Math.floor((west*128-.5)/tileWidth);
    const last=Math.floor(((west+wide)*128+.5)/tileWidth);
    const top=Math.floor(((88-north)*128-.5)/tileHeight);
    const bottom=Math.floor(((88-north+settings.span)*128+.5)/tileHeight);
    const indices=new Set();
    for(let y=top;y<=bottom;y++) for(let x=first;x<=last;x++) indices.add(4*y+(x+4)%4);
    return [...indices];
}

function chooseSource(maps, settings) {
    const grid=maps[1];
    return neededTiles(settings).every(i=>grid[i]) ? {grid,ppd:128} : maps[0];
}

function geometry(source, settings) {
    const {wide,west,north}=bounds(settings);
    const {grid,data,ppd}=source;
    const width=360*ppd;
    const height=grid ? 4*tileHeight : source.height;
    const startY=((grid?88:90)-north)*ppd-.5;
    function at(x,y) {
        if(!grid) return data[y*width+x];
        const tile=grid[Math.floor(y/tileHeight)*4+Math.floor(x/tileWidth)];
        return tile[(y%tileHeight)*tileWidth+x%tileWidth];
    }
    return (u,v)=>{
        const x=((west+wide*Math.max(0,Math.min(1,u)))*ppd-.5+width)%width;
        const y=Math.max(0,Math.min(height-1,startY+settings.span*Math.max(0,Math.min(1,v))*ppd));
        const col=Math.floor(x), row=Math.floor(y);
        const next=(col+1)%width, below=Math.min(row+1,height-1);
        const a=x-col, b=y-row;
        return (at(col,row)*(1-a)+at(next,row)*a)*(1-b)+(at(col,below)*(1-a)+at(next,below)*a)*b;
    };
}

// PlanetSurface.Faces and TIFF columns +X / rows +Z. Tharsis runs +X through -Y to -X. North is +Z.
function faceHeight(height, faces, index) {
    if(faces.length===1) return height;
    if(faces[index]==="-Y") return (x,z)=>height((index+1-x)/faces.length,z);
    return (x,z)=>height((index+x)/faces.length,1-z);
}

function smooth(t){
    return t*t*(3-2*t);
}

// One seeded field for the entire strip. Frequencies use face units so bays keep the same proportions on wide crops.
function coastline(faces,seed){
    const side=256, stride=side*faces+1;
    const field=new Float32Array(stride*(side+1));
    let state=seed;
    function random(){
        state=(Math.imul(state,1664525)+1013904223)>>>0;
        return state/2147483648-1;
    }
    for(let step=64,weight=.52;step>=1;step/=2,weight*=.62){
        const cols=side*faces/step+2;
        const grid=Float32Array.from({length:cols*(side/step+2)},random);
        for(let y=0;y<=side;y++){
            const b=smooth(y%step/step);
            const row=Math.floor(y/step)*cols;
            for(let x=0;x<stride;x++){
                const a=smooth(x%step/step);
                const i=row+Math.floor(x/step);
                const top=grid[i]*(1-a)+grid[i+1]*a;
                const bottom=grid[i+cols]*(1-a)+grid[i+cols+1]*a;
                field[y*stride+x]+=weight*(top*(1-b)+bottom*b);
            }
        }
    }
    return (u,v)=>{
        const x=u*side*faces, y=v*side;
        const i=Math.floor(y)*stride+Math.floor(x);
        const a=x%1, b=y%1;
        return (field[i]*(1-a)+field[i+1]*a)*(1-b)+(field[i+stride]*(1-a)+field[i+stride+1]*a)*b;
    };
}

function coastalMask({faces=1,rim,shape,seed=17}){
    const noise=shape==="natural" ? coastline(faces,seed) : null;
    const width=rim/100;
    return (u,v)=>{
        const edge=Math.min(u*faces,v,(1-u)*faces,1-v);
        if(edge<=0) return 0;
        if(shape==="box" || !shape) return smooth(Math.min(1,edge/width));
        const distance=.5-Math.sqrt((u-.5)**2+(v-.5)**2);
        if(!noise) return smooth(Math.max(0,Math.min(1,distance/width)));

        // Reserve open water even beneath the highest peaks. Taper the displacement before it reaches the interior.
        if(edge<=width*.12) return 0;
        const inland=(distance*.68+edge*.32)/width;
        if(inland>=1.6) return 1;
        const strength=.78*smooth(Math.min(1,(1.6-inland)/.65));
        const t=(inland-.28+noise(u,v)*strength)/.78;
        const shelf=Math.min(1,(edge/width-.12)/.38);
        return smooth(Math.max(0,Math.min(shelf,t)));
    };
}

// Sea level maps to game Y=100. Compress the seabed into the available 100 units.
function surface(sample,settings){
    const {sea,gain,rim}=settings;
    const mask=rim ? coastalMask(settings) : null;
    return (u,v)=>{
        const fade=mask ? mask(u,v) : 1;
        if(!fade) return 0;
        const d=sample(u,v)-sea;
        const z=d>0 ? Math.min(9800,100+gain*d) : Math.max(0,100+d/20);
        return z*fade;
    };
}

function quantile(sample, fraction) {
    const vals = new Float32Array(256*256);
    for (let i=0; i<vals.length; i++) vals[i] = sample((i%256+.5)/256, (Math.floor(i/256)+.5)/256);
    return Math.round(vals.sort()[Math.floor(fraction*vals.length)]);
}

function render(sample, settings, n, mode) {
    const height = surface(sample, settings);
    const width=n*(settings.faces??1);
    const pixels = new Uint8ClampedArray(width*n*4);
    const palette = [[100,87,125,100],[430,146,159,108],[900,211,184,125],
        [1650,197,123,77],[2600,149,84,60],[4100,224,195,158],[6000,250,240,220]];
    let wet=0, steep=0, peak=0;
    const step = 18/294912;
    for (let y=0; y<n; y++) for (let x=0; x<width; x++) {
        const u=(x+.5)/width, v=(y+.5)/n;
        const z=height(u,v);
        peak=Math.max(peak,z);
        const dx=(height(u+step*n/width,v)-height(u-step*n/width,v))/36;
        const dy=(height(u,v+step)-height(u,v-step))/36;
        const slope=dx*dx+dy*dy;
        const cliff=slope > .70408819; // tan(40 degrees) squared, Meitou terrain threshold.
        if (z<=100) wet++;
        else if (cliff) steep++;
        const index=4*(y*width+x);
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
    return {pixels, water:wet/(width*n), steep:steep/Math.max(1,width*n-wet), peak};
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
if (typeof module !== "undefined") module.exports={continent,island,layouts,faceHeight,tileName,neededTiles,decode,chooseSource,geometry,quantile,surface,rows,tiffHeader,render};
