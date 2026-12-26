"""Regenerate tide-pack from scratch using Python 3.13. Overwrites the tide assets."""
import os, json
from pathlib import Path
os.chdir(Path(__file__).resolve().parents[1])
import zlib,struct,wave,zipfile,random,shutil
from math import *
def save(path,text): path.write_text(text,encoding="utf8")
random.seed(24)
root=Path('Packs/tide-pack')
tex=root/'textures'
audio=root/'audio'
for folder in (tex,audio):folder.mkdir(exist_ok=True,parents=True)
save(root/'pack.json',json.dumps(dict(name="潮光群岛 · Tide",artStyle="toon",version=2,desc="海盐沙洲、逐光星核、潮汐经验珠与水晶音效",author="Ball Arena"),ensure_ascii=False))
def byte(n):return min(255,max(0,round(n)))
def png(name,n,fn):
 def chunk(tag,data):
  return struct.pack('>I',len(data))+tag+data+struct.pack('>I',zlib.crc32(tag+data))
 body=bytearray()
 for y in range(n):
  body.append(0)
  for x in range(n):
   v=fn(x,y)
   body.extend(map(byte, v if len(v)==4 else (*v,255)))
 (tex/(name+'.png')).write_bytes(b'\x89PNG\r\n\x1a\n'+chunk(b'IHDR',struct.pack('>2I5B',n,n,8,6,0,0,0))+chunk(b'IDAT',zlib.compress(body))+chunk(b'IEND',b''))
# View-space pearl shading, one square lookup per rarity. The in-game shader
# masks the circular border, adds reflected moving light and the solar orbit.
def pearl(x,y,rare):
 u,v=(x+.5)/96-1,1-(y+.5)/96
 r=hypot(u,v)
 def mix(a,b,t):
  t=min(1,max(0,t))
  return tuple(i+(j-i)*t for i,j in zip(a,b))
 def feather(t,m,w):return exp(-((t-m)/w)**2)
 def spot(cx,cy,sx,sy):return exp(-((u-cx)/sx)**2-((v-cy)/sy)**2)
 edge=(112,41,51) if rare else (12,43,94)
 dark=(213,75,24) if rare else (12,83,186)
 mid=(255,166,19) if rare else (16,188,239)
 light=(255,249,119) if rare else (81,255,233)
 frost=(255,255,225) if rare else (216,255,255)
 # A rich upper hemisphere and a crescent of transmitted light at the foot.
 c=mix(dark,mid,.56-.55*v+.25*u)
 c=mix(c,light,.34*spot(.27,-.32,.57,.56)+.48*spot(-.35,.44,.6,.44))
 c=mix(c,dark,.73*feather(r,.77,.17))
 c=mix(c,light, .89*feather(hypot(u-.08,(v-.09)*1.18),.82,.17)*min(1,max(0,.42-1.6*v)))
 c=mix(c,frost,.86*feather(r,.80,.051)*max(0,.34-v+.24*u))
 c=mix(c,light,.96*feather(r,.865,.046))
 c=mix(c,edge,min(1,max(0,(r-.87)/.055)))
 # Curved specular reflection and a second smaller glint.
 ca,sa=cos(.55),sin(.55)
 dx,dy=u+.33,v-.47
 spec=exp(-((dx*ca+dy*sa)/.27)**2-((dy*ca-dx*sa)/.113)**2)
 c=mix(c,frost,1.5*spec+.97*spot(-.57,.21,.078,.081)+.8*spot(.52,-.35,.064,.07))
 if rare:
  star=(abs(u/.53)**.66+abs(v/.64)**.66)
  c=mix(c,(255,104,8),.92*feather(star,1.11,.21))
  c=mix(c,(255,255,233),1.0-(star-.93)*9)
 else:
  c=mix(c,(190,255,255),.64*spot(.14,-.18,.30,.27))
 return c
for rare,name in enumerate(["XpPearl","XpSun"]):
 png(name,192,lambda x,y:pearl(x,y,rare))
 shutil.copyfile(tex/(name+".png"),Path("Assets/Resources/Art")/(name+".png"))
N=256
for zone,base in zip('BPMVCSLW',[(245,197,136),(137,205,174),(209,147,111),(167,185,197),(255,226,168),(255,173,60),(74,213,193),(175,126,95)]):
 for k in range(2):
  phase=random.random()*tau
  pix=[]
  for y in range(N):
   for x in range(N):
    u,v=x*tau/N,y*tau/N
    h=6*sin(u+sin(2*v)+phase)+4*cos(3*v+sin(u))+2*sin(7*u+4*v)+random.gauss(0,1.3)
    if zone=='W':h+=11*sin(v*4+.4*sin(3*u))
    pix.append([c+h for c in base])
  def ellipse(cx,cy,w,h,t,color,opacity,depth=0):
   ct,st=cos(t),sin(t)
   a=int(max(w,h))+2
   for y in range(int(cy)-a,int(cy)+a+1):
    for x in range(int(cx)-a,int(cx)+a+1):
     u=((x-cx)*ct+(y-cy)*st)/w;v=((y-cy)*ct-(x-cx)*st)/h
     q=1-u*u-v*v
     if q<=0:continue
     p=pix[y%N*N+x%N]
     alpha=min(1,q*5)*opacity
     shade=depth*(sqrt(q)-.55-.5*u-.75*v)
     for i in range(3):p[i]+=(color[i]+shade-p[i])*alpha
  for i in range(220):
   x,y=random.randrange(N),random.randrange(N)
   r=random.uniform(.45,2.7)
   ellipse(x,y,1.5*r,r*.67,.22,random.choice([(255,244,208),(121,76,54)]),random.uniform(.1,.52))
  for i in range(9):
   x,y=random.randrange(N),random.randrange(N)
   for j in range(random.randint(1,4)):
    w=random.uniform(2,7)
    x+=w*1.7;y+=random.uniform(-5,5)
    ellipse(x+1,y+w*.4,w*1.28,w*.81,.18,(96,64,49),.26)
    ellipse(x,y,w,w*.78,random.uniform(-.5,.5),random.choice([base,(242,211,163),(145,170,145)]),.94,31)
   if i%3==0 and zone in 'BPMVL':
    for t in [-1,-.6,-.3,.3,.7]:
     r=random.uniform(5,10)
     ellipse(x-8+r*sin(t),y-r*cos(t),1.9,r,t,(113,163,132),.94,40)
  png('Terrain_'+zone+str(k),N,lambda x,y:pix[y*N+x])
def skin(x,y):
 u=x*tau/N;v=y*pi/N
 f=sin(6*v+sin(3*u+v*3)*2+sin(6*u+v*5)*.45)
 glow=exp(-abs(f)*14)*95
 l=94+46*sin(4*u+v*5)+35*f+glow
 return l*.92,l,l*1.18
png("BallSkin",N,skin)
for name in ['ToonRing','ToonSpark','ToonGlow','ToonSmoke','TideStar','TideArc','TideEye','TideSun']:
 def fx(x,y):
  u,v=(x-127.5)/128,(y-127.5)/128
  r=hypot(u,v)
  t=atan2(v,u)
  a=exp(-7*r*r)
  if name=='ToonRing':a=exp(-85*abs(r-.85))+.7*exp(-145*abs(r-.78))*(cos(12*t)>.35)+.24*exp(-13*abs(r-.82))
  if name=='ToonSmoke':a=max(0,1-r*1.22+.1*sin(7*t))**.55
  if name in ['ToonSpark','TideStar']:a=exp(-30*abs(u*v)-3*r*r)*1.65
  if name=='TideArc':a=exp(-34*abs(r-.7-.09*sin(3*t)))*(.7+.6*cos(3*t))+.62*exp(-60*abs(r-.55))*(sin(3*t)>.3)
  if name=='TideEye':a=exp(-12*abs(hypot(u,1.9*v)-.61))+exp(-12*hypot(u*2,v))*.9
  if name=='TideSun':a=exp(-30*abs(r-.67-.045*cos(8*t)))+.6*exp(-50*abs(r-.58))+.6*exp(-20*r*r)
  return 255,255,255,255*a*min(1,max(0,1-r)*6)
 png(name,N,fx)
shutil.copyfile('Packs/clay-pack/textures/ToonCrack.png',tex/'ToonCrack.png')
for f in Path('Packs/clay-pack/audio').glob('music_track*.ogg'):shutil.copyfile(f,audio/f.name)
def tone(name,dur,notes,noise=0):
 sr=44100
 out=bytearray()
 lp=0
 for i in range(round(sr*dur)):
  t=i/sr
  lp=lp*.84+.16*random.uniform(-1,1)
  a=noise*lp*exp(-t*9/dur)
  for start,f,end,amp,length in notes:
   dt=t-start
   if dt<0 or dt>length:continue
   p=tau*(end*dt+(f-end)*length*.18*(1-exp(-dt/(length*.18))))
   a+=amp*(sin(p)+.21*sin(2.01*p)+.08*sin(3.95*p))*min(1,dt/.004)*exp(-5*dt/length)
  out.extend(struct.pack('<h',round(25500*tanh(a)*min(1,(dur-t)*40,t*400))))
 with wave.open(str(audio/(name+'.wav')),'wb') as w:
  w.setparams((1,2,sr,0,'NONE','NONE'));w.writeframes(out)
for key,d,f,g,h,n in [('impact',.26,300,82,540,.72),('slam',.72,194,43,136,1.35),('jump',.32,248,687,985,.23),('dash',.37,870,202,188,.92),('pickup',.24,746,880,1320,.06),('shatter',.68,135,64,1680,1.4)]:
 notes=[(0,f,g,.84,d),(.024,h,h*.95,.31,d*.77)]
 if key=='shatter':notes+=[(.024*i,random.randint(800,2600),740,.32,.31) for i in range(1,11)]
 tone('sfx_'+key,d,notes,n)
for name,ns,interval in [('sfx_cardpick',[660,990],.06),('sfx_levelup',[440,554,659,988],.096),('sfx_warn',[330,294,247],.17),('sfx_heartbeat',[72,56],.19),('stinger_win',[330,440,554,660,880,1108,1320],.14),('stinger_lose',[440,370,294,220],.23)]:
 length=.36 if name.startswith('sfx') else 1.35
 tone(name,len(ns)*interval+length,[(i*interval,f*1.05,f,.77,length) for i,f in enumerate(ns)],.08)
files=[]
with zipfile.ZipFile('Server/packs/tide-pack.zip','w',compression=zipfile.ZIP_DEFLATED) as z:
 for p in sorted(root.rglob('*')):
  if not p.is_file() or p.name=='_manifest.json':continue
  path=p.relative_to(root).as_posix()
  z.write(p,path)
  files.append(dict(path=path,kind='json' if p.parent==root else 'audio' if p.parent==audio else 'texture',name=p.stem,size=p.stat().st_size,url='/packs/tide-pack/'+path))
save(root/'_manifest.json',json.dumps(dict(name='tide-pack',artStyle='toon',files=files,bytes=sum(t['size'] for t in files))))
print(len(files))

