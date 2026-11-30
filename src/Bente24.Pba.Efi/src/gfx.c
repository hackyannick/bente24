/* Bibi PBA – Software-Rendering */
#include "gfx.h"
#include "users.h"   /* pba_utf8_next */

static inline uint32_t blend(uint32_t dst, uint32_t src, int a)
{
    if (a <= 0) return dst;
    if (a >= 255) return src;
    uint32_t ia = (uint32_t)(255 - a), ua = (uint32_t)a;
    uint32_t r = (((src >> 16) & 0xFF) * ua + ((dst >> 16) & 0xFF) * ia + 127) / 255;
    uint32_t g = (((src >> 8) & 0xFF) * ua + ((dst >> 8) & 0xFF) * ia + 127) / 255;
    uint32_t b = ((src & 0xFF) * ua + (dst & 0xFF) * ia + 127) / 255;
    return (r << 16) | (g << 8) | b;
}

static inline void put(canvas *c, int x, int y, uint32_t color, int a)
{
    if (x < 0 || y < 0 || x >= c->w || y >= c->h) return;
    uint32_t *p = &c->px[y * c->w + x];
    *p = blend(*p, color, a);
}

void gfx_fill(canvas *c, int x, int y, int w, int h, uint32_t color)
{
    int x0 = x < 0 ? 0 : x, y0 = y < 0 ? 0 : y;
    int x1 = x + w > c->w ? c->w : x + w, y1 = y + h > c->h ? c->h : y + h;
    for (int yy = y0; yy < y1; yy++) {
        uint32_t *row = &c->px[yy * c->w];
        for (int xx = x0; xx < x1; xx++) row[xx] = color;
    }
}

void gfx_fill_alpha(canvas *c, int x, int y, int w, int h, uint32_t color, int alpha)
{
    int x0 = x < 0 ? 0 : x, y0 = y < 0 ? 0 : y;
    int x1 = x + w > c->w ? c->w : x + w, y1 = y + h > c->h ? c->h : y + h;
    for (int yy = y0; yy < y1; yy++)
        for (int xx = x0; xx < x1; xx++) put(c, xx, yy, color, alpha);
}

/* ganzzahlige Wurzel */
static int isqrt(int v)
{
    if (v <= 0) return 0;
    int r = 0, b = 1 << 30;
    while (b > v) b >>= 2;
    while (b) { if (v >= r + b) { v -= r + b; r = (r >> 1) + b; } else r >>= 1; b >>= 2; }
    return r;
}

/* Abdeckung (0..255) eines Pixels im Eckkreis; Abstand in 1/16 Pixel */
static int corner_cov(int dx, int dy, int r)
{
    /* Pixelmittelpunkt relativ zum Kreismittelpunkt, Auflösung 1/16 */
    int fx = dx * 16 + 8, fy = dy * 16 + 8, fr = r * 16;
    int d = isqrt(fx * fx + fy * fy);
    if (d <= fr - 8) return 255;
    if (d >= fr + 8) return 0;
    return (fr + 8 - d) * 255 / 16;
}

void gfx_round_rect(canvas *c, int x, int y, int w, int h, int r, uint32_t color, int alpha)
{
    if (w <= 0 || h <= 0) return;
    if (r * 2 > w) r = w / 2;
    if (r * 2 > h) r = h / 2;
    for (int yy = 0; yy < h; yy++) {
        int py = y + yy;
        if (py < 0 || py >= c->h) continue;
        for (int xx = 0; xx < w; xx++) {
            int cov = 255;
            int cx = -1, cy = -1;
            if (xx < r) cx = r - 1 - xx; else if (xx >= w - r) cx = xx - (w - r);
            if (yy < r) cy = r - 1 - yy; else if (yy >= h - r) cy = yy - (h - r);
            if (cx >= 0 && cy >= 0) cov = corner_cov(cx, cy, r);
            if (cov) put(c, x + xx, py, color, cov * alpha / 255);
        }
    }
}

void gfx_shadow(canvas *c, int x, int y, int w, int h, int r, int spread, int alpha)
{
    for (int i = spread; i > 0; i--) {
        int a = alpha * (spread - i + 1) / (spread * spread / 2 + 1);
        if (a < 1) a = 1;
        gfx_round_rect(c, x - i, y - i + spread / 3, w + 2 * i, h + 2 * i, r + i, RGB(15, 23, 42), a);
    }
}

static const pba_glyph *find_glyph(const pba_font *f, uint32_t cp)
{
    int lo = 0, hi = f->count - 1;
    while (lo <= hi) {
        int mid = (lo + hi) / 2;
        if (f->glyphs[mid].cp == cp) return &f->glyphs[mid];
        if (f->glyphs[mid].cp < cp) lo = mid + 1; else hi = mid - 1;
    }
    return 0;
}

static const pba_glyph *glyph_or_fallback(const pba_font *f, uint32_t cp)
{
    const pba_glyph *g = find_glyph(f, cp);
    if (!g) g = find_glyph(f, '?');
    return g;
}

static int draw_glyph(canvas *c, const pba_font *f, int x, int y, uint32_t cp, uint32_t color)
{
    const pba_glyph *g = glyph_or_fallback(f, cp);
    if (!g) return 0;
    const uint8_t *src = f->px + g->off;
    for (int yy = 0; yy < g->h; yy++)
        for (int xx = 0; xx < g->w; xx++) {
            int a = src[yy * g->w + xx];
            if (a) put(c, x + g->x + xx, y + g->y + yy, color, a);
        }
    return g->adv;
}

int gfx_line_height(const pba_font *f)
{
    return f->ascent + f->descent;
}

int gfx_text(canvas *c, const pba_font *f, int x, int y, const char *utf8, uint32_t color)
{
    int x0 = x;
    const char *p = utf8;
    uint32_t cp;
    while ((cp = pba_utf8_next(&p)) != 0) x += draw_glyph(c, f, x, y, cp, color);
    return x - x0;
}

int gfx_text_width(const pba_font *f, const char *utf8)
{
    int w = 0;
    const char *p = utf8;
    uint32_t cp;
    while ((cp = pba_utf8_next(&p)) != 0) {
        const pba_glyph *g = glyph_or_fallback(f, cp);
        if (g) w += g->adv;
    }
    return w;
}

int gfx_text16(canvas *c, const pba_font *f, int x, int y, const uint16_t *s, int n, uint32_t color)
{
    int x0 = x;
    for (int i = 0; i < n; i++) x += draw_glyph(c, f, x, y, s[i], color);
    return x - x0;
}

int gfx_text16_width(const pba_font *f, const uint16_t *s, int n)
{
    int w = 0;
    for (int i = 0; i < n; i++) {
        const pba_glyph *g = glyph_or_fallback(f, s[i]);
        if (g) w += g->adv;
    }
    return w;
}

int gfx_text_wrapped(canvas *c, const pba_font *f, int x, int y, int width, const char *utf8, uint32_t color, int max_lines)
{
    /* in Codepoints zerlegen */
    uint16_t cps[600];
    int n = 0;
    const char *p = utf8;
    uint32_t cp;
    while ((cp = pba_utf8_next(&p)) != 0 && n < 600) cps[n++] = (uint16_t)(cp > 0xFFFF ? 0xFFFD : cp);
    int lh = gfx_line_height(f), lines = 0, i = 0;
    while (i < n && lines < max_lines) {
        while (i < n && cps[i] == ' ') i++;
        int start = i, last_space = -1, wsum = 0, j = i;
        while (j < n && cps[j] != '\n') {
            const pba_glyph *g = glyph_or_fallback(f, cps[j]);
            int adv = g ? g->adv : 0;
            if (wsum + adv > width && j > start) break;
            if (cps[j] == ' ') last_space = j;
            wsum += adv; j++;
        }
        int end = j;
        if (j < n && cps[j] != '\n' && last_space > start) end = last_space;
        if (c) gfx_text16(c, f, x, y + lines * lh, cps + start, end - start, color);
        lines++;
        i = end;
        if (i < n && cps[i] == '\n') i++;
    }
    return lines * lh;
}
