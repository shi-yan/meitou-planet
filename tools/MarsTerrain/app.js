const el=id=>document.getElementById(id);
const view=el("view"), map=el("map");
const presets=[[continent.lon,continent.lat,continent.span],[island.lon,island.lat,island.span],[296,-13,24],[69,-42,46],[226,18,35],[321,19,32],[137.4,-5.4,9]];
let [lon,lat]=presets[0], mode="Relief", queued=false;
const globe=document.createElement("canvas");
globe.width=720;
globe.height=360;
const g=globe.getContext("2d");
const atlas=g.createImageData(720,360);
for(let i=0;i<720*360;i++){
    const h=maps[0].data[(Math.floor(i/720)*8+4)*5760+i%720*8+4];
    const a=Math.max(0,Math.min(1,(h+6000)/13000));
    atlas.data.set([27+212*a,57+97*a,72+26*a,255],4*i);
}
g.putImageData(atlas,0,0);

function settings(){
    const span=+el("span").value;
    const faces=faceNames().length;
    const limit=Math.min(90-span/2,Math.acos(span*faces/360)*180/Math.PI);
    lat=Math.max(-limit,Math.min(limit,lat));
    lon=(lon%360+360)%360;
    return {lat,lon,span,faces,shape:el("shape").value,seed:+el("seed").value,sea:+el("sea").value,gain:+el("gain").value,rim:+el("rim").value};
}

function locator(s){
    const ctx=map.getContext("2d");
    ctx.drawImage(globe,0,0);
    ctx.strokeStyle="#ffebbe";
    ctx.lineWidth=3;
    const half=bounds(s).wide;
    for (const offset of [-720,0,720]) ctx.strokeRect(2*s.lon-half+offset,180-2*s.lat-s.span,half*2,2*s.span);
}

function draw(fast=false,load=true){
    const s=settings();
    const source=chooseSource(maps,s);
    const n=Math.round((fast?360:896)/Math.sqrt(s.faces));
    const width=n*s.faces;
    const r=render(geometry(source,s),s,n,mode);
    view.width=width;
    view.height=n;
    view.getContext("2d").putImageData(new ImageData(r.pixels,width,n),0,0);
    locator(s);
    el("location").textContent=Math.abs(lat).toFixed(2)+"° "+(lat<0?"S":"N")+"  ·  "+lon.toFixed(2)+"° E";
    el("size").textContent="≈ "+Math.round(s.span*s.faces*59.16)+" × "+Math.round(s.span*59.16)+" km";
    el("line").textContent=s.sea.toLocaleString()+" m";
    el("scale").textContent=s.gain.toFixed(2)+" units/m";
    el("edge").textContent=s.rim ? s.rim+"%" : "Off";
    el("variants").hidden=s.shape!=="natural" || !s.rim;
    el("variant").textContent=s.seed;
    el("water").textContent=(100*r.water).toFixed(1)+"% water";
    el("steep").textContent=(100*r.steep).toFixed(1)+"% of land over 40°";
    el("peak").textContent="Peak Y "+Math.round(r.peak).toLocaleString();
    const key={Relief:"Blue indicates flooded terrain. Shading emphasizes relief.",Height:"Black to white represents game heights 0 to 9,800.",Slope:"Red marks estimated slopes over 40°. Routes still need in-game checks."};
    const missing=neededTiles(s).filter(i=>!maps[1][i]);
    el("coverage").textContent=missing.some(i=>i<0||i>=16)
        ? "Polar cap · 16 samples/degree. Move inside ±88° for high resolution."
        : missing.length ? "Low-resolution preview · Missing "+missing.map(tileName).join(", ")
        : "High resolution · 128 samples/degree";
    if(load && !fast && missing.length && missing.every(i=>i>=0 && i<16)){
        const available=missing.filter(i=>files.has(i)||location.protocol!=="file:");
        if(available.some(i=>!failed.has(i)&&!pending.has(i))) loadTiles(available);
    }
    el("info").textContent=source.ppd+" samples/degree · "+Math.round(s.span*source.ppd)+" source rows · "+key[mode];
}

const files=new Map();
const pending=new Set();
const failed=new Set();


async function loadTiles(indices){
    let loaded=false;
    for(const i of indices){
        if(maps[1][i] || pending.has(i) || failed.has(i)) continue;
        const file=files.get(i);
        if(!file && location.protocol==="file:") continue;
        pending.add(i);
        try{
            el("coverage").textContent="Loading "+tileName(i)+"…";
            const input=file || await fetch(tileName(i));
            if(!file && !input.ok) throw Error("Missing tile");
            maps[1][i]=decode(new Uint8Array(await input.arrayBuffer()),128).data;
            loaded=true;
        }catch(error){
            failed.add(i);
            el("status").textContent=tileName(i)+" · "+error.message;
        }finally{
            pending.delete(i);
        }
    }
    if(loaded || !pending.size) draw(false,false);
}

el("tiles").onchange=()=>{
    const names=Array.from({length:16},(_,i)=>tileName(i));
    for(const file of el("tiles").files){
        const index=names.indexOf(file.name.toLowerCase());
        if(index<0 || file.size!==tileWidth*tileHeight*2){
            el("status").textContent="Invalid MOLA tile · "+file.name;
            continue;
        }
        failed.delete(index);
        files.set(index,file);
    }
    update();
};

let timer;
function update(){
    clearTimeout(timer);
    if (!queued) requestAnimationFrame(()=>{queued=false;draw(true);});
    queued=true;
    timer=setTimeout(()=>draw(),175);
}
function flood(){
    const s=settings();
    el("sea").value=quantile(geometry(chooseSource(maps,s),s),.38);
    update();
}
el("match").onclick=flood;
el("places").onchange=()=>{
    if(el("places").selectedIndex===0) return applyPreset(continent);
    if(el("places").selectedIndex===1) return applyPreset(island);
    const p=presets[el("places").selectedIndex];
    [lon,lat]=p;
    el("span").value=p[2];
    flood();
};
for(const button of el("modes").children) button.onclick=()=>{
    mode=button.textContent;
    for (const b of el("modes").children) b.classList.toggle("active",b===button);
    update();
};
for(const input of document.querySelectorAll("input[type=range]")) input.oninput=update;

for(const c of [map,view]){
    let start;
    c.onpointerdown=e=>{
        c.setPointerCapture(e.pointerId);
        start={x:e.clientX,y:e.clientY,...settings()};
        c.onpointermove(e);
    };
    c.onpointermove=e=>{
        if(!c.hasPointerCapture(e.pointerId)) return;
        const rect=c.getBoundingClientRect();
        if(c===map){
            lon=(e.clientX-rect.left)/rect.width*360;
            lat=90-(e.clientY-rect.top)/rect.height*180;
        }else{
            lon=start.lon+(start.x-e.clientX)*start.span*start.faces/rect.width/Math.cos(start.lat*Math.PI/180);
            lat=start.lat+(e.clientY-start.y)*start.span/rect.height;
        }
        el("places").selectedIndex=presets.length;
        update();
    };
}
function download(blob,name){
    const link=document.createElement("a");
    link.href=URL.createObjectURL(blob);
    link.download=name;
    link.click();
    setTimeout(()=>URL.revokeObjectURL(link.href),60000);
}
el("png").onclick=()=>{
    draw();
    view.toBlob(blob=>download(blob,"Mars-"+mode+".png"));
};
function faceNames(){
    return el("layout").value==="south" ? ["-Z"] : layouts[+el("layout").value];
}

function layout(){
    const faces=faceNames();
    el("guides").replaceChildren();
    el("target").replaceChildren();
    el("target").hidden=faces.length===1;
    if(faces.length>1 && window.showDirectoryPicker) el("target").add(new Option("All faces to folder","all"));
    for(const face of faces){
        el("target").add(new Option("Face "+face,face));
        if(faces.length===1) continue;
        const label=document.createElement("span");
        label.textContent=face;
        el("guides").append(label);
    }
    update();
}

async function exportFace(height,name,folder){
    const n=16385;
    const file=folder && await folder.getFileHandle(name,{create:true});
    const stream=file && await file.createWritable();
    const parts=[];
    async function write(bytes){
        if(stream) await stream.write(bytes);
        else parts.push(new Blob([bytes]));
    }
    try{
        await write(tiffHeader(n));
        for(let y=0;y<n;y+=128){
            await write(rows(height,n,y,Math.min(y+128,n)));
            el("status").textContent=name+" · "+Math.floor(100*y/n)+"%";
            await new Promise(resolve=>setTimeout(resolve,0));
        }
        if(stream) await stream.close();
        else download(new Blob(parts,{type:"image/tiff"}),name);
    }catch(error){
        if(stream) await stream.abort().catch(()=>{});
        throw error;
    }
}

el("save").onclick=async()=>{
    const s=settings(), faces=faceNames(), target=el("target").value;
    const source=chooseSource(maps,s);
    if(source.ppd===16 && !confirm("This crop uses 16 samples/degree. Export at low resolution?")) return;
    const height=surface(geometry(source,s),s);
    const stem="Mars-"+s.lon.toFixed(2)+"E-"+s.lat.toFixed(2)+"N";
    el("save").disabled=true;
    try{
        const folder=target==="all" ? await window.showDirectoryPicker({mode:"readwrite"}) : null;
        const batch=folder ? "-"+Date.now() : "";
        for(const [index,face] of faces.entries()){
            if(!folder && target!==face) continue;
            const suffix=faces.length===1 && face==="+X" ? "" : "-"+face;
            await exportFace(faceHeight(height,faces,index),stem+batch+suffix+".tif",folder);
        }
        el("status").textContent=folder ? "Saved "+faces.length+" faces." : "TIFF ready · Check your browser downloads.";
    }catch(error){
        el("status").textContent=error.message;
    }finally{
        el("save").disabled=false;
    }
};
function applyPreset(preset){
    ({lon,lat}=preset);
    for(const key of ["span","sea","gain","rim","seed"]) el(key).value=preset[key];
    el("shape").value=preset.shape;
    el("layout").value=preset===island ? "south" : preset.faces;
    layout();
}
el("shape").onchange=update;
el("layout").onchange=layout;
applyPreset(continent);
