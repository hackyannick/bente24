# Bente24 Endpoint Manager

Ein schlankes, selbst gehostetes Client-Management fürs Homelab – inspiriert von Matrix42 Empirum/Self Service:

- **Self-Service-Webportal**: Software aus einem Katalog auswählen, sie wird automatisch auf dem eigenen Laptop installiert
- **Admin auf Zeit**: befristete lokale Administratorrechte anfordern (mit oder ohne Genehmigung), automatisch wieder entzogen – auch wenn der Laptop offline ist
- **Managementkonsole** (Windows-Desktop-App, .NET Framework 4.8) für den Administrator
- **Agent** (Windows-Dienst, .NET Framework 4.8) auf jedem Client
- **Betriebssystem-Installation per PXE** (ProxyDHCP + TFTP + iPXE + wimboot + WinPE, unbeaufsichtigt mit `unattend.xml`, Agent und Software werden danach automatisch installiert)

```
                ┌───────────────────────────── Homelab-Server (Windows) ─────────────────────────────┐
  Browser ─────►│  Bente24.Server (Windows-Dienst)                                                   │
  (Portal)      │   ├─ REST-API  /api/...            ├─ Paket-Repository  (data\packages)            │
                │   ├─ Webportal  /                  ├─ JSON-Datenbank    (data\db)                  │
  Konsole ─────►│   ├─ PXE: ProxyDHCP (UDP 67/4011), TFTP (UDP 69), iPXE-Skripte /pxe/...            │
  (WinForms)    │   └─ SMB-Freigabe \\SERVER\Bente24Deploy  (install.wim + Agent für WinPE)          │
                └────────────────────────────────────────────────────────────────────────────────────┘
                          ▲  HTTP(S) Polling (Heartbeat, Jobs, Inventar)        ▲ PXE-Boot
                          │                                                     │
                ┌─────────┴──────────┐                                ┌─────────┴─────────┐
                │ Laptop             │                                │ Neuer/Neu zu       │
                │ Bente24.Agent      │                                │ installierender PC │
                │ (LocalSystem)      │                                └────────────────────┘
                └────────────────────┘
```

## Komponenten

| Projekt | Typ | Beschreibung |
|---|---|---|
| `src/Bente24.Shared` | Bibliothek | Datenmodelle, API-Verträge, API-Clients (gemeinsam genutzt) |
| `src/Bente24.Server` | Windows-Dienst / Konsole | REST-API, Webportal (`wwwroot`), Datenhaltung, PXE-Dienste |
| `src/Bente24.Pxe` | Bibliothek | TFTP-Server, ProxyDHCP, iPXE-/WinPE-/unattend-Generator |
| `src/Bente24.Agent` | Windows-Dienst | Client-Agent: Installationen, Admin auf Zeit, Inventar |
| `src/Bente24.ManagementConsole` | WinForms-App | Managementkonsole für Administratoren |

Alle Projekte zielen auf **.NET Framework 4.8** (C# 7.3) und lassen sich mit Visual Studio 2019/2022 öffnen (`Bente24.sln`).

## Schnellstart

### 1. Bauen

**Voraussetzung:** das **.NET SDK 6.0 oder neuer** (die Projekte nutzen das SDK-Projektformat und zielen auf .NET Framework 4.8;
ein separates .NET 4.8 Developer Pack ist nicht nötig). Variante A – nur Kommandozeile:

```powershell
winget install Microsoft.DotNet.SDK.8
```

Variante B – Visual Studio: **Visual Studio 2022** (Community genügt, ab 17.8) mit der Workload
**„.NET-Desktopentwicklung“** – darin ist das .NET SDK enthalten. Visual Studio 2019 kann das .NET SDK 8 nicht laden
und meldet dann „Das .NET SDK konnte nicht gefunden werden“.

Danach in einer **neuen** PowerShell im Repository-Ordner:

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1
```

Ergebnis in `publish\` (Server, Agent, ManagementConsole + Zips).

### 2. Server installieren (Windows-Server oder Windows-10/11-VM im Homelab)

```powershell
# als Administrator
xcopy /e publish\Server "C:\Program Files\Bente24\Server\"
cd "C:\Program Files\Bente24\Server"
.\Bente24.Server.exe install        # Dienst + URL-Reservierung + Firewall-Regeln
```

Beim ersten Start wird ein Benutzer **admin** mit Zufallspasswort angelegt. Das Passwort steht in
`C:\ProgramData\Bente24\Server\initial-admin-password.txt`. Zum Testen geht auch `Bente24.Server.exe console`.

Portal: `http://<server>:8080/`

### 3. Managementkonsole

`publish\ManagementConsole\Bente24.ManagementConsole.exe` starten, Server-URL + `admin` anmelden.
Unter **Einstellungen** zuerst die **Öffentliche Basis-URL** (z.B. `http://192.168.178.10:8080`) setzen –
diese URL verwenden Agents und iPXE.

### 4. Agent auf dem Laptop installieren

Den Befehl inkl. Enrollment-Key zeigt die Konsole unter *Einstellungen* an:

```powershell
# als Administrator, im entpackten Agent-Ordner
.\Bente24.Agent.exe install --server "http://192.168.178.10:8080" --key "<Enrollment-Key>"
```

Das Gerät erscheint danach in der Konsole unter **Geräte**. Dort den **Besitzer** (Portal-Benutzer) setzen –
nur dann kann der Benutzer im Portal Software für das Gerät anfordern.

### 5. Benutzer & Admin auf Zeit

In der Konsole unter **Benutzer** einen Portal-Benutzer anlegen und das **Windows-Konto** hinterlegen
(z.B. `LAPTOP01\yannick`, `DOMAIN\yannick` oder `AzureAD\yannick@outlook.de`). Dieses Konto wird bei
„Admin auf Zeit“ in die lokale Administratoren-Gruppe aufgenommen.

### 6. Software bereitstellen

**Softwarepakete → Neu**: MSI/EXE hochladen oder eine winget-ID (z.B. `Mozilla.Firefox`) eintragen,
„Im Katalog anzeigen“ aktivieren – fertig. Beispiele siehe [docs/AGENT.md](docs/AGENT.md).

### 7. Betriebssystem per PXE

Siehe [docs/PXE.md](docs/PXE.md) – kurz: iPXE-Dateien + wimboot + WinPE auf den Server legen,
Deployment-Freigabe mit `install.wim` und Agent anlegen, PXE/ProxyDHCP in den Einstellungen aktivieren,
in der Konsole ein **OS-Deployment** für die MAC-Adresse anlegen und den Rechner per Netzwerk booten.

## Dokumentation

- [docs/SERVER.md](docs/SERVER.md) – Server, API, Datenhaltung, Webportal
- [docs/AGENT.md](docs/AGENT.md) – Agent, Installer-Typen, Erkennungsregeln, Admin auf Zeit
- [docs/CONSOLE.md](docs/CONSOLE.md) – Managementkonsole
- [docs/PXE.md](docs/PXE.md) – PXE-/OS-Deployment

## Sicherheit (bitte lesen)

- Standardmäßig spricht alles **HTTP** – für ein abgeschottetes Homelab-Netz okay. Für HTTPS ein Zertifikat per
  `netsh http add sslcert` an den Port binden und `https://`-Präfixe in `server.config.json` eintragen.
- Der **Agent läuft als SYSTEM** und führt aus, was der Server ihm sagt. Wer Admin im Server ist, ist Admin auf allen Clients.
  Starke Passwörter verwenden, Server nicht ins Internet stellen.
- Der **Enrollment-Key** erlaubt das Registrieren neuer Geräte – nicht veröffentlichen.
- PXE-Deployment **löscht die Festplatte 0** des Zielrechners vollständig. Freigabe-Zugangsdaten und lokales
  Admin-Passwort stehen im Klartext in den WinPE-Skripten bzw. der `unattend.xml` (nur Lesekonto verwenden).
