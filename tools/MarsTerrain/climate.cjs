// All distances in the climate solver are in cells on the reduced grid.
const N=512, S=1024;
function terrain(raw){
    const width=raw.length/(2*S);
    const height=new Float32Array(width*N),sea=new Uint8Array(height.length);
    for(let i=0;i<height.length;i++){
        const j=2*(i%width)+4*width*Math.floor(i/width);
        height[i]=(raw[j]+raw[j+1]+raw[j+2*width]+raw[j+2*width+1])*9800/(4*65535);
        sea[i]=height[i]<=100;
        height[i]=Math.max(100,height[i]);
    }
    return {width,sea,smoothed:blur(height,3,3)};
}
function blur(a,r,passes){
    const width=a.length/N;
    const tmp=new Float32Array(a.length),out=new Float32Array(a.length);
    function pass(src,dst,lines,length,stride,step){
        for(let line=0;line<lines;line++){
            const start=line*step;
            const at=i=>src[start+Math.max(0,Math.min(length-1,i))*stride];
            let sum=0;
            for(let i=-r;i<=r;i++)sum+=at(i);
            for(let i=0;i<length;i++){
                dst[start+i*stride]=sum/(2*r+1);
                sum+=at(i+r+1)-at(i-r);
            }
        }
    }
    for(let k=0;k<passes;k++){
        pass(a,tmp,N,width,1,width);
        pass(tmp,out,width,N,width,1);
        a=out;
    }
    return out;
}
// Sweep along the dominant axis. Interpolate the upwind air and height on the previous line.
// At the outer boundary incoming air is saturated. Ocean cells gradually replenish it.
function sweep(t,angle,strength){
    const theta=angle*Math.PI/180;
    const dx=Math.cos(theta),dy=Math.sin(theta);
    const rows=Math.abs(dx)>=Math.abs(dy);
    const major=rows?dx:dy, minor=rows?dy:dx;
    const distance=1/Math.abs(major), frac=Math.abs(minor)*distance;
    const down=major>0?1:-1, lateral=minor>=0?1:-1;
    const stride=rows?1:t.width, cross=rows?t.width:1;
    const length=rows?t.width:N, breadth=rows?N:t.width;
    const recharge=1-Math.exp(-distance/20);
    let prev=new Float32Array(breadth).fill(1), next=new Float32Array(breadth);
    const rain=new Float32Array(t.sea.length), h=t.smoothed;
    for(let k=0;k<length;k++){
        let i=(down>0?k:length-1-k)*stride;
        for(let j=0;j<breadth;j++,i+=cross){
            const m=j-lateral, inside=m>=0&&m<breadth;
            const vapor=(1-frac)*prev[j]+frac*(inside?prev[m]:1);
            if(t.sea[i]){
                next[j]=vapor+(1-vapor)*recharge;
                continue;
            }
            const p=i-down*stride;
            const upstream=k?(1-frac)*h[p]+frac*(inside?h[p-lateral*cross]:100):100;
            const ascent=Math.max(0,h[i]-upstream);
            const deposited=vapor*(1-Math.exp(-distance/260-strength*ascent/2450));
            next[j]=vapor-deposited;
            rain[i]=deposited/distance;
        }
        [prev,next]=[next,prev];
    }
    return rain;
}
function weather(t,angle,strength,spread){
    const field=new Float32Array(t.sea.length);
    const samples=spread?[-1,-.5,0,.5,1]:[0];
    for(const a of samples){
        const weight=spread?(3-2*Math.abs(a))/9:1;
        const rain=sweep(t,angle+a*spread,strength);
        for(let i=0;i<field.length;i++)field[i]+=weight*rain[i];
    }
    const smooth=blur(field,2,2);
    for(let i=0;i<field.length;i++)if(t.sea[i])smooth[i]=0;
    return smooth;
}
// Smooth, repeatable displacement in map coordinates. The lattice is rotated between
// octaves so small bends do not line up with the large ones or the biome pixel grid.
function lattice(x,y,seed){
    let h=Math.imul(x,0x1f123bb5)^Math.imul(y,0x5f356495)^seed;
    h=Math.imul(h^(h>>>16),0x7feb352d);
    h=Math.imul(h^(h>>>15),0x846ca68b);
    return (h^(h>>>16))/2147483648;
}

function noise(x,y,seed){
    const i=Math.floor(x),j=Math.floor(y);
    const u=x-i,v=y-j;
    const a=u*u*(3-2*u),b=v*v*(3-2*v);
    const low=lattice(i,j,seed)*(1-a)+lattice(i+1,j,seed)*a;
    const high=lattice(i,j+1,seed)*(1-a)+lattice(i+1,j+1,seed)*a;
    return low*(1-b)+high*b;
}

function bend(x,y,seed){
    let u=(.8*x-.6*y)/37,v=(.6*x+.8*y)/37;
    let delta=0;
    for(const amplitude of [12,5,2.25,1,.4]){
        delta+=amplitude*noise(u,v,seed++);
        const next=1.7*u-1.3*v;
        v=1.3*u+1.7*v;
        u=next;
    }
    return delta;
}

// Preserve the experiment's original seed positions, including the third random
// draw per site used for the independent Voronoi moisture preview.
function regions(n,columns){
    let seed=8637;
    const rand=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
    const points=Array.from({length:n*columns},(_,i)=>[i%columns+rand(),Math.floor(i/columns)+rand(),rand()]);
    return (col,row)=>{
        const x=(col+.5+bend(col,row,3191))*n/S;
        const y=(row+.5+bend(col,row,9983))*n/S;
        let best=Infinity,id=0;
        for(let b=Math.max(0,Math.floor(y)-2);b<=Math.min(n-1,Math.floor(y)+2);b++)
        for(let a=Math.max(0,Math.floor(x)-2);a<=Math.min(columns-1,Math.floor(x)+2);a++){
            const j=b*columns+a,p=points[j],d=(p[0]-x)**2+(p[1]-y)**2;
            if(d<best){best=d;id=j;}
        }
        return id;
    };
}

// Interpolate the half-resolution climate field at biome centres without treating
// adjacent ocean as dry land. Rain and elevation stay in geographic coordinates.
function moisture(rain,{sea,width},x,y){
    const i=x>>1,j=y>>1;
    const u=Math.min(width-1,Math.max(0,i+(x%2?1:-1)));
    const v=Math.min(N-1,Math.max(0,j+(y%2?1:-1)));
    let sum=0,weight=0;
    function add(k,w){
        if(!sea[k]){
            sum+=w*rain[k];
            weight+=w;
        }
    }
    add(j*width+i,9);
    add(j*width+u,3);
    add(v*width+i,3);
    add(v*width+u,1);
    return weight?1-Math.exp(-sum/(weight*.005)):0;
}

function zone(w,h){
    if(h>4350)return 5;
    if(h>2150+w*1150)return 4;
    return w<.21?0:w<.38?1:w<.61?2:3;
}

function hybrid(raw,wetness){
    const t=terrain(raw),rain=weather(t,0,.5,30);
    const width=2*t.width;
    const n=14,columns=n*width/S,region=regions(n,columns);
    const total=new Float64Array(n*columns),area=new Uint32Array(n*columns);
    const ids=new Uint16Array(raw.length),local=new Float32Array(raw.length);
    const grid=new Uint8Array(raw.length);
    for(let i=0;i<grid.length;i++){
        if(raw[i]*9800/65535<=100)continue;
        const x=i%width,y=Math.floor(i/width);
        const id=region(x,y);
        ids[i]=id;
        local[i]=moisture(rain,t,x,y);
        total[id]+=local[i];
        area[id]++;
    }
    for(let i=0;i<grid.length;i++){
        const h=raw[i]*9800/65535;
        if(h<=100)continue;
        const x=i%width,y=Math.floor(i/width),id=ids[i];
        const variation=.013*noise((x+.7*y)/11,(y-.7*x)/11,2371)+.004*noise(x/4,y/4,5471);
        const w=.28*local[i]+.72*total[id]/area[id]+variation;
        const moistureIndex=Math.max(0,Math.min(1,w));
        grid[i]=zone(moistureIndex,h)+1;
        if(wetness)wetness[i]=Math.round(255*moistureIndex);
    }
    return grid;
}

// Elysium's land budget is 65% ash, 20% exposed rock, 10% steppe and 5% grass.
// Rank the whole island so its ocean fraction cannot change the balance.
function polar(raw,grid,wetness){
    const land=[];
    const rock=new Float32Array(raw.length),shelter=new Float32Array(raw.length);
    for(let i=0;i<grid.length;i++){
        if(!grid[i])continue;
        land.push(i);
        const x=i%S,y=Math.floor(i/S);
        const h=raw[i]*9800/65535;
        const sample=(dx,dy)=>raw[Math.max(0,Math.min(S-1,y+dy))*S+Math.max(0,Math.min(S-1,x+dx))]*9800/65535;
        const west=sample(-12,0),east=sample(12,0),north=sample(0,-12),south=sample(0,12);
        const relief=Math.hypot(west-east,north-south);
        const basin=(west+east+north+south)/4-h;
        const variation=bend(x,y,745);

        // Keep summit snow, expose dark volcanic flanks and favour wet hollows below the ridges.
        rock[i]=Math.min(h,3000)+relief+variation*38-3*Math.max(0,h-3000);
        shelter[i]=wetness[i]*4-h+Math.min(250,basin)*2-relief*.5+variation*18;
    }

    const rocky=Math.round(.20*land.length), grassy=Math.round(.05*land.length);
    const lowlands=Math.round(.15*land.length);
    land.sort((a,b)=>rock[b]-rock[a]);
    for(let k=0;k<rocky;k++)grid[land[k]]=5;

    const rest=land.slice(rocky).sort((a,b)=>shelter[b]-shelter[a]);
    for(const [k,i] of rest.entries()){
        if(k<grassy)grid[i]=3;
        else if(k<lowlands)grid[i]=2;
        else grid[i]=6;
    }

    // The wetness layer also drives grass paint and runoff.
    for(const i of land){
        if(grid[i]===3)continue;
        wetness[i]=Math.round(wetness[i]*(grid[i]===2 ? .35 : .04));
    }
}

module.exports={hybrid,polar};
