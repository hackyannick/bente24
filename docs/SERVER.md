# Bente24 Server

Der Server (`Bente24.Server.exe`, .NET Framework 4.8) stellt bereit:

- **REST-API** für Managementkonsole und Agents
- **Self-Service-Webportal** (Softwarekatalog, Meine Geräte, Meine Anfragen, Admin auf Zeit, Genehmigungen)
- **Paket-Repository** (hochgeladene Installationsdateien)
- **PXE** (TFTP, ProxyDHCP, iPXE-Skripte, WinPE-Dateien für das OS-Deployment – siehe `docs/PXE.md`)

## Installation (Windows)

Voraussetzung: Windows 10/11 oder Windows Server 2016+ mit .NET Framework 4.8 (z. B. als VM in Proxmox/Hyper-V).

1. Build-Ausgabe (`src/Bente24.Server/bin/Release/net48/`) nach z. B. `C:\Program Files\Bente24\Server` kopieren.
2. Eingabeaufforderung **als Administrator**:
   ```bat
   "C:\Program Files\Bente24\Server\Bente24.Server.exe" install --port 8080
   ```
   Das legt den Dienst `Bente24Server` (Autostart, Neustart bei Fehlern) an, erstellt Firewall-Regeln
   (TCP 8080, UDP 67/69/4011) und startet den Dienst.
3. Passwort des ersten Administrators steht in `C:\ProgramData\Bente24\Server\initial-admin-password.txt`
   (Benutzer `admin`). Nach der ersten Anmeldung ändern und die Datei löschen.
4. Webportal öffnen: `http://<server-ip>:8080/`

Deinstallation: `Bente24.Server.exe uninstall` (das Datenverzeichnis bleibt erhalten).

### Konsolenmodus (Test/Fehlersuche)

```bat
Bente24.Server.exe console --data D:\bente24-test --port 18080
```

Ohne Administratorrechte braucht `HttpListener` eine URL-Reservierung:
`netsh http add urlacl url=http://+:8080/ user=Jeder`

Unter Linux/Mono startet der Server ebenfalls im Konsolenmodus (Datenverzeichnis `~/.bente24-server`);
das ist für Tests gedacht, produktiv ist Windows vorgesehen.

## Datenverzeichnis

Standard: `%ProgramData%\Bente24\Server`

| Pfad | Inhalt |
|------|--------|
| `server.config.json` | HTTP-Port und Präfixe (`{"httpPort":8080,"httpPrefixes":["http://+:8080/"]}`) |
| `db\*.json` | Datenbank (Geräte, Pakete, Aufträge, Benutzer, Einstellungen, Audit-Log …), atomar geschrieben |
| `packages\<paket-id>\` | hochgeladene Installationsdateien |
| `pxe\tftp\` | `undionly.kpxe`, `ipxe.efi` |
| `pxe\http\` | `wimboot`, `winpe\BCD`, `winpe\boot.sdi`, `winpe\boot.wim` |
| `db\recoverykeys.json` | BitLocker-Wiederherstellungsschlüssel (Kennwörter DPAPI-geschützt) |
| `db\encryptioncommands.json` | offene PIN-/Rotations-/Anhalte-Befehle (PIN DPAPI-geschützt) |
| `db\pbacredentials.json` | PBA-Kennwort-Verifier (PBKDF2-Salt + Hash, beim Login erzeugt) |
| `secret.key` | nur ohne DPAPI (Mono/Tests): Schlüssel für die Geheimnis-Verschlüsselung |
| `logs\server-yyyyMMdd.log` | Protokoll |
| `wwwroot\` (optional) | überschreibt das mitgelieferte Webportal (eigenes Branding) |

**Backup:** Dienst stoppen und das komplette Datenverzeichnis sichern.
Die Wiederherstellungsschlüssel sind per DPAPI an **diesen Rechner** gebunden (LocalMachine) – ein Backup lässt sich
nur auf derselben Windows-Installation entschlüsseln. Sichern Sie daher den Server zusätzlich als komplettes
System-Image (z.B. Proxmox-/Hyper-V-Backup der VM) – siehe `docs/ENCRYPTION.md`.

## Wichtige Einstellungen (Managementkonsole → Einstellungen)

- **Öffentliche Server-URL** – unter dieser Adresse erreichen Agents und iPXE den Server
  (z. B. `http://192.168.178.10:8080`). Wird beim ersten Start automatisch ermittelt.
- **Registrierungsschlüssel** – wird bei der Agent-Installation angegeben (`--key`).
- **Self-Service** – automatische Genehmigung von Katalog-Anfragen bzw. Admin-auf-Zeit, maximale Dauer.
- **PXE** – siehe `docs/PXE.md`.
- **Festplattenverschlüsselung** (Bibi Endpoint Protection) – BitLocker-Richtlinie, Pre-Boot-PIN, Bibi PBA, siehe `docs/ENCRYPTION.md`.
- **AD-Anmeldung** – Portal-/Konsolen-Login mit dem AD-Konto (LDAP/LDAPS), Quelle der PBA-Kennwörter, siehe `docs/AD.md`.

## Sicherheit

- Passwörter: PBKDF2-SHA256 (100 000 Iterationen); Sitzungen 12 h gleitend (im Speicher – nach Neustart neu anmelden).
- Agents authentifizieren sich mit Geräte-ID + geheimem Token (serverseitig nur als SHA-256-Hash gespeichert).
  Ein Agent darf Paketdateien nur laden, wenn für ihn ein Auftrag zu diesem Paket existiert.
- Standardmäßig HTTP – für ein Homelab-LAN ausreichend. Für HTTPS ein Zertifikat an den Port binden
  (`netsh http add sslcert ipport=0.0.0.0:8443 certhash=<thumbprint> appid={…}`) und in
  `server.config.json` `https://+:8443/` als Präfix eintragen. Die PXE-/iPXE-Endpunkte sollten per HTTP
  erreichbar bleiben (iPXE-Standard-Builds prüfen keine eigenen Zertifikate).
- Die generierten Deployment-Dateien (`install.cmd`, `unattend.xml`) enthalten Zugangsdaten der
  Deployment-Freigabe und das lokale Admin-Passwort im Klartext und sind nur abrufbar, solange das
  Deployment *Geplant* oder *Gestartet* ist. Für die Freigabe ein Konto mit reinen Leserechten verwenden.

## API-Übersicht

Alle Antworten JSON (camelCase, Enums als Strings), Fehler als `{"error": "…"}`.

| Bereich | Endpunkte | Berechtigung |
|---|---|---|
| Auth | `POST /api/auth/login`, `POST /api/auth/logout`, `GET /api/auth/me`, `POST /api/auth/password` | angemeldet (`Authorization: Bearer <token>`) |
| Portal | `GET /api/portal/info` (anonym), `GET /api/portal/loginhint` (anonym), `GET /api/portal/catalog`, `GET /api/portal/devices`, `POST /api/portal/install`, `GET /api/portal/jobs`, `GET/POST /api/portal/admingrants`, `POST /api/portal/admingrants/{id}/end`, `GET /api/portal/encryption`, `POST /api/portal/encryption/pin`, `POST /api/portal/encryption/recoverykey` | angemeldet (nur eigene Geräte) |
| Admin | `/api/dashboard`, `/api/audit`, `/api/devices[/{id}[/jobs]]`, `/api/packages[/{id}[/file]]`, `/api/jobs[/{id}/approve\|reject\|cancel\|retry]`, `/api/admingrants[/{id}/approve\|reject\|revoke]`, `/api/users[/{name}[/password]]`, `/api/osimages`, `/api/deployments[/{id}/reset\|cancel]`, `/api/pxe/status`, `/api/settings`, `POST /api/settings/directory/test`, `GET /api/devices/{id}/recoverykeys?includeSecrets=`, `GET /api/recoverykeys/search?keyId=&reason=`, `POST /api/devices/{id}/encryption/rotate\|suspend` | Rolle Admin |
| Agent | `POST /api/agent/register` (Registrierungsschlüssel), `POST /api/agent/heartbeat`, `POST /api/agent/inventory`, `POST /api/agent/jobs/{id}/status`, `POST /api/agent/admingrants/{id}/status`, `GET /api/agent/packages/{id}/content`, `POST /api/agent/encryption/status\|escrow\|ack` | Header `X-Device-Id` + `X-Agent-Token` |
| PXE | `GET /pxe/boot.ipxe`, `GET /pxe/files/{pfad}`, `GET /pxe/deploy/{id}/{datei}` | anonym |

Der typisierte .NET-Client für alle Endpunkte liegt in `src/Bente24.Shared/Api/ApiClients.cs`.

## Ablauf eines Self-Service-Auftrags

1. Benutzer wählt im Portal ein Paket und sein Gerät → Auftrag `Pending`
   (oder `WaitingForApproval`, wenn das Paket Genehmigung verlangt bzw. automatische Genehmigung aus ist).
2. Beim nächsten Heartbeat (Standard alle 60 s) erhält der Agent den Auftrag inkl. Paketdefinition → `Delivered`.
3. Agent meldet `Running` und anschließend `Succeeded`/`Failed` mit Exit-Code und Log.
4. Aufträge ohne Rückmeldung werden nach *Timeout des Pakets + 30 min* als fehlgeschlagen markiert.

## Ablauf „Admin auf Zeit“

1. Benutzer fordert im Portal Rechte für sein Gerät an (Windows-Konto aus seinem Benutzerprofil).
2. Admin genehmigt (Portal → Genehmigungen oder Konsole) → Status `Active`, Ablaufzeit gesetzt.
3. Der Heartbeat liefert dem Agent die aktiven Freigaben (Soll-Zustand); der Agent nimmt das Konto in die
   lokale Administratorengruppe auf und entfernt es nach Ablauf – auch ohne Serververbindung.
4. Der Server markiert abgelaufene Freigaben automatisch als `Expired`; Benutzer oder Admin können vorzeitig beenden.
