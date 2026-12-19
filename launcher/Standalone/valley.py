# Original procedural pixel art for the launcher. No game textures.
from PIL import Image,ImageDraw
from pathlib import Path
import random,math
random.seed(754)
r=random.randint;choice=random.choice
im=Image.new('RGB',(512,220));p=ImageDraw.Draw(im)
def box(x,y,w,h,c):p.rectangle((x,y,x+w-1,y+h-1),fill=c)
def rgb(s):return tuple(bytes.fromhex(s))
def mix(a,b,x):return tuple(round(l*(1-x)+v*x) for l,v in zip(a,b))
def grad(y):
 stops=[(0,'46548b'),(42,'a882ad'),(82,'ffaf98'),(117,'ffdb9c'),(150,'f29398'),(170,'955d8a'),(220,'222949')]
 for (a,c),(b,d) in zip(stops,stops[1:]):
  if a<=y<=b:return mix(rgb(c),rgb(d),(y-a)/(b-a))
for y in range(220):
 for x in range(512):
  c=grad(y);g=math.hypot(x-309,(y-90)*1.23)
  im.putpixel((x,y),mix(c,(255,230,158),.65*max(0,1-g/95)**2))
for i in range(120):
 x,y=r(0,511),r(0,49);box(x,y,1,1,choice(['#f6cfc9','#c7a6c7']))
for x,y in [(213,29),(368,23),(273,13),(186,52)]:
 box(x-1,y,3,1,'#f9debf');box(x,y-2,1,5,'#ffeed0')
for i in range(35):
 x,y=r(0,495),r(10,100);w=r(12,70)
 for j in range(r(2,6)):
  box(x+r(-12,10),y+j*2,r(8,w),r(1,3),mix(grad(y),rgb('ffd5b8'),.15+.08*j))
box(297,78,26,26,'#fff3bc')
for y in (92,98,102):box(r(275,300),y,r(32,60),1,'#ffe0a1')
def terrain(points,c1,c2,end):
 heights=[]
 for a,b in zip(points,points[1:]):
  x=a[0]
  while x<b[0]:
   w=r(3,8);y=int(a[1]+(b[1]-a[1])*(x-a[0])/(b[0]-a[0]))+r(-2,3)
   if y<end:
    box(x,y,w,end-y,c1)
    if r(0,2):box(x,y,w,r(2,max(3,(end-y)//2)),c2)
   heights.append((x,y));x+=w
 return heights
terrain([(0,68),(210,100),(237,73),(278,112),(298,104),(316,116),(357,85),(373,98),(430,57),(512,88)],'#bb7897','#ce839a',143)
terrain([(0,90),(190,86),(254,110),(281,124),(314,130),(342,114),(367,110),(409,79),(512,66)],'#845784','#955f8b',142)
def pine(x,y,size,c,h):
 box(x-1,y-size,2,size,c)
 for i in range(3):
  w=1+size*(i+1)//11;top=y-size+(size*i//5)
  box(x-w,top,2*w+1,2+size//5,c);box(x-w,top,w,1,h)
for x,y in terrain([(0,68),(202,92),(256,121),(297,137),(342,129),(390,98),(512,88)],'#614778','#694d79',141):
 pine(x+1,y+2,r(5,16),'#604875','#865680')
for y in range(141,220):
 box(0,y,512,1,mix(rgb('bd7799'),rgb('323460'),(y-141)/79))
 for i in range(22):
  x=r(0,508)
  box(x,y,r(2,24),1,choice(['#da899d','#955c92','#6b518b']) if y<165 else '#684d80')
 for i in range(3):
  box(306+r(-16,15),y,r(4,25),1,choice(['#ffca9a','#ffada1','#ffd796']) if y<168 else '#cd7691')
for x,y in terrain([(0,103),(209,120),(257,141),(277,152),(293,158)],'#433762','#483b63',155):
 if y<150:pine(x,y+1,r(8,20),'#443662','#745381')
terrain([(345,153),(367,132),(391,123),(512,96)],'#37375a','#484066',161)
def cherry(x,y,w,h,colors):
 box(x-w//12,y-h,w//6,h,'#332842')
 for side in [-1,1]:
  for i in range(4):
   box(x+side*i*w//14-w//19,y-h*3//5-i*h//13,2+w//7,2+h//12,'#3e2b45')
 for j in range(46):
  dx=r(-w//2,w//2);dy=r(-w//6,w//6)+int(dx**2/w*.64)
  a=x+dx;b=y-h+dy;ww=r(w//8,w//3);hh=r(w//12,w//5)
  box(a-ww//2,b,ww,hh,colors[0])
  box(a-ww//2,b,ww,hh//2,colors[1])
 for j in range(82):
  dx=r(-w//2,w//2);a=x+dx;b=y-h-w//6+r(-w//12,w//6)+int(dx**2/w*.64)
  box(a,b,r(2,w//6),r(2,w//10),choice(colors[1:]))
 for j in range(w*2):
  dx=r(-w//2,w//2)
  box(x+dx,y-h+r(-w//6,w//4),r(1,4),1,choice(colors))
pink=['#9a456d','#d76080','#f98592','#ffaaa3','#ffd0ae']
cherry(428,116,47,47,pink);cherry(483,108,70,56,pink)
def house(x,y,w):
 box(x,y-23,w,23,'#854957');box(x+w-13,y-23,13,23,'#5d384e')
 for i in range(1,23,3):box(x,y-i,w,1,'#593549')
 for i in [0,12,w-15,w-3]:box(x+i,y-21,3,22,'#402c42')
 for xx in [x+4,x+17,x+w-10]:
  box(xx,y-15,7,10,'#ff9c57');box(xx,y-14,6,6,'#ffdd89');box(xx+3,y-15,1,10,'#c06e42');box(xx,y-11,7,1,'#96414b')
 box(x+6,y-39,6,14,'#56394d')
 for i in range(7):
  box(x+i*2-5,y-20-i*3,w+9-4*i,4,'#352d49')
  box(x+i*2-5,y-21-i*3,w+9-4*i,2,'#724050')
  box(x+i*2-5,y-21-i*3,4,1,'#ed956f')
 for i in range(4):
  box(x+7-i*4,y-44-i*5,3+i*2,3+i,'#ec9b9a')
house(365,128,43)
for i in range(14):
 box(349+8*i,122,2,9,'#402a40')
box(349,124,110,2,'#563040')
for x,y in terrain([(296,202),(337,158),(366,162),(409,157),(451,130),(512,107)],'#24243f','#36304e',220):
 box(x,y,9,3,'#7f4567')
for x in range(345,512,7):
 y=130+r(0,2)
 if x>414:y-=int((x-414)/4)
 box(x,y,8,r(20,38),'#31263e');box(x,y,7,r(7,25),choice(['#47304b','#4a334f','#332543']))
 box(x,y,8,4,'#a44e6b');box(x,y,8,2,'#f58780')
 for _ in range(4):box(x+r(0,7),y+r(3,17),2,3,'#62405b')
for i in range(15):
 x=343-i*4
 box(x,134+i*4,8,4,'#57344d');box(x,134+i*4,8,1,'#f09a7e')
for x,y in [(350,126),(413,127),(326,153),(302,177)]:
 box(x,y-10,2,12,'#48203b');box(x-1,y-11,4,6,'#ffab5d');box(x,y-10,2,4,'#ffec96')
for x,y in terrain([(0,134),(164,142),(206,168),(267,187),(301,194),(382,164),(482,132),(512,115)],'#1c2038','#21213c',220):
 pine(x,y+12,r(10,34),'#20213d','#453053')
cherry(476,167,108,120,['#542445','#8d365d','#bc486a','#ed6b83','#ff9b99'])
cherry(511,159,86,157,pink)
cherry(210,178,40,42,['#722e55','#ad4263','#d75d78','#ee8590'])
for i in range(340):
 x=r(0,511);y=r(175,225)
 if y>206-abs(280-x)//5:
  box(x,y,2,6,'#29273f');box(x,y,r(1,4),2,choice(['#f89597','#ef6688','#914463','#3a3860']))
for i in range(70):
 x,y=r(197,509),r(36,199)
 if x>398 or r(0,3)==1:box(x,y,2,1,choice(['#fff2be','#ffb2aa']))
im.save(Path(__file__).with_name('valley.png'))
