"""OoT Mod Studio icon option. Usage: python optionN.py <out.ico> <out.png>
Original artwork (no Nintendo imagery). Drawn at 2x then reduced to 1024; green tile, gold and parchment accents."""
import math, sys
from PIL import Image, ImageDraw, ImageFilter, ImageChops, ImageFont

S, K = 1024, 2
out_ico, out_png = sys.argv[1], sys.argv[2]

# palette (Theme.cs: gold / parchment / browns, plus the icon's forest green)
INK = (36, 24, 12); PARCH = (241, 230, 207); PARCH_D = (200, 184, 150)
GOLD = (232, 196, 112); GOLD2 = (214, 172, 86); GOLD_D = (160, 118, 52)
BROWN = (122, 90, 46); DBROWN = (58, 44, 31)
GREEN_L = (120, 210, 140); GREEN_M = (46, 132, 70); GREEN_D = (6, 48, 22)

def lerp(a, b, t): return tuple(int(round(a[i] + (b[i] - a[i]) * t)) for i in range(len(a)))
def vgrad(top, bottom):
    g = Image.linear_gradient("L").resize((S, S))
    return Image.composite(Image.new("RGBA", (S, S), bottom + (255,)), Image.new("RGBA", (S, S), top + (255,)), g)
def mask_from(fn):
    m = Image.new("L", (S, S), 0); fn(ImageDraw.Draw(m)); return m

class Layer:
    """Draw in 1024-unit coordinates; stored at 2x for smooth edges."""
    def __init__(s):
        s.im = Image.new("RGBA", (S * K, S * K), (0, 0, 0, 0)); s.d = ImageDraw.Draw(s.im)
    def _p(s, pts): return [(x * K, y * K) for x, y in pts]
    def poly(s, pts, fill, outline=None, ow=0):
        p = s._p(pts); s.d.polygon(p, fill=fill + (255,))
        if outline: s.d.line(p + [p[0], p[1]], fill=outline + (255,), width=int(ow * K), joint="curve"); [s.dot(q, ow / 2, outline) for q in pts]
    def dot(s, c, r, fill, outline=None, ow=0):
        R = r + (ow / 2 if outline else 0)
        if outline: s.d.ellipse((c[0] * K - R * K, c[1] * K - R * K, c[0] * K + R * K, c[1] * K + R * K), fill=outline + (255,))
        s.d.ellipse((c[0] * K - r * K, c[1] * K - r * K, c[0] * K + r * K, c[1] * K + r * K), fill=fill + (255,))
    def line(s, a, b, col, w):
        s.d.line(s._p([a, b]), fill=col + (255,), width=int(w * K)); s.dot(a, w / 2, col); s.dot(b, w / 2, col)
    def ring(s, c, r, w, col):
        s.d.ellipse((c[0] * K - r * K, c[1] * K - r * K, c[0] * K + r * K, c[1] * K + r * K), outline=col + (255,), width=int(w * K))

def rrect(c, along, length, width, ofs=0):
    """rotated rectangle polygon centred c, long axis direction `along`."""
    ux, uy = along; n = math.hypot(ux, uy); ux, uy = ux / n, uy / n; nx, ny = -uy, ux
    cx, cy = c[0] + ux * ofs, c[1] + uy * ofs
    h, w = length / 2, width / 2
    return [(cx - ux * h + nx * w, cy - uy * h + ny * w), (cx + ux * h + nx * w, cy + uy * h + ny * w),
            (cx + ux * h - nx * w, cy + uy * h - ny * w), (cx - ux * h - nx * w, cy - uy * h - ny * w)]

def pencil(L, tip, ang, length=380, hw=58, o=14):
    """Pencil with its point at `tip`; the body extends from the tip in direction ang (degrees, screen coords)."""
    dx, dy = math.cos(math.radians(ang)), math.sin(math.radians(ang)); nx, ny = -dy, dx
    P = lambda t, w: (tip[0] + dx * t + nx * w, tip[1] + dy * t + ny * w)
    nib, cap, fer = 150, 70, 46
    L.poly([P(-o * 0.9, 0), P(nib, hw + o), P(length + o, hw + o), P(length + o, -(hw + o)), P(nib, -(hw + o))], INK)
    L.poly([P(nib, hw), P(length - cap - fer, hw), P(length - cap - fer, -hw), P(nib, -hw)], PARCH)
    L.poly([P(nib, hw), P(length - cap - fer, hw), P(length - cap - fer, hw * 0.3), P(nib, hw * 0.3)], PARCH_D)
    L.poly([P(length - cap - fer, hw), P(length - cap, hw), P(length - cap, -hw), P(length - cap - fer, -hw)], GOLD2)
    L.poly([P(length - cap - fer, hw), P(length - cap - fer + 8, hw), P(length - cap - fer + 8, -hw), P(length - cap - fer, -hw)], INK)
    L.poly([P(length - cap, hw), P(length, hw), P(length, -hw), P(length - cap, -hw)], BROWN)
    k = (nib - o) / nib
    L.poly([P(o * 0.9, 0), P(nib - 4, hw * k), P(nib - 4, -hw * k)], (222, 204, 164))
    L.poly([P(o * 0.9, 0), P(nib - 4, hw * k), P(nib - 4, 0)], (176, 150, 100))
    g = 58
    L.poly([P(-o * 0.2, 0), P(g, hw * g / nib), P(g, -hw * g / nib)], INK)

def finish(L):
    pad, rad = 40, 190
    box = (pad, pad, S - pad, S - pad)
    img = Image.new("RGBA", (S, S), (0, 0, 0, 0))
    shadow = mask_from(lambda d: d.rounded_rectangle((pad + 6, pad + 22, S - pad + 6, S - pad + 22), rad, fill=170)).filter(ImageFilter.GaussianBlur(26))
    img.paste((0, 0, 0, 255), (0, 0), shadow)
    tile_mask = mask_from(lambda d: d.rounded_rectangle(box, rad, fill=255))
    img.paste(vgrad((46, 132, 70), (6, 48, 22)), (0, 0), tile_mask)
    rim_inner = mask_from(lambda d: d.rounded_rectangle((pad + 14, pad + 14, S - pad - 14, S - pad - 14), rad - 14, fill=255))
    img.paste(vgrad((120, 210, 140), (2, 26, 12)), (0, 0), ImageChops.subtract(tile_mask, rim_inner))
    art = L.im.resize((S, S), Image.LANCZOS)
    a = ImageChops.multiply(art.split()[3], rim_inner)
    sh = a.transform((S, S), Image.AFFINE, (1, 0, -6, 0, 1, -14)).filter(ImageFilter.GaussianBlur(14)).point(lambda v: int(v * 0.6))
    img.paste((0, 20, 8, 255), (0, 0), sh)
    clip = Image.new("RGBA", (S, S), (0, 0, 0, 0)); clip.paste(art, (0, 0), a)
    img = Image.alpha_composite(img, clip)
    gloss = mask_from(lambda d: d.ellipse((pad - 160, pad - 520, S - pad + 160, S * 0.44), fill=255)).filter(ImageFilter.GaussianBlur(10))
    gloss = ImageChops.multiply(gloss, rim_inner)
    glow = Image.new("RGBA", (S, S), (0, 0, 0, 0)); glow.paste(vgrad((255, 255, 255), (255, 255, 255)), (0, 0), gloss.point(lambda v: int(v * 0.14)))
    img = Image.alpha_composite(img, glow)
    img.save(out_png)
    img.save(out_ico, sizes=[(256, 256), (128, 128), (64, 64), (48, 48), (40, 40), (32, 32), (24, 24), (20, 20), (16, 16)])
    print("ok")

L = Layer()
# Option 5: "MS" monogram on a round parchment badge with ornamental rings
c = (512, 512)
L.dot(c, 400, GOLD, INK, 14)
L.dot(c, 360, PARCH, INK, 10)
L.ring(c, 322, 12, BROWN)
for a in (0, 90, 180, 270):
    p = (c[0] + 381 * math.cos(math.radians(a)), c[1] + 381 * math.sin(math.radians(a)))
    L.poly([(p[0] - 22, p[1]), (p[0], p[1] - 22), (p[0] + 22, p[1]), (p[0], p[1] + 22)], GREEN_D)
font = ImageFont.truetype("C:/Windows/Fonts/georgiab.ttf", 340 * K)
L.d.text((c[0] * K + 8 * K, 480 * K + 10 * K), "MS", font=font, fill=GOLD2 + (255,), anchor="mm")
L.d.text((c[0] * K, 480 * K), "MS", font=font, fill=(10, 62, 30, 255), anchor="mm")
L.line((300, 690), (724, 690), BROWN, 14)
L.poly([(512 - 26, 690), (512, 664), (512 + 26, 690), (512, 716)], GREEN_D)
finish(L)
