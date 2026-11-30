/* Bibi PBA – Software-Rendering in einen 32-Bit-Puffer (Format = EFI_GRAPHICS_OUTPUT_BLT_PIXEL: B,G,R,X) */
#ifndef BIBI_GFX_H
#define BIBI_GFX_H
#include <stdint.h>
#include "font.h"

typedef struct {
    uint32_t *px;
    int w, h;
} canvas;

#define RGB(r,g,b) ((uint32_t)(((r) << 16) | ((g) << 8) | (b)))

void gfx_fill(canvas *c, int x, int y, int w, int h, uint32_t color);
void gfx_fill_alpha(canvas *c, int x, int y, int w, int h, uint32_t color, int alpha);
/* gefülltes, kantengeglättetes abgerundetes Rechteck */
void gfx_round_rect(canvas *c, int x, int y, int w, int h, int r, uint32_t color, int alpha);
/* weicher Schatten unter einem abgerundeten Rechteck */
void gfx_shadow(canvas *c, int x, int y, int w, int h, int r, int spread, int alpha);

/* Text (UTF-8). y = Oberkante der Zeile. Rückgabe: Breite in Pixeln. */
int gfx_text(canvas *c, const pba_font *f, int x, int y, const char *utf8, uint32_t color);
int gfx_text_width(const pba_font *f, const char *utf8);
/* Codepoint-Zeichenkette (UCS-2) */
int gfx_text16(canvas *c, const pba_font *f, int x, int y, const uint16_t *s, int n, uint32_t color);
int gfx_text16_width(const pba_font *f, const uint16_t *s, int n);
int gfx_line_height(const pba_font *f);
/* Zeilenumbruch an Wortgrenzen; zeichnet höchstens max_lines Zeilen; Rückgabe: benutzte Höhe */
int gfx_text_wrapped(canvas *c, const pba_font *f, int x, int y, int width, const char *utf8, uint32_t color, int max_lines);
#endif
