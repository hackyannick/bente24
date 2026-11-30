/* Bibi PBA – Host-Unit-Tests: Krypto (NIST/RFC-Vektoren), users.dat-Parser, Tastaturbelegung.
 * Aufruf: test_host [users.dat benutzer passwort]  (optional: Querprüfung gegen extern erzeugte Datei) */
#include <stdio.h>
#include <string.h>
#include <stdlib.h>
#include "../src/crypto.h"
#include "../src/users.h"
#include "../src/keymap.h"

static int fails = 0, checks = 0;
#define CHECK(cond, msg) do { checks++; if (!(cond)) { fails++; printf("FAIL %s\n", msg); } else printf("OK   %s\n", msg); } while (0)

static void hex(const uint8_t *b, size_t n, char *out) { for (size_t i = 0; i < n; i++) sprintf(out + 2*i, "%02x", b[i]); }

static int sha_eq(const char *msg, size_t n, const char *exp)
{
    uint8_t d[32]; char h[65];
    sha256((const uint8_t *)msg, n, d); hex(d, 32, h);
    return strcmp(h, exp) == 0;
}

static int u16eq(const uint16_t *a, int n, const char *expect_utf8)
{
    char buf[32]; pba_ucs2_to_utf8(a, (size_t)n, buf, sizeof buf);
    return strcmp(buf, expect_utf8) == 0;
}

/* tippt eine Folge US-Zeichen und liefert das Ergebnis als UTF-8 */
static void type_seq(pba_keymap *km, const char *us, int altgr, char *out, size_t outsz)
{
    uint16_t acc[64]; int n = 0;
    for (const char *p = us; *p; p++) {
        uint16_t o[2]; int k = pba_keymap_translate(km, (uint16_t)(uint8_t)*p, altgr, o);
        for (int i = 0; i < k; i++) acc[n++] = o[i];
    }
    acc[n] = 0;
    pba_ucs2_to_utf8(acc, (size_t)n, out, outsz);
}

int main(int argc, char **argv)
{
    /* --- SHA-256 (FIPS 180-4) --- */
    CHECK(sha_eq("", 0, "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"), "SHA-256 leer");
    CHECK(sha_eq("abc", 3, "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"), "SHA-256 abc");
    CHECK(sha_eq("abcdbcdecdefdefgefghfghighijhijkijkljklmklmnlmnomnopnopq", 56,
                 "248d6a61d20638b8e5c026930c3e6039a33ce45964ff2167f6ecedd419db06c1"), "SHA-256 448 Bit");
    {
        static char big[1000001]; memset(big, 'a', 1000000);
        CHECK(sha_eq(big, 1000000, "cdc76e5c9914fb9281a1c7e284d73e67f1809a48a497200e046d39ccc7112cd0"), "SHA-256 1 Mio. 'a'");
    }
    /* --- HMAC-SHA256 (RFC 4231) --- */
    {
        uint8_t key[20], d[32]; char h[65];
        memset(key, 0x0b, 20);
        hmac_sha256(key, 20, (const uint8_t *)"Hi There", 8, d); hex(d, 32, h);
        CHECK(strcmp(h, "b0344c61d8db38535ca8afceaf0bf12b881dc200c9833da726e9376c2e32cff7") == 0, "HMAC RFC4231 #1");
        hmac_sha256((const uint8_t *)"Jefe", 4, (const uint8_t *)"what do ya want for nothing?", 28, d); hex(d, 32, h);
        CHECK(strcmp(h, "5bdcc146bf60754e6a042426089575c75a003f089d2739839dec58b964ec3843") == 0, "HMAC RFC4231 #2");
        uint8_t k131[131]; memset(k131, 0xaa, 131);
        hmac_sha256(k131, 131, (const uint8_t *)"Test Using Larger Than Block-Size Key - Hash Key First", 54, d); hex(d, 32, h);
        CHECK(strcmp(h, "60e431591ee0b67f0d8a26aacbf5b77f8e0bc6213728c5140546040f0ee37f54") == 0, "HMAC RFC4231 #6 (langer Schlüssel)");
    }
    /* --- PBKDF2-HMAC-SHA256 (RFC 7914 §11) --- */
    {
        uint8_t d[64]; char h[129];
        pbkdf2_sha256((const uint8_t *)"passwd", 6, (const uint8_t *)"salt", 4, 1, d, 64); hex(d, 64, h);
        CHECK(strcmp(h, "55ac046e56e3089fec1691c22544b605f94185216dde0465e68b9d57c20dacbc49ca9cccf179b645991664b39d77ef317c71b845b1e30bd509112041d3a19783") == 0, "PBKDF2 RFC7914 c=1");
        pbkdf2_sha256((const uint8_t *)"Password", 8, (const uint8_t *)"NaCl", 4, 80000, d, 64); hex(d, 64, h);
        CHECK(strcmp(h, "4ddcd8f60b98be21830cee5ef22701f9641a4418d04c0414aeff08876b34ab56a1d425a1225833549adb841b51c9b3176a272bdebba1d078478f62b397f33c8d") == 0, "PBKDF2 RFC7914 c=80000");
    }
    /* --- Normalisierung --- */
    {
        char o[64];
        pba_normalize_user("AD\\Y.Hack", o, sizeof o);       CHECK(strcmp(o, "y.hack") == 0, "Normalisierung DOMÄNE\\Benutzer");
        pba_normalize_user("  Y.Hack@ad.example.local ", o, sizeof o); CHECK(strcmp(o, "y.hack") == 0, "Normalisierung UPN + Leerzeichen");
        pba_normalize_user("@x", o, sizeof o);                CHECK(strcmp(o, "@x") == 0, "Normalisierung führendes @ bleibt");
    }
    /* --- Parser --- */
    {
        pba_config cfg;
        const char *ok =
            "BIBIPBA 1\norg=Homelab IT\nmsg=Hallo Welt – äöü\nmaxfail=3\n"
            "user=y.hack\tYannick Hack\t1000\t000102030405060708090a0b0c0d0e0f\t"
            "00000000000000000000000000000000000000000000000000000000000000ff\nend\n";
        CHECK(pba_parse((const uint8_t *)ok, strlen(ok), &cfg) == 0 && cfg.count == 1 && cfg.maxfail == 3, "Parser gültige Datei");
        CHECK(strcmp(cfg.org, "Homelab IT") == 0 && strcmp(cfg.users[0].display, "Yannick Hack") == 0, "Parser Felder");
        CHECK(pba_parse((const uint8_t *)"BIBIPBA 2\nend\n", 14, &cfg) != 0, "Parser falsche Version");
        const char *noend = "BIBIPBA 1\nuser=a\tA\t1\t000102030405060708090a0b0c0d0e0f\t00000000000000000000000000000000000000000000000000000000000000ff\n";
        CHECK(pba_parse((const uint8_t *)noend, strlen(noend), &cfg) != 0, "Parser ohne end = beschädigt");
        const char *nousers = "BIBIPBA 1\norg=x\nend\n";
        CHECK(pba_parse((const uint8_t *)nousers, strlen(nousers), &cfg) != 0, "Parser ohne Benutzer = ungültig");
        const char *badhex = "BIBIPBA 1\nuser=a\tA\t1\t0001\tzz\nend\n";
        CHECK(pba_parse((const uint8_t *)badhex, strlen(badhex), &cfg) != 0, "Parser ungültiges Hex");
        const char *crlf = "BIBIPBA 1\r\nuser=a\tA\t5\t000102030405060708090a0b0c0d0e0f\t00000000000000000000000000000000000000000000000000000000000000ff\r\nend\r\n";
        CHECK(pba_parse((const uint8_t *)crlf, strlen(crlf), &cfg) == 0, "Parser toleriert CRLF");
    }
    /* --- Tastatur --- */
    {
        pba_keymap km; char o[64];
        pba_keymap_init(&km, 1);
        type_seq(&km, "z.hack", 0, o, sizeof o);       CHECK(strcmp(o, "y.hack") == 0, "DE: z -> y");
        type_seq(&km, "Geheim!{-2026", 0, o, sizeof o); CHECK(strcmp(o, "Geheim!Üß2026") == 0, "DE: { -> Ü, - -> ß");
        type_seq(&km, "@#^&*()_+", 0, o, sizeof o);    /* + ist Tottaste ` -> offen */
        CHECK(strcmp(o, "\"§&/()=?") == 0, "DE: Umschalt-Ziffernreihe");
        { uint16_t f[1]; int n = pba_keymap_flush(&km, f); CHECK(n == 1 && f[0] == '`', "DE: Tottaste ` mit flush"); }
        type_seq(&km, "`  =e", 0, o, sizeof o);         CHECK(strcmp(o, "^ é") == 0, "DE: Tottasten ^+Leer, ´+e");
        type_seq(&km, "`x", 0, o, sizeof o);            CHECK(strcmp(o, "^x") == 0, "DE: ^ + x = ^x");
        type_seq(&km, "qe7890-]", 1, o, sizeof o);      CHECK(strcmp(o, "@€{[]}\\~") == 0, "DE: AltGr-Zeichen");
        type_seq(&km, "\\|';\"\":", 0, o, sizeof o);    CHECK(strcmp(o, "#'äöÄÄÖ") == 0, "DE: # ' ä ö Ä Ö");
        pba_keymap_init(&km, 0);
        type_seq(&km, "z-[", 0, o, sizeof o);           CHECK(strcmp(o, "z-[") == 0, "US: unverändert");
        uint16_t t[2] = { 0xDC, 0xDF }; CHECK(u16eq(t, 2, "Üß"), "UCS-2 -> UTF-8");
    }
    /* --- Querprüfung gegen extern erzeugte users.dat (Python hashlib / C# PbaUsersFile) --- */
    if (argc >= 4) {
        FILE *f = fopen(argv[1], "rb");
        static uint8_t buf[1 << 20]; size_t n = f ? fread(buf, 1, sizeof buf, f) : 0;
        if (f) fclose(f);
        pba_config cfg; const pba_user *m;
        int rc = pba_parse(buf, n, &cfg);
        CHECK(rc == 0, "Externe users.dat gültig");
        CHECK(rc == 0 && pba_verify(&cfg, argv[2], argv[3], &m) == 1, "Externes Passwort korrekt verifiziert");
        CHECK(rc == 0 && pba_verify(&cfg, argv[2], "falsch", &m) == 0, "Falsches Passwort abgelehnt");
        CHECK(rc == 0 && pba_verify(&cfg, "unbekannt", argv[3], &m) == 0, "Unbekannter Benutzer abgelehnt");
    }
    printf("%d/%d Prüfungen bestanden\n", checks - fails, checks);
    return fails ? 1 : 0;
}
