# Managementkonsole (Bente24.ManagementConsole)

Die Managementkonsole ist die Windows-Desktop-Anwendung (.NET Framework 4.8, WinForms) für Administratoren.
Sie spricht ausschließlich über die REST-API mit dem Bente24-Server und kann daher auf jedem
Windows-Rechner im Netz laufen – nicht nur auf dem Server selbst.

## Start und Anmeldung

1. `Bente24.ManagementConsole.exe` starten.
2. **Server-URL** (z.B. `http://192.168.178.10:8080`), **Benutzer** und **Passwort** eingeben.
3. Nur Benutzer mit der Rolle **Administrator** dürfen sich anmelden.

Mit „Server-URL und Benutzer merken“ werden URL und Benutzername in
`%AppData%\Bente24\console.json` gespeichert – das Passwort wird **nie** gespeichert.

Läuft die Anmeldung ab (z.B. nach einem Neustart des Servers), meldet die Konsole das und kehrt zur Anmeldung zurück.

## Aufbau

- **Navigation links** mit Bereichen; orange Zähler zeigen wartende Genehmigungen
  (Aufträge, Admin auf Zeit), blau die ausstehenden OS-Deployments.
- **Werkzeugleiste** je Bereich mit Aktionen und einem **Suchfeld** (filtert über alle Spalten).
- **Tabellen**: Klick auf den Spaltenkopf sortiert, Mehrfachauswahl mit Strg/Umschalt,
  Doppelklick bzw. Enter öffnet Details oder den Bearbeiten-Dialog.
- Der sichtbare Bereich wird **alle 15 Sekunden** automatisch aktualisiert (nicht während ein Dialog offen ist).
  `F5` aktualisiert sofort.
- **Statusleiste**: Server, angemeldeter Benutzer, Zeitpunkt der letzten Aktualisierung, Meldungen.

## Bereiche

| Bereich | Inhalt / Aktionen |
|---|---|
| **Übersicht** | Kennzahlen (Geräte online, Pakete, Aufträge, Fehler/Erfolge 24 h, Genehmigungen, Admin auf Zeit, Deployments) und Listen der wartenden Software- und Admin-Anfragen mit *Genehmigen*/*Ablehnen*. |
| **Geräte** | Alle registrierten Clients. *Details* (Hardware, Laufwerke, Netzwerk, installierte Software, lokale Administratoren, Aufträge, Admin-Freigaben), *Software zuweisen*, *Deinstallieren*, *Admin auf Zeit*, *PowerShell-Skript ausführen*, *Inventar aktualisieren*, *Neustart*, *Besitzer/Notizen bearbeiten*, *Betriebssystem neu installieren (PXE)*, *Löschen*. |
| **Aufträge** | Alle Aufträge mit Statusfilter. *Genehmigen*, *Ablehnen*, *Abbrechen*, *Wiederholen*, *Log anzeigen* (Installer-Ausgabe des Agents). |
| **Admin auf Zeit** | Befristete lokale Administratorrechte. *Neu* (sofort aktiv), *Genehmigen*, *Ablehnen*, *Widerrufen*; Restzeit und vom Agent gemeldeter Zustand. |
| **Softwarepakete** | Paket-Repository und Self-Service-Katalog. *Neu*, *Bearbeiten*, *Duplizieren*, *Löschen*, *Zuweisen*. |
| **Betriebssystem-Images** | install.wim-Dateien auf der Deployment-Freigabe (Pfad, Index, Produktschlüssel, Sichtbarkeit im iPXE-Menü). |
| **OS-Deployments** | Geplante Neuinstallationen per PXE (MAC, Computername, Image, Besitzer, Pakete). *Neu*, *Bearbeiten*, *Zurücksetzen*, *Abbrechen*, *Löschen*. |
| **PXE-Status** | Zustand von ProxyDHCP/TFTP, benötigte Boot-Dateien (✔/✘) und die letzten PXE-Ereignisse. |
| **Benutzer** | Benutzer für Webportal und Konsole: Rolle, Windows-Konto für „Admin auf Zeit“, Höchstdauer. *Passwort zurücksetzen*. |
| **Einstellungen** | Server-Einstellungen (öffentliche URL, Enrollment-Key, Intervalle, Self-Service, PXE, Deployment-Freigabe, Standardwerte) mit *Speichern*/*Verwerfen*, *Enrollment-Key neu generieren* und dem fertigen Installationsbefehl für den Agent zum Kopieren. |
| **Audit-Protokoll** | Wer hat wann was geändert. |

## Typische Abläufe

### Softwarepaket anlegen und im Self-Service-Katalog anbieten

1. **Softwarepakete → Neu…**
2. Registerkarte **Installation**: Typ wählen.
   - *MSI-Paket*: „Datei wählen…“ → Name, Version, Hersteller und der MSI-ProductCode
     (Erkennungsregel) werden automatisch ausgelesen.
   - *EXE-Setup*: Datei wählen und die Silent-Parameter eintragen (z.B. `/S` oder `/VERYSILENT /NORESTART`).
   - *winget* / *Chocolatey*: nur die Paket-ID eintragen (z.B. `Mozilla.Firefox`).
   - *PowerShell-Skript*: `.ps1` hochladen oder das Skript direkt eingeben.
3. Registerkarte **Erkennung**: Regel festlegen (MSI-ProductCode, Registry, Datei, Anzeigename) –
   damit erkennt der Agent bereits installierte Software und prüft den Erfolg.
4. Registerkarte **Allgemein**: Kategorie, Beschreibung und optional ein Icon (wird auf 64×64 px verkleinert).
5. Registerkarte **Self-Service**: „Im Webportal anzeigen“ aktivieren; bei Bedarf „Genehmigung erforderlich“.
6. **Speichern** – die Datei wird hochgeladen (Fortschrittsanzeige), der Server berechnet SHA256 und Größe.

Benutzer sehen das Paket danach im Webportal und können es für ihre Geräte anfordern.
Direkt verteilen: Paket markieren → **Zuweisen…** → Geräte anhaken → *Aufträge erstellen*.

### „Admin auf Zeit“ genehmigen

1. Ein Benutzer beantragt im Webportal Administratorrechte (Gerät, Dauer, Grund).
2. In der Konsole erscheint ein orangefarbener Zähler bei **Admin auf Zeit** und die Anfrage in der **Übersicht**.
3. Anfrage markieren → **Genehmigen**. Der Agent nimmt das Windows-Konto beim nächsten Heartbeat in die
   lokale Gruppe „Administratoren“ auf und entfernt es nach Ablauf automatisch wieder – auch wenn der Server
   dann nicht erreichbar ist.
4. Vorzeitig beenden: **Widerrufen**.

Ohne Anfrage direkt gewähren: **Geräte → Admin auf Zeit…** bzw. **Admin auf Zeit → Neu…**.
Das Windows-Konto wird aus dem Benutzerprofil des Gerätebesitzers bzw. dem angemeldeten Benutzer vorbelegt.

Hinweis für Benutzer: Neue Gruppenmitgliedschaften gelten erst nach erneuter Anmeldung – oder sofort,
wenn man bei der UAC-Abfrage die eigenen Anmeldedaten eingibt.

### Rechner per PXE neu installieren

Voraussetzungen (einmalig): PXE in den **Einstellungen** aktivieren, Deployment-Freigabe eintragen,
Boot-Dateien bereitstellen (siehe **PXE-Status**) und unter **Betriebssystem-Images** mindestens ein Image anlegen.

1. **Geräte →** Gerät markieren **→ Weitere Aktionen → Betriebssystem neu installieren (PXE)…**
   (MAC, Name und Besitzer werden übernommen) – oder **OS-Deployments → Neu…** für einen neuen Rechner.
2. MAC-Adresse, Computername (max. 15 Zeichen), Image, Besitzer, Gebietsschema, Zeitzone und
   optional Pakete wählen, die nach der Installation automatisch verteilt werden.
3. Speichern und die Sicherheitsabfrage bestätigen – **die Festplatte des Zielrechners wird beim
   nächsten PXE-Boot vollständig gelöscht!**
4. Rechner per Netzwerk (PXE) starten. Status: *Wartet auf PXE-Boot* → *Läuft* → *Abgeschlossen*
   (sobald sich der Agent nach der Installation registriert hat).
5. Fehlgeschlagen oder abgebrochen? **Zurücksetzen** plant das Deployment erneut ein.

## Bauen

```bash
dotnet build src/Bente24.ManagementConsole -c Release
```

Oder die Solution `Bente24.sln` in Visual Studio 2019/2022 öffnen. Die Oberfläche ist vollständig im Code
aufgebaut (keine Designer-/.resx-Dateien) und unterstützt hohe DPI-Werte (PerMonitorV2, Windows 10/11).
