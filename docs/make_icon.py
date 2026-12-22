"""Draws the app icon: docs/images/icon.png (1024 px) and windows/app.ico. Needs Pillow."""
import math, os
from PIL import Image, ImageDraw, ImageFilter
here = os.path.dirname(os.path.abspath(__file__)); N = 1024; K = 2; M = N * K
def lerp(a, b, t): return tuple(round(x + (y - x) * t) for x, y in zip(a, b))
grad = Image.new('RGB', (M, M)); d = ImageDraw.Draw(grad)
for i in range(2 * M): d.line([(i, 0), (0, i)], fill=lerp((46, 92, 255), (20, 196, 186), i / (2 * M)), width=2)
mask = Image.new('L', (M, M)); m = 100 * K
ImageDraw.Draw(mask).rounded_rectangle([m, m, M - m, M - m], 185 * K, fill=255)
img = Image.new('RGBA', (M, M)); img.paste(grad, (0, 0), mask)
c = Image.new('L', (M, M)); d = ImageDraw.Draw(c)
def e(x, y, r): d.ellipse([(x - r) * K, (y - r) * K, (x + r) * K, (y + r) * K], fill=255)
e(352, 566, 118); e(512, 452, 172); e(690, 548, 136); d.rounded_rectangle([234 * K, 560 * K, 826 * K, 684 * K], 62 * K, fill=255)
sh = Image.new('RGBA', (M, M)); sh.paste((8, 30, 90, 90), (0, 18 * K), c); sh = sh.filter(ImageFilter.GaussianBlur(22 * K)); sh.putalpha(Image.composite(sh.getchannel('A'), Image.new('L', (M, M)), mask))
img = Image.alpha_composite(img, sh); img.paste((255, 255, 255, 255), (0, 0), c)
# two arrows, cut in the colours of the background
a = Image.new('L', (M, M)); d = ImageDraw.Draw(a); cx, cy, r, w = 528, 556, 92, 30
for s in (20, 200):
    d.arc([(cx - r) * K, (cy - r) * K, (cx + r) * K, (cy + r) * K], s, s + 118, fill=255, width=w * K)
    t = math.radians(s + 118); q = r - w / 2; px, py = cx + q * math.cos(t), cy + q * math.sin(t); tx, ty = -math.sin(t), math.cos(t); nx, ny = math.cos(t), math.sin(t); h = 38
    d.polygon([((px + nx * h) * K, (py + ny * h) * K), ((px - nx * h) * K, (py - ny * h) * K), ((px + tx * 60) * K, (py + ty * 60) * K)], fill=255)
img.paste(grad, (0, 0), a)
img = img.resize((N, N), Image.LANCZOS); img.save(os.path.join(here, 'images', 'icon.png'))
crop = img.crop((84, 84, N - 84, N - 84))  # Windows icons have no margin
crop.save(os.path.join(here, '..', 'windows', 'app.ico'), sizes=[(s, s) for s in (16, 20, 24, 32, 40, 48, 64, 128, 256)])
