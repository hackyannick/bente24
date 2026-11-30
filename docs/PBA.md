# Bibi PBA – grafische Pre-Boot-Authentifizierung

Die **Bibi PBA** ist ein eigenes UEFI-Programm (`BibiPBA.efi`), das **vor Windows** startet: ein grafischer
Anmeldebildschirm mit Benutzername und Passwort (deutsche Tastaturbelegung). Erst nach erfolgreicher Anmeldung
wird der Windows-Bootmanager gestartet. Die PBA ist eine **Pilotfunktion** und wird in Bente24 **pro Gerät**
freigeschaltet; Standard bleibt die BitLocker-PIN (TPM+PIN).

Quellcode: [`src/Bente24.Pba.Efi`](../src/Bente24.Pba.Efi) (C, gnu-efi). Das fertige Binary liegt unter
`src/Bente24.Pba.Efi/dist/BibiPBA.efi` (mit `SHA256SUMS`) und wird vom Agent ausgeliefert.

---

## Ablauf beim Start

```
Firmware ──► \EFI\Bibi\BibiPBA.efi          (erster Eintrag in der UEFI-Bootreihenfolge)
              │ 1. \EFI\Bibi\users.dat lesen und in PCR 8 messen (TCG2), bevor etwas angezeigt wird
              │ 2. Anmeldemaske: Benutzer + Passwort, Prüfung gegen PBKDF2-Verifier
              │ 3. bei Erfolg:
              ▼
           \EFI\Microsoft\Boot\bootmgfw.efi  ──► BitLocker entsperrt über das TPM ──► Windows-Anmeldung (AD)
```

## Sicherheitsmodell

Die PBA ist ein **Tor vor dem Bootmanager**, das kryptographisch an BitLocker gekoppelt ist:

- Das Systemlaufwerk ist mit einem **TPM-Schutz** (statt TPM+PIN) verschlüsselt, dessen PCR-Profil
  **0, 2, 4, 8, 11** umfasst:
  - **PCR 0/2** – Firmware und Option-ROMs
  - **PCR 4** – Bootmanager-Code: die Firmware misst `BibiPBA.efi` und danach `bootmgfw.efi` hinein
  - **PCR 8** – die PBA misst den kompletten Inhalt von `users.dat` hinein (bzw. `BIBIPBA-NOUSERS`, wenn die
    Datei fehlt oder ungültig ist)
  - **PCR 11** – BitLocker-Zugriffskontrolle
- Wer die PBA **überspringt** (z.B. direkt den Windows-Bootmanager startet), **verändert** sie oder die
  Benutzerdatei **manipuliert** (eigenen Benutzer eintragen), ändert PCR 4 bzw. PCR 8. Das TPM gibt den
  BitLocker-Schlüssel dann **nicht** frei – BitLocker verlangt den **Wiederherstellungsschlüssel**.
- **Secure Boot muss ausgeschaltet sein**, weil `BibiPBA.efi` nicht von Microsoft signiert ist. (Alternative:
  eigene Secure-Boot-Schlüssel – nicht Teil dieses Piloten.) Ohne Secure Boot verwendet BitLocker das obige
  PCR-Profil statt PCR 7.
- **Fail to recovery, nie unbootbar:** Fehlt die Benutzerdatei oder ist sie beschädigt, zeigt die PBA einen Hinweis
  und startet Windows trotzdem – durch die abweichende PCR-8-Messung fragt BitLocker dann nach dem
  Wiederherstellungsschlüssel. Startet die PBA gar nicht (z.B. Secure Boot wieder eingeschaltet), bootet die
  Firmware den nächsten Eintrag (Windows) – ebenfalls mit BitLocker-Wiederherstellung. Daten gehen nie verloren;
  der Schlüssel ist im Self-Service-Portal und in der Konsole abrufbar.
- Passwörter werden in der PBA **nie gespeichert**: `users.dat` enthält nur PBKDF2-HMAC-SHA256-Verifier
  (16 Byte Salt, Standard 60 000 Iterationen). Passwortpuffer werden nach der Prüfung überschrieben.
- **Fehlversuche:** nach `maxfail` Fehlversuchen greift eine Sperrzeit (30 s, dann verdoppelt bis 15 min). Der
  Zähler liegt in einer nichtflüchtigen UEFI-Variable (`BibiPbaFail`) und wird **vor** jeder Prüfung erhöht – ein
  Neustart oder Stromausfall setzt ihn nicht zurück. Erfolgreiche Anmeldung setzt ihn auf 0.

### Was passiert bei Änderungen am Gerät?

| Ereignis | Folge |
|---|---|
| Benutzerliste ändert sich (neuer Besitzer, Passwortänderung beim Portal-Login) | Der Agent hält BitLocker für **einen** Neustart an und schreibt die neue `users.dat`; Windows versiegelt den Schlüssel danach automatisch mit den neuen PCR-Werten. |
| BIOS-/Firmware-Update | Vorher in der Konsole „BitLocker für einen Neustart anhalten“, sonst einmalig Wiederherstellungsschlüssel. |
| Windows-Funktionsupdate setzt die Bootreihenfolge zurück („Windows Boot Manager“ wieder zuerst) | Die PBA wird übersprungen → **einmalig BitLocker-Wiederherstellung**. Der Agent stellt die Reihenfolge danach wieder her. |
| Secure Boot wird eingeschaltet | Die PBA startet nicht mehr → BitLocker-Wiederherstellung. PBA in der Konsole deaktivieren oder Secure Boot wieder ausschalten. |
| `users.dat` gelöscht/beschädigt | Hinweis in der PBA, danach Windows mit BitLocker-Wiederherstellung. |

## Bedienung

- **Benutzername:** Windows-Anmeldename. `DOMÄNE\name` und `name@domäne` werden akzeptiert (die Domäne wird
  ignoriert, Groß-/Kleinschreibung egal). Der zuletzt angemeldete Name wird vorbelegt.
- **Passwort:** das AD-Passwort **vom letzten Login im Self-Service-Portal** (siehe unten).
- **Tastatur:** deutsche Belegung (QWERTZ) inkl. Umlauten, ß, AltGr-Zeichen (`@ € { [ ] } \ ~ |`) und
  Tottasten (`^ ´ \``, wie unter Windows: Taste + Leertaste ergibt das Zeichen selbst). **F2** schaltet auf US um.
- **Tab / ↑ / ↓:** Feld wechseln · **Esc:** Feld leeren · **Enter:** weiter/anmelden
- **F10:** Neustart · **F12:** Ausschalten
- Hinweis bei aktiver **Feststelltaste** (wenn die Firmware den Zustand meldet).

## Woher kommt das Passwort? („gegen das AD“)

Vor dem Windows-Start gibt es kein Netzwerk, also auch keine Live-Prüfung gegen einen Domänencontroller.
Bente24 verwendet deshalb **zwischengespeicherte Verifier**:

1. Der Benutzer meldet sich mit seinem **AD-Konto am Self-Service-Portal** an (LDAP-Bind gegen den DC).
2. Der Server berechnet dabei aus dem Passwort einen PBKDF2-Verifier und verteilt ihn an die PBA-Geräte, deren
   Besitzer der Benutzer ist (optional zusätzlich an alle Geräte für Administratoren als Notfallzugang).
3. Der Agent schreibt `users.dat` auf die EFI-Systempartition.

**Folge:** Nach einer Passwortänderung im AD gilt an der PBA so lange das **alte** Passwort, bis sich der Benutzer
einmal im Portal anmeldet. Das Portal zeigt den Stand („PBA-Passwort vom …“).

## Dateiformat `\EFI\Bibi\users.dat`

UTF-8 ohne BOM, Zeilenende LF (CRLF wird toleriert). Erzeugt von `PbaUsersFile.Build` (C#) bzw.
`tests/mkusers.py` (Python) – beide byte-identisch.

```
BIBIPBA 1
org=<Organisation>
msg=<Hinweistext>
maxfail=<n>
user=<benutzer>\t<anzeigename>\t<iterationen>\t<salt-hex, 32 Zeichen>\t<hash-hex, 64 Zeichen>
...
end
```

- `benutzer` klein geschrieben, ohne Domäne; Verifier = PBKDF2-HMAC-SHA256(UTF-8(Passwort, NFC), Salt, Iterationen, 32 Byte)
- Die Datei ist nur gültig mit Kopfzeile `BIBIPBA 1`, Endmarke `end` (Schutz gegen abgeschnittene Dateien) und
  mindestens einem Benutzer; sonst greift der Fehlerpfad (Hinweis + Weiterstart in die Wiederherstellung).
- Versionskennung (für den Abgleich durch den Agent): erste 16 Hex-Zeichen von SHA-256 über den Dateiinhalt.

## Aus dem Quellcode bauen (Linux / WSL)

```bash
sudo apt install gnu-efi build-essential python3-pil fonts-dejavu-core   # einmalig
cd src/Bente24.Pba.Efi
make            # build/BibiPBA.efi (+ build/bootmgfw-test.efi für Tests)
make test       # Host-Unit-Tests: SHA-256/HMAC/PBKDF2 (NIST/RFC-Vektoren), Parser, Tastaturbelegung
make preview    # Bildschirme als PPM auf dem Host rendern (ohne UEFI)
make dist       # build/BibiPBA.efi nach dist/ kopieren und SHA256SUMS erzeugen
make fonts      # Glyphenatlanten (src/font_data.h) aus DejaVu Sans neu erzeugen
```

Windows-Benutzer müssen nichts bauen – der Agent liefert `dist/BibiPBA.efi` aus.

## Tests

| Test | Inhalt |
|---|---|
| `make test` | 33 Host-Prüfungen: SHA-256 (FIPS 180-4), HMAC (RFC 4231), PBKDF2 (RFC 7914), Benutzernamen-Normalisierung, Parser inkl. Fehlerfälle, deutsche Belegung/AltGr/Tottasten, Querprüfung gegen Python-`hashlib` |
| `tests/cross-csharp.sh` | `users.dat` aus dem C#-Code (`Bente24.Shared`) wird vom C-Parser akzeptiert, Passwörter verifizieren (benötigt mono) |
| `tests/run-qemu.sh` | QEMU + OVMF (+ swtpm): Anmeldemaske, Anmeldung mit deutscher Belegung und AltGr, Vorbelegung, Fehlversuche + Sperrzeit (auch über Neustart), fehlende/beschädigte Benutzerdatei, PCR-8-Messung (gleiche Datei → gleicher Wert, geänderte/fehlende Datei → anderer Wert). Als `bootmgfw.efi` dient ein Test-Programm, das den Start meldet und PCR 8 ausliest. |

## Grenzen des Piloten

- Keine Live-Prüfung gegen das AD (siehe oben); Passwortstand = letzter Portal-Login.
- Secure Boot muss aus sein.
- Windows-Funktionsupdates können die Bootreihenfolge zurücksetzen → einmalige BitLocker-Wiederherstellung.
- Nur x86_64-UEFI (kein Legacy-BIOS, kein ARM).
- Physische Angriffe auf den laufenden Rechner (DMA, Kaltstart, TPM-Bus-Sniffing) sind nicht Gegenstand der
  PBA – wie bei TPM-only-BitLocker generell.
- Die 102. Taste deutscher Tastaturen (`< > |`) wird von vielen Firmwares nicht gemeldet; `|` ist über AltGr nur
  verfügbar, wenn die Firmware die Taste liefert.
