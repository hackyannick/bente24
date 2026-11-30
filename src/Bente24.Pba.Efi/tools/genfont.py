#!/usr/bin/env python3
"""Erzeugt src/font_data.h: Alpha-Glyphenatlanten (Anti-Aliasing) aus DejaVu Sans für die Bibi PBA.

DejaVu-Fonts: Bitstream Vera / DejaVu-Lizenz (freie Weitergabe und Einbettung erlaubt).
Aufruf: python3 tools/genfont.py [--fontdir /usr/share/fonts/truetype/dejavu] [--out src/font_data.h]
"""
import argparse, os
from PIL import Image, ImageDraw, ImageFont

CHARS = [chr(c) for c in range(0x20, 0x7F)] + list(
    "ÄÖÜäöüß€§°´…•–·"
    "âêîôûÂÊÎÔÛáéíóúÁÉÍÓÚàèìòùÀÈÌÒÙ")

# (C-Name, Datei, Pixelgröße) – Satz 1x und 1,5x (für Auflösungen ab ~1000 px Höhe)
FONTS = [
    ("font_small_1",  "DejaVuSans.ttf",      14),
    ("font_text_1",   "DejaVuSans.ttf",      18),
    ("font_bold_1",   "DejaVuSans-Bold.ttf", 18),
    ("font_title_1",  "DejaVuSans-Bold.ttf", 26),
    ("font_small_2",  "DejaVuSans.ttf",      21),
    ("font_text_2",   "DejaVuSans.ttf",      27),
    ("font_bold_2",   "DejaVuSans-Bold.ttf", 27),
    ("font_title_2",  "DejaVuSans-Bold.ttf", 39),
]

def render(path, size):
    f = ImageFont.truetype(path, size)
    ascent, descent = f.getmetrics()
    glyphs, data = [], bytearray()
    for ch in sorted(set(CHARS), key=ord):
        adv = int(round(f.getlength(ch)))
        l, t, r, b = f.getbbox(ch)  # relativ zum Ursprung oben links (Anker "la")
        w, h = max(0, r - l), max(0, b - t)
        if w and h:
            img = Image.new("L", (w, h), 0)
            ImageDraw.Draw(img).text((-l, -t), ch, font=f, fill=255)
            px = img.tobytes()
        else:
            px = b""
        glyphs.append((ord(ch), l, t, w, h, adv, len(data)))
        data += px
    return ascent, descent, glyphs, data

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--fontdir", default="/usr/share/fonts/truetype/dejavu")
    ap.add_argument("--out", default=os.path.join(os.path.dirname(__file__), "..", "src", "font_data.h"))
    a = ap.parse_args()
    out = ["/* Automatisch erzeugt von tools/genfont.py – nicht von Hand bearbeiten.",
           " * Glyphen: DejaVu Sans / DejaVu Sans Bold (Bitstream-Vera-/DejaVu-Lizenz). */",
           "#ifndef BIBI_FONT_DATA_H", "#define BIBI_FONT_DATA_H", '#include "font.h"', ""]
    for name, fname, size in FONTS:
        asc, desc, glyphs, data = render(os.path.join(a.fontdir, fname), size)
        out.append("static const uint8_t %s_px[%d] = {" % (name, max(1, len(data))))
        row = []
        for i, v in enumerate(data or b"\0"):
            row.append(str(v))
            if len(row) == 32:
                out.append("  " + ",".join(row) + ","); row = []
        if row: out.append("  " + ",".join(row) + ",")
        out.append("};")
        out.append("static const pba_glyph %s_gl[%d] = {" % (name, len(glyphs)))
        for cp, l, t, w, h, adv, off in glyphs:
            out.append("  {0x%04X,%d,%d,%d,%d,%d,%d}," % (cp, l, t, w, h, adv, off))
        out.append("};")
        out.append("static const pba_font %s = { %d, %d, %d, %s_gl, %s_px };" % (name, asc, desc, len(glyphs), name, name))
        out.append("")
    out.append("#endif")
    with open(a.out, "w", encoding="utf-8") as fh:
        fh.write("\n".join(out) + "\n")
    print("geschrieben:", os.path.normpath(a.out))

if __name__ == "__main__":
    main()
