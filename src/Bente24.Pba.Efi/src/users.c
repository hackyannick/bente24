/* Bibi PBA – users.dat Parser */
#include "users.h"
#include "crypto.h"

#define E_HEADER   -1
#define E_END      -2
#define E_USER     -3
#define E_NOUSERS  -4
#define E_TOOMANY  -5
#define E_SIZE     -6

const char *pba_parse_error(int code)
{
    switch (code) {
    case 0: return "ok";
    case E_HEADER: return "Kopfzeile fehlt";
    case E_END: return "Endmarke fehlt (Datei unvollständig)";
    case E_USER: return "ungültiger Benutzereintrag";
    case E_NOUSERS: return "keine Benutzer";
    case E_TOOMANY: return "zu viele Benutzer";
    case E_SIZE: return "Datei zu groß";
    default: return "unbekannter Fehler";
    }
}

static int hexval(char c)
{
    if (c >= '0' && c <= '9') return c - '0';
    if (c >= 'a' && c <= 'f') return c - 'a' + 10;
    if (c >= 'A' && c <= 'F') return c - 'A' + 10;
    return -1;
}

static int parse_hex(const char *s, size_t slen, uint8_t *out, size_t outlen)
{
    if (slen != outlen * 2) return -1;
    for (size_t i = 0; i < outlen; i++) {
        int a = hexval(s[2*i]), b = hexval(s[2*i+1]);
        if (a < 0 || b < 0) return -1;
        out[i] = (uint8_t)((a << 4) | b);
    }
    return 0;
}

static void copy_str(char *dst, size_t dstsz, const char *src, size_t n)
{
    if (dstsz == 0) return;
    if (n >= dstsz) {
        n = dstsz - 1;
        /* nicht mitten in einer UTF-8-Sequenz abschneiden */
        while (n > 0 && ((uint8_t)src[n] & 0xC0) == 0x80) n--;
    }
    for (size_t i = 0; i < n; i++) dst[i] = src[i];
    dst[n] = 0;
}

static int starts(const char *line, size_t len, const char *pfx)
{
    size_t i = 0;
    for (; pfx[i]; i++) if (i >= len || line[i] != pfx[i]) return 0;
    return 1;
}

static size_t cstrlen(const char *s) { size_t n = 0; while (s[n]) n++; return n; }

static uint32_t parse_uint(const char *s, size_t n, int *ok)
{
    uint64_t v = 0;
    *ok = n > 0 && n <= 9;
    for (size_t i = 0; i < n && *ok; i++) {
        if (s[i] < '0' || s[i] > '9') { *ok = 0; break; }
        v = v * 10 + (uint64_t)(s[i] - '0');
    }
    return (uint32_t)v;
}

int pba_parse(const uint8_t *data, size_t len, pba_config *cfg)
{
    const char *p = (const char *)data, *end = p + len;
    int line_no = 0, seen_end = 0;
    if (len > 1024 * 1024) return E_SIZE;
    for (size_t i = 0; i < sizeof(*cfg); i++) ((uint8_t *)cfg)[i] = 0;
    cfg->maxfail = 5;
    /* optionales UTF-8-BOM tolerieren */
    if (len >= 3 && (uint8_t)p[0] == 0xEF && (uint8_t)p[1] == 0xBB && (uint8_t)p[2] == 0xBF) p += 3;

    while (p < end && !seen_end) {
        const char *ls = p;
        while (p < end && *p != '\n') p++;
        size_t ll = (size_t)(p - ls);
        if (p < end) p++;
        if (ll > 0 && ls[ll-1] == '\r') ll--;
        line_no++;
        if (line_no == 1) {
            if (!(ll == 9 && starts(ls, ll, "BIBIPBA 1"))) return E_HEADER;
            continue;
        }
        if (ll == 0) continue;
        if (ll == 3 && starts(ls, ll, "end")) { seen_end = 1; break; }
        if (starts(ls, ll, "org=")) { copy_str(cfg->org, sizeof cfg->org, ls + 4, ll - 4); continue; }
        if (starts(ls, ll, "msg=")) { copy_str(cfg->msg, sizeof cfg->msg, ls + 4, ll - 4); continue; }
        if (starts(ls, ll, "maxfail=")) {
            int ok; uint32_t v = parse_uint(ls + 8, ll - 8, &ok);
            if (ok && v >= 1 && v <= 100) cfg->maxfail = v;
            continue;
        }
        if (starts(ls, ll, "user=")) {
            const char *f[5]; size_t fl[5]; int nf = 0;
            const char *q = ls + 5, *qe = ls + ll;
            f[0] = q;
            while (q < qe && nf < 5) {
                if (*q == '\t') { fl[nf] = (size_t)(q - f[nf]); nf++; if (nf < 5) f[nf] = q + 1; }
                q++;
            }
            if (nf != 4) return E_USER;  /* genau 4 Tabs -> 5 Felder */
            fl[4] = (size_t)(qe - f[4]);
            if (cfg->count >= PBA_MAX_USERS) return E_TOOMANY;
            pba_user *u = &cfg->users[cfg->count];
            if (fl[0] == 0 || fl[0] >= PBA_NAME_MAX) return E_USER;
            copy_str(u->name, sizeof u->name, f[0], fl[0]);
            copy_str(u->display, sizeof u->display, f[1], fl[1]);
            int ok; u->iterations = parse_uint(f[2], fl[2], &ok);
            if (!ok || u->iterations < 1 || u->iterations > 10000000) return E_USER;
            if (parse_hex(f[3], fl[3], u->salt, 16) != 0) return E_USER;
            if (parse_hex(f[4], fl[4], u->hash, 32) != 0) return E_USER;
            /* gespeicherte Namen zur Sicherheit erneut normalisieren */
            char tmp[PBA_NAME_MAX];
            pba_normalize_user(u->name, tmp, sizeof tmp);
            copy_str(u->name, sizeof u->name, tmp, cstrlen(tmp));
            cfg->count++;
            continue;
        }
        /* unbekannte Schlüssel ignorieren (Vorwärtskompatibilität) */
    }
    if (line_no == 0) return E_HEADER;
    if (!seen_end) return E_END;
    if (cfg->count == 0) return E_NOUSERS;
    return 0;
}

void pba_normalize_user(const char *in, char *out, size_t outsz)
{
    const char *s = in, *e;
    size_t n = cstrlen(in);
    /* letzter Backslash */
    for (size_t i = 0; i < n; i++) if (in[i] == '\\') s = in + i + 1;
    e = in + n;
    /* erstes @ nach Position 0 abschneiden */
    for (const char *q = s; q < e; q++) if (*q == '@' && q > s) { e = q; break; }
    while (s < e && (*s == ' ' || *s == '\t')) s++;
    while (e > s && (e[-1] == ' ' || e[-1] == '\t')) e--;
    size_t k = 0;
    for (const char *q = s; q < e && k + 1 < outsz; q++) {
        char c = *q;
        if ((uint8_t)c < 0x20) continue;
        if (c >= 'A' && c <= 'Z') c = (char)(c - 'A' + 'a');
        out[k++] = c;
    }
    if (outsz) out[k] = 0;
}

static int str_eq(const char *a, const char *b)
{
    while (*a && *a == *b) { a++; b++; }
    return *a == *b;
}

const pba_user *pba_find_user(const pba_config *cfg, const char *normalized)
{
    for (uint32_t i = 0; i < cfg->count; i++)
        if (str_eq(cfg->users[i].name, normalized)) return &cfg->users[i];
    return 0;
}

int pba_verify(const pba_config *cfg, const char *user_utf8, const char *password_utf8, const pba_user **matched)
{
    char norm[PBA_NAME_MAX];
    uint8_t dk[32];
    static const uint8_t dummy_salt[16] = { 0 };
    pba_normalize_user(user_utf8, norm, sizeof norm);
    const pba_user *u = pba_find_user(cfg, norm);
    size_t pwlen = cstrlen(password_utf8);
    if (matched) *matched = 0;
    if (!u) {
        /* gleiche Rechenzeit wie bei bekanntem Benutzer (keine Benutzer-Enumeration über die Laufzeit) */
        uint32_t it = cfg->count > 0 ? cfg->users[0].iterations : 1000;
        pbkdf2_sha256((const uint8_t *)password_utf8, pwlen, dummy_salt, 16, it, dk, 32);
        secure_zero(dk, sizeof dk);
        return 0;
    }
    pbkdf2_sha256((const uint8_t *)password_utf8, pwlen, u->salt, 16, u->iterations, dk, 32);
    int ok = ct_equal(dk, u->hash, 32);
    secure_zero(dk, sizeof dk);
    if (ok && matched) *matched = u;
    return ok;
}

size_t pba_ucs2_to_utf8(const uint16_t *in, size_t inlen, char *out, size_t outsz)
{
    size_t k = 0;
    for (size_t i = 0; i < inlen && in[i]; i++) {
        uint32_t c = in[i];
        if (c >= 0xD800 && c <= 0xDFFF) c = 0xFFFD;
        if (c < 0x80) { if (k + 1 >= outsz) break; out[k++] = (char)c; }
        else if (c < 0x800) { if (k + 2 >= outsz) break; out[k++] = (char)(0xC0 | (c >> 6)); out[k++] = (char)(0x80 | (c & 0x3F)); }
        else { if (k + 3 >= outsz) break; out[k++] = (char)(0xE0 | (c >> 12)); out[k++] = (char)(0x80 | ((c >> 6) & 0x3F)); out[k++] = (char)(0x80 | (c & 0x3F)); }
    }
    if (outsz) out[k] = 0;
    return k;
}

uint32_t pba_utf8_next(const char **pp)
{
    const uint8_t *p = (const uint8_t *)*pp;
    uint32_t c = p[0];
    if (c == 0) return 0;
    if (c < 0x80) { *pp += 1; return c; }
    if ((c & 0xE0) == 0xC0 && (p[1] & 0xC0) == 0x80) { *pp += 2; return ((c & 0x1F) << 6) | (p[1] & 0x3F); }
    if ((c & 0xF0) == 0xE0 && (p[1] & 0xC0) == 0x80 && (p[2] & 0xC0) == 0x80) {
        *pp += 3; return ((c & 0x0F) << 12) | ((uint32_t)(p[1] & 0x3F) << 6) | (p[2] & 0x3F);
    }
    if ((c & 0xF8) == 0xF0 && (p[1] & 0xC0) == 0x80 && (p[2] & 0xC0) == 0x80 && (p[3] & 0xC0) == 0x80) {
        *pp += 4; return 0xFFFD;
    }
    *pp += 1;
    return 0xFFFD;
}
