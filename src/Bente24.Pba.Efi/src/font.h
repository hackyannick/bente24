/* Bibi PBA – Glyphenformat (siehe tools/genfont.py) */
#ifndef BIBI_FONT_H
#define BIBI_FONT_H
#include <stdint.h>

typedef struct {
    uint16_t cp;        /* Unicode-Codepoint */
    int16_t  x, y;      /* Versatz der Bitmap relativ zu (Stiftposition, Zeilenoberkante) */
    uint16_t w, h;      /* Bitmapgröße */
    uint16_t adv;       /* Vorschub */
    uint32_t off;       /* Offset in px[] */
} pba_glyph;

typedef struct {
    int ascent, descent;
    int count;
    const pba_glyph *glyphs;   /* nach cp sortiert */
    const uint8_t *px;         /* Alpha 0..255 */
} pba_font;
#endif
