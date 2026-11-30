/*
 * Bibi PBA – grafische Pre-Boot-Authentifizierung (UEFI, x86_64)
 *
 * Ablauf:
 *   1. \EFI\Bibi\users.dat von der eigenen Partition lesen und in PCR 8 messen (TCG2), BEVOR etwas angezeigt wird.
 *   2. Grafische Anmeldung (GOP) mit deutscher Tastaturbelegung, Sperrzeit nach Fehlversuchen (NVRAM).
 *   3. Bei Erfolg \EFI\Microsoft\Boot\bootmgfw.efi laden und starten.
 *
 * Fehlerpfade führen nie zu einem unbootbaren Gerät: fehlt die Benutzerdatei oder ist sie beschädigt, startet
 * Windows trotzdem – durch die geänderte PCR-8-Messung gibt das TPM den BitLocker-Schlüssel dann nicht frei und
 * BitLocker verlangt den Wiederherstellungsschlüssel ("fail to recovery").
 */
#include <efi.h>
#include <efilib.h>
#include "crypto.h"
#include "users.h"
#include "keymap.h"
#include "gfx.h"
#include "ui.h"
#include "tcg2.h"

#define USERS_PATH   L"\\EFI\\Bibi\\users.dat"
#define BOOTMGR_PATH L"\\EFI\\Microsoft\\Boot\\bootmgfw.efi"
#define NOUSERS_MARK "BIBIPBA-NOUSERS"
#define MAX_MODE_W   1920
#define MAX_MODE_H   1080

/* Herstellerkennung für NVRAM-Variablen */
static EFI_GUID BibiVendorGuid = { 0x6d1f8e2a, 0x5c3b, 0x4f7e, { 0x9a, 0x41, 0xb1, 0xb1, 0xba, 0xe2, 0x40, 0x24 } };
static EFI_GUID TextInExGuid = EFI_SIMPLE_TEXT_INPUT_EX_PROTOCOL_GUID;
static EFI_GUID GopGuid = EFI_GRAPHICS_OUTPUT_PROTOCOL_GUID;
static EFI_GUID SerialGuid = SERIAL_IO_PROTOCOL;

static EFI_HANDLE g_image;
static EFI_HANDLE g_device;
static pba_config g_cfg;
static int g_cfg_ok;

static EFI_GRAPHICS_OUTPUT_PROTOCOL *g_gop;
static UINT32 g_orig_mode = 0xFFFFFFFF;
static canvas g_canvas;
static EFI_SIMPLE_TEXT_INPUT_EX_PROTOCOL *g_inex;
static SERIAL_IO_INTERFACE *g_serial;

/* ------------------------------------------------------------------ Hilfen */




static void slog(const char *msg)
{
    /* Diagnosezeilen nur auf eine vorhandene serielle Schnittstelle (nie auf den Bildschirm, nie Geheimnisse) */
    if (!g_serial) return;
    UINTN n = 0;
    while (msg[n]) n++;
    uefi_call_wrapper(g_serial->Write, 3, g_serial, &n, (VOID *)msg);
    UINTN two = 2;
    uefi_call_wrapper(g_serial->Write, 3, g_serial, &two, (VOID *)"\r\n");
}

static void slog_status(const char *prefix, EFI_STATUS st)
{
    char buf[96]; int k = 0;
    while (prefix[k] && k < 70) { buf[k] = prefix[k]; k++; }
    static const char hx[] = "0123456789abcdef";
    buf[k++] = '0'; buf[k++] = 'x';
    for (int i = 15; i >= 0; i--) buf[k++] = hx[((UINT64)st >> (i * 4)) & 0xF];
    buf[k] = 0;
    slog(buf);
}

static void stall_ms(UINTN ms)
{
    uefi_call_wrapper(BS->Stall, 1, ms * 1000);
}

/* ------------------------------------------------------------------ Dateien */

static EFI_STATUS read_file(CHAR16 *path, UINT8 **data, UINTN *len)
{
    EFI_FILE_HANDLE root = LibOpenRoot(g_device), f;
    EFI_STATUS st;
    if (!root) return EFI_NOT_FOUND;
    st = uefi_call_wrapper(root->Open, 5, root, &f, path, EFI_FILE_MODE_READ, 0);
    if (EFI_ERROR(st)) { uefi_call_wrapper(root->Close, 1, root); return st; }
    EFI_FILE_INFO *info = LibFileInfo(f);
    if (!info) { uefi_call_wrapper(f->Close, 1, f); uefi_call_wrapper(root->Close, 1, root); return EFI_DEVICE_ERROR; }
    UINTN size = info->FileSize;
    FreePool(info);
    if (size > 1024 * 1024) { uefi_call_wrapper(f->Close, 1, f); uefi_call_wrapper(root->Close, 1, root); return EFI_BAD_BUFFER_SIZE; }
    UINT8 *buf = AllocatePool(size + 1);
    if (!buf) { uefi_call_wrapper(f->Close, 1, f); uefi_call_wrapper(root->Close, 1, root); return EFI_OUT_OF_RESOURCES; }
    UINTN rd = size;
    st = uefi_call_wrapper(f->Read, 3, f, &rd, buf);
    uefi_call_wrapper(f->Close, 1, f);
    uefi_call_wrapper(root->Close, 1, root);
    if (EFI_ERROR(st) || rd != size) { FreePool(buf); return EFI_ERROR(st) ? st : EFI_DEVICE_ERROR; }
    buf[size] = 0;
    *data = buf; *len = size;
    return EFI_SUCCESS;
}

static int file_exists(CHAR16 *path)
{
    EFI_FILE_HANDLE root = LibOpenRoot(g_device), f;
    if (!root) return 0;
    EFI_STATUS st = uefi_call_wrapper(root->Open, 5, root, &f, path, EFI_FILE_MODE_READ, 0);
    if (!EFI_ERROR(st)) uefi_call_wrapper(f->Close, 1, f);
    uefi_call_wrapper(root->Close, 1, root);
    return !EFI_ERROR(st);
}

/* ------------------------------------------------------------------ TPM-Messung */

static void measure(const UINT8 *data, UINTN len)
{
    EFI_TCG2_PROTOCOL *tcg2 = NULL;
    EFI_GUID g = EFI_TCG2_PROTOCOL_GUID;
    EFI_STATUS st = uefi_call_wrapper(BS->LocateProtocol, 3, &g, NULL, (VOID **)&tcg2);
    if (EFI_ERROR(st) || !tcg2) { slog("BIBIPBA: TCG2 nicht vorhanden - keine Messung"); return; }

    static const char evdesc[] = "Bibi PBA users.dat";
    UINT8 evbuf[sizeof(EFI_TCG2_EVENT) + sizeof(evdesc)];
    EFI_TCG2_EVENT *ev = (EFI_TCG2_EVENT *)evbuf;
    ev->Size = (UINT32)(sizeof(EFI_TCG2_EVENT) - 1 + sizeof(evdesc) - 1);
    ev->Header.HeaderSize = (UINT32)sizeof(EFI_TCG2_EVENT_HEADER);
    ev->Header.HeaderVersion = EFI_TCG2_EVENT_HEADER_VERSION;
    ev->Header.PCRIndex = 8;
    ev->Header.EventType = EV_IPL;
    for (UINTN i = 0; i < sizeof(evdesc) - 1; i++) ev->Event[i] = (UINT8)evdesc[i];
    st = tcg2->HashLogExtendEvent(tcg2, 0, (EFI_PHYSICAL_ADDRESS)(UINTN)data, (UINT64)len, ev);
    slog_status("BIBIPBA: PCR8-Messung Status=", st);
}

/* ------------------------------------------------------------------ NVRAM */

#define VAR_ATTR (EFI_VARIABLE_NON_VOLATILE | EFI_VARIABLE_BOOTSERVICE_ACCESS | EFI_VARIABLE_RUNTIME_ACCESS)

static UINT32 load_fail_count(void)
{
    UINT32 v = 0; UINTN sz = sizeof v;
    if (EFI_ERROR(uefi_call_wrapper(RT->GetVariable, 5, L"BibiPbaFail", &BibiVendorGuid, NULL, &sz, &v)) || sz != sizeof v) return 0;
    return v > 100000 ? 100000 : v;
}

static void save_fail_count(UINT32 v)
{
    if (v == 0) {
        uefi_call_wrapper(RT->SetVariable, 5, L"BibiPbaFail", &BibiVendorGuid, VAR_ATTR, 0, NULL);
        return;
    }
    uefi_call_wrapper(RT->SetVariable, 5, L"BibiPbaFail", &BibiVendorGuid, VAR_ATTR, sizeof v, &v);
}

static int load_last_user(UINT16 *out, int cap)
{
    UINT16 buf[UI_FIELD_MAX + 1]; UINTN sz = sizeof buf - sizeof(UINT16);
    if (EFI_ERROR(uefi_call_wrapper(RT->GetVariable, 5, L"BibiPbaLastUser", &BibiVendorGuid, NULL, &sz, buf))) return 0;
    int n = (int)(sz / sizeof(UINT16));
    while (n > 0 && buf[n - 1] == 0) n--;
    if (n > cap) n = cap;
    for (int i = 0; i < n; i++) out[i] = buf[i];
    return n;
}

static void save_last_user(const UINT16 *u, int n)
{
    uefi_call_wrapper(RT->SetVariable, 5, L"BibiPbaLastUser", &BibiVendorGuid, VAR_ATTR, (UINTN)n * sizeof(UINT16), (VOID *)u);
}

static int lockout_for(UINT32 failed, UINT32 maxfail)
{
    if (failed < maxfail) return 0;
    UINT32 steps = failed - maxfail;
    if (steps > 5) steps = 5;
    int sec = 30 << steps;              /* 30 s, 60 s, 2 min, 4 min, 8 min, 15 min */
    return sec > 900 ? 900 : sec;
}

/* ------------------------------------------------------------------ Grafik */

static int setup_gop(void)
{
    EFI_STATUS st = uefi_call_wrapper(BS->LocateProtocol, 3, &GopGuid, NULL, (VOID **)&g_gop);
    if (EFI_ERROR(st) || !g_gop || !g_gop->Mode) { g_gop = NULL; return 0; }
    g_orig_mode = g_gop->Mode->Mode;
    UINT32 best = g_orig_mode; UINT64 best_area = 0;
    for (UINT32 i = 0; i < g_gop->Mode->MaxMode; i++) {
        EFI_GRAPHICS_OUTPUT_MODE_INFORMATION *info; UINTN isz;
        if (EFI_ERROR(uefi_call_wrapper(g_gop->QueryMode, 4, g_gop, i, &isz, &info))) continue;
        UINT32 w = info->HorizontalResolution, h = info->VerticalResolution;
        if (w <= MAX_MODE_W && h <= MAX_MODE_H && (UINT64)w * h > best_area) { best_area = (UINT64)w * h; best = i; }
        FreePool(info);
    }
    if (best != g_gop->Mode->Mode) uefi_call_wrapper(g_gop->SetMode, 2, g_gop, best);
    g_canvas.w = (int)g_gop->Mode->Info->HorizontalResolution;
    g_canvas.h = (int)g_gop->Mode->Info->VerticalResolution;
    g_canvas.px = AllocatePool((UINTN)g_canvas.w * (UINTN)g_canvas.h * 4);
    if (!g_canvas.px) { g_gop = NULL; return 0; }
    return 1;
}

static void blit(int x, int y, int w, int h)
{
    if (x < 0) { w += x; x = 0; }
    if (y < 0) { h += y; y = 0; }
    if (x + w > g_canvas.w) w = g_canvas.w - x;
    if (y + h > g_canvas.h) h = g_canvas.h - y;
    if (w <= 0 || h <= 0) return;
    uefi_call_wrapper(g_gop->Blt, 10, g_gop, (EFI_GRAPHICS_OUTPUT_BLT_PIXEL *)g_canvas.px, EfiBltBufferToVideo,
                      (UINTN)x, (UINTN)y, (UINTN)x, (UINTN)y, (UINTN)w, (UINTN)h, (UINTN)g_canvas.w * 4);
}

static int g_full_redraw = 1;

static void draw(const ui_state *s)
{
    ui_rect d;
    ui_render(&g_canvas, s, &d);
    if (g_full_redraw) { blit(0, 0, g_canvas.w, g_canvas.h); g_full_redraw = 0; }
    else blit(d.x, d.y, d.w, d.h);
}

/* ------------------------------------------------------------------ Textmodus (ohne GOP) */

static void tprint(const char *utf8)
{
    CHAR16 buf[300]; int n = 0;
    const char *p = utf8; UINT32 cp;
    while ((cp = pba_utf8_next(&p)) != 0 && n < 298) buf[n++] = (CHAR16)(cp > 0xFFFF ? '?' : cp);
    buf[n] = 0;
    uefi_call_wrapper(ST->ConOut->OutputString, 2, ST->ConOut, buf);
}

static void draw_text_mode(const ui_state *s)
{
    uefi_call_wrapper(ST->ConOut->ClearScreen, 1, ST->ConOut);
    tprint("\r\n  "); tprint(s->org && s->org[0] ? s->org : "Bibi Endpoint Protection");
    tprint("\r\n  ==============================================\r\n");
    if (s->screen != UI_LOGIN) {
        tprint("\r\n  "); tprint(s->headline ? s->headline : ""); tprint("\r\n\r\n  ");
        if (s->body) tprint(s->body);
        tprint("\r\n\r\n  F10: Neustart   F12: Ausschalten\r\n");
        return;
    }
    tprint("\r\n  Anmeldung vor dem Systemstart\r\n\r\n  ");
    if (s->msg) tprint(s->msg);
    tprint("\r\n\r\n  Benutzername: ");
    char u[400]; pba_ucs2_to_utf8(s->user, (size_t)s->user_len, u, sizeof u); tprint(u);
    if (s->focus == 0) tprint("_");
    tprint("\r\n  Passwort:     ");
    for (int i = 0; i < s->pass_len && i < 60; i++) tprint("*");
    if (s->focus == 1) tprint("_");
    tprint("\r\n\r\n  ");
    if (s->lockout_seconds > 0) { tprint("Zu viele Fehlversuche - bitte warten ("); char n[12]; int v = s->lockout_seconds, k = 0; char t[12];
        do { t[k++] = (char)('0' + v % 10); v /= 10; } while (v); for (int i = 0; i < k; i++) n[i] = t[k - 1 - i]; n[k] = 0; tprint(n); tprint(" s)"); }
    else if (s->busy) tprint("Prüfe ...");
    else if (s->status_text[0]) tprint(s->status_text);
    tprint("\r\n\r\n  F2: Tastatur DE/US   Enter: Anmelden   F10: Neustart   F12: Ausschalten\r\n");
}

static void render(const ui_state *s)
{
    if (g_gop) draw(s); else draw_text_mode(s);
}

/* ------------------------------------------------------------------ Eingabe */

typedef struct {
    UINT16 scan, ch;
    int altgr, caps;   /* caps: 1/0, -1 unbekannt */
} keyev;

/* Wartet höchstens timeout_ms auf eine Taste. 1 = Taste gelesen, 0 = Zeitablauf. */
static int read_key(keyev *k, UINTN timeout_ms)
{
    EFI_EVENT ev[2]; UINTN idx;
    EFI_EVENT timer = NULL;
    ev[0] = g_inex ? g_inex->WaitForKeyEx : ST->ConIn->WaitForKey;
    UINTN n = 1;
    if (timeout_ms) {
        if (!EFI_ERROR(uefi_call_wrapper(BS->CreateEvent, 5, EVT_TIMER, 0, NULL, NULL, &timer))) {
            uefi_call_wrapper(BS->SetTimer, 3, timer, TimerRelative, (UINT64)timeout_ms * 10000);
            ev[1] = timer; n = 2;
        }
    }
    uefi_call_wrapper(BS->WaitForEvent, 3, n, ev, &idx);
    if (timer) uefi_call_wrapper(BS->CloseEvent, 1, timer);
    if (n == 2 && idx == 1) return 0;

    k->scan = 0; k->ch = 0; k->altgr = 0; k->caps = -1;
    if (g_inex) {
        EFI_KEY_DATA kd;
        if (EFI_ERROR(uefi_call_wrapper(g_inex->ReadKeyStrokeEx, 2, g_inex, &kd))) return 0;
        k->scan = kd.Key.ScanCode; k->ch = kd.Key.UnicodeChar;
#ifdef PBA_KEYDEBUG
        {
            char b[80] = "KEY scan=xxxx ch=xxxx shift=xxxxxxxx toggle=xx"; static const char hx[] = "0123456789abcdef";
            for (int i = 0; i < 4; i++) b[9 + i] = hx[(kd.Key.ScanCode >> (12 - 4 * i)) & 15];
            for (int i = 0; i < 4; i++) b[17 + i] = hx[(kd.Key.UnicodeChar >> (12 - 4 * i)) & 15];
            for (int i = 0; i < 8; i++) b[28 + i] = hx[(kd.KeyState.KeyShiftState >> (28 - 4 * i)) & 15];
            for (int i = 0; i < 2; i++) b[44 + i] = hx[(kd.KeyState.KeyToggleState >> (4 - 4 * i)) & 15];
            slog(b);
        }
#endif
        /* AltGr: rechte Alt-Taste. Manche Firmwares (z.B. PS/2-Treiber in OVMF) melden sie als linke Alt-Taste,
         * Windows akzeptiert zudem Strg+Alt als AltGr – daher gilt jede Alt-Taste als AltGr (Alt allein hat hier keine
         * andere Bedeutung). */
        if (kd.KeyState.KeyShiftState & EFI_SHIFT_STATE_VALID)
            k->altgr = (kd.KeyState.KeyShiftState & (EFI_RIGHT_ALT_PRESSED | EFI_LEFT_ALT_PRESSED)) ? 1 : 0;
        if (kd.KeyState.KeyToggleState & EFI_TOGGLE_STATE_VALID)
            k->caps = (kd.KeyState.KeyToggleState & EFI_CAPS_LOCK_ACTIVE) ? 1 : 0;
        /* reine Umschalt-/Alt-Tastendrücke (ohne Zeichen) ignorieren */
        if (k->scan == 0 && k->ch == 0) return 0;
    } else {
        EFI_INPUT_KEY key;
        if (EFI_ERROR(uefi_call_wrapper(ST->ConIn->ReadKeyStroke, 2, ST->ConIn, &key))) return 0;
        k->scan = key.ScanCode; k->ch = key.UnicodeChar;
    }
    return 1;
}

static void power(EFI_RESET_TYPE t)
{
    slog(t == EfiResetShutdown ? "BIBIPBA: Ausschalten" : "BIBIPBA: Neustart");
    uefi_call_wrapper(RT->ResetSystem, 4, t, EFI_SUCCESS, 0, NULL);
}

/* ------------------------------------------------------------------ Bootmanager starten */

static void restore_video(void)
{
    if (!g_gop) return;
    gfx_fill(&g_canvas, 0, 0, g_canvas.w, g_canvas.h, 0);
    blit(0, 0, g_canvas.w, g_canvas.h);
    if (g_orig_mode != 0xFFFFFFFF && g_orig_mode != g_gop->Mode->Mode)
        uefi_call_wrapper(g_gop->SetMode, 2, g_gop, g_orig_mode);
}

static void fatal_screen(ui_state *s, const char *headline, const char *body);

static void chainload(ui_state *s)
{
    EFI_DEVICE_PATH *dp = FileDevicePath(g_device, BOOTMGR_PATH);
    EFI_HANDLE img = NULL;
    EFI_STATUS st = dp ? uefi_call_wrapper(BS->LoadImage, 6, FALSE, g_image, dp, NULL, 0, &img) : EFI_NOT_FOUND;
    if (dp) FreePool(dp);
    if (EFI_ERROR(st)) {
        slog_status("BIBIPBA: bootmgfw.efi konnte nicht geladen werden, Status=", st);
        fatal_screen(s, "Windows-Bootmanager nicht gefunden",
            "\\EFI\\Microsoft\\Boot\\bootmgfw.efi fehlt oder ist beschädigt. Bitte wenden Sie sich an Ihre IT. "
            "Die Daten auf dem Laufwerk bleiben verschlüsselt.");
        return;
    }
    slog("BIBIPBA: starte Windows-Bootmanager");
    restore_video();
    st = uefi_call_wrapper(BS->StartImage, 3, img, NULL, NULL);
    /* nur erreicht, wenn der Bootmanager zurückkehrt */
    slog_status("BIBIPBA: Bootmanager zurückgekehrt, Status=", st);
    if (g_gop) { setup_gop(); g_full_redraw = 1; }
    fatal_screen(s, "Windows konnte nicht gestartet werden", "Der Windows-Bootmanager wurde unerwartet beendet.");
}

static void fatal_screen(ui_state *s, const char *headline, const char *body)
{
    s->screen = UI_FATAL; s->headline = headline; s->body = body;
    g_full_redraw = 1;
    render(s);
    for (;;) {
        keyev k;
        if (!read_key(&k, 0)) continue;
        if (k.scan == SCAN_F10) power(EfiResetCold);
        if (k.scan == SCAN_F12) power(EfiResetShutdown);
    }
}

/* ------------------------------------------------------------------ Anmeldung */

static void login(ui_state *s)
{
    UINT16 pass[UI_FIELD_MAX];
    pba_keymap km;
    UINT32 failed = load_fail_count();
    pba_keymap_init(&km, 1);

    s->screen = UI_LOGIN;
    s->layout_de = 1;
    s->maxfail = (int)g_cfg.maxfail;
    s->failed = (int)failed;
    s->user_len = load_last_user(s->user, UI_FIELD_MAX);
    s->focus = s->user_len > 0 ? 1 : 0;
    s->caps = -1;
    s->lockout_seconds = lockout_for(failed, g_cfg.maxfail);
    if (s->lockout_seconds) slog("BIBIPBA: Sperrzeit aktiv (aus NVRAM)");
    g_full_redraw = 1;
    render(s);
    slog("BIBIPBA: Anmeldemaske bereit");

    for (;;) {
        keyev k;
        if (s->lockout_seconds > 0) {
            /* Sperrzeit: nur F10/F12 erlaubt, Countdown jede Sekunde */
            if (!read_key(&k, 1000)) {
                s->lockout_seconds--;
                if (s->lockout_seconds == 0) { s->status = ST_NONE; s->status_text[0] = 0; g_full_redraw = 1; }
                render(s);
                continue;
            }
            if (k.scan == SCAN_F10) power(EfiResetCold);
            if (k.scan == SCAN_F12) power(EfiResetShutdown);
            continue;
        }
        if (!read_key(&k, 0)) continue;
        if (k.caps >= 0 && k.caps != s->caps) s->caps = k.caps;

        if (k.scan == SCAN_F10) power(EfiResetCold);
        if (k.scan == SCAN_F12) power(EfiResetShutdown);
        if (k.scan == SCAN_F2) {
            km.layout_de = !km.layout_de; km.dead = 0;
            s->layout_de = km.layout_de;
            g_full_redraw = 1; render(s);
            continue;
        }
        if (k.scan == SCAN_UP || k.scan == SCAN_DOWN || k.ch == CHAR_TAB) {
            s->focus = !s->focus; km.dead = 0; render(s); continue;
        }
        if (k.scan == SCAN_ESC) {
            if (s->focus == 0) s->user_len = 0; else { secure_zero(pass, sizeof pass); s->pass_len = 0; }
            km.dead = 0; render(s); continue;
        }
        if (k.ch == CHAR_BACKSPACE) {
            if (km.dead) km.dead = 0;
            else if (s->focus == 0 && s->user_len > 0) s->user_len--;
            else if (s->focus == 1 && s->pass_len > 0) pass[--s->pass_len] = 0;
            render(s); continue;
        }
        if (k.ch == CHAR_CARRIAGE_RETURN || k.ch == CHAR_LINEFEED) {
            UINT16 f[1];
            if (pba_keymap_flush(&km, f)) {   /* offene Tottaste übernehmen */
                if (s->focus == 0 && s->user_len < UI_FIELD_MAX) s->user[s->user_len++] = f[0];
                else if (s->focus == 1 && s->pass_len < UI_FIELD_MAX) pass[s->pass_len++] = f[0];
            }
            if (s->focus == 0 && s->pass_len == 0) { s->focus = 1; s->status = ST_NONE; render(s); continue; }
            if (s->user_len == 0) {
                s->focus = 0; s->status = ST_ERROR;
                const char *m = "Bitte Benutzernamen eingeben."; int i = 0; while (m[i]) { s->status_text[i] = m[i]; i++; } s->status_text[i] = 0;
                render(s); continue;
            }
            if (s->pass_len == 0) {
                const char *m = "Bitte Passwort eingeben."; int i = 0; while (m[i]) { s->status_text[i] = m[i]; i++; } s->status_text[i] = 0;
                s->status = ST_ERROR; s->focus = 1; render(s); continue;
            }

            /* Fehlversuch vorab zählen (Stromunterbrechung umgeht die Sperre nicht) */
            failed++;
            save_fail_count(failed);
            s->busy = 1; s->status = ST_NONE; render(s);

            char u8[UI_FIELD_MAX * 3 + 1], p8[UI_FIELD_MAX * 3 + 1];
            pba_ucs2_to_utf8(s->user, (size_t)s->user_len, u8, sizeof u8);
            pba_ucs2_to_utf8(pass, (size_t)s->pass_len, p8, sizeof p8);
            const pba_user *m = NULL;
            int ok = pba_verify(&g_cfg, u8, p8, &m);
            secure_zero(p8, sizeof p8);
            secure_zero(pass, sizeof pass);
            s->pass_len = 0;
            s->busy = 0;

            if (ok) {
                failed = 0;
                save_fail_count(0);
                save_last_user(s->user, s->user_len);
                slog("BIBIPBA: Anmeldung erfolgreich");
                s->screen = UI_SUCCESS;
                s->headline = (m && m->display[0]) ? m->display : "Anmeldung erfolgreich";
                s->body = "Anmeldung erfolgreich.";
                g_full_redraw = 1; render(s);
                stall_ms(600);
                return;
            }
            slog("BIBIPBA: Anmeldung fehlgeschlagen");
            s->failed = (int)failed;
            s->status = ST_ERROR;
            {
                const char *mm = "Benutzername oder Passwort falsch."; int i = 0;
                while (mm[i]) { s->status_text[i] = mm[i]; i++; } s->status_text[i] = 0;
            }
            s->focus = 1;
            s->lockout_seconds = lockout_for(failed, g_cfg.maxfail);
            if (s->lockout_seconds) slog("BIBIPBA: Sperrzeit gestartet");
            render(s);
            continue;
        }

        /* druckbares Zeichen */
        UINT16 out[2];
        int n = pba_keymap_translate(&km, k.ch, k.altgr, out);
        for (int i = 0; i < n; i++) {
            if (out[i] < 0x20) continue;
            if (s->focus == 0) { if (s->user_len < UI_FIELD_MAX) s->user[s->user_len++] = out[i]; }
            else { if (s->pass_len < UI_FIELD_MAX) pass[s->pass_len++] = out[i]; }
        }
        if (n > 0 && s->status == ST_ERROR) s->status = ST_NONE;
        render(s);
    }
}

/* ------------------------------------------------------------------ Einstieg */

static void message_then_boot(ui_state *s, const char *headline, const char *body, int seconds)
{
    s->screen = UI_MESSAGE; s->headline = headline; s->body = body; s->countdown = seconds;
    g_full_redraw = 1;
    render(s);
    while (s->countdown > 0) {
        keyev k;
        if (read_key(&k, 1000)) {
            if (k.scan == SCAN_F10) power(EfiResetCold);
            if (k.scan == SCAN_F12) power(EfiResetShutdown);
            if (k.ch == CHAR_CARRIAGE_RETURN) break;
            continue;
        }
        s->countdown--;
        render(s);
    }
}

/* gnu-efi-crt0 ruft efi_main mit System-V-ABI auf (rdi/rsi) – daher kein EFIAPI */
EFI_STATUS efi_main(EFI_HANDLE image, EFI_SYSTEM_TABLE *systab)
{
    static ui_state s;
    EFI_LOADED_IMAGE *li = NULL;
    UINT8 *udata = NULL; UINTN ulen = 0;

    InitializeLib(image, systab);
    g_image = image;
    /* Watchdog der Firmware abschalten (sonst Reset nach 5 Minuten an der Anmeldemaske) */
    uefi_call_wrapper(BS->SetWatchdogTimer, 4, 0, 0, 0, NULL);
    uefi_call_wrapper(BS->LocateProtocol, 3, &SerialGuid, NULL, (VOID **)&g_serial);
    slog("BIBIPBA: Start");

    if (EFI_ERROR(uefi_call_wrapper(BS->HandleProtocol, 3, image, &LoadedImageProtocol, (VOID **)&li)) || !li)
        return EFI_LOAD_ERROR;
    g_device = li->DeviceHandle;

    /* 1. Benutzerdatei lesen und messen – vor jeder Anzeige */
    EFI_STATUS st = read_file(USERS_PATH, &udata, &ulen);
    int rc = -100;
    if (!EFI_ERROR(st)) rc = pba_parse(udata, ulen, &g_cfg);
    g_cfg_ok = (rc == 0);
    if (g_cfg_ok) {
        measure(udata, ulen);
        slog("BIBIPBA: Benutzerdatei gültig");
    } else {
        measure((const UINT8 *)NOUSERS_MARK, sizeof(NOUSERS_MARK) - 1);
        slog(EFI_ERROR(st) ? "BIBIPBA: Benutzerdatei fehlt" : "BIBIPBA: Benutzerdatei ungültig");
    }
    if (udata) { secure_zero(udata, ulen); FreePool(udata); }

    /* 2. Anzeige vorbereiten */
    uefi_call_wrapper(BS->HandleProtocol, 3, ST->ConsoleInHandle, &TextInExGuid, (VOID **)&g_inex);
    if (!setup_gop()) {
        slog("BIBIPBA: kein GOP - Textmodus");
        uefi_call_wrapper(ST->ConOut->EnableCursor, 2, ST->ConOut, FALSE);
    }
    /* Tastaturpuffer leeren (z.B. Tastendrücke aus dem Firmware-Menü) */
    uefi_call_wrapper(ST->ConIn->Reset, 2, ST->ConIn, FALSE);

    s.org = g_cfg_ok ? g_cfg.org : "Bibi Endpoint Protection";
    s.msg = g_cfg_ok ? g_cfg.msg : "";

    if (!file_exists(BOOTMGR_PATH)) {
        slog("BIBIPBA: bootmgfw.efi fehlt");
        fatal_screen(&s, "Windows-Bootmanager nicht gefunden",
            "\\EFI\\Microsoft\\Boot\\bootmgfw.efi fehlt. Bitte wenden Sie sich an Ihre IT.");
    }

    if (!g_cfg_ok) {
        message_then_boot(&s, "Benutzerdatei fehlt oder ist beschädigt",
            "Windows startet, BitLocker verlangt ggf. den Wiederherstellungsschlüssel. "
            "Diesen erhalten Sie im Self-Service-Portal oder beim Helpdesk.", 8);
        chainload(&s);
        return EFI_LOAD_ERROR;
    }

    /* 3. Anmeldung, dann Windows */
    login(&s);
    chainload(&s);
    return EFI_LOAD_ERROR;
}
