/* Bibi PBA – Tastaturbelegung: Firmware liefert Zeichen nach US-Layout, wir übersetzen nach Deutsch (T1). */
#ifndef BIBI_KEYMAP_H
#define BIBI_KEYMAP_H
#include <stdint.h>

typedef struct {
    int      layout_de;   /* 1 = Deutsch, 0 = US */
    uint16_t dead;        /* anstehende Tottaste (^ ´ `) oder 0 */
} pba_keymap;

void pba_keymap_init(pba_keymap *km, int layout_de);

/*
 * Übersetzt ein von der Firmware (US-Layout) gemeldetes Zeichen.
 * altgr = rechte Alt-Taste gedrückt. Schreibt 0..2 Zeichen nach out, Rückgabe = Anzahl.
 * Tottasten (^ ´ `) liefern zunächst 0 Zeichen und werden mit dem nächsten Zeichen kombiniert –
 * wie unter Windows (z.B. "^" + Leertaste = "^", "´" + "e" = "é", "^" + "x" = "^x").
 */
int pba_keymap_translate(pba_keymap *km, uint16_t us_char, int altgr, uint16_t out[2]);

/* Anstehende Tottaste verwerfen bzw. als Zeichen ausgeben (z.B. bei Enter). */
int pba_keymap_flush(pba_keymap *km, uint16_t out[1]);
#endif
