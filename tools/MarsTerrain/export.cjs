const fs=require("node:fs");
const path=require("node:path");
const {continent,island,layouts,faceHeight,tileName,neededTiles,decode,chooseSource,geometry,quantile,surface,rows,tiffHeader,render}=require("./terrain.js");
const dir=process.argv[2];
const wide=process.argv[3]==="--continent";
const south=process.argv[3]==="--south";
const settings=south ? island : wide ? continent : {lon:296,lat:-13,span:24,gain:.5,rim:5,faces:1};
const tiles={};
for(const i of neededTiles(settings)){
    tiles[i]=decode(fs.readFileSync(path.join(dir,tileName(i))),128).data;
}
const sample=geometry(chooseSource([null,tiles],settings),settings);
if(!wide && !south) settings.sea=quantile(sample,.38);
const stem=path.join(dir,south?"Elysium":wide?"Tharsis":"Valles");
console.log(settings);
for(const mode of ["Relief","Slope"]){
    const {pixels,water,steep,peak}=render(sample,settings,1600,mode);
    console.log({mode,water,steep,peak});
    fs.writeFileSync(stem+mode+".rgba",pixels);
}
const n=16385;
const faces=south ? ["-Z"] : layouts[settings.faces];
const height=surface(sample,settings);
for(const [index,face] of faces.entries()){
    const get=faceHeight(height,faces,index);
    const file=fs.openSync(stem+(wide||south?"-"+face:"")+".tif","wx");
    try{
        fs.writeSync(file,tiffHeader(n));
        for(let y=0;y<n;y+=128) fs.writeSync(file,rows(get,n,y,Math.min(y+128,n)));
    }finally{
        fs.closeSync(file);
    }
}
