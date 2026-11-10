#!/usr/bin/env python3
"""Hand-authored 2D teaching diagrams for Brains' whiteboard card.
Coordinates: x 0-100, y 0-h (top-left origin). Writes shared/diagrams.json.
Every part has an exact anchor, so a label always points at the right thing."""
import json, math, os

def C(x, y, rx, ry=None, n=28, rot=0):
    ry = rx if ry is None else ry
    pts = []
    for i in range(n):
        a = 2 * math.pi * i / n
        px, py = rx * math.cos(a), ry * math.sin(a)
        c, s = math.cos(math.radians(rot)), math.sin(math.radians(rot))
        pts.append([round(x + px * c - py * s, 2), round(y + px * s + py * c, 2)])
    return pts

def S(points, fill=None, color="ink", smooth=False, closed=True, w=None):
    d = {"p": [[round(a, 2), round(b, 2)] for a, b in points], "color": color, "closed": closed, "smooth": smooth}
    if fill: d["fill"] = fill
    if w: d["w"] = w
    return d

def E(x, y, rx, ry=None, fill=None, color="ink", rot=0, w=None):
    return S(C(x, y, rx, ry, rot=rot), fill, color, False, True, w)

def R(x, y, w, h, fill=None, color="ink", lw=None):
    return S([[x, y], [x + w, y], [x + w, y + h], [x, y + h]], fill, color, False, True, lw)

def L(points, color="ink", smooth=False, w=None):
    return S(points, None, color, smooth, False, w)

def A(ax, ay, bx, by, color="ink", cx=None, cy=None):
    d = {"a": [ax, ay], "b": [bx, by], "color": color}
    if cx is not None: d["c"] = [cx, cy]
    return d

def P(id_, en, fa, x, y):
    return {"id": id_, "en": en, "fa": fa, "at": [x, y]}

def gear(x, y, r1, r2, teeth, start=0.0):
    pts = []
    step = 2 * math.pi / teeth
    for i in range(teeth):
        a = start + i * step
        for f, r in ((-0.27, r1), (-0.15, r2), (0.15, r2), (0.27, r1)):
            pts.append([x + r * math.cos(a + f * step), y + r * math.sin(a + f * step)])
    return pts

D = {}

# ---------- Heart: four-chamber cross-section, blood flow arrows (viewer's left = heart's right)
D["heart"] = dict(h=100, en="the heart", keywords="heart cardiac blood circulation قلب", shapes=[
    S([[50,14],[68,16],[82,28],[86,44],[80,62],[66,80],[50,94],[36,82],[22,66],[14,48],[16,30],[28,18]], "red", "red", True),
    # chambers
    S([[24,30],[42,28],[46,44],[38,52],[24,50],[20,40]], "blue", "blue", True),
    S([[56,28],[74,30],[78,42],[74,50],[60,52],[52,44]], "red", "red", True),
    S([[24,56],[44,58],[46,72],[48,84],[36,74],[26,64]], "blue", "blue", True),
    S([[54,58],[74,56],[72,66],[62,76],[50,86],[52,72]], "red", "red", True),
    # septum
    L([[49,24],[50,50],[49,86]], "ink", True, 3),
    # vessels
    S([[44,16],[44,4],[52,2],[60,4],[62,10],[56,10],[50,8],[50,16]], "red", "red", True),
    S([[30,18],[30,2],[37,2],[37,18]], "blue", "blue"),
    S([[52,16],[56,8],[70,6],[72,12],[60,14],[58,20]], "blue", "purple"),
    S([[20,50],[10,50],[10,56],[22,56]], "blue", "blue"),
    # valves
    L([[28,52],[34,56],[40,52]], "ink", False, 2),
    L([[60,52],[66,56],[72,52]], "ink", False, 2),
], arrows=[A(33,6,33,26,"blue"),A(33,44,33,62,"blue"),A(38,70,46,26,"blue",44,50),A(66,34,66,46,"red"),A(66,54,62,70,"red"),A(54,74,48,12,"red",50,40)],
parts=[P("aorta","Aorta","آئورت",56,5),P("vena cava","Vena cava","بزرگ‌سیاهرگ",33,6),P("pulmonary artery","Pulmonary artery","سرخرگ ریوی",66,9),
 P("right atrium","Right atrium","دهلیز راست",30,38),P("left atrium","Left atrium","دهلیز چپ",66,38),P("right ventricle","Right ventricle","بطن راست",34,66),P("left ventricle","Left ventricle","بطن چپ",62,66),
 P("septum","Septum","دیواره قلب",49,55),P("valve","Valve","دریچه",34,55)])

# ---------- Lungs
D["lungs"] = dict(h=95, en="the lungs", keywords="lungs breathing respiratory ریه تنفس", shapes=[
    S([[46,26],[32,28],[18,44],[12,66],[14,86],[26,90],[40,82],[46,62]], "red", "red", True),
    S([[54,26],[68,28],[82,44],[88,66],[86,86],[74,90],[60,82],[54,62]], "red", "red", True),
    R(46,2,8,26,"gray","gray"),
    L([[50,28],[38,38],[28,52]],"gray",True,3), L([[50,28],[62,38],[72,52]],"gray",True,3),
    L([[38,38],[34,54],[28,68]],"gray",True,2), L([[62,38],[66,54],[72,68]],"gray",True,2),
    S([[8,94],[50,84],[92,94]],None,"orange",True,False,3),
], arrows=[A(58,6,58,22,"blue"),A(42,22,42,6,"red")],
parts=[P("trachea","Trachea","نای",50,12),P("bronchi","Bronchi","نایژه‌ها",38,38),P("left lung","Left lung","ریه چپ",76,70),P("right lung","Right lung","ریه راست",24,70),P("alveoli","Alveoli","کیسه‌های هوا",28,68),P("diaphragm","Diaphragm","دیافراگم",50,87)])

# ---------- F-35B jet side view, nose left, lift-fan hover system
D["jet"] = dict(h=62, en="a jet (F-35B)", keywords="f-35 f35 jet plane airplane hover fighter aircraft aviation جت هواپیما جنگنده اف۳۵", shapes=[
    S([[2,32],[14,26],[30,23],[38,17],[48,16],[54,23],[74,23],[84,10],[90,10],[88,26],[96,28],[90,34],[76,37],[22,37]], "gray", "ink"),
    S([[30,23],[38,17],[48,16],[52,23]], "blue", "blue"),
    S([[34,31],[62,31],[78,36],[50,44],[42,44]], "gray", "gray"),
    R(38,24,10,13,"blue","blue"),
    L([[39,28],[47,28]],"blue"),L([[39,33],[47,33]],"blue"),
    L([[48,30],[60,30]],"ink",False,2),
    R(60,26,18,9,"gray","ink"),
    S([[78,26],[86,27],[90,36],[84,46],[78,44],[81,36],[78,35]], "red", "red"),
], arrows=[A(43,38,43,58,"blue"),A(83,47,83,60,"orange"),A(43,14,43,2,"blue")],
parts=[P("cockpit","Cockpit","کابین خلبان",41,20),P("lift fan","Lift fan","فن بالابر",43,30),P("drive shaft","Drive shaft","شفت انتقال",54,30),P("engine","Engine","موتور",69,30),P("swivel nozzle","Swivel nozzle","نازل چرخان",84,40),P("wing","Wing","بال",55,40),P("tail","Tail fin","دم",87,16),P("air down","Air pushed down","هوای رو به پایین",43,52),P("lift","Lift","نیروی برا",43,6)])

# ---------- Airplane wing lift
D["wing"] = dict(h=60, en="how a wing makes lift", keywords="wing lift airfoil bernoulli flight بال پرواز نیروی برا", shapes=[
    S([[14,36],[26,26],[44,22],[66,26],[90,38],[62,38],[36,40],[20,40]], "gray", "ink", True),
    L([[4,20],[30,10],[58,12],[96,28]],"blue",True), L([[4,48],[30,50],[60,48],[96,44]],"blue",True),
], arrows=[A(50,18,50,4,"blue"),A(52,34,52,56,"red"),A(90,40,98,40,"orange"),A(4,14,18,14,"gray")],
parts=[P("lift","Lift","نیروی برا",50,8),P("weight","Weight","وزن",52,50),P("fast air","Faster air, low pressure","هوای سریع، فشار کم",30,10),P("slow air","Slower air, high pressure","هوای کند، فشار زیاد",30,50),P("wing","Wing","بال",50,31)])

# ---------- Turbofan
blades = [L([[20,12+i*4.2],[23,14+i*4.2]],"ink") for i in range(0)]
comp = [R(30+i*3.2,18+i*0.9,1.8,34-i*1.8,"blue","blue") for i in range(6)]
turb = [R(62+i*3.2,16+i*0.2,1.8,38-i*0.4,"orange","orange") for i in range(4)]
D["turbofan"] = dict(h=70, en="a jet engine", keywords="jet engine turbofan turbine compressor combustor موتور جت توربین", shapes=[
    S([[10,6],[80,10],[96,24],[96,46],[80,60],[10,64],[6,50],[6,20]], "gray", "ink", True),
    S([[12,20],[12,50],[18,50],[24,42],[24,28],[18,20]], "purple","purple"),
    R(16,10,3,50,"blue","blue"),*comp,
    S([[50,20],[60,20],[60,50],[50,50]], "red", "red"),
    *turb, R(24,33,52,4,"ink","ink"),
    S([[76,26],[92,31],[92,39],[76,44]], "yellow", "orange"),
], arrows=[A(0,30,12,30,"blue"),A(86,35,100,35,"red")],
parts=[P("fan","Fan","فن",17,16),P("compressor","Compressor","کمپرسور",38,24),P("combustor","Combustor","محفظه احتراق",55,30),P("turbine","Turbine","توربین",68,24),P("shaft","Shaft","شفت",42,35),P("nozzle","Exhaust nozzle","نازل خروجی",86,35),P("air in","Air in","ورود هوا",4,30)])

# ---------- Piston
D["piston"] = dict(h=95, en="a car engine cylinder", keywords="piston car engine cylinder combustion crankshaft موتور ماشین پیستون سیلندر", shapes=[
    R(26,14,48,48,"gray","ink"), R(32,14,36,48,None,"ink"),
    R(32,38,36,14,"blue","blue"),
    L([[32,42],[68,42]],"blue"),L([[32,46],[68,46]],"blue"),
    S([[46,52],[54,52],[60,74],[52,76]], "gray", "ink"),
    E(50,80,14,14,"gray","ink"),E(58,76,4,4,"orange","orange"),
    R(46,4,8,10,"yellow","orange"),
    S([[20,8],[34,8],[42,16],[36,20],[30,14],[20,14]], "blue","blue"),
    S([[80,8],[66,8],[58,16],[64,20],[70,14],[80,14]], "red","red"),
    S([[42,18],[58,18],[62,34],[38,34]], "orange","orange"),
], arrows=[A(50,36,50,50,"red"),A(70,74,62,88,"ink",72,88),A(14,11,24,11,"blue"),A(76,11,88,11,"red")],
parts=[P("spark plug","Spark plug","شمع",50,8),P("intake valve","Intake valve","سوپاپ ورودی",32,11),P("exhaust valve","Exhaust valve","سوپاپ خروجی",68,11),P("combustion","Combustion","احتراق",50,26),P("piston","Piston","پیستون",50,45),P("connecting rod","Connecting rod","شاتون",53,64),P("crankshaft","Crankshaft","میل‌لنگ",50,80)])

# ---------- Rocket
D["rocket"] = dict(h=105, en="a rocket", keywords="rocket spacex launch stage موشک فضاپیما", shapes=[
    S([[50,2],[60,18],[60,76],[40,76],[40,18]], "gray","ink",False),
    S([[50,2],[60,18],[40,18]], "red","red"),
    R(43,20,14,12,"yellow","orange"),
    R(43,34,14,16,"blue","blue"), R(43,52,14,18,"orange","orange"),
    S([[40,64],[28,84],[40,78]], "red","red"), S([[60,64],[72,84],[60,78]], "red","red"),
    S([[44,76],[56,76],[60,86],[40,86]], "ink","ink"),
    S([[42,88],[58,88],[56,100],[50,104],[44,100]], "orange","orange"),
], arrows=[A(30,70,30,30,"blue"),A(70,90,70,104,"red")],
parts=[P("nose cone","Nose cone","دماغه",50,10),P("payload","Payload","محموله",50,26),P("oxidizer","Oxidizer tank","مخزن اکسیدکننده",50,42),P("fuel","Fuel tank","مخزن سوخت",50,60),P("fins","Fins","باله‌ها",34,76),P("engine","Engine","موتور",50,81),P("exhaust","Exhaust","گاز خروجی",50,95),P("thrust","Thrust","نیروی پیشران",30,44)])

# ---------- Raspberry Pi 5 board (top view)
pins = [E(14+i*2.6, 6+j*2.6, 0.7,None,"yellow","orange") for i in range(20) for j in range(2)]
D["raspberry_pi"] = dict(h=70, en="a Raspberry Pi 5", keywords="raspberry pi board computer single-board رزبری پای", shapes=[
    R(4,2,92,64,"green","green"),*[E(x,y,1.6,None,"yellow","orange") for x,y in [(8,6),(92,6),(8,62),(70,62)]],
    R(12,3.5,54,8,"ink","ink"),*pins,
    R(28,24,22,22,"gray","ink"), R(54,26,10,14,"ink","ink"), R(14,24,10,12,"ink","ink"),
    R(78,6,20,16,"gray","ink"), R(78,26,20,16,"gray","ink"), R(78,46,20,16,"yellow","orange"),
    R(12,60,10,8,"gray","ink"), R(28,60,8,7,"gray","ink"), R(40,60,8,7,"gray","ink"),
    R(54,50,3,12,"yellow","orange"), R(62,50,3,12,"yellow","orange"), R(4,30,6,14,"gray","ink"),
],arrows=[],parts=[P("gpio pins","GPIO pins","پین‌های GPIO",30,7),P("processor","Processor","پردازنده",39,35),P("ram","RAM","رم",19,30),P("rp1","RP1 chip","تراشه RP1",59,33),P("usb ports","USB ports","پورت‌های USB",88,24),P("ethernet","Ethernet","پورت شبکه",88,54),P("usb-c power","USB-C power","برق USB-C",17,64),P("hdmi","Micro HDMI","پورت HDMI",38,64),P("camera port","Camera ports","پورت دوربین",59,56),P("microsd","microSD slot","شکاف microSD",7,37)])

# ---------- Smartphone internals
D["phone"] = dict(h=110, en="a smartphone (inside)", keywords="phone smartphone iphone mobile cell گوشی موبایل تلفن", shapes=[
    S([[26,2],[74,2],[80,8],[80,102],[74,108],[26,108],[20,102],[20,8]], "gray","ink"),
    S([[24,6],[76,6],[76,104],[24,104]], "blue","blue"),
    R(30,12,18,18,"gray","ink"),E(36,18,3,None,"ink","ink"),E(43,25,3,None,"ink","ink"),
    R(54,12,18,24,"green","green"),R(58,16,10,10,"ink","ink"),
    R(28,40,44,50,"yellow","orange"),
    E(50,98,3,None,"gray","ink"),R(40,94,5,4,"gray","ink"),R(55,94,5,4,"gray","ink"),
    R(50,6,12,3,"ink","ink"),
],arrows=[],parts=[P("camera","Camera","دوربین",40,21),P("processor","Processor (SoC)","پردازنده",63,21),P("logic board","Logic board","برد اصلی",58,32),P("battery","Battery","باتری",50,65),P("charging port","Charging port","پورت شارژ",50,98),P("speaker","Speaker","بلندگو",42,96),P("microphone","Microphone","میکروفون",57,96),P("display","Display","نمایشگر",26,75),P("antenna","Antenna","آنتن",56,7)])

# ---------- Laptop inside
D["laptop"] = dict(h=72, en="a laptop (inside)", keywords="laptop macbook notebook computer لپتاپ لپ تاپ کامپیوتر", shapes=[
    S([[12,2],[88,2],[92,6],[92,40],[8,40],[8,6]],"gray","ink"),R(13,6,74,31,"blue","blue"),
    S([[2,42],[98,42],[94,68],[6,68]],"gray","ink"),
    R(10,46,30,14,"green","green"),R(13,48,8,8,"ink","ink"),R(25,48,5,10,"yellow","orange"),R(32,48,5,10,"yellow","orange"),
    R(44,46,14,8,"gray","ink"),E(51,50,3.2,None,"purple","purple"),
    R(62,46,30,18,"yellow","orange"),L([[16,52],[48,50]],"orange",False,2),
],arrows=[],parts=[P("display","Display","نمایشگر",50,21),P("motherboard","Motherboard","مادربرد",35,58),P("cpu","CPU","پردازنده",17,52),P("ram","RAM","رم",28,52),P("storage","SSD storage","حافظه SSD",35,52),P("fan","Cooling fan","فن خنک‌کننده",51,50),P("heat pipe","Heat pipe","لوله حرارتی",40,51),P("battery","Battery","باتری",77,55)])

# ---------- CPU
D["cpu"] = dict(h=80, en="how a CPU works", keywords="cpu processor chip core cache alu پردازنده سی پی یو تراشه", shapes=[
    R(8,6,84,68,"gray","ink"),
    R(14,12,30,24,"blue","blue"),R(56,12,30,24,"blue","blue"),R(14,44,30,24,"blue","blue"),R(56,44,30,24,"blue","blue"),
    R(46,12,8,56,"yellow","orange"),
    R(18,16,10,8,"purple","purple"),R(30,16,10,8,"green","green"),R(18,26,22,7,"orange","orange"),
    *[L([[x,74],[x,79]],"orange") for x in range(12,92,6)],*[L([[x,1],[x,6]],"orange") for x in range(12,92,6)],
],arrows=[A(44,29,48,29,"ink"),A(52,20,56,20,"ink")],
parts=[P("core","CPU core","هسته پردازنده",71,24),P("control unit","Control unit","واحد کنترل",23,20),P("alu","ALU (math)","واحد محاسبه",35,20),P("registers","Registers","رجیسترها",29,29),P("cache","Cache memory","حافظه کش",50,40),P("pins","Pins","پین‌ها",50,77)])

# ---------- Atom
def orbit(rx,ry,rot): return S(C(50,42,rx,ry,n=48,rot=rot),None,"blue",False,True,1.2)
D["atom"] = dict(h=84, en="an atom", keywords="atom electron proton neutron nucleus اتم الکترون پروتون نوترون هسته", shapes=[
    orbit(42,16,0),orbit(42,16,60),orbit(42,16,120),
    E(47,40,4,None,"red","red"),E(53,40,4,None,"gray","ink"),E(50,45,4,None,"red","red"),E(46,46,4,None,"gray","ink"),E(54,46,4,None,"red","red"),E(50,36,4,None,"gray","ink"),
    E(92,42,3,None,"blue","blue"),E(29,6,3,None,"blue","blue"),E(29,78,3,None,"blue","blue"),
],arrows=[],parts=[P("proton","Proton (+)","پروتون (+)",47,40),P("neutron","Neutron","نوترون",53,40),P("electron","Electron (−)","الکترون (−)",92,42),P("orbit","Electron shell","مدار الکترون",8,42),P("nucleus","Nucleus","هسته",50,44)])

# ---------- DNA
a=[];b=[];r=[]
cols=["red","blue","green","orange"]
for i in range(21):
    y=3+i*4.4; x1=50+26*math.sin(i*0.62); x2=50-26*math.sin(i*0.62)
    a.append([x1,y]);b.append([x2,y])
    if i%2==0 and abs(x1-x2)>6:
        m=(x1+x2)/2; r.append(L([[x1,y],[m,y]],cols[(i//2)%4],False,3)); r.append(L([[m,y],[x2,y]],cols[((i//2)+1)%4],False,3))
D["dna"] = dict(h=96, en="DNA", keywords="dna gene genetics helix base pair دی ان ای ژن", shapes=[L(a,"blue",True,3),L(b,"purple",True,3),*r],arrows=[],
parts=[P("backbone","Sugar-phosphate backbone","ستون قند-فسفات",a[5][0],a[5][1]),P("second strand","Second strand","رشته دوم",b[5][0],b[5][1]),P("base pair","Base pair (A–T, G–C)","جفت باز",50,3+8*4.4),P("helix","Double helix","مارپیچ دوگانه",a[15][0],a[15][1])])

# ---------- Solar system
pl=[("mercury","Mercury","عطارد",13,1.2,"gray"),("venus","Venus","زهره",19,1.8,"yellow"),("earth","Earth","زمین",26,2,"blue"),("mars","Mars","مریخ",33,1.6,"red"),("jupiter","Jupiter","مشتری",44,4.2,"orange"),("saturn","Saturn","زحل",55,3.4,"yellow"),("uranus","Uranus","اورانوس",65,2.6,"blue"),("neptune","Neptune","نپتون",73,2.4,"purple")]
sh=[E(6,30,9,None,"yellow","orange")];ps=[P("sun","Sun","خورشید",6,30)]
for i,(id_,en,fa,x,rad,c) in enumerate(pl):
    y=30+(-1)**i*6; x2=16+x*1.05
    sh.append(L([[x2,0],[x2+2,30],[x2,60]],"gray",True,0.6)); sh.append(E(x2+1,y,rad,None,c,c)); ps.append(P(id_,en,fa,x2+1,y))
sh.append(E(16+55*1.05+1,36,6,1.2,None,"orange"))
D["solar_system"] = dict(h=60, en="the solar system", keywords="solar system planets sun منظومه شمسی سیاره خورشید", shapes=sh, arrows=[], parts=ps)

# ---------- Earth layers
D["earth_layers"] = dict(h=90, en="inside the Earth", keywords="earth layers core mantle crust زمین لایه هسته گوشته پوسته", shapes=[
    E(50,45,44,None,"blue","blue"),E(50,45,41,None,"orange","orange"),E(50,45,24,None,"red","red"),E(50,45,11,None,"yellow","orange"),
],arrows=[],parts=[P("crust","Crust","پوسته",50,3),P("mantle","Mantle","گوشته",50,14),P("outer core","Liquid outer core","هسته بیرونی مایع",50,27),P("inner core","Solid inner core","هسته درونی جامد",50,45)])

# ---------- Neuron
D["neuron"] = dict(h=60, en="a neuron", keywords="neuron nerve brain synapse axon نورون عصب مغز سیناپس آکسون", shapes=[
    *[L(p,"purple",True,2) for p in ([[18,30],[8,14],[2,8]],[[8,14],[12,4]],[[18,30],[4,30],[0,22]],[[4,30],[0,38]],[[18,30],[8,48],[2,56]],[[8,48],[14,58]])],
    E(18,30,8,None,"purple","purple"),E(18,30,3,None,"red","red"),
    L([[26,30],[86,30]],"purple",False,2),
    *[S(C(32+i*11,30,4.5,3,n=16),"yellow","orange") for i in range(5)],
    *[L(p,"purple",True,2) for p in ([[86,30],[94,20]],[[86,30],[96,30]],[[86,30],[94,40]])],
    E(94,20,2,None,"green","green"),E(96,30,2,None,"green","green"),E(94,40,2,None,"green","green"),
],arrows=[A(40,42,70,42,"red")],
parts=[P("dendrites","Dendrites","دندریت‌ها",6,14),P("cell body","Cell body","جسم سلولی",18,24),P("nucleus","Nucleus","هسته",18,30),P("axon","Axon","آکسون",60,30),P("myelin","Myelin sheath","غلاف میلین",43,30),P("terminals","Axon terminals","پایانه‌های آکسون",94,20),P("signal","Electrical signal","سیگنال الکتریکی",55,42)])

# ---------- Neural network
lay=[(14,[20,40,60]),(38,[10,30,50,70]),(62,[10,30,50,70]),(86,[30,50])]
sh=[]
for (x1,ys1),(x2,ys2) in zip(lay,lay[1:]):
    for a1 in ys1:
        for b1 in ys2: sh.append(L([[x1,a1],[x2,b1]],"gray",False,0.5))
for i,(x,ys) in enumerate(lay):
    for y in ys: sh.append(E(x,y,5,None,["blue","purple","purple","green"][i],["blue","purple","purple","green"][i]))
D["neural_network"] = dict(h=80, en="a neural network", keywords="neural network ai machine learning deep llm chatgpt model شبکه عصبی هوش مصنوعی یادگیری", shapes=sh, arrows=[A(14,76,86,76,"red")],
parts=[P("input layer","Input layer","لایه ورودی",14,40),P("hidden layers","Hidden layers","لایه‌های پنهان",38,30),P("output layer","Output layer","لایه خروجی",86,40),P("weights","Weights","وزن‌ها",26,30),P("training","Data flows forward","جریان داده",50,76)])

# ---------- Heat pump
D["heat_pump"] = dict(h=72, en="a heat pump", keywords="heat pump refrigerant hvac air conditioner fridge پمپ حرارتی کولر یخچال", shapes=[
    R(4,6,28,60,"blue","blue"),R(68,6,28,60,"red","red"),
    S([[42,4],[58,4],[58,18],[42,18]],"gray","ink"),S([[42,54],[58,54],[58,68],[42,68]],"yellow","orange"),
    L([[18,20],[18,10],[42,10]],"blue"),L([[58,10],[82,10],[82,20]],"red"),L([[82,50],[82,62],[58,62]],"red"),L([[42,62],[18,62],[18,50]],"blue"),
    L([[10,22],[26,26],[10,30],[26,34],[10,38],[26,42],[10,46]],"blue",False,2),L([[74,22],[90,26],[74,30],[90,34],[74,38],[90,42],[74,46]],"red",False,2),
],arrows=[A(30,10,40,10,"ink"),A(60,10,74,10,"ink"),A(72,62,60,62,"ink"),A(40,62,28,62,"ink"),A(0,34,6,34,"blue"),A(92,34,99,34,"red")],
parts=[P("evaporator","Evaporator (outside)","اواپراتور (بیرون)",18,34),P("compressor","Compressor","کمپرسور",50,11),P("condenser","Condenser (inside)","کندانسور (داخل)",82,34),P("expansion valve","Expansion valve","شیر انبساط",50,61),P("outside air","Cold outside air","هوای سرد بیرون",3,34),P("warm air","Warm air inside","هوای گرم داخل",96,34)])

# ---------- Water cycle
D["water_cycle"] = dict(h=78, en="the water cycle", keywords="water cycle rain evaporation cloud چرخه آب باران ابر تبخیر", shapes=[
    S([[0,60],[34,62],[100,56],[100,78],[0,78]],"blue","blue",True),
    S([[52,58],[70,28],[84,44],[92,36],[100,52],[100,58]],"green","green"),
    E(50,14,9,6,"gray","gray"),E(60,12,10,7,"gray","gray"),E(70,15,9,6,"gray","gray"),
    E(12,12,6,None,"yellow","orange"),
    *[L([[x,24],[x-1,34]],"blue",False,1.5) for x in (54,60,66,72)],
],arrows=[A(20,56,44,20,"red",20,30),A(66,38,76,54,"blue"),A(70,60,40,66,"blue")],
parts=[P("sun","Sun","خورشید",12,12),P("evaporation","Evaporation","تبخیر",24,40),P("condensation","Condensation","میعان",60,12),P("rain","Rain","بارش",63,30),P("runoff","Runoff","روان‌آب",55,63),P("ocean","Ocean","اقیانوس",15,70)])

# ---------- Eye
D["eye"] = dict(h=70, en="the eye", keywords="eye vision retina cornea lens چشم بینایی شبکیه قرنیه عدسی", shapes=[
    E(52,35,32,None,"yellow","orange"),S([[21,20],[12,28],[10,35],[12,42],[21,50]],"blue","blue",True),
    S([[28,22],[28,48],[32,40],[34,35],[32,30]],"purple","purple",True),
    S(C(34,35,4,10,n=20),"blue","blue"),
    S([[80,18],[84,30],[84,42],[78,54],[86,46],[88,35],[86,24]],"red","red",True),
    S([[82,35],[100,30],[100,40]],"yellow","orange"),
],arrows=[A(0,28,78,38,"orange"),A(0,42,78,34,"orange")],
parts=[P("cornea","Cornea","قرنیه",12,35),P("iris","Iris","عنبیه",29,26),P("lens","Lens","عدسی",34,35),P("retina","Retina","شبکیه",85,38),P("optic nerve","Optic nerve","عصب بینایی",95,35),P("vitreous","Vitreous gel","زجاجیه",58,44)])

# ---------- Plant cell
D["plant_cell"] = dict(h=75, en="a plant cell", keywords="plant cell biology chloroplast nucleus vacuole سلول گیاهی کلروپلاست", shapes=[
    R(6,4,88,67,"green","green",3),R(10,8,80,59,"yellow","orange"),
    S([[34,26],[62,20],[76,34],[64,52],[38,56],[26,42]],"blue","blue",True),
    E(22,20,9,None,"purple","purple"),E(22,20,3,None,"red","red"),
    *[S(C(x,y,5,2.6,n=16,rot=r),"green","green") for x,y,r in [(76,16,20),(82,50,-20),(18,58,10)]],
    S(C(50,62,5,2,n=16),"orange","orange"),
],arrows=[],parts=[P("cell wall","Cell wall","دیواره سلولی",50,5),P("membrane","Cell membrane","غشای سلولی",90,30),P("nucleus","Nucleus","هسته",22,20),P("vacuole","Vacuole","واکوئل",50,38),P("chloroplast","Chloroplast","کلروپلاست",76,16),P("mitochondria","Mitochondrion","میتوکندری",50,62)])

# ---------- Bicycle, side view
D["bicycle"] = dict(h=66, en="a bicycle", keywords="bicycle bike cycling chain pedal دوچرخه", shapes=[
    E(20,44,18,None,None,"ink",w=2.5),E(20,44,14.5,None,None,"gray",w=1),E(80,44,18,None,None,"ink",w=2.5),E(80,44,14.5,None,None,"gray",w=1),
    *[L([[20,44],[20+14.5*math.cos(a),44+14.5*math.sin(a)]],"gray",False,0.7) for a in [i*math.pi/6 for i in range(12)]],
    *[L([[80,44],[80+14.5*math.cos(a),44+14.5*math.sin(a)]],"gray",False,0.7) for a in [i*math.pi/6 for i in range(12)]],
    L([[20,44],[46,46],[36,22],[20,44]],"blue",False,3),L([[46,46],[69,20],[36,22]],"blue",False,3),L([[80,44],[67,14]],"blue",False,3),
    L([[36,22],[34,14]],"ink",False,3),S([[26,12],[42,12],[44,15],[28,15]],"gray","ink"),
    L([[67,14],[65,8],[74,6],[78,10]],"ink",True,3),
    E(46,46,5,None,"gray","ink"),L([[46,46],[52,54]],"ink",False,2.5),L([[49,55],[56,55]],"ink",False,3),
    L([[46,41],[20,40.5]],"orange",False,1),L([[46,51],[20,47.5]],"orange",False,1),
],arrows=[],parts=[P("frame","Frame","بدنه",40,34),P("front wheel","Front wheel","چرخ جلو",92,32),P("rear wheel","Rear wheel","چرخ عقب",8,32),P("handlebar","Handlebar","فرمان",72,7),P("saddle","Saddle","زین",34,13),P("pedal","Pedal","پدال",53,55),P("chain","Chain","زنجیر",32,41),P("fork","Fork","دوشاخه",73,28)])

# ---------- Car, side view with engine
D["car"] = dict(h=56, en="a car", keywords="car automobile vehicle engine ماشین خودرو اتومبیل موتور", shapes=[
    S([[3,38],[5,28],[24,24],[36,10],[66,10],[80,24],[95,28],[97,38],[97,42],[3,42]],"red","red",True),
    S([[38,13],[50,13],[50,24],[28,24]],"blue","blue"),S([[53,13],[65,13],[76,24],[53,24]],"blue","blue"),
    R(8,27,18,10,"gray","ink"),*[L([[11+i*3,27],[11+i*3,37]],"ink",False,0.8) for i in range(4)],
    R(84,31,10,6,"yellow","orange"),
    E(24,42,10,None,"ink","ink"),E(24,42,4.5,None,"gray","ink"),E(76,42,10,None,"ink","ink"),E(76,42,4.5,None,"gray","ink"),
    L([[50,24],[50,42]],"ink",False,1),R(40,29,6,1.6,"ink","ink"),
    L([[26,36],[60,40],[84,38]],"gray",False,2),
],arrows=[],parts=[P("engine","Engine","موتور",17,32),P("cabin","Cabin","اتاق",58,18),P("wheel","Wheel","چرخ",76,42),P("exhaust","Exhaust","اگزوز",84,38),P("hood","Hood","کاپوت",14,26),P("door","Door","در",46,34),P("trunk","Trunk","صندوق",90,29)])

# ---------- Tree with roots
D["tree"] = dict(h=100, en="a tree", keywords="tree roots trunk leaves branches درخت ریشه تنه برگ شاخه", shapes=[
    S([[0,72],[100,72],[100,100],[0,100]],"orange","orange"),
    S([[44,72],[46,44],[42,32],[47,36],[50,26],[53,36],[58,32],[54,44],[56,72]],"orange","ink",True),
    L([[47,48],[30,34]],"ink",True,3),L([[53,46],[72,32]],"ink",True,3),L([[49,38],[40,20]],"ink",True,2),L([[52,38],[62,18]],"ink",True,2),
    E(50,20,24,17,"green","green"),E(28,30,16,13,"green","green"),E(72,30,16,13,"green","green"),E(38,14,13,10,"green","green"),E(62,14,13,10,"green","green"),
    L([[46,72],[36,82],[22,88]],"ink",True,2.5),L([[54,72],[64,82],[80,86]],"ink",True,2.5),L([[50,72],[50,84],[46,96]],"ink",True,2.5),L([[36,82],[34,94]],"ink",True,1.5),L([[64,82],[68,95]],"ink",True,1.5),
],arrows=[],parts=[P("leaves","Leaves","برگ‌ها",50,16),P("branch","Branch","شاخه",32,36),P("trunk","Trunk","تنه",50,58),P("roots","Roots","ریشه‌ها",24,88),P("soil","Soil","خاک",90,92)])

# ---------- Flower
D["flower"] = dict(h=100, en="a flower", keywords="flower petal stamen pistil pollination plant گل گلبرگ پرچم مادگی گرده", shapes=[
    S([[49,48],[51,48],[52,98],[48,98]],"green","green"),
    S([[50,74],[66,62],[80,66],[68,78]],"green","green",True),S([[50,84],[34,72],[20,76],[32,88]],"green","green",True),
    *[S(C(50+19*math.cos(a),26+19*math.sin(a),12,8,n=18,rot=math.degrees(a)),"red","red") for a in [i*math.pi/3 for i in range(6)]],
    S(C(50,48,8,4,n=14),"green","green"),
    E(50,26,7,None,"yellow","orange"),
    *[L([[50,26],[50+11*math.cos(a),26+11*math.sin(a)]],"orange",False,1) for a in [i*math.pi/4 for i in range(8)]],
    *[E(50+11*math.cos(a),26+11*math.sin(a),1.2,None,"orange","orange") for a in [i*math.pi/4 for i in range(8)]],
],arrows=[],parts=[P("petal","Petal","گلبرگ",72,18),P("pistil","Pistil","مادگی",50,26),P("stamen","Stamen","پرچم",58,18),P("sepal","Sepal","کاسبرگ",50,48),P("stem","Stem","ساقه",50,92),P("leaf","Leaf","برگ",70,68)])

# ---------- DSLR camera cross-section, light path
D["camera"] = dict(h=70, en="a DSLR camera cross-section", keywords="camera dslr lens sensor mirror shutter photography دوربین عدسی سنسور آینه شاتر عکاسی", shapes=[
    S([[34,18],[42,18],[46,8],[64,8],[68,18],[96,18],[96,66],[34,66]],"gray","ink"),
    S([[2,26],[34,22],[34,62],[2,58]],"gray","ink"),
    S(C(8,42,2.5,15,n=20),"blue","blue"),S(C(20,42,3,18,n=20),"blue","blue"),
    S([[50,10],[60,10],[66,18],[44,18]],"yellow","orange"),
    S([[44,56],[64,28],[66,30],[46,58]],"blue","blue"),
    R(74,26,3,32,"ink","ink"),R(82,26,5,32,"green","green"),
    R(46,18,18,2.5,"purple","purple"),
    R(89,22,5,40,"ink","gray"),
],arrows=[A(0,42,55,42,"orange"),A(55,42,55,22,"orange"),A(55,14,70,6,"orange")],
parts=[P("lens","Lens","عدسی",20,28),P("mirror","Mirror","آینه",55,42),P("pentaprism","Pentaprism","منشور",55,13),P("shutter","Shutter","شاتر",75,42),P("sensor","Sensor","سنسور",84,42),P("focus screen","Focusing screen","صفحه فوکوس",55,19),P("screen","Rear screen","صفحه پشتی",91,42)])

# ---------- Router
D["router"] = dict(h=70, en="a wifi router", keywords="router wifi modem network antenna مودم روتر وای‌فای شبکه آنتن", shapes=[
    S([[8,42],[92,42],[96,58],[4,58]],"gray","ink"),
    L([[20,42],[14,10]],"ink",False,3),L([[80,42],[86,10]],"ink",False,3),
    *[E(30+i*8,50,1.5,None,"green","green") for i in range(4)],
    S([[62,47],[70,47],[70,54],[62,54]],"yellow","orange"),S([[73,47],[80,47],[80,54],[73,54]],"blue","blue"),S([[83,47],[90,47],[90,54],[83,54]],"blue","blue"),
    *[L([[50-r*math.cos(a),30-r*math.sin(a)] for a in [math.pi/4+i*math.pi/16 for i in range(9)]],"blue",True,1.8) for r in (8,15,22)],
    R(14,60,6,3,"ink","ink"),R(80,60,6,3,"ink","ink"),
],arrows=[],parts=[P("antenna","Antenna","آنتن",15,14),P("wifi signal","Wi-Fi signal","سیگنال وای‌فای",50,10),P("status lights","Status lights","چراغ‌ها",38,50),P("wan port","WAN port","پورت WAN",66,50),P("lan ports","LAN ports","پورت‌های LAN",81,50),P("case","Case","بدنه",20,54)])

# ---------- Volcano
D["volcano"] = dict(h=90, en="a volcano", keywords="volcano lava magma eruption آتشفشان گدازه ماگما فوران", shapes=[
    S([[0,90],[0,76],[28,56],[42,26],[58,26],[72,56],[100,76],[100,90]],"gray","ink"),
    S([[47,26],[53,26],[53,62],[60,74],[40,74],[47,62]],"red","red"),
    S(C(50,80,22,7,n=24),"orange","red"),
    S([[42,26],[46,30],[42,44],[37,52],[39,38]],"red","red"),S([[58,26],[54,30],[60,48],[64,50],[61,38]],"red","red"),
    E(42,10,8,6,"gray","gray"),E(54,6,9,6,"gray","gray"),E(62,12,7,5,"gray","gray"),
],arrows=[A(50,70,50,30,"red")],parts=[P("ash cloud","Ash cloud","ابر خاکستر",54,6),P("crater","Crater","دهانه",50,27),P("lava","Lava","گدازه",39,44),P("vent","Main vent","مجرا",50,50),P("magma chamber","Magma chamber","اتاقک ماگما",50,80),P("rock layers","Rock layers","لایه‌های سنگ",88,80)])

# ---------- Battery
D["battery"] = dict(h=70, en="a lithium-ion battery", keywords="battery lithium ion charge anode cathode باتری لیتیوم شارژ آند کاتد", shapes=[
    R(4,18,92,46,"yellow","ink"),
    R(10,22,18,38,"gray","ink"),R(72,22,18,38,"blue","blue"),
    L([[50,20],[50,62]],"gray",False,1.5),
    *[E(x,y,1.8,None,"orange","orange") for x,y in [(36,30),(44,44),(58,32),(64,50),(40,54)]],
    L([[19,18],[19,6],[42,6]],"ink",False,2),L([[81,18],[81,6],[58,6]],"ink",False,2),
    R(42,2,16,8,"green","green"),
],arrows=[A(60,40,34,40,"orange"),A(44,6,56,6,"blue")],
parts=[P("anode","Anode (−)","آند",19,41),P("cathode","Cathode (+)","کاتد",81,41),P("electrolyte","Electrolyte","الکترولیت",36,56),P("separator","Separator","جداکننده",50,26),P("lithium ions","Lithium ions","یون‌های لیتیوم",58,32),P("load","Device","دستگاه",50,6)])

# ---------- Electric motor
D["motor"] = dict(h=80, en="an electric motor", keywords="electric motor dc coil magnet rotor stator موتور الکتریکی سیم‌پیچ آهنربا روتور", shapes=[
    S([[2,18],[26,18],[26,62],[2,62]],"red","red"),S([[74,18],[98,18],[98,62],[74,62]],"blue","blue"),
    S([[32,26],[68,26],[68,54],[32,54]],None,"orange",False,True,3),
    L([[50,6],[50,74]],"gray",False,3),
    S([[44,66],[50,66],[50,72],[44,72]],"orange","orange"),S([[50,66],[56,66],[56,72],[50,72]],"yellow","orange"),
    L([[32,54],[44,66]],"orange",False,2),L([[68,54],[56,66]],"orange",False,2),
    L([[38,78],[46,72]],"ink",False,2),L([[62,78],[54,72]],"ink",False,2),
],arrows=[A(28,34,72,34,"purple"),A(28,46,72,46,"purple"),A(40,30,40,14,"green"),A(60,50,60,66,"green")],
parts=[P("north magnet","North magnet","قطب شمال",14,40),P("south magnet","South magnet","قطب جنوب",86,40),P("coil","Coil","سیم‌پیچ",32,40),P("shaft","Shaft","محور",50,10),P("commutator","Commutator","کموتاتور",50,69),P("brushes","Brushes","جاروبک‌ها",40,76),P("force","Force","نیرو",40,18)])

# ---------- Brain
D["brain"] = dict(h=78, en="the human brain", keywords="brain cerebrum cerebellum lobes frontal neuroscience مغز مخ مخچه لوب", shapes=[
    S([[10,34],[16,16],[34,6],[56,4],[76,10],[90,26],[92,44],[80,52],[62,52],[44,56],[24,52],[12,46]],"red","red",True),
    S([[10,34],[16,16],[34,6],[42,6],[44,30],[38,52],[24,52],[12,46]],"yellow","orange",True),
    S([[42,6],[56,4],[72,8],[66,26],[44,30]],"blue","blue",True),
    S([[66,26],[72,8],[76,10],[90,26],[92,44],[80,52],[70,48]],"purple","purple",True),
    S([[24,52],[38,52],[44,30],[66,26],[70,48],[52,54]],"green","green",True),
    S([[66,54],[82,52],[92,58],[86,68],[72,70],[62,62]],"orange","orange",True),
    S([[50,54],[60,56],[60,68],[56,78],[50,78],[50,66]],"gray","ink",True),
    *[L([[x,y],[x+6,y+6],[x+2,y+12]],"ink",True,0.7) for x,y in [(22,20),(32,26),(52,12),(58,34),(78,24),(30,40),(46,40)]],
    *[L([[66+i*4,58],[64+i*4,68]],"ink",False,0.6) for i in range(5)],
],arrows=[],parts=[P("frontal lobe","Frontal lobe","لوب پیشانی",24,28),P("parietal lobe","Parietal lobe","لوب آهیانه",58,16),P("occipital lobe","Occipital lobe","لوب پس‌سری",80,34),P("temporal lobe","Temporal lobe","لوب گیجگاهی",50,44),P("cerebellum","Cerebellum","مخچه",76,62),P("brain stem","Brain stem","ساقه مغز",55,68)])

# ---------- Tooth
D["tooth"] = dict(h=100, en="a tooth", keywords="tooth enamel dentin pulp root دندان مینا عاج پالپ ریشه", shapes=[
    S([[6,48],[28,46],[50,54],[72,46],[94,48],[94,100],[6,100]],"gray","gray",True),
    S([[20,6],[34,2],[50,8],[66,2],[80,6],[84,26],[76,46],[72,70],[64,96],[58,70],[50,54],[42,70],[36,96],[28,70],[24,46],[16,26]],"blue","blue",True),
    S([[27,12],[36,8],[50,14],[64,8],[73,12],[75,28],[68,46],[65,66],[62,84],[56,62],[50,48],[44,62],[38,84],[35,66],[32,46],[25,28]],"yellow","orange",True),
    S([[38,22],[50,26],[62,22],[62,36],[56,46],[53,60],[52,48],[50,44],[48,48],[47,60],[44,46],[38,36]],"red","red",True),
],arrows=[],parts=[P("enamel","Enamel","مینا",22,16),P("dentin","Dentin","عاج",30,30),P("pulp","Pulp","پالپ",50,32),P("gum","Gum and bone","لثه و استخوان",82,78),P("root","Root","ریشه",36,78)])

# ---------- Digestive system
D["digestive"] = dict(h=100, en="the digestive system", keywords="digestive system stomach intestine liver food گوارش معده روده کبد غذا", shapes=[
    L([[50,2],[50,28],[54,34]],"orange",True,4),
    S([[50,30],[66,28],[76,38],[72,50],[58,54],[50,46]],"orange","orange",True),
    S([[18,32],[48,28],[50,40],[40,50],[24,48]],"red","red",True),
    S([[30,58],[70,58],[78,64],[78,90],[70,92],[30,92],[22,90],[22,64]],None,"purple",True,True,5),
    L([[36,66],[62,66],[64,72],[36,74],[36,80],[62,80],[62,86],[42,86]],"yellow",True,4),
    L([[60,54],[66,60],[62,66]],"yellow",True,4),L([[42,86],[30,92]],"yellow",True,3),
    L([[50,92],[50,99]],"purple",False,5),
],arrows=[A(58,4,58,24,"ink")],parts=[P("esophagus","Esophagus","مری",50,14),P("liver","Liver","کبد",32,40),P("stomach","Stomach","معده",64,40),P("small intestine","Small intestine","روده باریک",50,73),P("large intestine","Large intestine","روده بزرگ",75,75),P("rectum","Rectum","راست‌روده",50,97)])

# ---------- Wind turbine
D["wind_turbine"] = dict(h=100, en="a wind turbine", keywords="wind turbine blades generator renewable energy توربین بادی پره ژنراتور انرژی", shapes=[
    S([[48,34],[52,34],[55,96],[45,96]],"gray","ink"),
    S([[42,26],[66,26],[68,34],[42,34]],"blue","ink"),
    R(50,28,10,4,"yellow","orange"),
    S([[42,30],[39,4],[43,4],[45,28]],"gray","ink",True),S([[42,30],[20,44],[18,41],[39,27]],"gray","ink",True),S([[42,30],[64,44],[62,47],[40,33]],"gray","ink",True),
    E(42,30,3.5,None,"ink","ink"),
    S([[30,96],[70,96],[70,100],[30,100]],"gray","ink"),
],arrows=[A(4,14,24,14,"blue"),A(4,22,16,22,"blue")],parts=[P("blades","Blades","پره‌ها",41,12),P("rotor hub","Rotor hub","توپی",42,30),P("nacelle","Nacelle","ناسل",62,30),P("generator","Generator","ژنراتور",55,30),P("tower","Tower","برج",50,70),P("wind","Wind","باد",14,18)])

# ---------- Solar panel
D["solar_panel"] = dict(h=72, en="a solar panel", keywords="solar panel photovoltaic sun electricity پنل خورشیدی سلول برق", shapes=[
    E(12,12,8,None,"yellow","orange"),
    S([[22,50],[42,20],[96,20],[80,50]],"blue","ink"),
    *[L([[22+i*11.6,50],[42+i*10.8,20]],"ink",False,0.8) for i in range(1,5)],
    L([[32,35],[88,35]],"ink",False,0.8),
    S([[22,50],[80,50],[80,54],[22,54]],"gray","ink"),
    L([[50,54],[50,66]],"ink",False,2.5),R(36,66,28,4,"gray","ink"),
    L([[70,54],[86,66]],"red",True,1.5),R(86,62,12,8,"green","green"),
],arrows=[A(19,18,46,30,"orange"),A(16,22,34,40,"orange")],parts=[P("sunlight","Sunlight","نور خورشید",30,24),P("cells","Solar cells","سلول‌ها",60,28),P("frame","Frame","قاب",50,52),P("stand","Stand","پایه",50,60),P("inverter","Inverter","اینورتر",92,66)])

# ---------- Helicopter
D["helicopter"] = dict(h=60, en="a helicopter", keywords="helicopter rotor tail hover چرخبال هلیکوپتر ملخ", shapes=[
    S([[10,34],[18,20],[42,16],[54,20],[58,28],[92,24],[94,28],[58,38],[44,44],[22,44]],"green","ink",True),
    S([[12,32],[20,22],[32,20],[32,34]],"blue","blue",True),
    L([[8,8],[80,8]],"ink",False,3),R(40,8,4,8,"ink","ink"),E(42,8,2.5,None,"ink","ink"),
    L([[92,16],[92,36]],"ink",False,2),E(92,26,2,None,"ink","ink"),
    L([[24,44],[22,52]],"ink",False,2),L([[42,44],[44,52]],"ink",False,2),L([[12,52],[52,52]],"ink",False,3),
],arrows=[A(30,4,30,0,"blue")],parts=[P("main rotor","Main rotor","ملخ اصلی",66,8),P("cockpit","Cockpit","کابین",22,28),P("tail boom","Tail boom","دم",72,29),P("tail rotor","Tail rotor","ملخ دم",92,26),P("skids","Skids","اسکی فرود",30,52),P("engine","Engine","موتور",48,24)])

# ---------- Submarine
D["submarine"] = dict(h=50, en="a submarine", keywords="submarine ballast periscope ocean زیردریایی پریسکوپ بالاست", shapes=[
    S([[4,32],[16,20],[80,20],[94,30],[80,44],[16,44]],"gray","ink",True),
    S([[38,20],[42,10],[60,10],[62,20]],"gray","ink"),
    L([[50,10],[50,2],[56,2]],"ink",False,2),
    R(16,34,24,8,"blue","blue"),R(58,34,20,8,"blue","blue"),
    *[E(x,28,2.2,None,"yellow","orange") for x in (24,34,44,54,64)],
    S([[94,30],[99,22],[99,38]],"gray","ink"),
],arrows=[],parts=[P("periscope","Periscope","پریسکوپ",53,2),P("conning tower","Conning tower","برج فرماندهی",50,14),P("ballast tanks","Ballast tanks","مخازن بالاست",28,38),P("hull","Pressure hull","بدنه فشار",70,26),P("propeller","Propeller","پروانه",97,30),P("sonar","Sonar","سونار",6,31)])

# ---------- Suspension bridge
D["bridge"] = dict(h=60, en="a suspension bridge", keywords="bridge suspension cable tower deck پل معلق کابل برج عرشه", shapes=[
    S([[0,48],[100,48],[100,60],[0,60]],"blue","blue"),
    R(24,6,5,48,"gray","ink"),R(71,6,5,48,"gray","ink"),
    L([[0,30],[26,6],[50,26],[74,6],[100,30]],"orange",True,2.5),
    *[L([[x,y],[x,38]],"gray",False,0.8) for x,y in [(8,23),(16,15),(34,12),(42,20),(50,26),(58,20),(66,12),(84,15),(92,23)]],
    S([[0,38],[100,38],[100,41],[0,41]],"ink","ink"),
],arrows=[A(50,30,50,37,"red")],parts=[P("tower","Tower","برج",26,20),P("main cable","Main cable","کابل اصلی",58,20),P("hangers","Hangers","آویزها",42,30),P("deck","Deck","عرشه",12,39),P("water","Water","آب",50,55)])

# ---------- Light bulb
D["light_bulb"] = dict(h=100, en="a light bulb", keywords="light bulb filament lamp edison لامپ رشته روشنایی", shapes=[
    S([[34,62],[22,44],[22,26],[34,8],[50,4],[66,8],[78,26],[78,44],[66,62]],"yellow","orange",True),
    R(36,62,28,6,"gray","ink"),*[R(36,68+i*6,28,4,"gray","ink") for i in range(3)],S([[42,86],[58,86],[52,94],[48,94]],"ink","ink"),
    L([[42,62],[38,36]],"ink",False,1.2),L([[58,62],[62,36]],"ink",False,1.2),
    L([[38,36],[42,30],[46,36],[50,30],[54,36],[58,30],[62,36]],"red",True,2),
    L([[50,62],[50,48]],"gray",False,1.5),
],arrows=[],parts=[P("glass","Glass bulb","حباب شیشه‌ای",70,20),P("filament","Filament","رشته",50,32),P("support wires","Support wires","سیم‌های نگهدارنده",40,48),P("inert gas","Inert gas","گاز بی‌اثر",28,32),P("base","Screw base","پایه رزوه‌ای",50,74),P("contact","Contact","کنتاکت",50,91)])

# ---------- Nuclear reactor
D["reactor"] = dict(h=80, en="a nuclear power plant", keywords="nuclear reactor power plant fission uranium راکتور هسته‌ای نیروگاه شکافت اورانیوم", shapes=[
    S([[4,76],[4,30],[12,12],[26,6],[40,12],[46,30],[46,76]],"gray","ink",True),
    R(14,42,22,28,"red","red"),*[R(18+i*5,36,2.5,28,"ink","ink") for i in range(3)],
    R(54,28,12,44,"blue","ink"),
    R(70,20,14,14,"green","green"),R(86,22,12,10,"yellow","orange"),
    L([[36,48],[54,36]],"red",False,2.5),L([[54,62],[36,64]],"blue",False,2.5),L([[66,34],[72,27]],"orange",False,2.5),L([[77,34],[77,70],[66,66]],"blue",True,2),
],arrows=[A(40,47,50,40,"red"),A(50,62,40,63,"blue"),A(74,27,84,27,"orange")],
parts=[P("containment","Containment","پوسته ایمنی",25,12),P("reactor core","Reactor core","قلب راکتور",25,60),P("control rods","Control rods","میله‌های کنترل",23,40),P("steam generator","Steam generator","مولد بخار",60,50),P("turbine","Turbine","توربین",77,27),P("generator","Generator","ژنراتور",92,27),P("cooling","Cooling water","آب خنک‌کننده",77,55)])

# ---------- Animal cell
D["animal_cell"] = dict(h=80, en="an animal cell", keywords="animal cell biology nucleus mitochondria سلول جانوری هسته میتوکندری", shapes=[
    S([[10,40],[16,16],[40,4],[68,6],[90,22],[94,48],[80,70],[50,78],[22,68]],"yellow","orange",True),
    E(46,38,16,14,"purple","purple"),E(46,38,5,None,"red","red"),
    *[S(C(x,y,7,3.2,n=16,rot=r),"orange","red") for x,y,r in [(76,26,30),(26,58,-20),(70,60,10)]],
    L([[20,30],[28,26],[22,34],[30,34],[24,40]],"blue",True,1.6),
    L([[58,14],[70,12],[60,18],[72,18]],"green",True,1.6),
    *[E(x,y,1.2,None,"ink","ink") for x,y in [(50,66),(56,70),(44,62),(36,18),(80,44),(16,48)]],
],arrows=[],parts=[P("nucleus","Nucleus","هسته",46,38),P("membrane","Cell membrane","غشا",90,22),P("mitochondria","Mitochondrion","میتوکندری",76,26),P("er","Endoplasmic reticulum","شبکه آندوپلاسمی",24,34),P("golgi","Golgi body","گلژی",64,15),P("ribosomes","Ribosomes","ریبوزوم‌ها",50,66),P("cytoplasm","Cytoplasm","سیتوپلاسم",60,50)])

# ---------- Virus
D["virus"] = dict(h=90, en="a virus", keywords="virus coronavirus spike rna infection ویروس کرونا اسپایک", shapes=[
    *[L([[50+27*math.cos(a),45+27*math.sin(a)],[50+38*math.cos(a),45+38*math.sin(a)]],"red",False,2.2) for a in [i*math.pi/6 for i in range(12)]],
    *[E(50+39*math.cos(a),45+39*math.sin(a),3,None,"red","red") for a in [i*math.pi/6 for i in range(12)]],
    E(50,45,28,None,"blue","blue"),E(50,45,22,None,"gray","gray"),
    L([[36,42],[42,34],[48,44],[54,34],[60,46],[64,40],[58,56],[48,50],[40,58]],"purple",True,2),
],arrows=[],parts=[P("spike protein","Spike protein","پروتئین اسپایک",85,45),P("envelope","Envelope","پوشش",50,20),P("capsid","Capsid","کپسید",32,58),P("rna","RNA genome","ژنوم RNA",48,44)])

# ---------- Telescope
D["telescope"] = dict(h=80, en="a reflecting telescope", keywords="telescope mirror astronomy reflector تلسکوپ آینه نجوم", shapes=[
    S([[10,20],[80,4],[90,34],[20,50]],"gray","ink"),
    L([[80,4],[90,34]],"blue",True,4),
    L([[32,18],[34,26]],"blue",False,3),
    R(26,6,8,12,"yellow","orange"),
    L([[50,27],[52,76]],"ink",False,2.5),L([[52,76],[36,80]],"ink",False,2.5),L([[52,76],[68,80]],"ink",False,2.5),
],arrows=[A(0,24,84,12,"orange"),A(84,20,36,24,"orange"),A(32,22,30,12,"orange")],
parts=[P("primary mirror","Primary mirror","آینه اصلی",85,19),P("secondary mirror","Secondary mirror","آینه ثانویه",33,22),P("eyepiece","Eyepiece","چشمی",30,9),P("tube","Tube","لوله",58,28),P("mount","Mount","پایه",52,60),P("incoming light","Incoming light","نور ورودی",10,23)])

# ---------- Lever / pulley / gears
D["gears"] = dict(h=70, en="gears", keywords="gears gear ratio torque cog machine چرخ‌دنده گشتاور نسبت دنده", shapes=[
    S(gear(32,36,24,29,14),"blue","ink"),
    E(32,36,5,None,"gray","ink"),
    S(gear(71.5,36,10.5,15.5,8,0.39),"orange","ink"),
    E(71,36,3.5,None,"gray","ink"),
],arrows=[A(14,16,44,8,"blue",26,4),A(84,50,62,52,"orange",76,58)],parts=[P("driver gear","Driver gear","چرخ‌دنده محرک",20,48),P("driven gear","Driven gear","چرخ‌دنده متحرک",76,28),P("teeth","Teeth","دندانه‌ها",56,36),P("shaft","Shaft","محور",32,36)])

D["pulley"] = dict(h=80, en="a pulley system", keywords="pulley rope lift force mechanical advantage قرقره طناب نیرو مزیت مکانیکی", shapes=[
    R(10,0,70,5,"gray","ink"),L([[51,5],[51,14]],"ink",False,2),E(51,14,8,None,"blue","ink"),
    L([[27,5],[27,50]],"orange",False,1.5),L([[43,50],[43,14]],"orange",False,1.5),L([[59,14],[59,62]],"orange",False,1.5),
    E(35,50,8,None,"orange","ink"),L([[35,50],[35,62]],"ink",False,2),R(24,62,22,14,"gray","ink"),
],arrows=[A(66,34,66,62,"red"),A(16,62,16,42,"green")],parts=[P("fixed pulley","Fixed pulley","قرقره ثابت",51,14),P("moving pulley","Moving pulley","قرقره متحرک",35,50),P("rope","Rope","طناب",43,32),P("load","Load","بار",35,70),P("pull","Your pull","نیروی شما",59,48)])

# ---------- Simple circuit
D["circuit"] = dict(h=66, en="a simple electric circuit", keywords="circuit electricity current voltage battery resistor switch مدار برق جریان ولتاژ باتری مقاومت کلید", shapes=[
    L([[10,14],[42,14]],"ink",False,2),L([[60,14],[90,14],[90,52],[66,52]],"ink",False,2),L([[34,52],[10,52],[10,14]],"ink",False,2),
    L([[42,14],[58,6]],"ink",False,2),E(42,14,1.5,None,"ink","ink"),E(60,14,1.5,None,"ink","ink"),
    L([[34,44],[34,60]],"ink",False,2.5),L([[40,47],[40,57]],"ink",False,2.5),    E(10,33,7,None,"yellow","orange"),L([[6,29],[14,37]],"orange",False,1.4),L([[14,29],[6,37]],"orange",False,1.4),
    S([[90,22],[86,25],[94,29],[86,33],[94,37],[86,41],[90,44]],None,"red",False,False,2),
    L([[40,52],[66,52]],"ink",False,2),
],arrows=[A(66,18,84,18,"blue"),A(18,48,30,48,"blue")],parts=[P("battery","Battery","باتری",37,52),P("switch","Switch","کلید",50,10),P("bulb","Bulb","لامپ",10,33),P("resistor","Resistor","مقاومت",90,33),P("current","Current","جریان",75,18)])

# ---------- Hydro dam
D["dam"] = dict(h=70, en="a hydroelectric dam", keywords="dam hydroelectric water turbine reservoir سد برق‌آبی توربین مخزن", shapes=[
    S([[0,14],[46,14],[46,66],[0,66]],"blue","blue"),
    S([[46,8],[54,8],[70,66],[46,66]],"gray","ink"),
    S([[70,56],[100,56],[100,66],[70,66]],"blue","blue"),
    L([[30,40],[50,52],[60,60]],"ink",True,3.5),
    E(60,60,4,None,"orange","ink"),R(58,44,8,8,"green","green"),L([[60,56],[62,52]],"ink",False,2),
    L([[62,44],[66,30],[80,20]],"ink",True,1.2),R(78,14,6,10,"yellow","orange"),
],arrows=[A(32,42,48,52,"blue"),A(66,62,90,62,"blue")],parts=[P("reservoir","Reservoir","مخزن",20,30),P("dam wall","Dam wall","دیواره سد",50,20),P("penstock","Penstock","لوله آب‌بر",42,46),P("turbine","Turbine","توربین",60,60),P("generator","Generator","ژنراتور",62,48),P("power lines","Power lines","خطوط برق",81,18),P("river","River","رودخانه",88,62)])

out = os.path.join(os.path.dirname(__file__), "..", "diagrams.json")
json.dump(D, open(out, "w"), ensure_ascii=False, separators=(",", ":"))
print(len(D), "diagrams", os.path.getsize(out) // 1024, "KB")
