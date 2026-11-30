/* Test-Ersatz für bootmgfw.efi: meldet den Start (Bildschirm + seriell), liest PCR 8 (TPM2_PCR_Read über TCG2)
 * und schaltet die VM nach einigen Sekunden aus. Nur für die QEMU-Tests – wird nie ausgeliefert. */
#include <efi.h>
#include <efilib.h>
#include "tcg2.h"

static SERIAL_IO_INTERFACE *g_serial;

static void ser(const char *s)
{
    if (!g_serial) return;
    UINTN n = 0; while (s[n]) n++;
    uefi_call_wrapper(g_serial->Write, 3, g_serial, &n, (VOID *)s);
}

static void read_pcr8(char *hexout)
{
    EFI_GUID g = EFI_TCG2_PROTOCOL_GUID;
    EFI_TCG2_PROTOCOL *t = NULL;
    hexout[0] = 0;
    if (EFI_ERROR(uefi_call_wrapper(BS->LocateProtocol, 3, &g, NULL, (VOID **)&t)) || !t) {
        const char *m = "kein-TPM"; int i = 0; while (m[i]) { hexout[i] = m[i]; i++; } hexout[i] = 0; return;
    }
    UINT8 cmd[20] = { 0x80,0x01, 0,0,0,20, 0x00,0x00,0x01,0x7E, 0,0,0,1, 0x00,0x0B, 3, 0x00,0x01,0x00 };
    UINT8 rsp[128];
    for (int i = 0; i < 128; i++) rsp[i] = 0;
    EFI_STATUS st = t->SubmitCommand(t, sizeof cmd, cmd, sizeof rsp, rsp);
    if (EFI_ERROR(st) || rsp[6] || rsp[7] || rsp[8] || rsp[9]) {
        const char *m = "PCR-Read-Fehler"; int i = 0; while (m[i]) { hexout[i] = m[i]; i++; } hexout[i] = 0; return;
    }
    static const char hx[] = "0123456789abcdef";
    for (int i = 0; i < 32; i++) { hexout[i*2] = hx[rsp[30+i] >> 4]; hexout[i*2+1] = hx[rsp[30+i] & 15]; }
    hexout[64] = 0;
}

/* gnu-efi-crt0 ruft efi_main mit System-V-ABI auf (rdi/rsi) – daher kein EFIAPI */
EFI_STATUS efi_main(EFI_HANDLE image, EFI_SYSTEM_TABLE *systab)
{
    InitializeLib(image, systab);
    EFI_GUID sg = SERIAL_IO_PROTOCOL;
    uefi_call_wrapper(BS->LocateProtocol, 3, &sg, NULL, (VOID **)&g_serial);
    char pcr[80];
    read_pcr8(pcr);
    uefi_call_wrapper(ST->ConOut->SetAttribute, 2, ST->ConOut, EFI_WHITE | EFI_BACKGROUND_BLUE);
    uefi_call_wrapper(ST->ConOut->ClearScreen, 1, ST->ConOut);
    Print(L"\r\n\r\n   TEST: Windows Boot Manager gestartet\r\n\r\n   PCR8 = ");
    CHAR16 w[80]; int i = 0; for (; pcr[i] && i < 79; i++) w[i] = (CHAR16)pcr[i]; w[i] = 0;
    Print(L"%s\r\n", w);
    ser("\r\nTESTAPP: Windows Boot Manager gestartet\r\nTESTAPP: PCR8=");
    ser(pcr);
    ser("\r\n");
    uefi_call_wrapper(BS->Stall, 1, 4 * 1000 * 1000);
    uefi_call_wrapper(RT->ResetSystem, 4, EfiResetShutdown, EFI_SUCCESS, 0, NULL);
    return EFI_SUCCESS;
}
