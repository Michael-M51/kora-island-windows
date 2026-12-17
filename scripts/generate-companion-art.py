"""Original Kora companion pixel artwork. Pillow draws only whole pixels, never antialiases.

Every pet lives in a 32x32 cell, with a stable ground anchor at (16,28).
The recipe is intentionally retained so new colorways and visual repairs stay reproducible.
"""
from pathlib import Path
from PIL import Image, ImageDraw, ImageFont
import json, math, wave, struct

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / 'src/KoraIsland.App/Assets/Companions'
REVIEW = ROOT / 'art-review'
ROWS = ['idle', 'walk', 'run', 'notice', 'interact', 'settle', 'rest', 'stretch', 'play', 'turn']
PAL = {
    'cat': {'cream': ('#EED9B1','#BE946E','#FFF1D4'), 'cocoa': ('#B98977','#805B58','#E9BCAA'), 'slate': ('#9FACBA','#687A91','#D3DCE3')},
    'dog': {'cream': ('#E2B87B','#A97853','#FFE3B2'), 'cocoa': ('#AA8068','#795D50','#D8B396'), 'slate': ('#A5ADB2','#6A7781','#E2DCDA')},
    'turtle': {'moss': ('#88A96B','#4E7657','#C7D68F'), 'mint': ('#80B8A2','#528978','#CAE9BA'), 'amber': ('#B3AA68','#7B8251','#E5D99C')},
    'fish': {'coral': ('#EBA18C','#C96E72','#FFDDAC'), 'gold': ('#E8BD66','#C48B56','#FFE7A7'), 'pearl': ('#BCD5D3','#83A9BB','#F0E9CF')},
}
INK = '#3F3C46'; EYE = '#353340'; PINK = '#D58F91'

def rect(d, xy, fill, outline=None): d.rectangle(xy, fill=fill, outline=outline)
def poly(d, xy, fill, outline=INK): d.polygon(xy, fill=fill, outline=outline)
def rounded(d, xy, fill, outline=INK, radius=3): d.rounded_rectangle(xy, radius=radius, fill=fill, outline=outline)
def blink(d,x,y,f,sleep=False):
    if sleep or f == 5: rect(d,(x,y+1,x+2,y+1),EYE)
    else:
        rect(d,(x,y,x+1,y+2),EYE); rect(d,(x,y,x,y),'#FFF5DE')

def cat(d,p,a,f):
    fur, shade, light = p
    resting = a == 'rest' or (a == 'settle' and f >= 3)
    stretch = a == 'stretch' or (a == 'interact' and f < 3)
    pounce = a == 'play'; moving = a in ('walk','run','turn')
    bob = -1 if a == 'run' and f in (1,2,4,5) else 0
    h = 2 if resting else (1 if a == 'settle' and f == 2 else (-1 if pounce and f in (1,2) else 0))
    # The curled tail and triangular ears read as a cat at 32 pixels.
    poly(d,[(7,24),(3,24),(2,22),(2,17),(3,15),(5,15),(5,20),(7,21)],fur)
    rect(d,(3,16,4,18),light)
    if resting:
        rounded(d,(6,21,25,28),fur,radius=4); rect(d,(8,26,23,27),shade)
    else:
        rounded(d,(6,18+bob if stretch else 16+bob,25 if stretch else 23,26+bob),fur,radius=4)
        rect(d,(8,18+bob,10,21+bob),shade); rect(d,(12,18+bob,14,20+bob),shade)
        feet = [(9,26,11,28),(19,25,22,28)]
        if moving:
            feet = [(8+(f%3),25,10+(f%3),28-(f%2)),(19-(f%3),25,21-(f%3),28-((f+1)%2))]
        if stretch: feet=[(7,25,10,28),(23,25,28,27)]
        if a == 'settle' and f in (1,2): feet=[(11,26,14,28),(17,26,20,28)]
        for foot in feet: rounded(d,foot,light,radius=1)
    hx = 18 if not stretch else 20; hy=10+h+bob
    poly(d,[(hx,hy+4),(hx-1,hy-3),(hx+2,hy-5),(hx+5,hy),(hx+8,hy-4),(hx+10,hy-2),(hx+10,hy+5)],fur)
    poly(d,[(hx,hy-2),(hx+1,hy-3),(hx+3,hy)],PINK,outline=None)
    poly(d,[(hx+7,hy-1),(hx+8,hy-2),(hx+9,hy)],PINK,outline=None)
    rounded(d,(hx-1,hy,hx+10,hy+12),fur,radius=3)
    rect(d,(hx+1,hy+7,hx+8,hy+10),light)
    blink(d,hx+5,hy+4,f,resting)
    rect(d,(hx+9,hy+7,hx+10,hy+7),PINK); rect(d,(hx+7,hy+9,hx+8,hy+9),shade)
    rect(d,(hx-1,hy+7,hx+1,hy+7),shade)
    if a == 'notice': rect(d,(hx+1,hy+2,hx+3,hy+2),shade)
    if a == 'play' and f >= 3: rounded(d,(26,25,30,29),'#CFA1C0',radius=2)

def dog(d,p,a,f):
    fur,shade,light=p
    rest = a == 'rest' or (a=='settle' and f>=4)
    moving=a in ('walk','run','turn'); hop=a=='play' and f in (2,3)
    bob=-2 if hop else (-1 if a=='run' and f%3 else 0)
    tail=1 if a in ('notice','play','interact') and f%2 else 0
    poly(d,[(7,21+bob),(3,19+bob-tail),(2,16+bob-tail),(4,15+bob-tail),(7,18+bob)],fur)
    rounded(d,(6,17+bob+(3 if rest else 0),23,27+bob),fur,radius=4)
    rect(d,(8,19+bob,13,23+bob),shade)
    if not rest:
        for x,phase in ((9,f),(19,f+1)):
            dx=(phase%3-1) if moving else 0; lift=phase%2 if moving else 0
            rounded(d,(x+dx,24+bob,x+dx+3,28-lift+bob),light,radius=1)
    else: rect(d,(9,26,23,28),light,INK)
    hx=19; hy=10+bob+(3 if rest else 0)
    if a=='notice' and f>=2: hx-=1; hy+=1
    rounded(d,(hx-3,hy,hx+8,hy+12),fur,radius=4)
    rounded(d,(hx-4,hy+1,hx,hy+10),shade,radius=2)
    rect(d,(hx-2,hy+4,hx-1,hy+7),fur)
    rounded(d,(hx+4,hy+7,hx+11,hy+11),light,radius=2)
    rect(d,(hx+9,hy+7,hx+11,hy+8),EYE)
    blink(d,hx+4,hy+3,f,rest)
    rect(d,(hx+6,hy+11,hx+8,hy+11),shade)
    if a=='interact':
        rounded(d,(hx+5,hy+10,hx+12,hy+13),'#87B6B1',radius=1)
        rect(d,(hx+7,hy+11,hx+10,hy+12),'#B8D6C0')
    if a=='play' and f>=4: rounded(d,(26,26,30,30),'#E7A786',radius=2)

def turtle(d,p,a,f):
    shell,shade,skin=p
    rest=a=='rest' or (a=='settle' and f>=3); peek=a in ('notice','interact','stretch')
    neck=0 if rest else (2 if peek and f>=2 else 1)
    # Low dome shell, a projecting neck and four tiny paddle feet.
    for x,phase in ((8,f),(20,f+2)):
        lift=(phase%3==1) if a in ('walk','run') else False
        rounded(d,(x,24-(1 if lift else 0),x+4,28-(1 if lift else 0)),skin,radius=1)
    rounded(d,(3,22,8,24),skin,radius=1)
    poly(d,[(6,24),(6,17),(8,12),(12,9),(18,9),(23,13),(25,20),(24,25)],shell)
    rect(d,(8,22,22,24),shade)
    poly(d,[(11,12),(17,11),(21,15),(20,20),(14,21),(10,17)],shade)
    poly(d,[(12,13),(16,12),(19,15),(18,18),(14,19),(11,16)],shell)
    rect(d,(9,14,9,17),skin); rect(d,(20,16,21,18),skin)
    if not rest:
        rounded(d,(22,19,26+neck,24),skin,radius=2)
        rounded(d,(24+neck,16,29+neck,24),skin,radius=2)
        blink(d,26+neck,18,f,False)
        rect(d,(28+neck,22,29+neck,22),shade)
    else:
        rounded(d,(23,20,28,25),skin,radius=2); blink(d,25,21,f,True)
    if a=='interact': poly(d,[(26,26),(28,24),(31,24),(29,28)],'#8AB47B',outline=shade)

def fish(d,p,a,f):
    body,shade,light=p
    rest=a=='rest'; moving=a in ('walk','run','turn','play')
    # Tail fin widens independently of a round body. Transparent cell bounds never change.
    flap = (f%3)-1
    poly(d,[(9,15),(3,10+flap),(2,11+flap),(3,22-flap),(9,19)],body)
    rect(d,(4,14,5,18),shade)
    poly(d,[(12,10),(14,6),(18,7),(20,12)],body)
    poly(d,[(14,21),(16,27),(20,24),(21,20)],body)
    rounded(d,(7,10,28,23),body,radius=6)
    rect(d,(11,11,20,12),light); rect(d,(10,20,22,21),shade)
    poly(d,[(15,16),(11,17+flap),(15,20),(18,18)],shade,outline=None)
    rect(d,(18,16,18,18),light)
    blink(d,23,14,f,rest)
    rect(d,(28,18,29,18),shade)
    if a in ('notice','interact') and f in (2,3,4):
        d.ellipse((28,7-(f%2),30,9-(f%2)),outline='#99D0D5')
    if moving: rect(d,(6,17,7,18),light)

DRAW = {'cat':cat,'dog':dog,'turtle':turtle,'fish':fish}
def pet(species,color,animation,f):
    im=Image.new('RGBA',(32,32)); DRAW[species](ImageDraw.Draw(im),PAL[species][color],animation,f); return im

def decoration(name):
    im=Image.new('RGBA',(32,32)); d=ImageDraw.Draw(im)
    wood='#B88669'; dark='#725A53'; cream='#E8CFAC'; green='#91B88A'; stone='#809891'
    if name=='box':
        poly(d,[(5,17),(16,13),(27,17),(27,28),(5,28)],wood)
        poly(d,[(5,17),(1,13),(12,9),(16,13)],cream); poly(d,[(16,13),(21,9),(31,14),(27,17)],cream)
        rect(d,(14,18,17,28),dark); rect(d,(7,22,11,24),'#D8AD84')
    elif name in ('cushion','shelter'):
        rounded(d,(3,19,28,29),'#BBA2BF',radius=5); rounded(d,(6,20,25,26),'#D8BFD6',outline='#947C9E',radius=3)
        if name=='shelter': poly(d,[(3,20),(7,7),(24,7),(28,20)],cream); rounded(d,(11,13,22,26),dark,radius=4)
    elif name=='scratching-post':
        rounded(d,(6,25,27,29),wood,radius=1); rect(d,(13,6,20,25),cream,INK)
        for y in (8,11,14,17,20,23): rect(d,(14,y,19,y),wood)
        rect(d,(11,3,22,6),wood,INK)
    elif name in ('ball','yarn','rosette'):
        col='#DFA38E' if name=='ball' else '#B39CC3'; d.ellipse((8,15,24,30),fill=col,outline=INK)
        if name=='ball': poly(d,[(12,16),(16,18),(15,22),(10,22)],cream,outline=None); poly(d,[(20,24),(24,24),(22,28),(18,27)],cream,outline=None)
        elif name=='yarn':
            for y in (18,21,24,27): d.line((10,y,23,y-2),fill='#856C99'); d.line((9,27,4,29,2,28),fill=col,width=1)
        else: poly(d,[(12,27),(10,31),(16,29),(22,31),(20,27)],'#8DAFB9'); rect(d,(14,20,18,24),cream)
    elif name in ('flowers','lotus'):
        if name=='flowers':
            rounded(d,(4,23,28,29),wood,radius=2)
            for x,y in ((8,15),(16,10),(24,16)):
                rect(d,(x,y+2,x,y+12),green); d.ellipse((x-4,y-3,x+4,y+4),fill='#D9A4B6',outline='#AA7F9A'); rect(d,(x-1,y,x+1,y+1),cream)
        else:
            d.ellipse((3,22,29,29),fill=green,outline='#527E72')
            for coords in [[(16,24),(10,21),(11,15),(16,18)],[(16,24),(16,13),(20,17),(22,22)],[(16,24),(24,17),(25,24)]]: poly(d,coords,'#E7B5C4',outline='#AD809E')
    elif name=='shade':
        rect(d,(15,10,18,28),wood,INK); poly(d,[(2,12),(6,7),(13,3),(19,3),(27,7),(30,12)],green); rect(d,(6,10,26,12),'#6C9A77')
        rounded(d,(7,26,25,29),'#BDA381',radius=2)
    elif name=='leaves':
        for box in [(2,20,17,28),(14,16,29,25),(10,24,25,30)]:
            d.ellipse(box,fill=green,outline='#548975'); d.line((box[0]+2,box[1]+4,box[2]-2,box[1]+4),fill='#ADC995')
    elif name=='plant':
        d.ellipse((8,26,26,30),fill=stone,outline=INK)
        for x,top,lean in ((12,6,-3),(18,3,3),(22,12,4)):
            d.line((x,28,x+lean,top),fill='#548975',width=2)
            for y in range(top+2,25,6): poly(d,[(x,y),(x-5,y-4),(x-5,y-1),(x,y+3),(x+4,y-1),(x+4,y-4)],green,outline='#548975')
    elif name in ('cave','arch'):
        poly(d,[(3,29),(3,19),(7,10),(12,7),(22,9),(28,17),(29,29)],stone)
        if name=='cave': rounded(d,(10,18,24,30),'#4D6570',radius=5)
        else: rounded(d,(10,13,23,31),'#649CA2',outline='#506F77',radius=6)
        rect(d,(6,18,9,22),'#A5B9A0'); rect(d,(15,10,20,12),'#B7C5AB')
    elif name=='feeding-spot':
        d.ellipse((4,22,28,31),fill=stone,outline=INK); d.ellipse((7,23,25,28),fill='#DCC896',outline='#7A8271')
        for x,y in ((12,24),(19,26),(22,24),(15,27)): rect(d,(x,y,x+1,y+1),'#C6876B')
    elif name=='basking-rock':
        poly(d,[(2,29),(4,22),(9,17),(22,15),(29,21),(30,28),(24,30)],stone)
        poly(d,[(5,23),(10,18),(21,17),(26,21),(22,24),(10,25)],'#B5BDA1',outline=None)
    elif name in ('lamp','bubble-lantern'):
        rect(d,(15,11,17,27),wood,INK); rect(d,(10,27,23,29),wood,INK)
        if name=='lamp': poly(d,[(7,15),(11,6),(21,6),(26,15)],'#E6CB8E'); rect(d,(9,14,24,16),'#DCAA72')
        else: d.ellipse((9,4,24,19),fill='#B7DDC7',outline=INK); rect(d,(14,8,18,14),'#F8E7B0')
    return im

DECOR=['box','cushion','scratching-post','ball','flowers','shade','plant','cave','arch','feeding-spot','basking-rock','lamp','leaves','shelter','yarn','rosette','lotus','bubble-lantern']
DECOR_SIZES=dict(zip(DECOR,[(40,24),(42,14),(24,42),(16,16),(30,30),(46,54),(28,52),(46,32),(42,44),(22,12),(38,24),(20,42),(32,18),(38,36),(24,20),(22,18),(26,18),(20,30)]))

def habitat(kind):
    im=Image.new('RGBA',(320,160)); d=ImageDraw.Draw(im)
    if kind=='cozy-nook':
        rect(d,(0,0,319,35),'#50465F'); rect(d,(0,40,319,159),'#B1917F'); rect(d,(0,36,319,39),'#806978')
        for x in range(0,320,40): rect(d,(x,40,x,159),'#9C7C71')
        for x,y in [(0,128),(40,65),(80,144),(120,78),(160,135),(200,57),(240,149),(280,80),(0,85),(80,57),(160,91),(240,107)]: rect(d,(x,y,x+39,y),'#9C7C71')
        rounded(d,(23,6,91,33),'#D9C49F',outline='#3F3C46',radius=3); rect(d,(28,10,86,29),'#83A4AB'); rect(d,(55,10,58,29),'#D9C49F')
        rect(d,(29,24,54,29),'#D4B79B'); rect(d,(59,24,85,29),'#B7C9B3')
        rect(d,(206,26,293,29),'#BD9879'); rect(d,(211,29,214,34),'#BD9879'); rect(d,(284,29,287,34),'#BD9879')
        for x,h,col in [(217,13,'#A6B4A0'),(225,18,'#D7B398'),(233,15,'#BBA3BD')]: rect(d,(x,26-h,x+5,25),col,INK)
        rounded(d,(42,108,281,151),'#AA8196',outline='#735D75',radius=5); rect(d,(49,115,274,144),'#C4A0AC')
        for x in range(54,272,10): rect(d,(x,117,x+2,118),'#D6B6B5'); rect(d,(x,140,x+2,141),'#D6B6B5')
    elif kind=='garden':
        rect(d,(0,0,319,159),'#8CAE87'); rect(d,(0,0,319,37),'#ADC5A1'); rect(d,(0,38,319,39),'#708C75')
        for x in range(-5,320,25):
            poly(d,[(x,37),(x,9),(x+5,5),(x+10,9),(x+10,37)],'#D5C9A9',outline='#96A68A')
        rect(d,(0,17,319,19),'#BAAE93'); rect(d,(0,29,319,31),'#BAAE93')
        poly(d,[(114,40),(144,40),(173,159),(126,159)],'#C4B395',outline='#A9A181')
        for x,y in [(18,81),(60,106),(244,82),(300,114),(24,139),(215,145),(275,64),(78,145)]:
            rect(d,(x,y,x,y+2),'#648A69'); rect(d,(x+3,y-1,x+3,y+1),'#A9C399')
        rounded(d,(17,113,81,148),'#789F79',outline='#64846C',radius=7)
        for x,y in [(23,118),(64,134),(277,126),(244,118)]: rect(d,(x,y,x+2,y+2),'#D6C68C')
    elif kind=='aquarium':
        rect(d,(0,0,319,159),'#465B6C'); rect(d,(9,28,310,150),'#649BA6',INK); rect(d,(12,35,307,146),'#70AFB5')
        rect(d,(12,35,307,38),'#AACED0'); rect(d,(12,132,307,147),'#C9BE9A')
        for x,y in [(23,140),(88,137),(170,145),(260,140),(295,135),(131,139)]: rect(d,(x,y,x+3,y+1),'#AAAD8F')
        for x,y,h in [(18,101,26),(302,86,40)]:
            d.line((x,132,x,132-h),fill='#548579',width=2); poly(d,[(x,121),(x-5,115),(x,111),(x+5,105)],'#8BB59B',outline=None)
        rect(d,(8,20,311,27),'#ABC1BA',INK); rect(d,(14,22,305,23),'#D9D7BF')
        rect(d,(8,150,311,157),'#ABC1BA',INK)
        for x,y in [(65,49),(153,77),(262,55),(210,112)]: d.ellipse((x,y,x+3,y+3),outline='#A6D0CC')
    else:
        rect(d,(0,0,319,159),'#9CB78B'); rect(d,(0,0,319,13),'#719474'); rect(d,(0,14,319,65),'#B8BB94')
        rounded(d,(28,68,291,155),'#7D9E8D',outline='#677F72',radius=13); rounded(d,(34,76,285,148),'#75ADA7',outline='#A9C4B1',radius=10)
        for x,y in [(70,96),(150,114),(251,90),(202,138)]: rect(d,(x,y,x+17,y),'#A3CAC0'); rect(d,(x+4,y+3,x+11,y+3),'#94BDB4')
        for x,y in [(8,29),(55,18),(268,35),(293,47)]:
            poly(d,[(x,y+16),(x+3,y),(x+6,y+10),(x+10,y+2),(x+11,y+17)],'#6F9573',outline=None)
        for x,y in [(17,66),(293,93),(90,69),(256,67)]: rounded(d,(x,y,x+11,y+6),'#ABB49A',outline='#7E9580',radius=2)
        rect(d,(14,59,305,62),'#A5AD87')
    # Common subtle one-pixel edge keeps the scenery readable against every app theme.
    d.rectangle((0,0,319,159),outline='#4E5A57')
    return im

def save_all():
    for sub in ['Pets','Habitats','Decorations','Moments','Sounds']: (OUT/sub).mkdir(parents=True,exist_ok=True)
    REVIEW.mkdir(parents=True,exist_ok=True)
    for species,colors in PAL.items():
        for color in colors:
            sheet=Image.new('RGBA',(192,320))
            for row,a in enumerate(ROWS):
                for f in range(6): sheet.paste(pet(species,color,a,f),(f*32,row*32))
            sheet.save(OUT/'Pets'/f'{species}-{color}.png')
    for k in ['cozy-nook','garden','aquarium','pond-garden']: habitat(k).save(OUT/'Habitats'/f'{k}.png')
    for name in DECOR:
        art=decoration(name); art.crop(art.getbbox()).resize(DECOR_SIZES[name],Image.Resampling.NEAREST).save(OUT/'Decorations'/f'{name}.png')
    # Journal cards depict the actual discoverable object interaction.
    for species,color,obj in [('cat','cream','box'),('dog','cream','ball'),('turtle','moss','basking-rock'),('fish','coral','arch')]:
        card=Image.new('RGBA',(64,40),'#D8CFAD'); card.alpha_composite(decoration(obj),(27,7)); card.alpha_composite(pet(species,color,'interact',3),(5,6));
        ImageDraw.Draw(card).rectangle((0,0,63,39),outline='#887E76'); card.save(OUT/'Moments'/f'{species}.png')
    manifest={'cell':[32,32],'anchor':[16,28],'framesPerRow':6,'fps':10,'rows':ROWS,'habitatSize':[320,160],'colors':{k:list(v) for k,v in PAL.items()},'decorations':DECOR}
    (OUT/'manifest.json').write_text(json.dumps(manifest,indent=2)+'\n',encoding='utf-8')
    unknown=Image.new('RGBA',(32,32)); ud=ImageDraw.Draw(unknown); rounded(ud,(5,7,26,28),'#A79787',radius=3); ud.text((13,12),'?',fill='#F1E0C0'); unknown.save(OUT/'unknown.png')
    for name,notes,duration in [('greeting',[523.25,659.25],.12),('discovery',[659.25,783.99,1046.5],.18)]:
        rate=22050; samples=[]
        for i in range(int(duration*rate)):
            t=i/rate; local=t/duration; idx=min(len(notes)-1,int(local*len(notes))); phase=t*notes[idx]*math.tau
            envelope=math.sin(math.pi*local)**2; value=.12*envelope*(math.sin(phase)+.15*math.sin(phase*2))
            samples.append(struct.pack('<h',int(value*32767)))
        with wave.open(str(OUT/'Sounds'/f'{name}.wav'),'wb') as w: w.setnchannels(1);w.setsampwidth(2);w.setframerate(rate);w.writeframes(b''.join(samples))
    # Nearest-neighbor contact sheets include readable native-sized rows.
    contact=Image.new('RGB',(960,600),'#DFDACC'); d=ImageDraw.Draw(contact)
    for sidx,(species,colors) in enumerate(PAL.items()):
        y=sidx*145; d.text((8,y+5),species,fill=INK)
        for ci,color in enumerate(colors):
            x=90+ci*260; d.text((x,y+5),color,fill=INK)
            for ai,a in enumerate(['idle','walk','run','notice','interact','rest']):
                contact.paste(pet(species,color,a,2).resize((64,64),Image.Resampling.NEAREST),(x+ai*38,y+25),pet(species,color,a,2).resize((64,64),Image.Resampling.NEAREST))
            for ai,a in enumerate(['idle','walk','run','notice','interact','rest']):
                im=pet(species,color,a,2);contact.paste(im,(x+ai*38,y+100),im)
    contact.save(REVIEW/'companions-contact.png')
    sc=Image.new('RGBA',(640,320))
    presets=['cozy-nook','garden','aquarium','pond-garden']; props=[[('box',64,126),('cushion',160,132),('scratching-post',255,112)],[('ball',100,130),('flowers',250,120),('shade',54,104)],[('plant',55,138),('cave',252,138),('arch',161,137)],[('basking-rock',83,70),('lamp',250,70),('leaves',87,134),('shelter',170,71)]]
    for i,k in enumerate(presets):
        home=habitat(k)
        for p,x,y in props[i]:
            dec=Image.open(OUT/'Decorations'/f'{p}.png'); home.alpha_composite(dec,(x-dec.width//2,y-dec.height))
        spec=['cat','dog','fish','turtle'][i]; color=list(PAL[spec])[0];home.alpha_composite(pet(spec,color,'idle',0),(115,92 if i!=3 else 35))
        sc.alpha_composite(home,((i%2)*320,(i//2)*160))
    sc.resize((1280,640),Image.Resampling.NEAREST).save(REVIEW/'habitats-contact.png')
    # Full frame review makes gait and anchor defects visible row by row.
    frames=Image.new('RGBA',(768,1280),'#DFDACC')
    for si,(sp,cols) in enumerate(PAL.items()):
        sh=Image.open(OUT/'Pets'/f'{sp}-{list(cols)[0]}.png'); frames.alpha_composite(sh.resize((384,640),Image.Resampling.NEAREST),((si%2)*384,(si//2)*640))
    frames.save(REVIEW/'animation-contact.png')
    desktop=Image.new('RGB',(590,420),'#D8D9D9');dd=ImageDraw.Draw(desktop)
    for row,dpi in enumerate([1,1.25,1.5,2]):
        dd.text((8,row*85+5),f'{int(dpi*100)}% DPI, Small 48 logical pixel cell',fill=INK)
        for col,(species,colors) in enumerate(PAL.items()):
            im=pet(species,list(colors)[0],'walk',2);size=round(48*dpi);im=im.resize((size,size),Image.Resampling.NEAREST);desktop.paste(im,(200+col*85,row*85+15),im)
    desktop.save(REVIEW/'desktop-scale-contact.png')

if __name__=='__main__': save_all()
