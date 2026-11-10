#!/usr/bin/env python3
"""Turns the Lucide icon set (ISC license) into shared/icons.json for the whiteboard.
Every icon becomes absolute M/L/C/Z paths on a 24x24 grid, so the apps only need a tiny path reader.
Usage: make_icons.py <lucide-react folder>"""
import json, math, os, re, sys

SKIP_SUFFIX = ("-off","-x","-plus","-minus","-check","-alert","-dashed","-slash","-question")
SKIP_PREFIX = ("arrow-","arrows-","chevron","align-","text-","corner-","panel-","list-","table-","pilcrow","heading","indent","outdent","wrap-","tally","step-","skip-","fold-","between-","axis-","square-","circle-")
KEEP = set()

def arc(x1,y1,rx,ry,phi,fa,fs,x2,y2):
    if rx==0 or ry==0: return [("L",x2,y2)]
    rx,ry=abs(rx),abs(ry); c,s=math.cos(math.radians(phi)),math.sin(math.radians(phi))
    dx,dy=(x1-x2)/2,(y1-y2)/2; xp,yp=c*dx+s*dy,-s*dx+c*dy
    l=xp*xp/(rx*rx)+yp*yp/(ry*ry)
    if l>1: rx*=math.sqrt(l); ry*=math.sqrt(l)
    n=max(0,rx*rx*ry*ry-rx*rx*yp*yp-ry*ry*xp*xp); d=rx*rx*yp*yp+ry*ry*xp*xp
    k=(1 if fa!=fs else -1)*math.sqrt(n/d) if d else 0
    cxp,cyp=k*rx*yp/ry,-k*ry*xp/rx
    cx,cy=c*cxp-s*cyp+(x1+x2)/2,s*cxp+c*cyp+(y1+y2)/2
    a1=math.atan2((yp-cyp)/ry,(xp-cxp)/rx); a2=math.atan2((-yp-cyp)/ry,(-xp-cxp)/rx)
    da=a2-a1
    if fs and da<0: da+=2*math.pi
    if not fs and da>0: da-=2*math.pi
    segs=max(1,math.ceil(abs(da)/(math.pi/2)-1e-9)); out=[]; t=4/3*math.tan(da/segs/4)
    for i in range(segs):
        b1=a1+i*da/segs; b2=b1+da/segs
        def pt(u,v): return (c*rx*u-s*ry*v+cx, s*rx*u+c*ry*v+cy)
        p1=pt(math.cos(b1)-t*math.sin(b1),math.sin(b1)+t*math.cos(b1))
        p2=pt(math.cos(b2)+t*math.sin(b2),math.sin(b2)-t*math.cos(b2))
        p3=pt(math.cos(b2),math.sin(b2))
        out.append(("C",p1[0],p1[1],p2[0],p2[1],p3[0],p3[1]))
    return out

def parse(d):
    toks=re.findall(r'[MmLlHhVvCcSsQqTtAaZz]|[-+]?(?:\d*\.\d+|\d+\.?)(?:[eE][-+]?\d+)?',d)
    i=0;x=y=sx=sy=0;cmd=None;out=[];lc=None;lq=None
    def num():
        nonlocal i
        v=float(toks[i]);i+=1;return v
    def flag():
        # arc flags can be glued to the next number: "a1 1 0 011 1"
        nonlocal i
        t=toks[i]
        if t in("0","1"): i+=1;return int(t)
        toks[i]=t[1:]; return int(t[0])
    while i<len(toks):
        if re.match(r'[A-Za-z]',toks[i]): cmd=toks[i];i+=1
        r=cmd.islower();C=cmd.upper();ox,oy=(x,y) if r else (0,0)
        if C=="Z": out.append(("Z",));x,y=sx,sy;lc=lq=None;continue
        if C=="M":
            x,y=num()+ox,num()+oy;sx,sy=x,y;out.append(("M",x,y));cmd="l" if r else "L";lc=lq=None
        elif C=="L": x,y=num()+ox,num()+oy;out.append(("L",x,y));lc=lq=None
        elif C=="H": x=num()+ox;out.append(("L",x,y));lc=lq=None
        elif C=="V": y=num()+oy;out.append(("L",x,y));lc=lq=None
        elif C in"CS":
            if C=="C": a,b=num()+ox,num()+oy
            else: a,b=(2*x-lc[0],2*y-lc[1]) if lc else (x,y)
            c,d2=num()+ox,num()+oy;e,f=num()+ox,num()+oy
            out.append(("C",a,b,c,d2,e,f));lc=(c,d2);lq=None;x,y=e,f
        elif C in"QT":
            if C=="Q": qa,qb=num()+ox,num()+oy
            else: qa,qb=(2*x-lq[0],2*y-lq[1]) if lq else (x,y)
            e,f=num()+ox,num()+oy
            out.append(("C",x+2/3*(qa-x),y+2/3*(qb-y),e+2/3*(qa-e),f+2/3*(qb-f),e,f));lq=(qa,qb);lc=None;x,y=e,f
        elif C=="A":
            rx,ry,phi=num(),num(),num();fa=flag();fs=flag();e,f=num()+ox,num()+oy
            out+=arc(x,y,rx,ry,phi,fa,fs,e,f);x,y=e,f;lc=lq=None
    return out

def shape(tag,a):
    g=lambda k,d=0.0:float(a.get(k,d))
    if tag=="path": return parse(a["d"])
    if tag=="line": return [("M",g("x1"),g("y1")),("L",g("x2"),g("y2"))]
    if tag in("polyline","polygon"):
        n=[float(v) for v in re.findall(r'[-+]?\d*\.?\d+',a["points"])]
        o=[("M",n[0],n[1])]+[("L",n[j],n[j+1]) for j in range(2,len(n),2)]
        return o+([("Z",)] if tag=="polygon" else [])
    if tag in("circle","ellipse"):
        rx=g("r") if tag=="circle" else g("rx"); ry=g("r") if tag=="circle" else g("ry"); cx,cy=g("cx"),g("cy")
        return [("M",cx+rx,cy)]+arc(cx+rx,cy,rx,ry,0,0,1,cx-rx,cy)+arc(cx-rx,cy,rx,ry,0,0,1,cx+rx,cy)+[("Z",)]
    if tag=="rect":
        x,y,w,h=g("x"),g("y"),g("width"),g("height");r=g("rx",a.get("ry",0))
        if r<=0: return [("M",x,y),("L",x+w,y),("L",x+w,y+h),("L",x,y+h),("Z",)]
        return [("M",x+r,y),("L",x+w-r,y)]+arc(x+w-r,y,r,r,0,0,1,x+w,y+r)+[("L",x+w,y+h-r)]+arc(x+w,y+h-r,r,r,0,0,1,x+w-r,y+h)+[("L",x+r,y+h)]+arc(x+r,y+h,r,r,0,0,1,x,y+h-r)+[("L",x,y+r)]+arc(x,y+r,r,r,0,0,1,x+r,y)+[("Z",)]
    return []

def fmt(cmds):
    return " ".join(c[0]+",".join(("%.2f"%v).rstrip("0").rstrip(".") for v in c[1:]) for c in cmds)

ALIASES = {"bicycle":"bike","kitten":"cat","puppy":"dog","automobile":"car","vehicle":"car","truck":"truck","lorry":"truck","airplane":"plane","aeroplane":"plane","aircraft":"plane","boat":"sailboat","home":"house","building":"building","tree":"tree-deciduous","oak":"tree-deciduous","pine":"tree-pine","palm":"tree-palm","forest":"trees","flower":"flower","rose":"flower-2","sunflower":"flower","bulb":"lightbulb","light bulb":"lightbulb","lamp":"lamp","computer":"computer","pc":"computer","desktop":"monitor","screen":"monitor","display":"monitor","mobile":"smartphone","phone":"smartphone","cellphone":"smartphone","telephone":"phone","internet":"globe","web":"globe","world":"globe","earth":"earth","planet":"earth","wifi":"wifi","wireless":"wifi","modem":"router","disk":"hard-drive","hdd":"hard-drive","ssd":"hard-drive","memory":"memory-stick","ram":"memory-stick","processor":"cpu","chip":"cpu","gpu":"microchip","money":"banknote","cash":"banknote","dollar":"banknote","bank":"landmark","coin":"coins","wallet":"wallet","medicine":"pill","drug":"pill","doctor":"stethoscope","hospital":"hospital","injection":"syringe","vaccine":"syringe","dna":"dna","insect":"bug","water":"droplet","rain":"cloud-rain","snow":"snowflake","storm":"cloud-lightning","electricity":"zap","fire":"flame","flame":"flame","wind":"wind","sun":"sun","star":"star","moon":"moon","mountain":"mountain","person":"user","human":"user","man":"user","woman":"user","people":"users","team":"users","kid":"baby","child":"baby","key":"key","door":"door-open","window":"app-window","book":"book-open","school":"school","university":"university","teacher":"presentation","student":"graduation-cap","fish":"fish","bird":"bird","rabbit":"rabbit","bunny":"rabbit","turtle":"turtle","snail":"snail","squirrel":"squirrel","pizza":"pizza","coffee":"coffee","apple":"apple","banana":"banana","grape":"grape","cherry":"cherry","carrot":"carrot","egg":"egg","cake":"cake","music":"music","guitar":"guitar","piano":"piano","drum":"drum","microphone":"mic","mic":"mic","headphones":"headphones","speaker":"speaker","camera":"camera","video":"video","film":"film","tv":"tv","television":"tv","clock":"clock","watch":"watch","timer":"timer","hourglass":"hourglass","map":"map","compass":"compass","train":"train-front","bus":"bus","ship":"ship","anchor":"anchor","rocket":"rocket","satellite":"satellite","telescope":"telescope","microscope":"microscope","magnet":"magnet","scale":"scale","balance":"scale","hammer":"hammer","wrench":"wrench","gear":"cog","robot":"bot","ai":"brain","brain":"brain","heart":"heart","bone":"bone","eye":"eye","ear":"ear","trophy":"trophy","medal":"medal","crown":"crown","gift":"gift","shirt":"shirt","glasses":"glasses","umbrella":"umbrella","tent":"tent","sword":"sword","shield":"shield","lock":"lock","password":"key-round","security":"shield","database":"database","server":"server","cloud":"cloud","code":"code","terminal":"terminal","bug":"bug","email":"mail","mail":"mail","chat":"message-circle","message":"message-circle","search":"search","shopping":"shopping-cart","cart":"shopping-cart","store":"store","factory":"factory","farm":"tractor","tractor":"tractor","wheat":"wheat","leaf":"leaf","plant":"sprout","seed":"sprout","recycle":"recycle","nuclear":"atom","atom":"atom","chemistry":"flask-conical","flask":"flask-conical","lab":"flask-conical","battery":"battery-full","solar panel":"solar-panel","pencil":"pencil","pen":"pen","paint":"paintbrush","brush":"paintbrush","palette":"palette","ruler":"ruler","calculator":"calculator","graph":"chart-line","chart":"chart-bar"}

src=os.path.join(sys.argv[1],"dist","esm","icons")
icons={}
for f in sorted(os.listdir(src)):
    if not f.endswith(".js"): continue
    name=f[:-3]
    if name not in KEEP and (name.endswith(SKIP_SUFFIX) or name.startswith(SKIP_PREFIX)): continue
    text=open(os.path.join(src,f)).read()
    m=re.search(r'__iconNode = (\[.*?\]);\s*\nconst ',text,re.S)
    if not m: continue
    cmds=[]
    for tag,attrs in re.findall(r'\[\s*"(\w+)",\s*\{(.*?)\}\s*\]',m.group(1),re.S):
        a=dict(re.findall(r'"?([\w-]+)"?:\s*"([^"]*)"',attrs)); a.pop("key",None)
        try: cmds.append(fmt(shape(tag,a)))
        except Exception as e: print("skip part",name,tag,e)
    if cmds: icons[name]=cmds
aliases={k:v for k,v in ALIASES.items() if v in icons}
missing=[k for k,v in ALIASES.items() if v not in icons]
here=os.path.dirname(os.path.abspath(__file__))
out=os.path.join(here,"..","icons.json")
json.dump({"icons":icons,"aliases":aliases},open(out,"w"),separators=(",",":"))
print(len(icons),"icons",len(aliases),"aliases",os.path.getsize(out)//1024,"KB; aliases to missing icons:",missing)
