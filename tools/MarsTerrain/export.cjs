const fs = require("node:fs");
const path = require("node:path");
const dir=process.argv[2];
const {decode,chooseSource,geometry,quantile,surface,rows,tiffHeader,render} = require("./terrain.js");
const maps = ["megt90n000eb","megt00n270hb"].map((name,i)=>decode(fs.readFileSync(path.join(dir,name+".img")),i?128:16));
const settings={lon:296,lat:-13,span:24,gain:.5,rim:5};
const sample=geometry(chooseSource(maps,settings),settings);
settings.sea=quantile(sample,.38);
const stem=path.join(dir,"Valles");
console.log(settings);
for(const mode of ["Relief","Slope"]){
    const n=1600;
    const {pixels,water,steep,peak}=render(sample,settings,n,mode);
    console.log({mode,water,steep,peak});
    fs.writeFileSync(stem+mode+".rgba",pixels);
}
const n=16385;
const file=fs.openSync(stem+".tif","wx");
fs.writeSync(file,tiffHeader(n));
const get=surface(sample,settings);
for(let y=0;y<n;y+=128) fs.writeSync(file,rows(get,n,y,Math.min(y+128,n)));
fs.closeSync(file);
