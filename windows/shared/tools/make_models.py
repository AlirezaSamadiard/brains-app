#!/usr/bin/env python3
"""Hand-built rotatable 3D teaching models for Brains' whiteboard card. Writes shared/models.json.
Y is up, +Z faces the viewer. Each part is one colored piece with a label anchor, so labels always
point at the right thing. Both apps turn these simple shapes into meshes at draw time."""
import json, math, os

def _base(d, p, rot, s=None):
    if p: d["p"] = list(p)
    if rot: d["rot"] = list(rot)
    if s: d["scale"] = list(s)
    return d
def sph(r, p=None, s=None, rot=None): return _base({"s":"sphere","r":r}, p, rot, s)
def box(w, h, d, p=None, rot=None, round=0): 
    o = _base({"s":"box","size":[w,h,d]}, p, rot)
    if round: o["round"] = round
    return o
def cyl(r, h, p=None, rot=None, r2=None):
    o = _base({"s":"cylinder","r":r,"h":h}, p, rot)
    if r2 is not None: o["r2"] = r2
    return o
def tor(R, t, p=None, rot=None): return _base({"s":"torus","r":R,"tube":t}, p, rot)
def tube(pts, r): return {"s":"tube","points":[list(x) for x in pts],"r":r}
def lathe(profile, p=None, rot=None, sweep=360):
    o = _base({"s":"lathe","profile":[list(x) for x in profile]}, p, rot)
    if sweep != 360: o["sweep"] = sweep
    return o
def ext(outline, depth, p=None, rot=None): return _base({"s":"extrude","outline":[list(x) for x in outline],"depth":depth}, p, rot)
def part(id_, en, fa, color, shapes, at=None, shell=False):
    d = {"id":id_,"en":en,"fa":fa,"color":color,"shapes":shapes}
    if at: d["at"] = list(at)
    if shell: d["shell"] = True
    return d
def model(en, keywords, parts, yaw=-25, pitch=18): return {"en":en,"keywords":keywords,"yaw":yaw,"pitch":pitch,"parts":parts}
H = (0,0,90)   # lay a Y-axis shape along X

M = {}

M["raspberry_pi"] = model("a Raspberry Pi", "raspberry pi rpi single board computer sbc رزبری پای", [
    part("board","Circuit board","برد مدار","pcb",[box(8.5,0.16,5.6,round=0.03)],at=(-1.5,0.1,1.2)),
    part("gpio","GPIO pins","پین‌های GPIO","gold",[box(5.1,0.25,0.5,(-0.5,0.2,-2.45),round=0.02)]+[cyl(0.035,0.5,(-2.9+i*0.26,0.55,-2.45+j*0.24-0.12)) for i in range(20) for j in range(2)],at=(-0.5,0.7,-2.45)),
    part("processor","Processor","پردازنده","dark",[box(1.5,0.18,1.5,(-1.2,0.17,-0.1),round=0.03)],at=(-1.2,0.27,-0.1)),
    part("ram","RAM","رم","graphite",[box(1.5,0.14,1.0,(0.75,0.15,-0.2),round=0.03)],at=(0.75,0.22,-0.2)),
    part("usb","USB ports","پورت‌های USB","metal",[box(1.75,1.5,1.3,(3.55,0.82,0.7)),box(1.75,1.5,1.3,(3.55,0.82,-1.1))],at=(4.2,1.3,0.7)),
    part("ethernet","Ethernet port","پورت اترنت","metal",[box(1.8,1.3,1.6,(3.5,0.72,2.3-0.2))],at=(4.2,1.2,2.1)),
    part("power","Power port","پورت برق","silver",[box(0.9,0.35,0.75,(-3.2,0.25,2.55),round=0.08)],at=(-3.2,0.35,2.8)),
    part("hdmi","HDMI ports","پورت‌های HDMI","silver",[box(0.65,0.3,0.75,(-1.9,0.23,2.55),round=0.05),box(0.65,0.3,0.75,(-0.65,0.23,2.55),round=0.05)],at=(-1.3,0.35,2.8)),
    part("camera","Camera connector","کانکتور دوربین","cream",[box(0.3,0.5,2.2,(0.4,0.33,1.35))],at=(0.4,0.6,1.35)),
    part("display","Display connector","کانکتور نمایشگر","cream",[box(0.3,0.5,2.2,(-3.8,0.33,0.0))],at=(-3.8,0.6,0)),
    part("audio","Audio jack","جک صدا","dark",[box(0.7,0.55,0.7,(1.0,0.36,2.45)),cyl(0.18,0.25,(1.0,0.36,2.85),(90,0,0))],at=(1.0,0.5,2.9)),
], yaw=-28, pitch=38)

M["heart"] = model("the human heart", "heart cardiac قلب", [
    part("left ventricle","Left ventricle","بطن چپ","red",[sph(1.55,(0.55,-0.75,0),(1,1.45,1),(0,0,-16))],at=(1.15,-1.1,1.1)),
    part("right ventricle","Right ventricle","بطن راست","rose",[sph(1.4,(-0.75,-0.45,0.25),(1,1.25,0.95),(0,0,22))],at=(-1.1,-0.7,1.3)),
    part("apex","Apex","نوک قلب","red",[sph(0.7,(0.45,-2.65,0.05),(0.9,1.1,0.9))],at=(0.45,-3.2,0.1)),
    part("left atrium","Left atrium","دهلیز چپ","rose",[sph(0.95,(1.0,1.0,-0.45),(1.05,0.85,0.9))],at=(1.75,1.15,-0.2)),
    part("right atrium","Right atrium","دهلیز راست","blue",[sph(1.05,(-1.2,1.05,-0.05),(0.95,1,0.95))],at=(-1.95,1.0,0.3)),
    part("aorta","Aorta","آئورت","red",[tube([(0.25,0.9,0),(0.25,2.2,0.05),(0.2,3.05,-0.1),(-0.2,3.45,-0.45),(-0.05,3.5,-1.0),(0.75,3.1,-1.4),(1.05,2.0,-1.55),(1.1,0.2,-1.65)],0.46),tube([(0.05,3.45,-0.55),(-0.15,4.4,-0.6)],0.15),tube([(0.3,3.5,-0.85),(0.3,4.4,-0.95)],0.15),tube([(0.6,3.3,-1.15),(0.8,4.3,-1.3)],0.15)],at=(0.2,3.4,-0.1)),
    part("pulmonary artery","Pulmonary artery","سرخرگ ریوی","blue",[tube([(-0.55,0.75,0.75),(-0.3,1.8,0.6),(0.1,2.3,0.25),(1.0,2.4,-0.25),(2.4,2.6,-0.5)],0.38),tube([(0.1,2.3,0.25),(-1.0,2.65,-0.4),(-2.3,2.8,-0.7)],0.28)],at=(2.4,2.6,-0.5)),
    part("vena cava","Superior vena cava","بزرگ‌سیاهرگ زبرین","blue",[tube([(-1.3,1.5,-0.25),(-1.3,3.5,-0.3),(-1.25,4.3,-0.3)],0.36),tube([(-1.3,0.3,-0.45),(-1.25,-1.3,-0.8)],0.34)],at=(-1.25,4.2,-0.3)),
    part("pulmonary veins","Pulmonary veins","سیاهرگ‌های ریوی","rose",[tube([(1.3,1.25,-0.75),(2.6,1.55,-0.9)],0.17),tube([(1.3,0.85,-0.85),(2.6,0.75,-1.05)],0.17)],at=(2.6,1.0,-1.0)),
    part("coronary arteries","Coronary arteries","سرخرگ‌های کرونری","gold",[tube([(0.2,0.6,1.05),(0.5,-0.2,1.45),(0.55,-1.2,1.35),(0.45,-2.3,0.75)],0.055),tube([(0.5,-0.2,1.45),(1.25,-0.6,1.25),(1.75,-1.5,0.55)],0.045)],at=(0.55,-1.2,1.4)),
], yaw=-8, pitch=6)

def _fuselage(): return lathe([(0,-6.2),(0.16,-5.6),(0.4,-4.6),(0.68,-3.4),(0.86,-2),(0.95,0),(0.98,2),(0.82,3.6),(0.62,4.5),(0.52,4.9)],None,(0,0,-90))
M["jet"] = model("an F-35 jet", "f-35 f35 f35b jet fighter plane airplane aircraft هواپیما جت جنگنده اف۳۵", [
    part("fuselage","Fuselage","بدنه","steel",[_fuselage(),box(3.6,0.5,2.1,(1.0,-0.15,0),round=0.18)],at=(1.4,0.55,0.9)),
    part("canopy","Canopy","کابین خلبان","glass",[sph(0.56,(-3.0,0.68,0),(2.2,0.9,0.88))],at=(-3.0,1.15,0)),
    part("wings","Wings","بال‌ها","graphite",[ext([(0,0),(1.4,0),(2.8,-3.6),(2.2,-3.9),(0.6,-3.9)],0.1,(-0.6,-0.05,-0.75),(90,0,0)),ext([(0,0),(1.4,0),(2.8,3.6),(2.2,3.9),(0.6,3.9)],0.1,(-0.6,-0.05,0.75),(90,0,0))],at=(1.2,0,3.2)),
    part("tail fins","Tail fins","سکان‌ها","graphite",[ext([(0,0),(1.2,0),(1.75,1.5),(1.05,1.5)],0.08,(3.0,0.35,0.55),(20,0,0)),ext([(0,0),(1.2,0),(1.75,1.5),(1.05,1.5)],0.08,(3.0,0.35,-0.55),(-20,0,0))],at=(4.3,1.8,-1.1)),
    part("stabilizers","Stabilizers","سکان افقی","graphite",[ext([(0,0),(1.3,0),(1.9,-1.7),(1.1,-1.8)],0.07,(3.3,-0.1,-0.75),(90,0,0)),ext([(0,0),(1.3,0),(1.9,1.7),(1.1,1.8)],0.07,(3.3,-0.1,0.75),(90,0,0))],at=(4.6,-0.1,2.3)),
    part("lift fan","Lift fan","فن بالابر","blue",[cyl(0.62,0.5,(-1.5,0.74,0))],at=(-1.5,1.1,0)),
    part("engine nozzle","Engine nozzle","نازل موتور","metal",[lathe([(0.52,0),(0.5,0.45),(0.42,0.95)],(4.85,0,0),(0,0,-90)),cyl(0.32,0.05,(5.3,0,0),H)],at=(5.75,0,0)),
    part("air intake","Air intake","ورودی هوا","dark",[box(1.0,0.5,0.32,(-1.6,0.02,0.95),(0,-10,0),round=0.04),box(1.0,0.5,0.32,(-1.6,0.02,-0.95),(0,10,0),round=0.04)],at=(-2.05,0,1.15)),
    part("roll nozzles","Roll nozzles","نازل‌های کنترل","metal",[cyl(0.13,0.3,(0.1,-0.28,2.0)),cyl(0.13,0.3,(0.1,-0.28,-2.0))],at=(0.1,-0.45,2.0)),
], yaw=-32, pitch=24)

M["turbofan"] = model("a turbofan jet engine", "turbofan jet engine turbine fan compressor موتور جت توربوفن کمپرسور توربین", [
    part("nacelle","Nacelle","پوسته موتور","silver",[lathe([(1.75,-3.8),(2.0,-3.2),(2.05,-1.6),(1.9,0.4),(1.45,2),(1.1,3.2)],None,(0,0,-90))],at=(-1.5,2.15,0),shell=True),
    part("fan","Fan blades","پره‌های فن","blue",[sph(0.5,(-3.1,0,0),(1.3,1,1))]+[box(0.09,1.55,0.42,(-2.95,1.05*math.cos(i*math.pi/9),1.05*math.sin(i*math.pi/9)),(i*20,0,0)) for i in range(18)],at=(-3.0,1.2,0.9)),
    part("compressor","Compressor","کمپرسور","green",[cyl(1.15-i*0.09,0.1,(-1.9+i*0.34,0,0),H) for i in range(8)]+[lathe([(0.55,-2.1),(0.5,0.65)],None,(0,0,-90))],at=(-0.8,0.9,0.5)),
    part("combustor","Combustion chamber","اتاق احتراق","orange",[lathe([(0.8,0.75),(0.95,1.0),(0.95,1.5),(0.72,1.8)],None,(0,0,-90))],at=(1.25,0.95,0)),
    part("turbine","Turbine","توربین","red",[cyl(0.72+i*0.09,0.11,(1.95+i*0.33,0,0),H) for i in range(4)],at=(2.45,0.95,0)),
    part("shaft","Main shaft","محور اصلی","metal",[cyl(0.18,5.8,(-0.3,0,0),H)],at=(0.35,0.18,0.2)),
    part("exhaust","Exhaust cone","مخروط اگزوز","graphite",[lathe([(0.5,3.2),(0.34,3.95),(0.02,4.55)],None,(0,0,-90))],at=(3.95,0.35,0)),
], yaw=-30, pitch=16)

M["atom"] = model("an atom", "atom nucleus electron proton neutron اتم هسته الکترون پروتون نوترون", [
    part("protons","Protons","پروتون‌ها","red",[sph(0.4,p) for p in [(0.28,0.2,0.14),(-0.35,0.07,0.28),(0.07,-0.42,-0.14),(-0.07,0.4,-0.3)]],at=(0.2,0.2,0.3)),
    part("neutrons","Neutrons","نوترون‌ها","silver",[sph(0.4,p) for p in [(-0.28,-0.28,-0.2),(0.42,-0.17,-0.3),(0.0,0.0,0.48),(-0.42,0.36,-0.03)]],at=(-0.35,-0.25,-0.1)),
    part("orbits","Electron orbits","مدار الکترون‌ها","gray",[tor(2.6,0.028,None,(90,0,0)),tor(2.6,0.028,None,(90,60,0)),tor(2.6,0.028,None,(90,-60,0))],at=(0,2.6,0.05)),
    part("electrons","Electrons","الکترون‌ها","blue",[sph(0.2,(2.6,0,0)),sph(0.2,(-1.3,1.3*math.sqrt(3)*0+0,2.25)),sph(0.2,(-1.3,0,-2.25))],at=(2.6,0,0)),
], yaw=-18, pitch=26)
# electrons sit on the tilted rings
M["atom"]["parts"][3]["shapes"] = [sph(0.2,(2.6,0,0)),sph(0.2,(1.3,0,-2.25)),sph(0.2,(-1.3,0,-2.25)),sph(0.2,(-2.6,0,0)),sph(0.2,(-1.3,0,2.25)),sph(0.2,(1.3,0,2.25))]
M["atom"]["parts"][2]["shapes"] = [tor(2.6,0.028),tor(2.6,0.028,None,(60,0,0)),tor(2.6,0.028,None,(-60,0,0))]
M["atom"]["parts"][3]["shapes"] = [sph(0.2,(2.6,0,0)),sph(0.2,(-2.6,0,0)),sph(0.2,(0,2.25,1.3)),sph(0.2,(0,-2.25,-1.3)),sph(0.2,(0,2.25,-1.3)),sph(0.2,(0,-2.25,1.3))]

def _helix(phase, n=44, turns=2, R=1.15, height=7):
    return [(R*math.cos(phase+2*math.pi*turns*i/n), -height/2+height*i/n, R*math.sin(phase+2*math.pi*turns*i/n)) for i in range(n+1)]
_rungs = [cyl(0.07,2*1.15,(0,-3.5+7*i/20+0.17,0),(0,-math.degrees(2*math.pi*2*(i+0.5)/20),90)) for i in range(20)]
M["dna"] = model("a DNA double helix", "dna gene genetics helix دی‌ان‌ای ژن مارپیچ", [
    part("backbone a","Sugar-phosphate backbone","اسکلت قند-فسفات","blue",[tube(_helix(0),0.14)],at=(1.15,-3.5,0)),
    part("backbone b","Second strand","رشته دوم","purple",[tube(_helix(math.pi),0.14)],at=(-1.15,-3.5,0)),
    part("base pairs ac","Base pairs A–T","جفت‌باز A–T","orange",_rungs[0::2],at=_helix(0,20)[1][:1]+(-3.0,)+(0.3,)),
    part("base pairs gc","Base pairs G–C","جفت‌باز G–C","green",_rungs[1::2],at=(0,1.4,0.3)),
], yaw=0, pitch=8)

_planets = [("mercury","Mercury","عطارد","gray",0.16,1.6),("venus","Venus","زهره","cream",0.25,2.3),("earth","Earth","زمین","blue",0.27,3.0),("mars","Mars","مریخ","red",0.2,3.7),("jupiter","Jupiter","مشتری","orange",0.62,4.9),("saturn","Saturn","زحل","gold",0.5,6.2),("uranus","Uranus","اورانوس","sky",0.36,7.3),("neptune","Neptune","نپتون","blue",0.34,8.3)]
_angles = [0.6,2.4,4.0,5.4,1.2,3.1,4.7,0.1]
M["solar_system"] = model("the solar system", "solar system planets sun orbit منظومه شمسی سیارات خورشید مدار", [
    part("sun","Sun","خورشید","gold",[sph(1.05)],at=(0,1.05,0)),
    part("orbits","Orbits","مدارها","gray",[tor(p[5],0.016) for p in _planets]),
]+[part(p[0],p[1],p[2],p[3],[sph(p[4],(p[5]*math.cos(a),0,p[5]*math.sin(a)))]+([tor(p[4]*1.7,0.04,(p[5]*math.cos(a),0,p[5]*math.sin(a)),(14,0,0))] if p[0]=="saturn" else []),at=(p[5]*math.cos(a),p[4],p[5]*math.sin(a))) for p,a in zip(_planets,_angles)], yaw=-10, pitch=34)

M["neuron"] = model("a neuron", "neuron nerve cell axon dendrite synapse نورون عصب آکسون دندریت سیناپس", [
    part("cell body","Cell body","جسم سلولی","purple",[sph(0.95,(-3.4,0,0),(1,0.92,0.92))],at=(-3.2,0.8,0.5)),
    part("nucleus","Nucleus","هسته","rose",[sph(0.36,(-3.4,0,0.72))],at=(-3.4,0,1.05)),
    part("dendrites","Dendrites","دندریت‌ها","purple",[tube(p,0.07) for p in [[(-3.9,0.7,0),(-4.6,1.6,0.3),(-5.0,2.4,0.1)],[(-4.6,1.6,0.3),(-4.0,2.5,0.5)],[(-4.2,0.1,0.5),(-5.3,0.3,1.0),(-6.1,0.9,0.9)],[(-5.3,0.3,1.0),(-5.8,-0.5,1.3)],[(-3.9,-0.7,-0.2),(-4.6,-1.6,-0.5),(-4.5,-2.5,-0.3)],[(-4.6,-1.6,-0.5),(-5.5,-1.9,-0.3)],[(-3.2,0.85,-0.3),(-3.0,1.9,-0.6),(-3.3,2.7,-0.5)],[(-4.2,0,-0.5),(-5.2,-0.2,-1.1)]]],at=(-5.0,2.4,0.1)),
    part("axon","Axon","آکسون","orange",[tube([(-2.5,0,0),(0,0.2,0),(2.4,-0.1,0),(4.4,0,0)],0.09)],at=(-2.05,0.1,0.05)),
    part("myelin","Myelin sheath","غلاف میلین","cream",[cyl(0.26,0.95,(-1.1+i*1.25,0.2-0.3*(i/4.0)**2,0),H) for i in range(5)],at=(0.15,0.42,0.1)),
    part("terminals","Axon terminals","پایانه‌های آکسون","green",[tube(p,0.05) for p in [[(4.4,0,0),(5.2,0.7,0.2)],[(4.4,0,0),(5.3,0.1,0.5)],[(4.4,0,0),(5.3,-0.6,-0.2)],[(4.4,0,0),(5.1,0.3,-0.6)]]]+[sph(0.13,p) for p in [(5.2,0.7,0.2),(5.3,0.1,0.5),(5.3,-0.6,-0.2),(5.1,0.3,-0.6)]],at=(5.3,0.7,0.2)),
], yaw=-6, pitch=10)

_crank_y = -2.9
M["piston_engine"] = model("a piston engine", "piston engine cylinder crankshaft car motor موتور پیستون سیلندر میل‌لنگ خودرو", [
    part("cylinder","Cylinder","سیلندر","silver",[lathe([(1.25,-1.2),(1.25,2.7)],None,None,300),lathe([(1.5,-1.2),(1.5,2.7)],None,None,300)],at=(1.5,1.2,0.4),shell=True),
    part("cylinder head","Cylinder head","سرسیلندر","graphite",[box(3.4,0.65,3.2,(0,3.0,0),round=0.08)],at=(-1.7,3.2,0.8)),
    part("piston","Piston","پیستون","metal",[cyl(1.2,1.25,(0,0.55,0)),cyl(1.22,0.07,(0,0.95,0)),cyl(1.22,0.07,(0,0.75,0))],at=(0,0.6,1.2)),
    part("connecting rod","Connecting rod","شاتون","steel",[tube([(0,0.2,0),(0.55,-1.1,0),(0.95,_crank_y+0.4,0)],0.17),tor(0.32,0.09,(0.95,_crank_y+0.4,0),(90,0,0))],at=(0.55,-1.1,0.15)),
    part("crankshaft","Crankshaft","میل‌لنگ","graphite",[cyl(0.32,4.2,(0,_crank_y,0),(90,0,0)),box(1.5,0.5,0.32,(0.45,_crank_y+0.1,0.45),(0,0,20)),box(1.5,0.5,0.32,(0.45,_crank_y+0.1,-0.45),(0,0,20)),cyl(0.85,0.25,(0,_crank_y,1.9),(90,0,0))],at=(0,_crank_y,2.05)),
    part("valves","Valves","سوپاپ‌ها","gold",[cyl(0.45,0.08,(-0.6,2.5,0)),cyl(0.07,1.2,(-0.6,3.1,0)),cyl(0.45,0.08,(0.6,2.5,0)),cyl(0.07,1.2,(0.6,3.1,0))],at=(0.6,3.75,0)),
    part("spark plug","Spark plug","شمع","orange",[cyl(0.14,1.2,(0,3.5,0.45)),cyl(0.05,0.28,(0,2.8,0.45))],at=(0,4.15,0.45)),
], yaw=-24, pitch=14)

M["rocket"] = model("a rocket", "rocket spacecraft launch stage موشک فضاپیما پرتاب", [
    part("nose cone","Fairing","دماغه","silver",[lathe([(0.02,6.6),(0.3,6.2),(0.62,5.4),(0.78,4.6)])],at=(0.45,5.9,0.2)),
    part("payload","Payload","محموله","gold",[cyl(0.78,0.5,(0,4.35,0))],at=(0.78,4.35,0)),
    part("second stage","Second stage","مرحله دوم","silver",[cyl(0.8,2.0,(0,3.1,0))],at=(0.8,3.1,0)),
    part("interstage","Interstage","میان‌مرحله","dark",[cyl(0.82,0.3,(0,1.95,0))],at=(0.82,1.95,0)),
    part("first stage","First stage","مرحله اول","steel",[cyl(0.85,5.4,(0,-0.95,0))],at=(0.85,-0.3,0)),
    part("fuel tank","Fuel tanks","مخازن سوخت","blue",[cyl(0.86,0.5,(0,0.8,0)),cyl(0.86,0.5,(0,-2.1,0))],at=(0.86,-2.1,0)),
    part("fins","Fins","بالچه‌ها","red",[ext([(0,0),(1.0,-0.7),(1.0,-1.4),(0,-1.0)],0.08,(0.78*math.cos(a),-2.5,0.78*math.sin(a)),(0,-math.degrees(a),0)) for a in [i*math.pi/2+math.pi/4 for i in range(4)]],at=(1.3,-3.3,1.3)),
    part("engines","Engines","موتورها","metal",[lathe([(0.1,-3.65),(0.24,-3.9),(0.4,-4.3)],(x,0,z)) for x,z in [(0,0),(0.5,0),(-0.5,0),(0,0.5),(0,-0.5)]],at=(0.5,-4.3,0)),
], yaw=-16, pitch=8)

def _shell(R, sweep=270): return lathe([(R*math.sin(math.pi*i/20), R*math.cos(math.pi*i/20)) for i in range(21)],None,(0,-90,0),sweep)
M["earth_layers"] = model("the layers of the Earth", "earth layers crust mantle core geology لایه‌های زمین پوسته گوشته هسته", [
    part("crust","Crust","پوسته","green",[_shell(3.0)],at=(-2.1,2.1,0)),
    part("upper mantle","Upper mantle","گوشته بالایی","orange",[_shell(2.88)],at=(1.9,0.5,1.9)),
    part("lower mantle","Lower mantle","گوشته پایینی","rust",[_shell(2.35)],at=(1.4,-0.9,1.4)),
    part("outer core","Outer core","هسته بیرونی","gold",[_shell(1.55)],at=(0.95,0.6,0.95)),
    part("inner core","Inner core","هسته درونی","yellow",[sph(0.72)],at=(0.45,0.3,0.45)),
], yaw=-48, pitch=24)

M["wind_turbine"] = model("a wind turbine", "wind turbine renewable energy blades توربین بادی انرژی پره", [
    part("tower","Tower","برج","silver",[cyl(0.2,6.6,(0,-1.5,0),None,0.34)],at=(0.27,-1.6,0)),
    part("nacelle","Nacelle","ناسل","steel",[box(1.5,0.55,0.55,(0,2.05,-0.25),(0,90,0),round=0.14)],at=(0,2.35,-0.7)),
    part("hub","Hub","توپی","graphite",[sph(0.3,(0,2.05,0.7),(1,1,1.2))],at=(0,2.05,1.05)),
    part("blades","Blades","پره‌ها","white",[ext([(-0.2,0.1),(0.28,0.15),(0.3,1.2),(0.1,4.0),(-0.03,4.0),(-0.16,1.2)],0.1,(0,2.05,0.7),(0,0,i*120)) for i in range(3)],at=(0,5.8,0.7)),
    part("generator","Generator","ژنراتور","copper",[cyl(0.2,0.6,(0,2.05,-0.25),(90,0,0))],at=(0.32,2.05,-0.25)),
    part("foundation","Foundation","پی","gray",[cyl(0.9,0.25,(0,-4.9,0))],at=(0.85,-4.85,0)),
], yaw=-30, pitch=8)

M["car"] = model("a car", "car automobile vehicle ماشین خودرو", [
    part("body","Body","بدنه","red",[box(4.4,0.65,1.8,(0,-0.1,0),round=0.22)],at=(0.3,0.1,0.92)),
    part("cabin","Cabin","اتاق","rose",[ext([(-1.15,0),(-0.55,0.7),(0.75,0.7),(1.45,0),],1.56,(-0.1,0.2,0))],at=(0.1,0.92,0)),
    part("windows","Windows","شیشه‌ها","glass",[ext([(-0.95,0.05),(-0.5,0.62),(0.1,0.62),(0.1,0.05)],1.6,(-0.1,0.2,0)),ext([(0.2,0.05),(0.2,0.62),(0.7,0.62),(1.25,0.05)],1.6,(-0.1,0.2,0))],at=(-0.5,0.62,0.8)),
    part("wheels","Wheels","چرخ‌ها","dark",[cyl(0.42,0.3,(x,-0.45,z),(90,0,0)) for x in (-1.35,1.35) for z in (-0.82,0.82)]+[cyl(0.22,0.32,(x,-0.45,z),(90,0,0)) for x in (-1.35,1.35) for z in ()],at=(-1.35,-0.6,0.98)),
    part("headlights","Headlights","چراغ‌های جلو","yellow",[box(0.1,0.16,0.42,(-2.2,0.02,0.58),round=0.03),box(0.1,0.16,0.42,(-2.2,0.02,-0.58),round=0.03)],at=(-2.25,0.05,0.58)),
    part("taillights","Taillights","چراغ‌های عقب","rust",[box(0.1,0.14,0.42,(2.2,0.04,0.6),round=0.03),box(0.1,0.14,0.42,(2.2,0.04,-0.6),round=0.03)],at=(2.25,0.05,0.6)),
    part("engine hood","Hood (engine)","کاپوت (موتور)","rose",[box(1.1,0.05,1.5,(-1.55,0.23,0))],at=(-1.55,0.27,0.2)),
], yaw=-35, pitch=16)

M["laptop"] = model("a laptop", "laptop macbook notebook computer لپ‌تاپ", [
    part("base","Base","بدنه","silver",[box(5.0,0.16,3.4,None,round=0.06)],at=(2.3,0,1.5)),
    part("keyboard","Keyboard","صفحه‌کلید","graphite",[box(4.3,0.03,1.6,(0,0.09,-0.55))],at=(-1.2,0.12,-0.55)),
    part("trackpad","Trackpad","ترک‌پد","gray",[box(1.6,0.02,1.0,(0,0.09,1.05))],at=(0,0.11,1.05)),
    part("screen","Screen","صفحه‌نمایش","blue",[box(4.6,2.85,0.02,(0,1.75,-1.82),(-8,0,0))],at=(0.4,2.0,-1.75)),
    part("lid","Lid","درب","silver",[box(5.0,3.2,0.08,(0,1.75,-1.88),(-8,0,0),round=0.03)],at=(-2.4,3.0,-2.0)),
    part("camera","Camera","دوربین","dark",[cyl(0.05,0.03,(0,3.2,-1.62),(82,0,0))],at=(0,3.25,-1.6)),
    part("ports","Ports","پورت‌ها","dark",[box(0.05,0.07,0.3,(-2.5,0,0.5)),box(0.05,0.07,0.3,(-2.5,0,0.05))],at=(-2.53,0,0.3)),
], yaw=-22, pitch=22)

M["phone"] = model("a smartphone", "phone smartphone iphone mobile گوشی موبایل تلفن", [
    part("frame","Frame","قاب","silver",[box(3.1,6.4,0.32,None,round=0.14)],at=(1.55,-1.5,0)),
    part("screen","Screen","صفحه‌نمایش","blue",[box(2.85,6.1,0.02,(0,0,0.17),round=0.01)],at=(0.5,0.5,0.19)),
    part("camera","Front camera","دوربین جلو","dark",[cyl(0.09,0.02,(0,2.75,0.19),(90,0,0))],at=(0,2.75,0.2)),
    part("rear cameras","Rear cameras","دوربین‌های عقب","graphite",[box(1.25,1.25,0.08,(-0.65,2.3,-0.2),round=0.06),cyl(0.26,0.1,(-0.95,2.6,-0.24),(90,0,0)),cyl(0.26,0.1,(-0.95,2.0,-0.24),(90,0,0)),cyl(0.2,0.1,(-0.35,2.3,-0.24),(90,0,0))],at=(-0.65,2.3,-0.3)),
    part("buttons","Buttons","دکمه‌ها","steel",[box(0.05,0.7,0.1,(1.57,1.3,0)),box(0.05,0.45,0.1,(-1.57,1.6,0)),box(0.05,0.45,0.1,(-1.57,1.0,0))],at=(1.6,1.3,0)),
    part("charging port","Charging port","پورت شارژ","dark",[box(0.55,0.05,0.12,(0,-3.2,0))],at=(0,-3.23,0)),
], yaw=-28, pitch=8)

_wheel = lambda x,z_: [tor(1.55,0.07,(x,0,0),(90,0,0)),cyl(0.12,0.4,(x,0,0),(90,0,0))]+[cyl(0.012,1.5,(x+0.75*math.cos(i*math.pi/6),0.75*math.sin(i*math.pi/6),0),(0,0,math.degrees(i*math.pi/6)-90)) for i in range(12)]
M["bicycle"] = model("a bicycle", "bicycle bike cycling دوچرخه", [
    part("rear wheel","Rear wheel","چرخ عقب","dark",_wheel(-2.6,0),at=(-4.1,0.4,0)),
    part("front wheel","Front wheel","چرخ جلو","dark",_wheel(2.7,0),at=(4.2,0.4,0)),
    part("frame","Frame","بدنه","blue",[tube([(-2.6,0,0),(-0.2,-0.1,0),(-0.9,1.8,0),(-2.6,0,0)],0.07),tube([(-0.2,-0.1,0),(1.6,1.9,0),(-0.9,1.8,0)],0.08)],at=(0.4,1.0,0.1)),
    part("fork","Fork","دوشاخه","blue",[tube([(1.6,1.9,0),(1.75,1.2,0),(2.7,0,0)],0.06)],at=(2.1,0.7,0)),
    part("handlebar","Handlebar","فرمان","graphite",[tube([(1.6,1.9,0),(1.45,2.5,0)],0.06),tube([(1.45,2.5,-0.7),(1.45,2.5,0.7)],0.06)],at=(1.45,2.55,0.7)),
    part("saddle","Saddle","زین","graphite",[tube([(-0.9,1.8,0),(-1.05,2.4,0)],0.05),sph(0.34,(-1.15,2.5,0),(1.6,0.3,0.7))],at=(-1.15,2.65,0)),
    part("pedals","Pedals and crank","پدال‌ها","steel",[cyl(0.34,0.06,(-0.2,-0.1,0.16),(90,0,0)),box(0.08,0.75,0.08,(-0.2,-0.42,0.2)),box(0.35,0.06,0.3,(-0.2,-0.8,0.3))],at=(-0.2,-0.85,0.32)),
    part("chain","Chain","زنجیر","metal",[tube([(-0.2,0.2,0.1),(-2.6,0.13,0.1)],0.02),tube([(-0.2,-0.42,0.1),(-2.6,-0.13,0.1)],0.02)],at=(-1.5,0.2,0.1)),
], yaw=-15, pitch=8)

out = os.path.join(os.path.dirname(os.path.abspath(__file__)), "..", "models.json")
json.dump(M, open(out, "w"), ensure_ascii=False, separators=(",", ":"))
print(len(M), "models", os.path.getsize(out) // 1024, "KB")
