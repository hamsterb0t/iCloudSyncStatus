"""Builds the README pictures from the app's own --render output (invented files only).

python docs/make_pictures.py <folder with windows pictures> <folder with mac pictures>
"""
import os, sys
from PIL import Image, ImageDraw, ImageFilter, ImageFont

win, mac = sys.argv[1:3]
here = os.path.join(os.path.dirname(os.path.abspath(__file__)), 'images')
F = os.path.join(os.environ.get('WINDIR', 'C:/Windows'), 'Fonts')
font = lambda size, bold=False, ko=False: ImageFont.truetype(os.path.join(F, ('malgunbd.ttf' if bold else 'malgun.ttf') if ko else ('segoeuib.ttf' if bold else 'segoeui.ttf')), size)

def load(folder, name): return Image.open(os.path.join(folder, name + '.png')).convert('RGB')

def rounded(im, r):
    m = Image.new('L', (im.width * 2, im.height * 2), 0)
    ImageDraw.Draw(m).rounded_rectangle((0, 0, m.width - 1, m.height - 1), r * 2, fill=255)
    out = im.convert('RGBA'); out.putalpha(m.resize(im.size, Image.LANCZOS)); return out

def gradient(w, h, a, b, c):
    s = Image.new('RGB', (2, 2)); s.putdata([a, b, b, c]); return s.resize((w, h), Image.BICUBIC).convert('RGBA')

def place(bg, im, x, y, r=20):
    im = rounded(im, r)
    sh = Image.new('RGBA', bg.size, (0, 0, 0, 0)); sh.paste((8, 20, 50, 120), (x, y + 22), im.getchannel('A'))
    bg.alpha_composite(sh.filter(ImageFilter.GaussianBlur(30))); bg.alpha_composite(im, (x, y))

def fit(im, h): return im.resize((round(im.width * h / im.height), h), Image.LANCZOS)

TEXT = {'en': ('iCloud Sync Status', ['See what iCloud Drive', 'is really doing.'], ['Live status, speed and problems.', 'Repairs split file names.', 'Windows and macOS.']),
        'ko': ('iCloud Sync Status', ['iCloud Drive가 지금', '무엇을 하는지 한눈에.'], ['실시간 상태, 속도, 문제 해결', '맥 한글 파일명 자모 분리 복구', 'Windows · macOS'])}

def hero(lang, theme):
    dark = theme == 'dark'; ko = lang == 'ko'
    bg = gradient(2400, 1200, *(((16, 24, 48), (24, 44, 92), (20, 96, 168)) if dark else ((228, 240, 255), (188, 218, 255), (120, 180, 252))))
    d = ImageDraw.Draw(bg); ink = (255, 255, 255) if dark else (14, 32, 66); soft = (190, 208, 240) if dark else (52, 80, 128)
    ic = Image.open(os.path.join(here, 'icon.png')).convert('RGBA').resize((150, 150), Image.LANCZOS); bg.alpha_composite(ic, (130, 210))
    t, big, small = TEXT[lang]
    d.text((130, 400), t, font=font(50, True), fill=soft)
    for i, l in enumerate(big): d.text((126, 480 + i * 100), l, font=font(76 if ko else 82, True, ko), fill=ink)
    for i, l in enumerate(small): d.text((130, 730 + i * 58), l, font=font(38, False, ko), fill=soft)
    place(bg, fit(load(mac, 'mac-activity-%s-%s' % (theme, lang)), 960), 1720, 180)
    place(bg, fit(load(win, 'pending-%s-%s' % (theme, lang)), 1000), 1090, 100)
    bg.convert('RGB').resize((1600, 800), Image.LANCZOS).save(os.path.join(here, 'hero-%s-%s.png' % (lang, theme)), optimize=True)

def strip(lang, theme, out, items):
    dark = theme == 'dark'; h = 960; ims = [fit(i, h) for i in items]; gap = 70
    w = sum(i.width for i in ims) + gap * (len(ims) + 1)
    bg = gradient(w, h + 150, *(((20, 26, 44), (26, 36, 66), (28, 58, 108)) if dark else ((240, 246, 255), (222, 235, 255), (196, 219, 254))))
    x = gap
    for i in ims: place(bg, i, x, 60, 16); x += i.width + gap
    bg = bg.convert('RGB'); bg.resize((1600, round(bg.height * 1600 / bg.width)), Image.LANCZOS).save(os.path.join(here, '%s-%s-%s.png' % (out, lang, theme)), optimize=True)

for lang in ('en', 'ko'):
    for theme in ('light', 'dark'):
        hero(lang, theme); p = '-%s-%s' % (theme, lang)
        strip(lang, theme, 'windows', [load(win, n + p) for n in ('activity', 'pending', 'problems')])
        strip(lang, theme, 'mac', [load(mac, 'mac-' + n + p) for n in ('activity', 'pending', 'names')])
