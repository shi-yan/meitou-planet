// All distances in the climate solver are in cells on the reduced grid.
const N=512, S=1024, count=N*N, make=()=>new Float32Array(count);
function terrain(raw){
    const height=make(),sea=new Uint8Array(count);
    for(let i=0;i<count;i++){
        const j=2*(i%N)+2*S*(i>>9);
        height[i]=(raw[j]+raw[j+1]+raw[j+S]+raw[j+S+1])*9800/(4*65535);
        sea[i]=height[i]<=100;
        height[i]=Math.max(100,height[i]);
    }
    return {raw,height,sea,smoothed:blur(height,3,3)};
}
function blur(a,r,passes){
    let tmp=make(),out=make();
    for(let k=0;k<passes;k++){
        for(let y=0;y<N;y++){
            let sum=0;
            for(let x=-r;x<=r;x++)sum+=a[y*N+Math.max(0,x)];
            for(let x=0;x<N;x++){
                tmp[y*N+x]=sum/(2*r+1);
                sum+=a[y*N+Math.min(N-1,x+r+1)]-a[y*N+Math.max(0,x-r)];
            }
        }
        for(let x=0;x<N;x++){
            let sum=0;
            for(let y=-r;y<=r;y++)sum+=tmp[Math.max(0,y)*N+x];
            for(let y=0;y<N;y++){
                out[y*N+x]=sum/(2*r+1);
                sum+=tmp[Math.min(N-1,y+r+1)*N+x]-tmp[Math.max(0,y-r)*N+x];
            }
        }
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
    const stride=rows?1:N, cross=rows?N:1;
    const recharge=1-Math.exp(-distance/20);
    let prev=new Float32Array(N).fill(1), next=new Float32Array(N);
    const rain=make(), h=t.smoothed;
    for(let k=0;k<N;k++){
        let i=(down>0?k:N-1-k)*stride;
        for(let j=0;j<N;j++,i+=cross){
            const m=j-lateral, inside=m>=0&&m<N;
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
    const field=make();
    const samples=spread?[-1,-.5,0,.5,1]:[0];
    for(const a of samples){
        const weight=spread?(3-2*Math.abs(a))/9:1;
        const rain=sweep(t,angle+a*spread,strength);
        for(let i=0;i<count;i++)field[i]+=weight*rain[i];
    }
    const smooth=blur(field,2,2);
    for(let i=0;i<count;i++)if(t.sea[i])smooth[i]=0;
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
function regions(n){
    let seed=8637;
    const rand=()=>((seed=(Math.imul(seed,1664525)+1013904223)>>>0)/4294967296);
    const points=Array.from({length:n*n},(_,i)=>[i%n+rand(),Math.floor(i/n)+rand(),rand()]);
    return (col,row)=>{
        const x=(col+.5+bend(col,row,3191))*n/S;
        const y=(row+.5+bend(col,row,9983))*n/S;
        let best=Infinity,id=0;
        for(let b=Math.max(0,Math.floor(y)-2);b<=Math.min(n-1,Math.floor(y)+2);b++)
        for(let a=Math.max(0,Math.floor(x)-2);a<=Math.min(n-1,Math.floor(x)+2);a++){
            const j=b*n+a,p=points[j],d=(p[0]-x)**2+(p[1]-y)**2;
            if(d<best){best=d;id=j;}
        }
        return id;
    };
}

// Interpolate the 512² climate field at 1024² biome centres without treating
// adjacent ocean as dry land. Rain and elevation stay in geographic coordinates.
function moisture(rain,sea,x,y){
    const i=x>>1,j=y>>1;
    const u=Math.min(N-1,Math.max(0,i+(x%2?1:-1)));
    const v=Math.min(N-1,Math.max(0,j+(y%2?1:-1)));
    let sum=0,weight=0;
    function add(k,w){
        if(!sea[k]){
            sum+=w*rain[k];
            weight+=w;
        }
    }
    add(j*N+i,9);
    add(j*N+u,3);
    add(v*N+i,3);
    add(v*N+u,1);
    return weight?1-Math.exp(-sum/(weight*.005)):0;
}

function zone(w,h){
    if(h>4350)return 5;
    if(h>2150+w*1150)return 4;
    return w<.21?0:w<.38?1:w<.61?2:3;
}

function hybrid(raw,wetness){
    const t=terrain(raw),rain=weather(t,0,.5,30);
    const n=14,region=regions(n);
    const total=new Float64Array(n*n),area=new Uint32Array(n*n);
    const ids=new Uint16Array(S*S),local=new Float32Array(S*S);
    const grid=new Uint8Array(S*S);
    for(let i=0;i<grid.length;i++){
        if(raw[i]*9800/65535<=100)continue;
        const x=i%S,y=Math.floor(i/S);
        const id=region(x,y);
        ids[i]=id;
        local[i]=moisture(rain,t.sea,x,y);
        total[id]+=local[i];
        area[id]++;
    }
    for(let i=0;i<grid.length;i++){
        const h=raw[i]*9800/65535;
        if(h<=100)continue;
        const x=i%S,y=Math.floor(i/S),id=ids[i];
        const variation=.013*noise((x+.7*y)/11,(y-.7*x)/11,2371)+.004*noise(x/4,y/4,5471);
        const w=.28*local[i]+.72*total[id]/area[id]+variation;
        const moistureIndex=Math.max(0,Math.min(1,w));
        grid[i]=zone(moistureIndex,h)+1;
        if(wetness)wetness[i]=Math.round(255*moistureIndex);
    }
    return grid;
}

module.exports={hybrid};
