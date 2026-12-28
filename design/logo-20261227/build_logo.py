from pathlib import Path
import math
import json
from PIL import Image, ImageDraw, ImageFont

OUT = Path(__file__).resolve().parent
SCALE = 3
POINTS = [(172,290),(310,290),(365,563),(436,382),(531,382),(600,563),(669,284),(814,238),(688,729),(552,729),(482,546),(408,729),(273,729)]

def rounded_path(points, radius=15):
    segments = []
    for i,p in enumerate(points):
        prev,nxt=points[i-1],points[(i+1)%len(points)]
        def near(q):
            length=math.dist(p,q)
            t=min(radius/length,.22)
            return (p[0]+(q[0]-p[0])*t,p[1]+(q[1]-p[1])*t)
        segments.append((near(prev),p,near(nxt)))
    path=f'M {segments[0][0][0]:.3f},{segments[0][0][1]:.3f}'
    sampled=[]
    for a,p,b in segments:
        path+=f' L {a[0]:.3f},{a[1]:.3f} Q {p[0]},{p[1]} {b[0]:.3f},{b[1]:.3f}'
        for j in range(13):
            t=j/12
            sampled.append(((1-t)**2*a[0]+2*(1-t)*t*p[0]+t*t*b[0],(1-t)**2*a[1]+2*(1-t)*t*p[1]+t*t*b[1]))
    return path+' Z',sampled

PATH,SAMPLED=rounded_path(POINTS)
DEFS='''<defs>
<linearGradient id="base" x1="0" y1="0" x2="1" y2="1"><stop stop-color="#302552"/><stop offset="1" stop-color="#151A2E"/></linearGradient>
<linearGradient id="ribbon" x1="0" y1="0" x2="1" y2="1"><stop stop-color="#C4B5FD"/><stop offset=".5" stop-color="#8D73EE"/><stop offset="1" stop-color="#5B4BCC"/></linearGradient>
<linearGradient id="mint" x1="0" y1="1" x2="1" y2="0"><stop stop-color="#28B9AD"/><stop offset="1" stop-color="#A1F6DB"/></linearGradient>
<clipPath id="mark"><path d="'''+PATH+'''"/></clipPath>
</defs>'''

def svg(background=True,mono=False):
    base='<rect x="32" y="32" width="960" height="960" rx="218" fill="url(#base)"/>' if background else ''
    body=f'<path d="{PATH}" fill="'+('#5B4BCC' if mono else 'url(#ribbon)')+'"/>'
    if not mono:
        body+='''<g clip-path="url(#mark)">
<path d="M 172,290 L 310,290 L 408,729 L 273,729 Z" fill="#AC96FA"/>
<path d="M 365,563 L 436,382 L 482,546 L 408,729 Z" fill="#6B52C7"/>
<path d="M 436,382 L 531,382 L 688,729 L 552,729 Z" fill="#9274ED"/>
<path d="M 600,563 L 669,284 L 814,238 L 688,729 L 552,729 Z" fill="url(#mint)"/>
<path d="M 600,563 L 688,729 L 552,729 Z" fill="#1A8E95" opacity=".35"/>
</g>'''
    return '<svg xmlns="http://www.w3.org/2000/svg" width="1024" height="1024" viewBox="0 0 1024 1024"><title>电商店铺工作台 · 聚店成翼</title>'+DEFS+base+body+'</svg>'

def polygon(draw,pts,fill):
    draw.polygon([(round(x*SCALE),round(y*SCALE)) for x,y in pts],fill=fill)

def make_mark(background=True,mono=False):
    size=1024*SCALE
    result=Image.new('RGBA',(size,size))
    if background:
        mask=Image.new('L',(size,size)); d=ImageDraw.Draw(mask)
        d.rounded_rectangle((32*SCALE,32*SCALE,992*SCALE,992*SCALE),218*SCALE,fill=255)
        grad=Image.new('RGBA',(size,size))
        gd=ImageDraw.Draw(grad)
        for y in range(size):
            t=y/(size-1)
            c=tuple(round(a+(b-a)*t) for a,b in zip((48,37,82),(21,26,46)))+(255,)
            gd.line((0,y,size,y),fill=c)
        result.paste(grad,(0,0),mask)
    clip=Image.new('L',(size,size)); polygon(ImageDraw.Draw(clip),SAMPLED,255)
    layer=Image.new('RGBA',(size,size),'#5B4BCC' if mono else '#8D73EE')
    d=ImageDraw.Draw(layer)
    if not mono:
        polygon(d,[(172,290),(310,290),(408,729),(273,729)],'#AC96FA')
        polygon(d,[(365,563),(436,382),(482,546),(408,729)],'#6B52C7')
        polygon(d,[(436,382),(531,382),(688,729),(552,729)],'#9274ED')
        mintmask=Image.new('L',(size,size))
        polygon(ImageDraw.Draw(mintmask),[(600,563),(669,284),(814,238),(688,729),(552,729)],255)
        mint=Image.new('RGBA',(size,size)); md=ImageDraw.Draw(mint)
        for y in range(size):
            t=max(0,min(1,(y/SCALE-238)/491))
            c=tuple(round(a+(b-a)*t) for a,b in zip((161,246,219),(40,185,173)))+(255,)
            md.line((0,y,size,y),fill=c)
        layer.paste(mint,(0,0),mintmask)
        polygon(d,[(600,563),(688,729),(552,729)],'#299E9E')
    result.paste(layer,(0,0),clip)
    return result.resize((1024,1024),Image.Resampling.LANCZOS)

for name,bg,mono in [('app-icon',True,False),('logo-transparent',False,False),('logo-monochrome',False,True)]:
    (OUT/f'{name}.svg').write_text(svg(bg,mono),encoding='utf-8')
    make_mark(bg,mono).save(OUT/f'{name}-1024.png')

icon=make_mark()
for size in (512,256,128,64,48,32,24,16):
    icon.resize((size,size),Image.Resampling.LANCZOS).save(OUT/f'app-icon-{size}.png')
icon.save(OUT/'StoreWorkbench.ico',sizes=[(s,s) for s in (16,24,32,48,64,128,256)])

def font(size,bold=False):
    return ImageFont.truetype('C:/Windows/Fonts/'+('msyhbd.ttc' if bold else 'msyh.ttc'),size)

board=Image.new('RGB',(1680,1080),'#F6F5FA'); d=ImageDraw.Draw(board)
d.text((92,62),'STORE WORKBENCH',font=font(20,True),fill='#655B7D')
d.text((92,110),'聚店成翼',font=font(66,True),fill='#252139')
d.text((94,209),'电商店铺工作台  /  LOGO DESIGN',font=font(23),fill='#787087')
d.rounded_rectangle((92,292,932,990),radius=30,fill='#EAE7F3')
board.paste(icon.resize((570,570),Image.Resampling.LANCZOS),(227,340),icon.resize((570,570),Image.Resampling.LANCZOS))
d.text((1032,316),'多店汇聚 · 一处掌握',font=font(32,True),fill='#302A46')
d.text((1032,381),'W 工作台 × 连续折带 × 上扬之翼',font=font(20),fill='#787087')
mark=make_mark(False).resize((218,218),Image.Resampling.LANCZOS)
board.paste(mark,(1020,440),mark)
mono=make_mark(False,True).resize((218,218),Image.Resampling.LANCZOS)
board.paste(mono,(1300,440),mono)
d.text((1050,670),'透明底标志',font=font(18),fill='#787087')
d.text((1330,670),'单色适配',font=font(18),fill='#787087')
for x,c,label in [(1032,'#5B4BCC','工作台紫'),(1210,'#AC96FA','浅鸢尾'),(1388,'#70DFCC','薄荷青')]:
    d.rounded_rectangle((x,754,x+138,814),radius=12,fill=c)
    d.text((x,832),label,font=font(17),fill='#787087')
for x,size in [(1040,64),(1170,48),(1280,32),(1370,24),(1450,16)]:
    thumb=icon.resize((size,size),Image.Resampling.LANCZOS)
    board.paste(thumb,(x,925-size),thumb)
    d.text((x,939),str(size),font=font(14),fill='#787087')
d.text((94,1022),'01 / 聚店成翼',font=font(16),fill='#8A8198')
d.text((1170,1022),'SVG  /  PNG  /  WINDOWS ICO',font=font(16),fill='#8A8198')
board.save(OUT/'logo-presentation.png')

(OUT/'设计说明.md').write_text('''# 聚店成翼

为「电商店铺工作台」设计的原创几何标志。W 取自 Workbench，连续折带表达多平台店铺的集中管理；折面表达独立窗口，薄荷青的上扬末端表达效率与拓展。延续现有界面的紫色，并加入薄荷青作识别色。

## 文件

- app-icon.svg：带深色圆角底的矢量应用图标。
- logo-transparent.svg：透明底彩色矢量标志。
- logo-monochrome.svg：单色矢量标志。
- *-1024.png：1024 像素透明 PNG。
- app-icon-{尺寸}.png：512、256、128、64、48、32、24、16 像素。
- StoreWorkbench.ico：包含 16 / 24 / 32 / 48 / 64 / 128 / 256 像素的 Windows 图标。
- logo-presentation.png：设计预览。
- build_logo.py：无需联网的可复现绘制脚本，依赖现有 Pillow。

## 使用

界面展示可使用透明底 SVG；Windows 桌面应用可使用 ICO。当前仅交付设计资产，尚未修改应用工程或替换运行程序的图标。

原生 SVG 绘制，PNG 使用相同几何路径抗锯齿绘制，没有调用外部图像模型。SVG 使用渐变，PNG 作对应的近似色彩渲染。概念为原创绘制，未进行商标近似检索。
''',encoding='utf-8')
print(json.dumps({'output':str(OUT),'files':len(list(OUT.iterdir())),'preview':[1680,1080]},ensure_ascii=False))
