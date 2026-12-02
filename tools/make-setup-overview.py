#!/usr/bin/env python3
"""Render an accurate, silent 1080p RDR2 Co-op setup overview.

Requires Pillow and ffmpeg. Uses the repository's genuine installer screenshot.
This is an instructional graphic, not recorded gameplay or evidence of runtime tests.
"""
from pathlib import Path
import argparse
import json
import subprocess
from PIL import Image, ImageDraw, ImageFont

SOURCE = Path(__file__).resolve()
parser = argparse.ArgumentParser(description=__doc__)
parser.add_argument('--output-dir', type=Path, default=SOURCE.parent)
parser.add_argument('--installer', type=Path)
args = parser.parse_args()
ROOT = args.output_dir.resolve()
ROOT.mkdir(parents=True, exist_ok=True)
INSTALLER = args.installer or next((p for p in [
    ROOT/'windows-installer.png',
    SOURCE.parent.parent/'art/screenshots/windows-installer.png',
    SOURCE.parent.parent/'docs/assets/windows-installer.png'
] if p.exists()), ROOT/'windows-installer.png')
W, H = 1920, 1080
BG = '#130e0b'
PANEL = '#241a13'
CREAM = '#f5e9d3'
MUTED = '#bca88e'
GOLD = '#d7b572'
RED = '#b72f26'
FONT_DIR = Path('/usr/share/fonts/truetype/noto')
REGULAR = FONT_DIR / 'NotoSans-Regular.ttf'
BOLD = FONT_DIR / 'NotoSans-Bold.ttf'
SERIF = FONT_DIR / 'NotoSerifDisplay-Bold.ttf'
MONO = Path('/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf')
URL = 'erekle2909.github.io/rdr2-coop/'
DURATION = 9

def font(size, bold=False, serif=False, mono=False):
    path = MONO if mono else SERIF if serif else BOLD if bold else REGULAR
    return ImageFont.truetype(str(path), size)

def text(draw, xy, value, size=48, fill=CREAM, bold=False, serif=False, mono=False):
    draw.text(xy, value, font=font(size,bold,serif,mono), fill=fill, stroke_width=0)

def wrap(draw, value, size, width, bold=False):
    out = []
    for paragraph in value.split('\n'):
        line = ''
        for word in paragraph.split():
            candidate = (line + ' ' + word).strip()
            if line and draw.textlength(candidate, font=font(size,bold)) > width:
                out.append(line); line = word
            else:
                line = candidate
        out.append(line)
    return out

def paragraph(draw, xy, value, width, size=44, fill=CREAM, bold=False, leading=1.35):
    x,y=xy
    for line in wrap(draw,value,size,width,bold):
        text(draw,(x,y),line,size,fill,bold)
        y += int(size*leading)
    return y

def bullets(draw, items, x=110, y=340, width=1650, size=45, gap=32):
    for item in items:
        draw.rounded_rectangle((x,y+21,x+8,y+48),radius=4,fill=RED)
        y = paragraph(draw,(x+34,y),item,width-34,size) + gap
    return y

def base(number, kicker, title):
    im=Image.new('RGB',(W,H),BG)
    d=ImageDraw.Draw(im)
    for y in range(H):
        t=y/H
        c=(int(28-12*t),int(20-9*t),int(14-6*t))
        d.line((0,y,W,y),fill=c)
    d.polygon([(1420,0),(1920,0),(1920,770)],fill='#24180f')
    d.polygon([(1640,0),(1920,0),(1920,430)],fill='#2c1c12')
    d.rectangle((0,0,14,H),fill=RED)
    text(d,(110,58),'RDR2 CO-OP',29,GOLD,True)
    text(d,(350,60),'EREKLE FORK',24,MUTED)
    text(d,(1715,56),f'{number:02d} / 10',27,MUTED)
    text(d,(110,144),kicker.upper(),25,GOLD,True)
    text(d,(110,196),title,76,CREAM,True,True)
    d.line((110,306,1810,306),fill='#59402a',width=2)
    d.line((110,306,280,306),fill=RED,width=5)
    d.line((110,944,1810,944),fill='#59402a',width=1)
    text(d,(110,970),URL,30,GOLD)
    text(d,(110,1015),'UNOFFICIAL EARLY BETA  •  QUICK SETUP OVERVIEW',18,MUTED)
    for j in range(10):
        x=1480+j*34
        d.rounded_rectangle((x,990,x+22,995),radius=2,fill=RED if j+1==number else '#59402a')
    return im,d

SLIDES = []
def save(im, name, caption):
    idx=len(SLIDES)+1
    path=ROOT/f'slide-{idx:02d}.png'
    im.save(path,optimize=True)
    SLIDES.append({'file':path.name,'name':name,'duration':DURATION,'caption':caption})

# 1 — clear scope and attribution.
im,d=base(1,'Play the story together','One host. Up to three friends.')
paragraph(d,(110,365),'RDR2 Story Co-op on PC',1500,64,CREAM,True)
paragraph(d,(110,475),'A visual overview of installation, connection options,\nand joining a friend’s story.',1600,45,MUTED)
d.rounded_rectangle((110,665,1810,856),radius=18,fill=PANEL)
text(d,(150,695),'Original mod: BigCheeseThe3st/rdr2-coop',42,GOLD,True)
text(d,(150,766),'Independent fork maintained by Erekle Macharadze.',36,CREAM)
save(im,'Introduction','RDR2 Story Co-op on PC: one host and up to three friends. Unofficial early beta. Original mod by BigCheeseThe3st; independent fork by Erekle Macharadze.')

# 2 — progression is correctly distinguished from save-file writes.
im,d=base(2,'Before you install','Choose whose story to play.')
bullets(d,[
    'The player whose story you want to follow is the host.',
    'Joining does not advance your own campaign.',
    'Guests need a save from Chapter 2 or later.',
    'This is a beta. Keep a separate backup of your saves.'
],y=355,size=47,gap=34)
save(im,'Before you begin','Choose whose story to follow: that player hosts. Joining does not advance your own campaign. Guests need a Chapter 2 or later save. Keep a separate save backup for this beta.')

# 3 — genuine screenshot, preserved without changing its contents.
im,d=base(3,'Every player','Download. Extract. Install.')
bullets(d,[
    'Open the setup page linked below.',
    'Download the mod ZIP, not “Source code”.',
    'Extract All outside your game folder.',
    'Run RDR2CoopSetup.exe from the extracted files.',
    'Check the selected RDR2 game folder.'
],y=350,width=955,size=40,gap=29)
shot=Image.open(INSTALLER).convert('RGB')
shot.thumbnail((460,555),Image.Resampling.LANCZOS)
sx,sy=1300,335
d.rounded_rectangle((sx-13,sy-13,sx+shot.width+13,sy+shot.height+13),radius=14,fill='#5b4230')
im.paste(shot,(sx,sy))
text(d,(sx,sy+shot.height+17),'Actual Windows installer',22,MUTED)
save(im,'Install the mod','Every player downloads the mod ZIP from the setup page, extracts it, and runs RDR2CoopSetup.exe. Do not choose Source code. Confirm the RDR2 game folder.')

# 4 — roles.
im,d=base(4,'Inside the installer','Pick your role.')
for x,label,lines in [
    (110,'HOST',['Select “I am HOSTING”.','Choose a room password.','Share it privately with friends.']),
    (980,'FRIENDS',['Select “I am JOINING”.','Use the host’s room password.','Enter the host’s address.'])
]:
    d.rounded_rectangle((x,355,x+830,750),radius=20,fill=PANEL)
    text(d,(x+42,390),label,32,GOLD,True)
    yy=465
    for line in lines:
        yy=paragraph(d,(x+42,yy),line,745,38)+24
text(d,(110,809),'Follow one connection method, then click Install / Update.',43,CREAM,True)
save(im,'Choose your role','In the installer, the host chooses Hosting; friends choose Joining. Use the same room password. Follow one connection method, then click Install / Update.')

# 5 — options without a performance guarantee.
im,d=base(5,'Internet play','Choose one connection method.')
for x,label,headline,body in [
    (110,'OPTION A','Playit','Only the host installs Playit.\nFriends use the shared address.'),
    (980,'OPTION B','Tailscale','Everyone installs Tailscale\nand uses their own account.')
]:
    d.rounded_rectangle((x,355,x+830,770),radius=20,fill=PANEL)
    text(d,(x+42,392),label,27,GOLD,True)
    text(d,(x+42,445),headline,66,CREAM,True,True)
    paragraph(d,(x+42,560),body,740,42)
text(d,(110,824),'Both routes can work without manual router port forwarding.',40,MUTED)
save(im,'Choose networking','Choose one route. With Playit, only the host installs the networking app. With Tailscale, everyone installs the app and uses their own account. Neither requires manual router port forwarding for this setup.')

# 6 — exact local target.
im,d=base(6,'Option A · host','Create the Playit tunnel.')
text(d,(110,355),'Install Playit, sign in, then add a tunnel:',43,CREAM)
cards=[('TUNNEL TYPE','Custom UDP'),('LOCAL ADDRESS','127.0.0.1'),('LOCAL PORT','27460')]
for i,(label,value) in enumerate(cards):
    x=110+i*580
    d.rounded_rectangle((x,459,x+540,665),radius=18,fill=PANEL)
    text(d,(x+32,490),label,25,GOLD,True)
    text(d,(x+32,552),value,44,CREAM,True,mono=True)
paragraph(d,(110,735),'Keep Playit open while you host.\nCopy the complete public address it gives you.',1650,46)
save(im,'Playit host setup','Host: install Playit and add a Custom UDP tunnel. Local address 127.0.0.1, local port 27460. Keep Playit running while hosting and copy the complete public address.')

# 7 — preserve external/public port.
im,d=base(7,'Option A · friends','Keep the assigned public port.')
text(d,(110,350),'Use the full address supplied by your host:',43,CREAM)
d.rounded_rectangle((110,454,1810,648),radius=18,fill=PANEL)
text(d,(150,494),'example.gl.at.ply.gg:12345',65,GOLD,True,mono=True)
text(d,(150,595),'Example only — use your host’s actual address.',25,MUTED)
bullets(d,[
    'Keep the assigned :port. Do not replace it with :27460.',
    'Paste it into Joining. Friends do not install Playit.'
],y=706,size=41,gap=27)
save(im,'Playit guest address','Friends: use the host’s complete public address, including its assigned port. The displayed address is an example only. Do not replace the assigned port with 27460. Friends do not need Playit.')

# 8 — least-friction correct account/invitation route.
im,d=base(8,'Option B · everyone','Connect with Tailscale.')
bullets(d,[
    'Install Tailscale. Each player signs in to their own account.',
    'Host: share your PC from the Tailscale Machines page.',
    'Create an invite for each friend; each friend accepts it.',
    'Friends join the host’s Tailscale 100.x.y.z address, port 27460.'
],y=350,size=43,gap=27)
text(d,(110,849),'Connection quality depends on your networks; direct links are not guaranteed.',31,MUTED)
save(im,'Tailscale setup','Everyone installs Tailscale with their own account. Host: share your PC from the Machines page and create an invitation for each friend. Friends accept, then join the host’s Tailscale 100.x.y.z address on port 27460. Direct links are not guaranteed.')

# 9 — actual key sequence, clear host ordering.
im,d=base(9,'Start playing','Host first. Friends join next.')
bullets(d,[
    'Host: launch RDR2 and load Story Mode.',
    'Friends: load a Chapter 2 or later save.',
    'Use the saved address, or open direct join:'
],y=350,size=45,gap=26)
xx=110
for label,width in [('F10',190),('F10',190),('F',145)]:
    d.rounded_rectangle((xx,685,xx+width,805),radius=16,fill=PANEL,outline='#81603d',width=2)
    text(d,(xx+36,706),label,49,GOLD,True,mono=True)
    xx+=width+75
text(d,(860,715),'Enter the host’s address + password.',40,CREAM)
text(d,(110,849),'F10 twice opens the co-op menu; F lets you enter an address.',32,MUTED)
save(im,'Launch and join','The host loads Story Mode first. Friends load a Chapter 2 or later save. Use the saved address or press F10 twice, then F, and enter the host’s address and room password.')

# 10 — durable canonical link and honest attribution.
im,d=base(10,'Need the full steps?','The guide stays up to date.')
text(d,(110,356),URL,57,GOLD,True)
paragraph(d,(110,466),'Bug reports for this fork:',1600,37,MUTED)
text(d,(110,529),'github.com/Erekle2909/rdr2-coop/issues',42,CREAM,True)
text(d,(110,612),'F10 twice > More > Save logs to the Desktop',39,CREAM)
d.rounded_rectangle((110,715,1810,893),radius=18,fill=PANEL)
text(d,(145,741),'Original mod: BigCheeseThe3st/rdr2-coop  •  GPL-3.0',34,GOLD,True)
text(d,(145,802),'Independent Erekle fork. Unofficial early beta.',35,CREAM)
save(im,'Guide, support and credit','Use the setup page for current downloads and complete instructions. Report this fork’s bugs at github.com/Erekle2909/rdr2-coop/issues. F10 twice, More, Save logs to the Desktop collects logs. Original mod by BigCheeseThe3st. Independent Erekle fork, GPL-3.0, unofficial early beta.')

def srt_time(t):
    return f'{t//3600:02d}:{t//60%60:02d}:{t%60:02d},000'

captions=[]
for i,slide in enumerate(SLIDES):
    captions.append(f'{i+1}\n{srt_time(i*DURATION)} --> {srt_time((i+1)*DURATION)}\n{slide["caption"]}\n')
(ROOT/'setup-overview.srt').write_text('\n'.join(captions),encoding='utf-8')
(ROOT/'slides.json').write_text(json.dumps(SLIDES,indent=2),encoding='utf-8')
concat=[]
for slide in SLIDES:
    concat.extend([f"file '{slide['file']}'",f'duration {DURATION}'])
concat.append(f"file '{SLIDES[-1]['file']}'")
(ROOT/'slides.ffconcat').write_text('\n'.join(concat)+'\n')

# A compact contact sheet for editorial inspection, not part of the video.
cw,ch=640,360
sheet=Image.new('RGB',(cw*2,ch*5),'#100b08')
for i,slide in enumerate(SLIDES):
    thumb=Image.open(ROOT/slide['file']).resize((cw,ch),Image.Resampling.LANCZOS)
    sheet.paste(thumb,((i%2)*cw,(i//2)*ch))
sheet.save(ROOT/'contact-sheet.png',optimize=True)

cmd=['ffmpeg','-hide_banner','-loglevel','error','-y','-f','concat','-safe','0',
     '-i',str(ROOT/'slides.ffconcat'),'-t',str(len(SLIDES)*DURATION),
     '-vf','fps=24,format=yuv420p','-c:v','libx264','-preset','medium',
     '-tune','stillimage','-crf','24','-movflags','+faststart','-an',
     str(ROOT/'setup-overview.mp4')]
subprocess.run(cmd,check=True)
print(json.dumps({'slides':len(SLIDES),'duration_seconds':len(SLIDES)*DURATION,
    'video_bytes':(ROOT/'setup-overview.mp4').stat().st_size,'output':str(ROOT/'setup-overview.mp4')}))
