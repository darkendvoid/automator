import sys
from PIL import Image, ImageDraw, ImageFont, ImageFilter
import glob, os
# The Font Awesome font Dalamud ships (XIVLauncher.Core on Linux keeps its assets here); FA_FONT overrides it.
FA = os.environ.get("FA_FONT") or sorted(glob.glob(os.path.expanduser("~/.xlcore/dalamudAssets/*/UIRes/FontAwesomeFreeSolid.otf")))[-1]
S = 1024
def rgb(r,g,b,a=1.0): return (int(r*255),int(g*255),int(b*255),int(a*255))
GREEN, AMBER, GOLD = rgb(.42,.82,.46), rgb(.98,.70,.26), rgb(.95,.82,.36)
ACCENT = rgb(.20,.78,.74)

img = Image.new("RGBA", (S,S), (0,0,0,0))
# background: rounded square with a vertical gradient
bg = Image.new("RGBA", (S,S))
top, bot = (34,42,52), (14,17,22)
for y in range(S):
    t = y/(S-1)
    ImageDraw.Draw(bg).line([(0,y),(S,y)], fill=tuple(int(top[i]+(bot[i]-top[i])*t) for i in range(3))+(255,))
mask = Image.new("L",(S,S),0); ImageDraw.Draw(mask).rounded_rectangle([8,8,S-9,S-9], 190, fill=255)
img.paste(bg,(0,0),mask)
d = ImageDraw.Draw(img)
d.rounded_rectangle([8,8,S-9,S-9], 190, outline=ACCENT, width=14)

# conveyor: belt top surface, belt body, rollers, legs
bx0, bx1, by0, by1 = 70, S-70, 640, 740
r = (by1-by0)//2
# legs
for x in (200, S-200):
    d.rounded_rectangle([x-22, by1-10, x+22, 900], 10, fill=(60,70,84,255))
    d.rounded_rectangle([x-60, 880, x+60, 912], 12, fill=(60,70,84,255))
# belt body (rounded ends)
d.rounded_rectangle([bx0, by0, bx1, by1], r, fill=(52,60,72,255), outline=(110,124,140,255), width=8)
# belt surface stripes moving right (chevrons)
for x in range(bx0+r+10, bx1-r-40, 92):
    d.polygon([(x, by0+22), (x+34, by0+r), (x, by1-22), (x+20, by1-22), (x+54, by0+r), (x+20, by0+22)], fill=(84,96,112,255))
# rollers at each end
for cx in (bx0+r, bx1-r):
    d.ellipse([cx-r+14, by0+14, cx+r-14, by1-14], fill=(150,162,178,255))
    d.ellipse([cx-16, by0+r-16, cx+16, by0+r+16], fill=(52,60,72,255))

# three tiles on the belt with the step icons
icons = [("", GOLD), ("", AMBER), ("", GREEN)]  # the belt runs right: Gather comes off first
tw, gap = 250, 42
x0 = (S - (3*tw + 2*gap))//2
ty1 = by0 - 6; ty0 = ty1 - tw
font = ImageFont.truetype(FA, 150)
for i,(glyph,col) in enumerate(icons):
    x = x0 + i*(tw+gap)
    # shadow
    sh = Image.new("RGBA",(S,S),(0,0,0,0)); ImageDraw.Draw(sh).rounded_rectangle([x+6,ty0+14,x+tw+6,ty1+10], 48, fill=(0,0,0,140))
    img.alpha_composite(sh.filter(ImageFilter.GaussianBlur(10)))
    d = ImageDraw.Draw(img)
    fill = tuple(int(c*0.22 + 26) for c in col[:3]) + (255,)
    d.rounded_rectangle([x,ty0,x+tw,ty1], 48, fill=fill, outline=col, width=12)
    l,t,rr,b = d.textbbox((0,0), glyph, font=font)
    d.text((x+tw/2-(l+rr)/2, ty0+tw/2-(t+b)/2), glyph, font=font, fill=col)

# motion arrow above the tiles
ay = 210
d.rounded_rectangle([200, ay-14, S-260, ay+14], 14, fill=ACCENT)
d.polygon([(S-290, ay-60), (S-190, ay), (S-290, ay+60)], fill=ACCENT)

out = img.resize((512,512), Image.LANCZOS)
out.save(sys.argv[1])
out.resize((64,64), Image.LANCZOS).save(sys.argv[1].replace(".png","-64.png"))
