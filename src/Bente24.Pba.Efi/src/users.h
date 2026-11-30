/* Bibi PBA – Parser für \EFI\Bibi\users.dat und Benutzerprüfung (portabel) */
#ifndef BIBI_USERS_H
#define BIBI_USERS_H
#include <stdint.h>
#include <stddef.h>

#define PBA_MAX_USERS   64
#define PBA_NAME_MAX    128
#define PBA_TEXT_MAX    512

typedef struct {
    char     name[PBA_NAME_MAX];      /* UTF-8, klein geschrieben */
    char     display[PBA_NAME_MAX];   /* UTF-8 */
    uint32_t iterations;
    uint8_t  salt[16];
    uint8_t  hash[32];
} pba_user;

typedef struct {
    char     org[PBA_NAME_MAX];
    char     msg[PBA_TEXT_MAX];
    uint32_t maxfail;
    uint32_t count;
    pba_user users[PBA_MAX_USERS];
} pba_config;

/* 0 = ok; sonst Fehlercode (<0). Gültig nur mit Kopfzeile "BIBIPBA 1", "end"-Zeile und >= 1 Benutzer. */
int pba_parse(const uint8_t *data, size_t len, pba_config *cfg);

/* Normalisiert eine Benutzereingabe wie NormalizeUserName (C#): Domäne\ und @suffix entfernen, trimmen, ASCII klein. */
void pba_normalize_user(const char *in, char *out, size_t outsz);

/* Sucht Benutzer (bereits normalisiert); NULL wenn unbekannt. */
const pba_user *pba_find_user(const pba_config *cfg, const char *normalized);

/* Prüft Passwort (UTF-8). 1 = korrekt. Bei unbekanntem Benutzer wird zur Zeitangleichung trotzdem gerechnet. */
int pba_verify(const pba_config *cfg, const char *user_utf8, const char *password_utf8, const pba_user **matched);

/* UCS-2 (CHAR16) -> UTF-8, nullterminiert; gibt Länge zurück. */
size_t pba_ucs2_to_utf8(const uint16_t *in, size_t inlen, char *out, size_t outsz);
/* Nächsten Codepoint aus UTF-8 lesen (ungültig -> U+FFFD). */
uint32_t pba_utf8_next(const char **p);

const char *pba_parse_error(int code);
#endif
