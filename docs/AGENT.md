# Bente24 Agent

Der Agent läuft als Windows-Dienst **„Bente24 Agent“** (`Bente24Agent`, Konto *LocalSystem*) auf jedem verwalteten Laptop/PC. Er

- registriert das Gerät am Bente24-Server (Enrollment-Key),
- meldet sich regelmäßig per Heartbeat (Standard: alle 60 s, während Aufträgen alle 10 s),
- installiert/deinstalliert Software (MSI, EXE, winget, Chocolatey, PowerShell),
- führt Skripte und Neustarts aus,
- setzt **„Admin auf Zeit“** um und entzieht die Rechte zuverlässig wieder,
- überträgt ein Hardware-/Software-Inventar (beim Start, alle 6 Stunden, nach Installationen und auf Anforderung).

Voraussetzungen: Windows 10/11 (oder Server 2016+), .NET Framework 4.8, Netzwerkzugriff auf den Server (Standard-Port 8080).

## Installation

Komplette Build-Ausgabe (u. a. `Bente24.Agent.exe`, `Bente24.Shared.dll`, `Newtonsoft.Json.dll`) auf den Client kopieren und in einer **Eingabeaufforderung als Administrator** ausführen:

```bat
Bente24.Agent.exe install --server http://192.168.178.10:8080 --key DEIN-ENROLLMENT-KEY
```

Der Enrollment-Key steht in der Managementkonsole unter **Einstellungen**.

`install` erledigt:

1. Stoppt einen evtl. laufenden Agent-Dienst.
2. Kopiert alle Dateien nach `%ProgramFiles%\Bente24\Agent` (falls nicht bereits von dort gestartet).
3. Schreibt die Konfiguration nach `%ProgramData%\Bente24\Agent\agent.json`.
4. Legt den Dienst an (`sc create … start= auto obj= LocalSystem`), setzt Beschreibung und Wiederherstellungsoptionen (Neustart nach 1/1/5 Minuten).
5. Startet den Dienst. Der Dienst registriert das Gerät anschließend selbstständig.

Ein erneutes `install` (z. B. mit neuer Version) aktualisiert die Dateien und behält die Registrierung, solange die Server-URL gleich bleibt.

Beim PXE-Deployment ruft `SetupComplete.cmd` automatisch
`Bente24.Agent.exe install --server … --key … --deployment <ID>` auf. Über die Deployment-ID ordnet der Server das neue Gerät zu (Besitzer, Pakete nach Installation).

### Verteilung per Gruppenrichtlinie / Skript

```bat
xcopy \\SERVER\Bente24Deploy\agent "%TEMP%\Bente24Agent\" /e /i /y
"%TEMP%\Bente24Agent\Bente24.Agent.exe" install --server http://SERVER:8080 --key KEY
```

## Befehle

| Befehl | Beschreibung |
|---|---|
| `install --server URL --key KEY [--deployment ID]` | Installiert/aktualisiert den Dienst |
| `uninstall [--purge]` | Stoppt den Dienst, **entfernt alle vom Agent vergebenen befristeten Adminrechte** und löscht den Dienst. `--purge` löscht zusätzlich Konfiguration, Cache und Logs |
| `run` (oder `console`) | Agent im Vordergrund mit Konsolen-Log (zur Fehlersuche; vorher Dienst stoppen). Strg+C beendet |
| `status` | Zeigt Dienststatus, Server, Geräte-ID, Verbindungstest |
| `inventory` | Gibt das Inventar als JSON aus (ohne es zu senden) |
| `bitlocker` | Gibt den BitLocker-/TPM-Status (inkl. Bibi PBA) als JSON aus (nur lesend, ändert nichts) |
| `pba status` | Zustand der Bibi PBA als JSON (nur lesend) |
| `pba remove [--force]` | Notabschaltung der Bibi PBA (siehe Abschnitt „Bibi PBA“) |

Alle Befehle benötigen Administratorrechte (Manifest `requireAdministrator`).

## Dateien und Pfade

| Pfad | Inhalt |
|---|---|
| `%ProgramFiles%\Bente24\Agent\` | Programmdateien |
| `%ProgramData%\Bente24\Agent\agent.json` | Server-URL, Enrollment-Key, Geräte-ID, Agent-Token (DPAPI-verschlüsselt, *LocalMachine*) |
| `%ProgramData%\Bente24\Agent\grants.json` | Lokal angewendete „Admin auf Zeit“-Freigaben |
| `%ProgramData%\Bente24\Agent\completed-jobs.json` | IDs der zuletzt bearbeiteten Aufträge (verhindert Doppelausführung) |
| `%ProgramData%\Bente24\Agent\encryption.json` | BitLocker: IDs der gesicherten Wiederherstellungsschlüssel, erledigte Befehle (keine Schlüssel, keine PINs) |
| `%ProgramData%\Bente24\Agent\cache\` | Temporäre Installationsdateien (werden nach jedem Auftrag gelöscht) |
| `%ProgramData%\Bente24\Agent\logs\agent-JJJJMMTT.log` | Log, 14 Tage Aufbewahrung |

Das Verzeichnis `%ProgramData%\Bente24\Agent` ist auf **SYSTEM** und **Administratoren** beschränkt (Vererbung deaktiviert).

## Kommunikation

- Alle Verbindungen gehen vom Agent zum Server (Polling) – auf dem Client muss kein Port geöffnet werden.
- Authentifizierung über die Header `X-Device-Id` und `X-Agent-Token`. Lehnt der Server das Token ab (HTTP 401, z. B. weil das Gerät in der Konsole gelöscht wurde), registriert sich der Agent automatisch neu.
- Statusmeldungen (Auftragsstatus, Adminrechte) landen in einer Outbox und werden in der richtigen Reihenfolge erneut gesendet, falls der Server kurz nicht erreichbar ist.
- HTTPS wird unterstützt (TLS 1.2), wenn der Server mit Zertifikat betrieben wird. Das Zertifikat muss für Windows vertrauenswürdig sein.

## Aufträge und Installer-Typen

Aufträge werden nacheinander abgearbeitet. Ablauf einer Installation:

1. **Erkennung vorab:** Ist eine Erkennungsregel definiert und erfüllt → Ergebnis *„Bereits installiert“* (Erfolg), es wird nichts ausgeführt.
2. **Download:** Hochgeladene Datei vom Server (`/api/agent/packages/{id}/content`) oder alternativ von der `SourceUrl`. Ist `FileSha256` gesetzt, wird die Prüfsumme verifiziert – bei Abweichung schlägt der Auftrag fehl.
3. **Ausführung** (unsichtbar als SYSTEM, mit Timeout `TimeoutMinutes`; bei Überschreitung wird der Prozessbaum beendet).
4. **Auswertung:** Exit-Code muss in `SuccessExitCodes` stehen (Standard `0, 3010, 1641`; 3010/1641 = *„Neustart erforderlich“*).
5. **Erkennung danach:** Ist eine Regel definiert, muss sie nach der Installation erfüllt sein (bis zu ~15 s Wartezeit), sonst *„Installation gemeldet, aber Erkennungsregel nicht erfüllt“*.
6. Log (Ausgabe des Installers, bei MSI die letzten 200 Zeilen des MSI-Logs, max. 64 KB) wird an den Server übertragen und ist in der Konsole beim Auftrag sichtbar.

| Typ | Ausgeführter Befehl | Hinweise |
|---|---|---|
| **Msi** | `msiexec.exe /i "datei.msi" /qn /norestart /l*v "log" <InstallArguments>` | `InstallArguments` z. B. `ALLUSERS=1 INSTALLDIR="C:\Tools\App"` |
| **Exe** | `"datei.exe" <InstallArguments>` | Silent-Parameter des Herstellers angeben (`/S`, `/silent`, `/quiet` …) |
| **Winget** | `winget install --id "<ID>" --exact --silent --accept-package-agreements --accept-source-agreements --scope machine --disable-interactivity <InstallArguments>` | Keine Datei nötig. winget wird für SYSTEM aus `%ProgramFiles%\WindowsApps\Microsoft.DesktopAppInstaller_*` gestartet. Exit-Codes `0x8A15002B` und `0x8A150061` (bereits installiert/kein Update) gelten als Erfolg |
| **Chocolatey** | `choco install "<ID>" -y --no-progress <InstallArguments>` | Chocolatey muss auf dem Client installiert sein |
| **PowerShell** | `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "skript.ps1" <InstallArguments>` | Hochgeladene `.ps1` oder `ScriptContent`. Exit-Code per `exit 0` / `exit 1` setzen |

### Deinstallation

Reihenfolge der Methoden:

1. `UninstallCommand` (wird über `cmd.exe /c` ausgeführt), z. B. `"C:\Program Files\Notepad++\uninstall.exe" /S`
2. MSI: Erkennungstyp *MsiProductCode* → `msiexec /x {GUID} /qn /norestart`
3. winget/Chocolatey: `winget uninstall --id …` bzw. `choco uninstall … -y`
4. Erkennungstyp *DisplayName* → `QuietUninstallString` aus der Registry, bzw. `UninstallString` (MSI-Einträge werden automatisch zu `msiexec /x {GUID} /qn` umgeschrieben)
5. Sonst: Fehler *„Keine Deinstallationsmethode“*

Nach erfolgreicher Deinstallation darf die Erkennungsregel nicht mehr zutreffen.

### Erkennungsregeln

| Typ | Wert | Beispiel |
|---|---|---|
| `MsiProductCode` | ProductCode | `{23170F69-40C1-2702-2301-000001000000}` |
| `RegistryKey` | `HIVE\Pfad` oder `HIVE\Pfad\|Wertname` (64- und 32-Bit-Ansicht werden geprüft) | `HKLM\SOFTWARE\Mozilla\Mozilla Firefox` · `HKLM\SOFTWARE\7-Zip\|Path` |
| `File` | Datei- oder Ordnerpfad, Umgebungsvariablen erlaubt | `%ProgramFiles%\Notepad++\notepad++.exe` |
| `DisplayName` | Teil des Anzeigenamens unter „Apps & Features“ | `Mozilla Firefox` |

### Beispiele

**7-Zip (MSI)**
- Typ: `Msi`, Datei: `7z2301-x64.msi` hochladen
- Argumente: *(leer)*
- Erkennung: `MsiProductCode` = `{23170F69-40C1-2702-2301-000001000000}`
- Deinstallation: automatisch über den ProductCode

**Firefox (winget)**
- Typ: `Winget`, Paket-ID: `Mozilla.Firefox`
- Erkennung: `DisplayName` = `Mozilla Firefox`
- Deinstallation: automatisch (`winget uninstall`)

**Notepad++ (EXE)**
- Typ: `Exe`, Datei: `npp.8.6.Installer.x64.exe`
- Argumente: `/S`
- Erkennung: `File` = `%ProgramFiles%\Notepad++\notepad++.exe`
- Deinstallation: `"%ProgramFiles%\Notepad++\uninstall.exe" /S`

**Einstellung per PowerShell**
- Typ: `PowerShell`, ScriptContent:
  ```powershell
  New-Item -Path 'HKLM:\SOFTWARE\Firma' -Force | Out-Null
  Set-ItemProperty -Path 'HKLM:\SOFTWARE\Firma' -Name 'Konfiguriert' -Value 1
  exit 0
  ```
- Erkennung: `RegistryKey` = `HKLM\SOFTWARE\Firma|Konfiguriert`

### Weitere Auftragstypen

| Typ | Parameter |
|---|---|
| `RunScript` | `script` (PowerShell-Inhalt), optional `timeoutMinutes` (Standard 30) |
| `Reboot` | optional `delaySeconds` (Standard 300) und `message`. Der Erfolg wird **vor** dem Neustart gemeldet; der Benutzer sieht die Windows-Neustartmeldung und kann mit `shutdown /a` abbrechen |
| `RefreshInventory` | – |

## Admin auf Zeit

Der Server liefert bei jedem Heartbeat den **Soll-Zustand**: alle aktuell aktiven Freigaben für das Gerät (Konto + Ablaufzeit). Der Agent gleicht ab:

- **Neue Freigabe:** Das Konto (z. B. `LAPTOP01\yannick`, `DOMAIN\user`, `AzureAD\user@contoso.com`) wird mit `net localgroup <Administratoren> <Konto> /add` zur lokalen Administratoren-Gruppe hinzugefügt. Der Gruppenname wird sprachunabhängig über die SID `S-1-5-32-544` ermittelt („Administratoren“ / „Administrators“).
- **War das Konto schon vorher Administrator**, wird das vermerkt (`WasMemberBefore`) und es wird beim Ablauf **nicht** entfernt. Der Agent entfernt nur Mitgliedschaften, die er selbst hinzugefügt hat.
- **Ablauf / Widerruf:** Fehlt die Freigabe im Soll-Zustand (Admin oder Benutzer hat beendet) oder ist sie abgelaufen, wird das Konto wieder entfernt.
- **Offline-Schutz:** Zusätzlich prüft ein lokaler Timer alle 30 Sekunden die Ablaufzeiten in `grants.json` – auch ohne Serververbindung und nach einem Neustart werden Rechte pünktlich entzogen. Zeitabweichungen zwischen Client und Server werden über die Serverzeit aus dem Heartbeat ausgeglichen.
- Jede Änderung wird an den Server gemeldet (*Applied*, *Removed*, *Failed*) und ist in der Konsole sichtbar.
- Bei `uninstall` werden alle vom Agent vergebenen Rechte entfernt.

**Hinweise für Benutzer** (werden per `msg.exe` angezeigt, sofern vorhanden – auf Windows Home fehlt `msg.exe`):

- Eine neue Gruppenmitgliedschaft wirkt erst bei einer **neuen Anmeldung**. Sofort funktioniert: bei einer **UAC-Abfrage** das *eigene* Konto mit Kennwort eingeben (die UAC-Anmeldung erzeugt ein neues Token mit Adminrechten).
- Für Admin-Rechte im Explorer/Desktop: ab- und wieder anmelden.
- Nach Ablauf bleibt eine bereits laufende, erhöhte Anwendung bis zu ihrem Ende erhöht – neue Erhöhungen sind nicht mehr möglich.

Azure-AD-Konten: Das Konto muss im Format `AzureAD\benutzer@domain.tld` hinterlegt sein. Zur Prüfung der Mitgliedschaft wird die SID aufgelöst; das klappt, sobald sich der Benutzer einmal am Gerät angemeldet hat.

## Festplattenverschlüsselung (BitLocker) – Bibi Endpoint Protection

Ist in der Konsole unter **Einstellungen → Festplattenverschlüsselung** die Richtlinie aktiviert, setzt der Agent
BitLocker mit **Pre-Boot-Authentifizierung (TPM + PIN)** durch. Er arbeitet in einem eigenen Thread alle 5 Minuten
(während der Verschlüsselung alle 2 Minuten) und sofort, wenn der Heartbeat neue Anweisungen liefert.

### Grundregeln

- Es wird **nie verschlüsselt, bevor der Server die Sicherung des Wiederherstellungsschlüssels bestätigt** hat.
- Es wird **nie entschlüsselt** und nie das letzte Wiederherstellungskennwort entfernt.
- Die **PIN** wird nur im Arbeitsspeicher gehalten, nie protokolliert und nie auf die Festplatte geschrieben.
- Ist ein Gerät in der Konsole **ausgenommen**, erzwingt der Agent nichts – bereits vorhandene Schlüssel werden aber weiterhin gesichert.

### Ablauf auf dem Systemlaufwerk

1. BitLocker-Richtlinie in die Registry schreiben (siehe unten).
2. Voraussetzungen prüfen: Windows Pro/Enterprise/Education, TPM vorhanden und bereit.
3. Wiederherstellungskennwort (48 Ziffern) anlegen und **auf dem Server sichern**.
4. TPM-Schutz hinzufügen – **TPM+PIN**, falls der Benutzer bereits im Portal eine PIN festgelegt hat, sonst zunächst nur TPM.
5. Verschlüsselung starten (XTS-AES 256, standardmäßig nur belegter Speicher). Der Benutzer kann normal weiterarbeiten.
6. Fehlt die geforderte PIN, erinnert der Agent den Benutzer höchstens alle 8 Stunden per Meldung, sie im Portal festzulegen.
   Sobald sie gesetzt ist, ersetzt der Agent den TPM-Schutz durch TPM+PIN (pro Laufwerk ist nur **eine** TPM-basierte
   Schutzvorrichtung erlaubt). Schlägt das fehl (z.B. PIN zu kurz), wird der TPM-Schutz wiederhergestellt.

Weitere Fälle:
- **Geräteverschlüsselung „wartet auf Aktivierung“** (neue Geräte mit vorverschlüsseltem Laufwerk ohne TPM-Schutz):
  Schlüssel sichern, TPM-Schutz hinzufügen, Schutz einschalten. Die vorhandene Methode (oft XTS-AES 128) bleibt erhalten.
- **Angehaltener Schutz** wird wieder eingeschaltet – außer der Agent hat ihn selbst in den letzten 24 Stunden auf
  Anweisung der Konsole angehalten. Für Wartung (BIOS-Update) daher **„BitLocker anhalten“ in der Konsole** verwenden,
  nicht `manage-bde -protectors -disable` von Hand.
- **Entschlüsselung läuft** (manuell gestartet): Der Agent greift nicht ein und verschlüsselt nach Abschluss erneut.

### Feste Datenlaufwerke

Wenn aktiviert und das Systemlaufwerk vollständig verschlüsselt und geschützt ist: Wiederherstellungskennwort anlegen und
sichern, Verschlüsselung starten, **automatische Entsperrung** einschalten. Gesperrte (fremde) Laufwerke werden ignoriert,
Wechseldatenträger nicht verschlüsselt.

### Befehle aus Konsole und Portal

| Befehl | Wirkung |
|---|---|
| PIN setzen (Portal) | Ersetzt TPM bzw. TPM+PIN durch TPM+PIN mit neuer PIN |
| Wiederherstellungsschlüssel rotieren | Neues Kennwort anlegen → sichern → erst danach alte Kennwörter löschen |
| BitLocker anhalten | `DisableKeyProtectors(1)`: Schutz bis zum nächsten Neustart aus |

Jeder Befehl wird quittiert (Erfolg/Fehler mit Meldung). Auf Geräten ohne BitLocker werden Befehle sofort mit Fehler quittiert.

### Lokale Richtlinie (HKLM\SOFTWARE\Policies\Microsoft\FVE)

| Wert | Inhalt |
|---|---|
| `UseAdvancedStartup=1`, `EnableBDEWithNoTPM=0` | Zusätzliche Authentifizierung beim Start, nur mit TPM |
| `UseTPM=2`, `UseTPMPIN=2`, `UseTPMKey=2`, `UseTPMKeyPIN=2` | Alle TPM-Varianten **erlaubt** (PIN „erlaubt“ statt „erforderlich“, damit bis zur PIN-Vergabe TPM-only möglich ist; die Pflicht setzt Bente24 über die Compliance durch) |
| `UseEnhancedPin`, `MinimumPIN` | Erweiterte PIN / Mindestlänge laut Richtlinie |
| `OSEnablePrebootInputProtectorsOnSlates=1` | PIN-Eingabe auch auf Touch-Geräten erlauben |
| `EncryptionMethodWithXtsOs/Fdv` | Verschlüsselungsmethode (6 = XTS-AES 128, 7 = XTS-AES 256), `…Rdv=4` (AES-CBC 128) |
| `OSRecovery…`, `FDVRecovery…` | Wiederherstellungskennwort erlaubt, **keine AD-Sicherung erforderlich** (Sicherung erfolgt in Bente24) |

Nur abweichende Werte werden geschrieben. **Domänen-Gruppenrichtlinien können diese Werte überschreiben** – verlangt eine
GPO z.B. AD-Sicherung oder verbietet die Start-PIN, schlägt die Durchsetzung mit einer entsprechenden Meldung fehl.

### Manuelle Kontrolle

```powershell
manage-bde -status
manage-bde -protectors -get C:
& "C:\Program Files\Bente24\Agent\Bente24.Agent.exe" bitlocker
```

Log-Einträge stehen wie gewohnt in `agent-JJJJMMTT.log` (Suchbegriffe „BitLocker“, „Wiederherstellung“, „TPM“).

### Bekannte Grenzen

- **Windows Home** hat kein vollwertiges BitLocker – Status „nicht unterstützt“.
- **TPM** muss im BIOS/UEFI aktiviert sein; ohne TPM wird nicht verschlüsselt.
- Die Pre-Boot-PIN wird mit **US-Tastaturlayout** eingegeben (Y/Z und Sonderzeichen liegen anders!) – bei erweiterten PINs
  am besten nur Buchstaben a–x und Ziffern verwenden.
- Die PIN wird vom Portal über den Server zum Agent übertragen – **HTTPS verwenden**, sonst geht sie im Klartext durchs Netz.
- Pro Laufwerk ist nur eine TPM-basierte Schutzvorrichtung möglich (TPM *oder* TPM+PIN).

## Bibi PBA (Pilot) – grafische Anmeldung vor dem Systemstart

Für einzelne, in der Konsole freigeschaltete Geräte ersetzt die **Bibi PBA** die BitLocker-PIN: Vor dem Windows Boot Manager
startet `BibiPBA.efi` (grafischer Login, deutsches Tastaturlayout) und prüft Benutzername + Passwort gegen die
Benutzerdatei `users.dat` (PBKDF2-Hashes, vom Server aus dem AD-Passwort der letzten Portal-Anmeldung erzeugt).
Erst nach erfolgreicher Anmeldung startet Windows.

### Voraussetzungen

| Voraussetzung | Prüfung durch den Agent |
|---|---|
| UEFI (kein Legacy-BIOS) | `GetFirmwareType` |
| **Secure Boot aus** (die PBA ist nicht von Microsoft signiert) | `HKLM\SYSTEM\CurrentControlSet\Control\SecureBoot\State\UEFISecureBootEnabled` |
| BitLocker verfügbar, TPM bereit | wie oben |
| Systemlaufwerk verschlüsselt (oder in Verschlüsselung) mit TPM-Schutz | WMI `Win32_EncryptableVolume` |
| `pba\BibiPBA.efi` im Agent-Verzeichnis | wird vom Build mitgeliefert |
| mindestens ein PBA-Benutzer | Gerätebesitzer muss sich einmal im Portal angemeldet haben |

Solange eine Voraussetzung fehlt, ändert der Agent nichts und meldet den Grund (`Pba.UnsupportedReason`); das Gerät bleibt beim
normalen BitLocker-Schutz (ggf. mit PIN).

### Was der Agent beim Aktivieren tut

1. **Sicherheitsnetz:** Wiederherstellungskennwort vorhanden und auf dem Server gesichert – sonst keine Änderung.
2. **EFI-Systempartition** temporär mit `mountvol <Buchstabe>: /S` einhängen, `\EFI\Bibi\BibiPBA.efi` und `\EFI\Bibi\users.dat`
   schreiben (Prüfsumme wird nach dem Schreiben verifiziert), wieder aushängen. `\EFI\Microsoft` wird nie verändert.
3. **Firmware-Booteintrag** „Bibi PBA“: `bcdedit /copy {bootmgr} /d "Bibi PBA"`, `bcdedit /set {id} path \EFI\Bibi\BibiPBA.efi`,
   `bcdedit /set {fwbootmgr} displayorder {id} /addfirst`.
4. **TPM-Bindung:** Alle TPM-basierten Schutzvorrichtungen (TPM, TPM+PIN …) werden durch einen TPM-Schutz mit dem PCR-Profil
   **0, 2, 4, 8, 11** ersetzt (PCR 4 = Bootmanager inkl. PBA, PCR 8 = von der PBA gemessene Benutzerdatei).
5. **Übergang:** Weil sich dadurch die TPM-Messwerte ändern, wird BitLocker **für genau einen Neustart angehalten**
   (`DisableKeyProtectors(1)`). Beim ersten Start über die PBA entsperrt Windows mit dem Klartextschlüssel und versiegelt den
   TPM-Schutz danach automatisch neu – ab dann gibt das TPM den Schlüssel nur noch frei, wenn genau diese PBA mit genau dieser
   Benutzerdatei gestartet wurde. Der Benutzer erhält einen Hinweis (msg.exe).

Ein Übergang wird dauerhaft vorgemerkt und in jedem Durchlauf wiederholt, bis das Anhalten geklappt hat. Solange er offen ist,
setzt der Agent BitLocker **nicht** manuell fort (sonst würde an die Messwerte ohne PBA versiegelt).
Bitte nach der Aktivierung **„Neu starten“** wählen (nicht „Herunterfahren“ mit Schnellstart).

Jede neue Benutzerdatei (z.B. Passwortänderung + Portal-Anmeldung, neuer Besitzer) löst ebenfalls einen Übergang aus (PCR 8 ändert sich).

Während die PBA aktiv ist, wird keine BitLocker-PIN verlangt; PIN-Befehle aus dem Portal werden mit
„Gerät nutzt Bibi PBA – keine PIN erforderlich“ quittiert. Neu verschlüsselte Geräte erhalten direkt den TPM-Schutz mit PBA-Profil.

### Deaktivieren

Wird die PBA in der Konsole für das Gerät abgeschaltet: Sicherheitsnetz → TPM-Schutz zurück auf Windows-Standard →
Booteintrag entfernen (`bcdedit /delete {id}`) → `\EFI\Bibi` löschen → BitLocker für einen Neustart anhalten.
Verlangt die Richtlinie eine PIN, fordert das Portal den Benutzer danach wieder dazu auf.

### Kommandozeile

```powershell
& "C:\Program Files\Bente24\Agent\Bente24.Agent.exe" pba status
```
```powershell
& "C:\Program Files\Bente24\Agent\Bente24.Agent.exe" pba remove
```

`pba remove` ist die **Notabschaltung** (z.B. Server nicht erreichbar). Ohne `--force` nur, wenn ein Wiederherstellungskennwort
nachweislich gesichert wurde (`encryption.json`). Der Dienst installiert die PBA danach erst wieder, wenn sie in der Konsole einmal
deaktiviert und erneut aktiviert wurde. Manuell geht es auch mit `bcdedit /enum firmware` (Eintrag mit Pfad `\EFI\Bibi\BibiPBA.efi`
suchen) und `bcdedit /delete {id}` – danach unbedingt `manage-bde -protectors -disable C: -RebootCount 1`.

### Wiederherstellung und bekannte Grenzen

- **Startet die PBA nicht** (Datei beschädigt, Secure Boot eingeschaltet, Booteintrag verschwunden), bootet die Firmware direkt den
  Windows Boot Manager. Die Messwerte passen dann nicht → BitLocker zeigt den **Wiederherstellungsbildschirm**. Den Schlüssel gibt es
  im Self-Service-Portal (Verschlüsselung → Wiederherstellungsschlüssel) oder beim Helpdesk (Konsole → Schlüssel suchen). Daten gehen
  dabei nicht verloren.
- **Windows-Funktionsupdates** setzen gelegentlich die Bootreihenfolge zurück. Der erste Start danach verlangt dann einmalig den
  Wiederherstellungsschlüssel; der Agent repariert die Reihenfolge beim nächsten Durchlauf (Hinweis im Status).
- **Secure Boot später eingeschaltet:** Die PBA kann nicht mehr starten (siehe oben); der Agent ändert nichts und meldet
  „Secure Boot ist aktiv – Bibi PBA kann nicht starten“.
- **BIOS-/Firmware-Updates** ändern PCR 0/2 – vorher in der Konsole „Für einen Neustart anhalten“ verwenden.
- Ungeprüft auf echter Hardware (Pilot): Anlegen des Firmware-Eintrags über `bcdedit /copy {bootmgr}`, WMI-Methode
  `GetKeyProtectorPlatformValidationProfile`, Parameter `DisableCount` von `DisableKeyProtectors`.
- Zustandsdatei: `%ProgramData%\Bente24\Agent\pba.json` (keine Geheimnisse).

## Fehlersuche

1. `Bente24.Agent.exe status` – Dienststatus, Konfiguration und Verbindungstest.
2. Log lesen: `%ProgramData%\Bente24\Agent\logs\agent-<Datum>.log`.
3. Interaktiv debuggen: `sc stop Bente24Agent`, dann `Bente24.Agent.exe run`.

| Problem | Lösung |
|---|---|
| „Registrierung abgelehnt (401/403)“ | Enrollment-Key falsch → `install --server … --key <richtiger Key>` erneut ausführen |
| „Serverkommunikation fehlgeschlagen“ | Server-URL/Port, Windows-Firewall auf dem Server (TCP 8080), DNS prüfen. Der Agent versucht es mit steigenden Abständen (max. 5 Min.) erneut |
| Gerät in Konsole gelöscht | Agent registriert sich beim nächsten Heartbeat automatisch neu (neue Geräte-ID) |
| winget-Paket schlägt fehl | App Installer aktuell? Unter SYSTEM ist `winget` erst nach der ersten Benutzeranmeldung bzw. Store-Aktualisierung vorhanden. Paket-ID mit `winget search` prüfen; manche Pakete unterstützen `--scope machine` nicht → `InstallArguments` leer lassen und Paket ohne Scope testen |
| MSI Exit 1618 | Eine andere Installation läuft (z. B. Windows Update) → Auftrag später wiederholen |
| MSI Exit 1603 | Siehe MSI-Log im Auftragsdetail (nach „Value 3“ suchen) |
| „Erkennungsregel nicht erfüllt“ | Regel prüfen (z. B. 32-Bit-Pfad `%ProgramFiles(x86)%`), Installation lief evtl. ins Benutzerprofil |
| Adminrechte werden nicht entzogen | `grants.json` und Log prüfen; schlägt das Entfernen fehl, wird es bei jedem Durchlauf (30 s) erneut versucht |
| Token nicht entschlüsselbar (z. B. nach Klonen der Festplatte) | Agent verwirft das Token automatisch und registriert sich neu |
