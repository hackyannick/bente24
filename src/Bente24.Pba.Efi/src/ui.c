/* Bibi PBA – Bildschirmaufbau im Stil des Bente24-Webportals */
#include "ui.h"
#include "font_data.h"

#define C_BG       RGB(0xf4, 0xf6, 0xfa)
#define C_CARD     RGB(0xff, 0xff, 0xff)
#define C_TEXT     RGB(0x0f, 0x17, 0x2a)
#define C_MUTED    RGB(0x64, 0x74, 0x8b)
#define C_BORDER   RGB(0xcb, 0xd5, 0xe1)
#define C_ACCENT   RGB(0x25, 0x63, 0xeb)
#define C_ACCENT_L RGB(0xdb, 0xea, 0xfe)
#define C_ERROR    RGB(0xdc, 0x26, 0x26)
#define C_ERROR_L  RGB(0xfe, 0xe2, 0xe2)
#define C_WARN     RGB(0xb4, 0x53, 0x09)
#define C_WARN_L   RGB(0xfe, 0xf3, 0xc7)
#define C_OK       RGB(0x15, 0x80, 0x3d)
#define C_OK_L     RGB(0xdc, 0xfc, 0xe7)
#define C_FIELD    RGB(0xf8, 0xfa, 0xfc)

typedef struct {
    int s2;  /* 1 = großer Satz (1,5x) */
    const pba_font *small, *text, *bold, *title;
} theme;

static int S(const theme *t, int v) { return t->s2 ? v * 3 / 2 : v; }

static void fmt_int(char *out, int v)
{
    char tmp[12]; int n = 0;
    if (v < 0) v = 0;
    do { tmp[n++] = (char)('0' + v % 10); v /= 10; } while (v);
    for (int i = 0; i < n; i++) out[i] = tmp[n - 1 - i];
    out[n] = 0;
}

static void str_cat(char *dst, int cap, const char *src)
{
    int n = 0; while (dst[n]) n++;
    while (*src && n + 1 < cap) dst[n++] = *src++;
    dst[n] = 0;
}

static void logo(canvas *c, const theme *t, int x, int y, int size)
{
    gfx_round_rect(c, x, y, size, size, size / 4, C_ACCENT, 255);
    /* Schloss-Symbol */
    int bw = size * 9 / 20, bh = size * 7 / 20, bx = x + (size - bw) / 2, by = y + size * 9 / 20;
    int sw = size * 6 / 20, sh = size * 6 / 20, sx = x + (size - sw) / 2, sy = by - sh + size / 20;
    gfx_round_rect(c, sx, sy, sw, sh + size / 10, sw / 2, RGB(255, 255, 255), 255);
    int th = size / 16 + 1;
    gfx_round_rect(c, sx + th, sy + th, sw - 2 * th, sh + size / 10, (sw - 2 * th) / 2, C_ACCENT, 255);
    gfx_round_rect(c, bx, by, bw, bh, size / 14, RGB(255, 255, 255), 255);
    gfx_round_rect(c, x + size / 2 - size / 32 - 1, by + bh / 3, size / 16 + 2, bh / 3, 2, C_ACCENT, 255);
    (void)t;
}

static void field(canvas *c, const theme *t, int x, int y, int w, int h, const char *label,
                  const uint16_t *txt, int len, int bullets, int focused, int enabled)
{
    gfx_text(c, t->bold, x, y, label, C_TEXT);
    int fy = y + gfx_line_height(t->bold) + S(t, 6);
    int bw = focused ? S(t, 2) : 1;
    if (focused) gfx_round_rect(c, x - S(t, 4), fy - S(t, 4), w + S(t, 8), h + S(t, 8), S(t, 11), C_ACCENT, 45);
    gfx_round_rect(c, x, fy, w, h, S(t, 8), focused ? C_ACCENT : C_BORDER, 255);
    gfx_round_rect(c, x + bw, fy + bw, w - 2 * bw, h - 2 * bw, S(t, 8) - bw, enabled ? C_CARD : C_FIELD, 255);
    int pad = S(t, 12), avail = w - 2 * pad - S(t, 4);
    int ty = fy + (h - gfx_line_height(t->text)) / 2;
    int tx = x + pad, cursor_x;
    if (bullets) {
        uint16_t b[UI_FIELD_MAX]; int n = len > UI_FIELD_MAX ? UI_FIELD_MAX : len;
        for (int i = 0; i < n; i++) b[i] = 0x2022;
        int start = 0;
        while (start < n && gfx_text16_width(t->text, b + start, n - start) > avail) start++;
        cursor_x = tx + gfx_text16(c, t->text, tx, ty, b + start, n - start, C_TEXT);
    } else {
        int start = 0;
        while (start < len && gfx_text16_width(t->text, txt + start, len - start) > avail) start++;
        cursor_x = tx + gfx_text16(c, t->text, tx, ty, txt + start, len - start, C_TEXT);
    }
    if (focused && enabled)
        gfx_fill(c, cursor_x + 1, ty + S(t, 2), S(t, 2), gfx_line_height(t->text) - S(t, 4), C_ACCENT);
}

static void badge(canvas *c, const theme *t, int x, int y, int w, enum ui_status st, const char *text)
{
    uint32_t fg = C_ACCENT, bg = C_ACCENT_L;
    if (st == ST_ERROR) { fg = C_ERROR; bg = C_ERROR_L; }
    else if (st == ST_WARN) { fg = C_WARN; bg = C_WARN_L; }
    else if (st == ST_OK) { fg = C_OK; bg = C_OK_L; }
    int lh = gfx_line_height(t->text);
    int lines = gfx_text_wrapped(0, t->text, 0, 0, w - S(t, 24), text, fg, 3) / lh;
    int h = lines * lh + S(t, 16);
    gfx_round_rect(c, x, y, w, h, S(t, 8), bg, 255);
    gfx_text_wrapped(c, t->text, x + S(t, 12), y + S(t, 8), w - S(t, 24), text, fg, 3);
}

static void footer(canvas *c, const theme *t, const ui_state *s)
{
    int fh = S(t, 44), y = c->h - fh;
    gfx_fill(c, 0, y, c->w, fh, C_CARD);
    gfx_fill(c, 0, y, c->w, 1, RGB(0xe2, 0xe8, 0xf0));
    int ty = y + (fh - gfx_line_height(t->small)) / 2, x = S(t, 24);
    if (s->screen == UI_LOGIN) {
        x += gfx_text(c, t->small, x, ty, s->layout_de ? "F2: Tastatur DE/US (aktuell: DE)" : "F2: Tastatur DE/US (aktuell: US)", C_MUTED) + S(t, 28);
        x += gfx_text(c, t->small, x, ty, "Enter: Anmelden", C_MUTED) + S(t, 28);
        x += gfx_text(c, t->small, x, ty, "Tab: Feld wechseln", C_MUTED) + S(t, 28);
    }
    if (s->screen != UI_SUCCESS) {
        x += gfx_text(c, t->small, x, ty, "F10: Neustart", C_MUTED) + S(t, 28);
        gfx_text(c, t->small, x, ty, "F12: Ausschalten", C_MUTED);
    }
    const char *brand = "Bibi Endpoint Protection";
    int bw = gfx_text_width(t->bold, brand);
    gfx_text(c, t->bold, c->w - bw - S(t, 24), y + (fh - gfx_line_height(t->bold)) / 2, brand, C_ACCENT);
}

void ui_render(canvas *c, const ui_state *s, ui_rect *dirty)
{
    theme t;
    t.s2 = c->h >= 1000 && c->w >= 1600;
    t.small = t.s2 ? &font_small_2 : &font_small_1;
    t.text  = t.s2 ? &font_text_2  : &font_text_1;
    t.bold  = t.s2 ? &font_bold_2  : &font_bold_1;
    t.title = t.s2 ? &font_title_2 : &font_title_1;

    gfx_fill(c, 0, 0, c->w, c->h, C_BG);

    /* Kopfzeile: Logo + Organisation */
    int ls = S(&t, 40);
    logo(c, &t, S(&t, 24), S(&t, 20), ls);
    const char *org = (s->org && s->org[0]) ? s->org : "Bibi Endpoint Protection";
    gfx_text(c, t.bold, S(&t, 24) + ls + S(&t, 14), S(&t, 20) + (ls - gfx_line_height(t.bold)) / 2, org, C_TEXT);

    footer(c, &t, s);

    /* Karte */
    int cw = S(&t, 600);
    if (cw > c->w - S(&t, 32)) cw = c->w - S(&t, 32);
    int pad = S(&t, 36), inner = cw - 2 * pad;
    int lh_text = gfx_line_height(t.text), lh_bold = gfx_line_height(t.bold), lh_title = gfx_line_height(t.title);
    int fieldh = S(&t, 46);
    const char *login_title = "Anmeldung vor dem Systemstart";
    int title_h = gfx_text_wrapped(0, t.title, 0, 0, inner,
        s->screen == UI_LOGIN ? login_title : (s->headline ? s->headline : ""), 0, 2);
    int ch;
    (void)lh_title;
    if (s->screen == UI_LOGIN) {
        int msgh = (s->msg && s->msg[0]) ? gfx_text_wrapped(0, t.text, 0, 0, inner, s->msg, 0, 3) + S(&t, 18) : 0;
        ch = pad + title_h + S(&t, 8) + msgh + S(&t, 10)
           + 2 * (lh_bold + S(&t, 6) + fieldh + S(&t, 18))
           + S(&t, 4) + fieldh               /* Schaltfläche */
           + S(&t, 18) + 2 * lh_text + S(&t, 26) /* Statusbereich */
           + pad;
    } else {
        int bh = s->body ? gfx_text_wrapped(0, t.text, 0, 0, inner, s->body, 0, 8) : 0;
        ch = pad + S(&t, 56) + S(&t, 20) + title_h + S(&t, 12) + bh + S(&t, 24) + lh_text + pad;
    }
    int cx = (c->w - cw) / 2;
    int avail_h = c->h - S(&t, 44) - S(&t, 80);
    int cy = S(&t, 80) + (avail_h - ch) / 2;
    if (cy < S(&t, 72)) cy = S(&t, 72);

    gfx_shadow(c, cx, cy, cw, ch, S(&t, 16), S(&t, 14), 26);
    gfx_round_rect(c, cx, cy, cw, ch, S(&t, 16), C_CARD, 255);
    if (dirty) { dirty->x = cx - S(&t, 4); dirty->y = cy - S(&t, 4); dirty->w = cw + S(&t, 8); dirty->h = ch + S(&t, 8); }

    int x = cx + pad, y = cy + pad;
    if (s->screen != UI_LOGIN) {
        /* Hinweis-/Fehlerseite */
        uint32_t ic = s->screen == UI_FATAL ? C_ERROR : (s->screen == UI_SUCCESS ? C_OK : C_WARN);
        uint32_t icl = s->screen == UI_FATAL ? C_ERROR_L : (s->screen == UI_SUCCESS ? C_OK_L : C_WARN_L);
        int is = S(&t, 56);
        gfx_round_rect(c, x, y, is, is, is / 2, icl, 255);
        const char *sym = s->screen == UI_SUCCESS ? "✓" : "!";
        if (s->screen == UI_SUCCESS) sym = "OK";
        int sw = gfx_text_width(t.title, sym);
        gfx_text(c, t.title, x + (is - sw) / 2, y + (is - lh_title) / 2, sym, ic);
        y += is + S(&t, 20);
        y += gfx_text_wrapped(c, t.title, x, y, inner, s->headline ? s->headline : "", C_TEXT, 2);
        y += S(&t, 12);
        if (s->body) y += gfx_text_wrapped(c, t.text, x, y, inner, s->body, C_MUTED, 8);
        y += S(&t, 24);
        if (s->screen == UI_MESSAGE && s->countdown > 0) {
            char line[96] = "Weiter in "; char n[12]; fmt_int(n, s->countdown);
            str_cat(line, sizeof line, n); str_cat(line, sizeof line, " Sekunden …  (Enter: sofort)");
            gfx_text(c, t.text, x, y, line, C_ACCENT);
        } else if (s->screen == UI_FATAL) {
            gfx_text(c, t.text, x, y, "F10: Neustart  ·  F12: Ausschalten", C_ACCENT);
        } else if (s->screen == UI_SUCCESS) {
            gfx_text(c, t.text, x, y, "Windows wird gestartet …", C_ACCENT);
        }
        return;
    }

    y += gfx_text_wrapped(c, t.title, x, y, inner, login_title, C_TEXT, 2);
    y += S(&t, 8);
    if (s->msg && s->msg[0]) {
        y += gfx_text_wrapped(c, t.text, x, y, inner, s->msg, C_MUTED, 3);
        y += S(&t, 18);
    }
    y += S(&t, 10);
    int locked = s->lockout_seconds > 0;
    field(c, &t, x, y, inner, fieldh, "Benutzername", s->user, s->user_len, 0, s->focus == 0 && !s->busy && !locked, !locked);
    y += lh_bold + S(&t, 6) + fieldh + S(&t, 18);
    field(c, &t, x, y, inner, fieldh, "Passwort", 0, s->pass_len, 1, s->focus == 1 && !s->busy && !locked, !locked);
    y += lh_bold + S(&t, 6) + fieldh + S(&t, 18);

    /* Schaltfläche */
    y += S(&t, 4);
    uint32_t btn = (s->busy || locked) ? RGB(0x93, 0xb4, 0xf5) : C_ACCENT;
    gfx_round_rect(c, x, y, inner, fieldh, S(&t, 8), btn, 255);
    const char *bt = s->busy ? "Prüfe …" : "Anmelden";
    int btw = gfx_text_width(t.bold, bt);
    gfx_text(c, t.bold, x + (inner - btw) / 2, y + (fieldh - lh_bold) / 2, bt, RGB(255, 255, 255));
    y += fieldh + S(&t, 18);

    /* Status: Sperre > Fehlermeldung > Feststelltaste */
    if (locked) {
        char line[160] = "Zu viele Fehlversuche – bitte warten: ";
        char m[12], sec[12];
        fmt_int(m, s->lockout_seconds / 60);
        int ss = s->lockout_seconds % 60;
        sec[0] = (char)('0' + ss / 10); sec[1] = (char)('0' + ss % 10); sec[2] = 0;
        str_cat(line, sizeof line, m); str_cat(line, sizeof line, ":"); str_cat(line, sizeof line, sec);
        badge(c, &t, x, y, inner, ST_ERROR, line);
    } else if (s->status != ST_NONE && s->status_text[0]) {
        badge(c, &t, x, y, inner, s->status, s->status_text);
    } else if (s->caps == 1) {
        badge(c, &t, x, y, inner, ST_WARN, "Feststelltaste ist aktiv.");
    } else if (s->failed > 0) {
        char line[96] = "Fehlversuche: "; char n[12];
        fmt_int(n, s->failed); str_cat(line, sizeof line, n);
        str_cat(line, sizeof line, " von "); fmt_int(n, s->maxfail); str_cat(line, sizeof line, n);
        gfx_text(c, t.small, x, y, line, C_MUTED);
    }
    if (!locked && s->caps == 1 && s->status != ST_NONE) {
        int bw = gfx_text_width(t.small, "Feststelltaste aktiv");
        gfx_text(c, t.small, x + inner - bw, cy + pad + lh_title - gfx_line_height(t.small), "Feststelltaste aktiv", C_WARN);
    }
}
