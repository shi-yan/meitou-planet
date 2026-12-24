// Read only the single-strip format produced by the terrain explorer.
const fs=require("node:fs");
const {hybrid}=require("./climate.cjs");
const {tiffHeader}=require("./terrain.js");
const source=fs.openSync(process.argv[2],"r");
const header=Buffer.from(tiffHeader(16385));
const block=Buffer.alloc(16*16385*2);
const raw=new Uint16Array(1024*1024);

function read(size){
    let offset=0;
    while(offset<size){
        const length=fs.readSync(source,block,offset,size-offset);
        if(!length)throw Error("Incomplete heightmap");
        offset+=length;
    }
}
read(header.length);
if(!block.subarray(0,header.length).equals(header))throw Error("Use a 16-bit TIFF exported by the Mars terrain explorer.");
for(let y=0;y<1024;y++){
    read(block.length);
    for(let x=0;x<1024;x++){
        let sum=0;
        for(let j=0;j<16;j++)for(let i=0;i<16;i++)sum+=block.readUInt16LE(2*(j*16385+x*16+i));
        raw[y*1024+x]=Math.round(sum/256);
    }
}
fs.closeSync(source);
const wetness=new Uint8Array(raw.length);
const grid=hybrid(raw,wetness);
fs.writeFileSync(process.argv[3]+'.wet',wetness);
fs.writeFileSync(process.argv[3],grid);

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
