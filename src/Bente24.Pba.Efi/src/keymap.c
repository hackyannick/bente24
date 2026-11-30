/* Bibi PBA – deutsche Tastaturbelegung */
#include "keymap.h"

void pba_keymap_init(pba_keymap *km, int layout_de)
{
    km->layout_de = layout_de;
    km->dead = 0;
}

static uint16_t map_de(uint16_t c)
{
    switch (c) {
    case 'y': return 'z';   case 'z': return 'y';
    case 'Y': return 'Z';   case 'Z': return 'Y';
    case '-': return 0x00DF; /* ß */
    case '=': return 0x00B4; /* ´ (tot) */
    case '[': return 0x00FC; /* ü */
    case ']': return '+';
    case ';': return 0x00F6; /* ö */
    case '\'': return 0x00E4; /* ä */
    case '`': return '^';    /* (tot) */
    case '\\': return '#';
    case '/': return '-';
    case '@': return '"';
    case '#': return 0x00A7; /* § */
    case '^': return '&';
    case '&': return '/';
    case '*': return '(';
    case '(': return ')';
    case ')': return '=';
    case '_': return '?';
    case '+': return '`';    /* (tot) */
    case '{': return 0x00DC; /* Ü */
    case '}': return '*';
    case ':': return 0x00D6; /* Ö */
    case '"': return 0x00C4; /* Ä */
    case '<': return ';';
    case '>': return ':';
    case '?': return '_';
    case '~': return 0x00B0; /* ° */
    case '|': return '\'';
    default: return c;
    }
}

static uint16_t map_altgr(uint16_t c)
{
    switch (c) {
    case 'q': case 'Q': return '@';
    case 'e': case 'E': return 0x20AC; /* € */
    case '7': return '{';
    case '8': return '[';
    case '9': return ']';
    case '0': return '}';
    case '-': return '\\';   /* AltGr + ß */
    case ']': return '~';    /* AltGr + + */
    case '<': case ',': return '|'; /* 102. Taste, falls als < gemeldet */
    default: return 0;
    }
}

static int is_dead(uint16_t c)
{
    return c == '^' || c == 0x00B4 || c == '`';
}

static uint16_t compose(uint16_t dead, uint16_t c)
{
    static const uint16_t base[] = { 'a','e','i','o','u','A','E','I','O','U' };
    static const uint16_t circ[] = { 0xE2,0xEA,0xEE,0xF4,0xFB,0xC2,0xCA,0xCE,0xD4,0xDB };
    static const uint16_t acut[] = { 0xE1,0xE9,0xED,0xF3,0xFA,0xC1,0xC9,0xCD,0xD3,0xDA };
    static const uint16_t grav[] = { 0xE0,0xE8,0xEC,0xF2,0xF9,0xC0,0xC8,0xCC,0xD2,0xD9 };
    for (int i = 0; i < 10; i++) {
        if (base[i] != c) continue;
        if (dead == '^') return circ[i];
        if (dead == 0x00B4) return acut[i];
        if (dead == '`') return grav[i];
    }
    return 0;
}

int pba_keymap_translate(pba_keymap *km, uint16_t us_char, int altgr, uint16_t out[2])
{
    uint16_t c;
    if (us_char == 0) return 0;
    if (!km->layout_de) {
        out[0] = us_char;
        return 1;
    }
    if (altgr) {
        c = map_altgr(us_char);
        if (c == 0) return 0;
    } else {
        c = map_de(us_char);
    }

    if (km->dead) {
        uint16_t d = km->dead;
        km->dead = 0;
        if (c == ' ') { out[0] = d; return 1; }
        if (!altgr && is_dead(c)) { out[0] = d; out[1] = c; return 2; }   /* zwei Tottasten: beide ausgeben */
        uint16_t comp = compose(d, c);
        if (comp) { out[0] = comp; return 1; }
        out[0] = d; out[1] = c;
        return 2;
    }
    if (!altgr && is_dead(c)) {
        km->dead = c;
        return 0;
    }
    out[0] = c;
    return 1;
}

int pba_keymap_flush(pba_keymap *km, uint16_t out[1])
{
    if (!km->dead) return 0;
    out[0] = km->dead;
    km->dead = 0;
    return 1;
}
