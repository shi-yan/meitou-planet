// Read only the single-strip format produced by the terrain explorer.
const fs=require("node:fs");
const {hybrid,polar}=require("./climate.cjs");
const path=require("node:path");
const {tiffHeader,layouts,faceHeight}=require("./terrain.js");
const side=1024;
const header=Buffer.from(tiffHeader(16385));

function readFace(file){
    const source=fs.openSync(file,"r");
    const block=Buffer.alloc(16*16385*2);
    const raw=new Uint16Array(side*side);
    function read(size){
        let offset=0;
        while(offset<size){
            const length=fs.readSync(source,block,offset,size-offset);
            if(!length)throw Error("Incomplete heightmap: "+file);
            offset+=length;
        }
    }
    try{
        read(header.length);
        if(!block.subarray(0,header.length).equals(header))throw Error("Expected a Mars explorer TIFF: "+file);
        for(let y=0;y<side;y++){
            read(block.length);
            for(let x=0;x<side;x++){
                let sum=0;
                for(let j=0;j<16;j++)for(let i=0;i<16;i++)sum+=block.readUInt16LE(2*(j*16385+x*16+i));
                raw[y*side+x]=Math.round(sum/256);
            }
        }
        return raw;
    }finally{
        fs.closeSync(source);
    }
}

// Use the exporter's chart rotations in both directions. Biome pixels represent cell centres.
function chartIndices(faces,index){
    const width=side*faces.length;
    const locate=faceHeight((u,v)=>Math.floor(v*side)*width+Math.floor(u*width),faces,index);
    const indices=new Uint32Array(side*side);
    for(let y=0;y<side;y++)for(let x=0;x<side;x++){
        indices[y*side+x]=locate((x+.5)/side,(y+.5)/side);
    }
    return indices;
}

function climate(raw){
    const wetness=new Uint8Array(raw.length);
    return {grid:hybrid(raw,wetness),wetness};
}

function write(file,grid,wetness){
    fs.writeFileSync(file+".wet",wetness);
    fs.writeFileSync(file,grid);
}

function continent(input,output,faces){
    const raw=new Uint16Array(side*side*faces.length);
    const indices=faces.map((_,i)=>chartIndices(faces,i));
    for(const [i,face] of faces.entries()){
        const samples=readFace(path.join(input,face+".tif"));
        for(let j=0;j<samples.length;j++)raw[indices[i][j]]=samples[j];
    }
    const {grid,wetness}=climate(raw);
    if(faces.length===1 && faces[0]==="-Z")polar(raw,grid,wetness);
    for(const [i,face] of faces.entries()){
        const extract=field=>Uint8Array.from(indices[i],j=>field[j]);
        write(path.join(output,face+".raw"),extract(grid),extract(wetness));
    }
}

const [input,output]=process.argv.slice(2);
if(fs.statSync(input).isDirectory()){
    fs.mkdirSync(output,{recursive:true});
    continent(input,output,layouts[3]);
    continent(input,output,["-Z"]);
    process.exit(0);
}
const raw=readFace(input);
const {grid,wetness}=climate(raw);
write(output,grid,wetness);

// The full planet needs the maps even on a crop without a matching landing.
if(process.argv.includes("--climate-only"))process.exit(0);

// Prefer a low, level grassy landing with forest to the east, away from wet ground.
const candidates=[];
for(let y=32;y<992;y++)for(let x=32;x<992;x++){
    const i=y*1024+x;
    if(grid[i-1]!==3||grid[i]!==4||raw[i]<1300||raw[i]>6500)continue;
    // Keep both spawn points on their respective sides. Score the neighbourhood
    // by its balance and relief, without imposing a straight dividing line.
    if(grid[i-1025]!==3||grid[i-1024]!==4)continue;
    let cost=0,grass=0,forest=0;
    for(let j=-4;j<4;j++)for(let k=-4;k<4;k++){
        const n=i+j*1024+k;
        if(grid[n]===3)grass++;
        else if(grid[n]===4)forest++;
        else cost+=400;
        cost+=Math.abs(raw[i]-raw[n]);
    }
    cost+=Math.abs(grass-forest)*40;
    candidates.push({x,y,cost});
}
candidates.sort((a,b)=>a.cost-b.cost);
const first=candidates[0];
if(!first)throw Error("No suitable grassland-to-forest landing in this crop.");
const sites=[first];
if(process.argv.includes("--regions")){
    // Keep both three-zone tangent charts well apart, including their interpolation margins.
    const distant=candidates.find(p=>Math.hypot(p.x-first.x,p.y-first.y)>=320 &&
        Math.min(p.x,p.y,1024-p.x,1024-p.y)>=64);
    if(distant)sites.push(distant);
}
console.log(sites.map(p=>[p.x,p.y].join(",")).join(";"));
