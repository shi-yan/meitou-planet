const el=id=>document.getElementById(id);
const view=el("view"), map=el("map");
const presets=[[296,-13,24],[69,-42,46],[226,18,35],[321,19,32],[137.4,-5.4,9]];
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
    lat=Math.max(-90+span/2,Math.min(90-span/2,lat));
    lon=(lon%360+360)%360;
    return {lat,lon,span,sea:+el("sea").value,gain:+el("gain").value,rim:+el("rim").value};
}

function locator(s){
    const ctx=map.getContext("2d");
    ctx.drawImage(globe,0,0);
    ctx.strokeStyle="#ffebbe";
    ctx.lineWidth=3;
    const half=s.span/Math.cos(s.lat*Math.PI/180);
    for (const offset of [-720,0,720]) ctx.strokeRect(2*s.lon-half+offset,180-2*s.lat-s.span,half*2,2*s.span);
}

function draw(fast=false){
    const s=settings();
    const source=chooseSource(maps,s);
    const n=fast?360:896;
    const r=render(geometry(source,s),s,n,mode);
    view.width=view.height=n;
    view.getContext("2d").putImageData(new ImageData(r.pixels,n,n),0,0);
    locator(s);
    el("location").textContent=Math.abs(lat).toFixed(2)+"° "+(lat<0?"S":"N")+"  ·  "+lon.toFixed(2)+"° E";
    el("size").textContent="≈ "+Math.round(s.span*59.16)+" km";
    el("line").textContent=s.sea.toLocaleString()+" m";
    el("scale").textContent=s.gain.toFixed(2)+" units/m";
    el("edge").textContent=s.rim+"%";
    el("water").textContent=(100*r.water).toFixed(1)+"% water";
    el("steep").textContent=(100*r.steep).toFixed(1)+"% of land over 40°";
    el("peak").textContent="Peak Y "+Math.round(r.peak).toLocaleString();
    const key={Relief:"Blue indicates flooded terrain. Shading emphasizes relief.",Height:"Black to white represents game heights 0 to 9,800.",Slope:"Red marks estimated slopes over 40°. Routes still need in-game checks."};
    el("info").textContent=source.ppd+" samples/degree · "+Math.round(s.span*source.ppd)+" source rows · "+key[mode];
}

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
for(const input of document.querySelectorAll("input")) input.oninput=update;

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
            lon=start.lon+(start.x-e.clientX)*start.span/rect.width/Math.cos(start.lat*Math.PI/180);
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
el("save").onclick=async()=>{
    const s=settings(), n=16385;
    const height=surface(geometry(chooseSource(maps,s),s),s);
    const parts=[tiffHeader(n)];
    el("save").disabled=true;
    try{
        for(let y=0;y<n;y+=128){
            parts.push(new Blob([rows(height,n,y,Math.min(y+128,n))]));
            el("status").textContent="Building TIFF · "+Math.floor(100*y/n)+"%";
            await new Promise(resolve=>setTimeout(resolve,0));
        }
        download(new Blob(parts,{type:"image/tiff"}),"Mars-"+s.lon.toFixed(2)+"E-"+s.lat.toFixed(2)+"N.tif");
        el("status").textContent="TIFF ready · Check your browser downloads.";
    }catch(error){
        el("status").textContent=error.message;
    }finally{
        el("save").disabled=false;
    }
};
draw();
