/* Bibi PBA – Bildschirmaufbau (unabhängig von UEFI, auch auf dem Host renderbar) */
#ifndef BIBI_UI_H
#define BIBI_UI_H
#include <stdint.h>
#include "gfx.h"

#define UI_FIELD_MAX 128

enum ui_screen { UI_LOGIN = 0, UI_MESSAGE = 1, UI_FATAL = 2, UI_SUCCESS = 3 };
enum ui_status { ST_NONE = 0, ST_INFO = 1, ST_ERROR = 2, ST_WARN = 3, ST_OK = 4 };

typedef struct {
    enum ui_screen screen;
    const char *org;            /* UTF-8 */
    const char *msg;            /* UTF-8 */
    uint16_t user[UI_FIELD_MAX]; int user_len;
    int pass_len;               /* nur Länge – Passwortzeichen werden nie gezeichnet */
    int focus;                  /* 0 = Benutzer, 1 = Passwort */
    int caps;                   /* Feststelltaste aktiv: 1, unbekannt: -1 */
    int layout_de;
    int busy;                   /* "Prüfe …" */
    int lockout_seconds;        /* > 0: Sperre läuft */
    int failed, maxfail;
    enum ui_status status;
    char status_text[256];
    const char *headline;       /* für UI_MESSAGE / UI_FATAL */
    const char *body;
    int countdown;              /* UI_MESSAGE: Sekunden bis zum Weiterstart */
} ui_state;

typedef struct { int x, y, w, h; } ui_rect;

/* Zeichnet den kompletten Bildschirm. dirty = Bereich, der sich bei Eingaben ändert (Karte). */
void ui_render(canvas *c, const ui_state *s, ui_rect *dirty);
#endif
