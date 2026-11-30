# Bente24.Pba.Efi – Bibi PBA (UEFI)

Grafische Pre-Boot-Authentifizierung für Bibi Endpoint Protection. Ausführliche Beschreibung, Sicherheitsmodell
und Bedienung: [docs/PBA.md](../../docs/PBA.md).

| Pfad | Inhalt |
|---|---|
| `src/main.c` | UEFI-Einstieg: Messung (TCG2/PCR 8), GOP, Tastatur, Sperrzeit (NVRAM), Start von `bootmgfw.efi` |
| `src/ui.c`, `src/gfx.c` | Bildschirmaufbau und Software-Rendering (auch auf dem Host lauffähig) |
| `src/crypto.c` | SHA-256, HMAC-SHA256, PBKDF2-HMAC-SHA256 |
| `src/users.c` | Parser für `\EFI\Bibi\users.dat`, Benutzerprüfung, UTF-8 |
| `src/keymap.c` | deutsche Tastaturbelegung inkl. AltGr und Tottasten |
| `src/font_data.h` | erzeugt von `tools/genfont.py` (DejaVu Sans) |
| `tests/` | Host-Tests, Vorschau, C#-Querprüfung, QEMU/OVMF/swtpm-Integrationstests |
| `dist/BibiPBA.efi` | fertiges Binary (wird vom Agent ausgeliefert) + `SHA256SUMS` |

```bash
make && make test && tests/run-qemu.sh
```
