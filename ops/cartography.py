"""Read saved 26.4 surface chunks without opening or changing the game world."""
import io, json, os, re, struct, sys, time, zlib
from pathlib import Path
from functools import lru_cache

sys.path.insert(0,str(Path.cwd()/'mc-web/image-lib'))
from PIL import Image

REGIONS=Path('world/dimensions/minecraft/overworld/region')
CACHE=Path('friendsmc-state/atlas')
KEEP={b'xPos',b'zPos',b'yPos',b'status',b'Heightmaps',b'WORLD_SURFACE',b'sections',
      b'block_states',b'palette',b'data',b'Y',b'id',b''}
INTS={1:'>b',2:'>h',3:'>i',4:'>q',5:'>f',6:'>d'}

def nbt(raw):
    buf=io.BytesIO(raw)
    def num(fmt):return struct.unpack(fmt,buf.read(struct.calcsize(fmt)))[0]
    def string():return buf.read(num('>H'))
    def node(tag,keep,depth):
        if depth>64:raise ValueError()
        if tag in INTS:return num(INTS[tag])
        if tag==8:return string()
        if tag==10:
            obj={}
            while True:
                kind=num('>B')
                if not kind:return obj
                key=string()
                take=keep and key in KEEP
                value=node(kind,take,depth+1)
                if take:obj[key]=value
        if tag==9:
            kind=num('>B')
            size=num('>i')
            if not 0<=size<=65536:raise ValueError()
            if keep:return [node(kind,True,depth+1) for _ in range(size)]
            for _ in range(size):node(kind,False,depth+1)
            return
        size=num('>i')*{7:1,11:4,12:8}[tag]
        if not 0<=size<=16777216:raise ValueError()
        if keep:return buf.read(size)
        buf.seek(size,1)
    if num('>B')!=10:raise ValueError()
    string()
    return node(10,True,0)

def unpack(raw,n,bits):
    if not raw:return [0]*n
    per=64//bits;mask=(1<<bits)-1
    return [(word>>shift)&mask for word, in struct.iter_unpack('>Q',raw)
            for shift in range(0,per*bits,bits)][:n]

@lru_cache(4096)
def pigment(name):
    s=name.decode('ascii','ignore').split(':')[-1]
    for keys,rgb in PALETTE:
        if any(k in s for k in keys):return rgb
    return (141,147,128)

PALETTE=[
    (('pink_petals','cherry_leaves','cherry_sapling'),(246,160,191)),
    (('cherry',),(206,134,135)),(('snow','quartz','white_'),(239,245,246)),
    (('ice',),(158,206,238)),(('water','seagrass','kelp','bubble_column'),(55,127,180)),
    (('moss','grass','fern','short_dry','sugar_cane'),(141,179,86)),
    (('leaves','bush','sapling','vine','bamboo'),(65,125,69)),
    (('sand','birch','end_stone'),(230,213,157)),(('dirt','mud','root','farmland','podzol'),(151,112,73)),
    (('log','wood','plank','oak','spruce','chest','barrel'),(172,133,86)),
    (('lava','magma','fire'),(247,107,32)),(('redstone','brick','red_'),(170,66,53)),
    (('deepslate','black','obsidian','coal'),(66,65,77)),(('stone','andesite','gravel','tuff'),(154,155,151)),
    (('iron','diorite'),(208,205,196)),(('flower','wheat','hay','yellow','gold'),(223,190,81))]

def render(raw):
    chunk=nbt(raw)
    if chunk.get(b'status')!=b'minecraft:full':return None
    h=unpack(chunk[b'Heightmaps'][b'WORLD_SURFACE'],256,9)
    sections={s[b'Y']:s[b'block_states'] for s in chunk[b'sections'] if b'block_states' in s}
    colors={}
    pixels=bytearray()
    for i,v in enumerate(h):
        y=chunk[b'yPos']*16+v-1
        key=y//16
        if key not in colors:
            bs=sections.get(key,{b'palette':[b'air']})
            pal=[pigment(a.get(b'id',a.get(b'')) if isinstance(a,dict) else a) for a in bs[b'palette']]
            bits=max(4,(len(pal)-1).bit_length())
            colors[key]=(pal,bs.get(b'data'),bits)
        pal,data,bits=colors[key]
        index=(y%16)*256+i
        p=64//bits
        code=0 if not data else (struct.unpack_from('>Q',data,index//p*8)[0]>>((index%p)*bits))&((1<<bits)-1)
        rise=v-h[i-16] if i>=16 else h[i+16]-v
        shade=max(-32,min(26,rise*9))+max(-12,min(16,(y-80)//5))
        pixels.extend(max(0,min(255,c+shade)) for c in pal[code])
        pixels.append(255)
    return Image.frombytes('RGBA',(16,16),bytes(pixels))

def atomic(file,content):
    tmp=file.with_suffix(file.suffix+'.part')
    tmp.write_bytes(content);tmp.replace(file)

def update(region):
    x,z=map(int,region.stem.split('.')[1:])
    file=CACHE/(region.stem+'.png')
    header=CACHE/(region.stem+'.idx')
    stamp=region.stat().st_mtime_ns
    if header.exists() and file.exists() and header.stat().st_mtime_ns>=stamp:return file
    old=header.read_bytes() if header.exists() and file.exists() else b''
    with region.open('rb') as f:
        hdr=f.read(8192)
        if len(hdr)!=8192:return
        canvas=Image.open(file).convert('RGBA') if old else Image.new('RGBA',(512,512))
        for i in range(0,4096,4):
            if hdr[i:i+4]==old[i:i+4] and hdr[4096+i:4100+i]==old[4096+i:4100+i]:continue
            ptr,length=int.from_bytes(hdr[i:i+3],'big'),hdr[i+3]
            pos=(i//4%32*16,i//128*16)
            if not ptr or not length:
                if old:canvas.paste((0,0,0,0),(*pos,pos[0]+16,pos[1]+16))
                continue
            f.seek(ptr*4096)
            n,kind=struct.unpack('>IB',f.read(5))
            if not 1<n<=length*4096-4 or kind not in (1,2,3):raise ValueError((n,kind))
            b=f.read(n-1)
            tile=render(zlib.decompress(b,47) if kind!=3 else b)
            if tile:canvas.paste(tile,pos)
        f.seek(0)
        if f.read(8192)!=hdr or region.stat().st_mtime_ns!=stamp:return
    buffer=io.BytesIO();canvas.save(buffer,format='PNG',compress_level=3)
    atomic(file,buffer.getvalue());atomic(header,hdr)
    return file

def scan():
    CACHE.mkdir(parents=True,exist_ok=True)
    tiles=[]
    for region in sorted(REGIONS.glob('r.*.*.mca')):
        if not re.fullmatch(r'r\.-?\d+\.-?\d+\.mca',region.name):continue
        try:update(region)
        except Exception as exc:print('tile skipped',region.name,type(exc).__name__,str(exc)[:100],flush=True)
        f=CACHE/(region.stem+'.png')
        if f.is_file():
            x,z=map(int,region.stem.split('.')[1:])
            tiles.append([x,z,f.stat().st_mtime_ns//1000000])
        time.sleep(.05)
    if tiles:atomic(CACHE/'index.json',json.dumps(dict(at=int(time.time()),tiles=tiles)).encode())
    return len(tiles)

if __name__=='__main__':
    os.umask(0o077);os.nice(12)
    while True:
        print('mapped regions',scan(),flush=True)
        if '--once' in sys.argv:break
        time.sleep(90)
