/* Host-Vorschau: rendert verschiedene Bildschirmzustände als PPM (ohne UEFI) */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "../src/ui.h"

static void save(canvas *c, const char *path)
{
    FILE *f = fopen(path, "wb");
    fprintf(f, "P6\n%d %d\n255\n", c->w, c->h);
    for (int i = 0; i < c->w * c->h; i++) {
        uint32_t p = c->px[i];
        unsigned char rgb[3] = { (unsigned char)(p >> 16), (unsigned char)(p >> 8), (unsigned char)p };
        fwrite(rgb, 1, 3, f);
    }
    fclose(f);
}

int main(int argc, char **argv)
{
    const char *dir = argc > 1 ? argv[1] : ".";
    int sizes[][2] = { { 1280, 800 }, { 1920, 1080 } };
    for (int k = 0; k < 2; k++) {
        canvas c = { malloc(sizeof(uint32_t) * sizes[k][0] * sizes[k][1]), sizes[k][0], sizes[k][1] };
        ui_state s; memset(&s, 0, sizeof s);
        s.org = "Homelab IT"; s.msg = "Bitte mit Ihrem Windows-Benutzernamen und Passwort anmelden.";
        s.layout_de = 1; s.maxfail = 5; s.caps = 0;
        const char *u = "y.hack"; for (int i = 0; u[i]; i++) s.user[s.user_len++] = (uint16_t)u[i];
        s.pass_len = 9; s.focus = 1;
        char p[256];
        ui_render(&c, &s, 0); snprintf(p, sizeof p, "%s/preview-login-%d.ppm", dir, sizes[k][0]); save(&c, p);
        s.failed = 2; s.status = ST_ERROR; strcpy(s.status_text, "Benutzername oder Passwort falsch.");
        ui_render(&c, &s, 0); snprintf(p, sizeof p, "%s/preview-error-%d.ppm", dir, sizes[k][0]); save(&c, p);
        s.status = ST_NONE; s.lockout_seconds = 87;
        ui_render(&c, &s, 0); snprintf(p, sizeof p, "%s/preview-lockout-%d.ppm", dir, sizes[k][0]); save(&c, p);
        memset(&s, 0, sizeof s); s.screen = UI_MESSAGE; s.countdown = 6;
        s.headline = "Benutzerdatei fehlt oder ist beschädigt";
        s.body = "Windows startet, BitLocker verlangt ggf. den Wiederherstellungsschlüssel. Diesen erhalten Sie im Self-Service-Portal oder beim Helpdesk.";
        ui_render(&c, &s, 0); snprintf(p, sizeof p, "%s/preview-message-%d.ppm", dir, sizes[k][0]); save(&c, p);
        free(c.px);
    }
    return 0;
}
