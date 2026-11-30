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
| **Geräte** | Alle registrierten Clients. *Details* (Hardware, Laufwerke, Netzwerk, installierte Software, lokale Administratoren, Aufträge, Admin-Freigaben), *Software zuweisen*, *Deinstallieren*, *Admin auf Zeit*, *PowerShell-Skript ausführen*, *Inventar aktualisieren*, *Neustart*, *Besitzer/Notizen bearbeiten*, *Betriebssystem neu installieren (PXE)*, *Löschen*; Spalte und Menü *Verschlüsselung* (Schlüssel anzeigen/rotieren, BitLocker anhalten, Ausnahme). Die Gerätedetails haben eine Registerkarte *Verschlüsselung* (TPM, Laufwerke, Schlüsselschutz, gesicherte Schlüssel). |
| **Aufträge** | Alle Aufträge mit Statusfilter. *Genehmigen*, *Ablehnen*, *Abbrechen*, *Wiederholen*, *Log anzeigen* (Installer-Ausgabe des Agents). |
| **Admin auf Zeit** | Befristete lokale Administratorrechte. *Neu* (sofort aktiv), *Genehmigen*, *Ablehnen*, *Widerrufen*; Restzeit und vom Agent gemeldeter Zustand. |
| **Verschlüsselung** | *Bibi Endpoint Protection*: BitLocker-Zustand aller Geräte (Compliance, Fortschritt, Pre-Boot-PIN, TPM, Wiederherstellungsschlüssel) mit Filter *Nicht konform / Wird verschlüsselt / Konform / Ausgenommen*. *Wiederherstellungsschlüssel suchen* (Helpdesk), *Schlüssel anzeigen*, *Schlüssel rotieren*, *Für einen Neustart anhalten*, *Ausnahme* setzen/aufheben, *Bibi PBA aktivieren (Pilot)/deaktivieren*; Spalte *Bibi PBA (Pilot)* mit dem PBA-Zustand. Der Zähler in der Navigation zeigt nicht konforme Geräte. |
| **Softwarepakete** | Paket-Repository und Self-Service-Katalog. *Neu*, *Bearbeiten*, *Duplizieren*, *Löschen*, *Zuweisen*. |
| **Betriebssystem-Images** | install.wim-Dateien auf der Deployment-Freigabe (Pfad, Index, Produktschlüssel, Sichtbarkeit im iPXE-Menü). |
| **OS-Deployments** | Geplante Neuinstallationen per PXE (MAC, Computername, Image, Besitzer, Pakete). *Neu*, *Bearbeiten*, *Zurücksetzen*, *Abbrechen*, *Löschen*. |
| **PXE-Status** | Zustand von ProxyDHCP/TFTP, benötigte Boot-Dateien (✔/✘) und die letzten PXE-Ereignisse. |
| **Benutzer** | Benutzer für Webportal und Konsole: Rolle, Quelle (*AD*/*Lokal*), Windows-Konto für „Admin auf Zeit“, Höchstdauer, *PBA-Kennwort vom*. *Passwort zurücksetzen* (nur lokale Benutzer). |
| **Einstellungen** | Server-Einstellungen (öffentliche URL, Enrollment-Key, Intervalle, Self-Service, PXE, Deployment-Freigabe, Standardwerte, Festplattenverschlüsselung, Bibi PBA, Active Directory) mit *Speichern*/*Verwerfen*, *Enrollment-Key neu generieren*, *AD-Verbindung testen* und dem fertigen Installationsbefehl für den Agent zum Kopieren. |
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
aufgebaut (keine Designer-/.resx-Dateien) und skaliert mit der System-DPI (Windows-Skalierung 100–200 %).

### Festplattenverschlüsselung (Bibi Endpoint Protection)

Die Verschlüsselung basiert auf **BitLocker** mit **Pre-Boot-Authentifizierung (TPM + PIN)**. Der Agent setzt
die Richtlinie durch; die Wiederherstellungsschlüssel werden verschlüsselt auf dem Bente24-Server gesichert,
**bevor** die Verschlüsselung startet.

**Einrichten**

1. **Einstellungen → 5. Festplattenverschlüsselung (BitLocker)**:
   *BitLocker erzwingen* = Ja, Methode (XTS-AES 256 empfohlen), *Pre-Boot-PIN erforderlich*, PIN-Mindestlänge,
   *Feste Datenlaufwerke verschlüsseln*, *Schlüssel nach Abruf rotieren* → **Speichern**.
2. Die Agents verschlüsseln beim nächsten Kontakt. Fortschritt und Zustand: **Verschlüsselung**
   (Filter *Wird verschlüsselt* / *Nicht konform*).
3. Ist eine PIN gefordert, legen die Benutzer sie im **Webportal → Verschlüsselung** fest. Bis dahin steht das
   Gerät auf *PIN fehlt* (geschützt nur durch das TPM).
4. Geräte ohne BitLocker (z.B. Windows Home) erscheinen als *Nicht unterstützt*; Geräte, die nicht
   verschlüsselt werden sollen: **Ausnahme → Von Richtlinie ausnehmen** (es wird nichts entschlüsselt).

> **Datensicherung:** Die Wiederherstellungsschlüssel liegen im Datenverzeichnis des Servers
> (`%ProgramData%\Bente24\Server`). Dieses Verzeichnis unbedingt regelmäßig sichern!

**Compliance-Zustände**

| Zustand | Bedeutung |
|---|---|
| Konform | Systemlaufwerk verschlüsselt, Schutz an, ggf. PIN gesetzt, Schlüssel gesichert |
| Wird verschlüsselt | Verschlüsselung läuft (Fortschritt in %) |
| PIN fehlt | Verschlüsselt, aber die geforderte Pre-Boot-PIN ist noch nicht gesetzt |
| Angehalten | BitLocker-Schutz ist ausgesetzt (z.B. nach *Für einen Neustart anhalten* oder Windows-Update) |
| Schlüssel nicht gesichert | Auf dem Gerät existiert ein Wiederherstellungsschlüssel, der nicht auf dem Server liegt |
| TPM nicht bereit / Nicht unterstützt | Hardware- bzw. Editionsproblem – siehe *Hinweis* |
| Nicht verschlüsselt / Fehler | Richtlinie greift (noch) nicht – *Hinweis* bzw. *Letzter Fehler* in den Gerätedetails prüfen |

**Helpdesk: Benutzer kommt nicht mehr ins System (PIN vergessen, BIOS-Update, Hardwaretausch)**

1. Der Benutzer liest die **Schlüssel-ID** vom blauen BitLocker-Wiederherstellungsbildschirm vor
   (mindestens die ersten 8 Zeichen).
2. **Verschlüsselung → Wiederherstellungsschlüssel suchen…** → Schlüssel-ID und **Grund** eingeben
   (z.B. „Anruf Max Muster, PIN vergessen“) → *Suchen*.
3. Gerät und Laufwerk mit dem Anrufer abgleichen und das **48-stellige Kennwort** vorlesen
   (große, gut lesbare Anzeige; *Kopieren* möglich).
4. Der Abruf steht mit Benutzer und Grund im **Audit-Protokoll**. Ist *Schlüssel nach Abruf rotieren* aktiv,
   ersetzt der Agent den Schlüssel automatisch, sobald das Gerät wieder online ist – der vorgelesene Schlüssel
   ist danach ungültig.
5. Hat der Benutzer die PIN vergessen, legt er nach dem Start im Webportal eine neue fest.

Benutzer können ihren eigenen Schlüssel auch selbst im **Webportal → Verschlüsselung** abrufen.

**Vor BIOS-/Firmware-Updates:** Gerät markieren → **Für einen Neustart anhalten…**. Der Agent setzt BitLocker
für genau einen Neustart aus, danach aktiviert Windows den Schutz automatisch wieder – so wird nach dem Update
kein Wiederherstellungsschlüssel verlangt.

### Active Directory (LDAP) einrichten

Portal und Konsole können sich gegen das AD anmelden. Beim **Portal-Login** eines AD-Benutzers wird zugleich sein
**PBA-Kennwort** (PBKDF2-Verifier, nie das Passwort selbst) für die Bibi PBA aktualisiert.

1. **Einstellungen → 7. Active Directory (LDAP)**:
   *Aktiviert* = Ja, *Server* (Domänencontroller, z.B. `dc01.ad.example.local`), *Port* 636 + *LDAPS* = Ja
   (empfohlen) bzw. 389, *Domäne (DNS)* (`ad.example.local`), *Domäne (NetBIOS)* (`AD`), optional *Such-Basis-DN*,
   *Benutzergruppe (DN)* (nur deren Mitglieder dürfen sich anmelden) und *Admin-Gruppe (DN)* (erhalten die Rolle Admin)
   → **Speichern**.
2. **AD-Verbindung testen…** → AD-Benutzername + Passwort → zeigt Erfolg/Fehler, Anzeigename, Windows-Konto
   (`AD\benutzer`), Admin ja/nein und die Gruppen. Der Test meldet niemanden an und aktualisiert kein PBA-Kennwort.
3. AD-Benutzer werden beim ersten Login automatisch angelegt (Quelle *AD*). Alternativ unter **Benutzer → Neu** mit
   Haken *AD-Benutzer (Anmeldung per LDAP)* vorab anlegen (Benutzername = AD-Anmeldename, kein Passwort nötig).
   Für AD-Benutzer gibt es kein *Passwort zurücksetzen* – das Passwort wird im AD geändert.

> Ohne LDAPS werden Passwörter beim LDAP-Bind je nach DC-Konfiguration unverschlüsselt übertragen. Im Homelab
> mindestens LDAPS oder ein abgeschottetes Netz verwenden.

### Bibi PBA (Pilot) – eigene grafische Pre-Boot-Anmeldung

Statt der BitLocker-PIN meldet sich der Benutzer vor dem Windows-Start an einem grafischen Anmeldebildschirm
(deutsches Tastaturlayout) mit seinem **Windows-/AD-Benutzernamen und Passwort** an. Die PBA prüft gegen das
Kennwort, das beim letzten **Portal-Login** hinterlegt wurde (vor dem Start gibt es kein Netzwerk). Der TPM-Schutz
von BitLocker ist an die PBA gebunden (PCR 0, 2, 4, 8, 11): Wird die PBA übersprungen oder verändert, verlangt
BitLocker den Wiederherstellungsschlüssel.

**Voraussetzungen**

- UEFI-Firmware, **Secure Boot aus** (die PBA ist nicht von Microsoft signiert)
- BitLocker auf dem Systemlaufwerk aktiv (*BitLocker erzwingen*), Wiederherstellungsschlüssel gesichert
- Der **Besitzer** des Geräts hat sich mindestens einmal im Webportal angemeldet (Spalte *PBA-Kennwort vom* unter
  **Benutzer**). Mit *PBA: Admins als Notfallzugang* können sich zusätzlich Administratoren anmelden.

**Aktivieren**

1. Testgerät in **Verschlüsselung** (oder **Geräte**) markieren → **Aktionen/Verschlüsselung → Bibi PBA aktivieren
   (Pilot)…** → Hinweise bestätigen.
2. Der Agent installiert die PBA auf der EFI-Systempartition, setzt den Booteintrag an die erste Stelle, bindet den
   TPM-Schutz an die PBA und hält BitLocker **einmalig für einen Neustart** an. Spalte *Bibi PBA (Pilot)*:
   *Aktivierung beim nächsten Neustart*.
3. **Erster Neustart:** Die PBA erscheint, der Benutzer meldet sich an, Windows startet. Danach steht der Zustand
   auf **Aktiv** und die Compliance auf *Konform* (eine PIN ist nicht mehr nötig).
4. Details (UEFI, Secure Boot, Booteintrag, TPM-Bindung, Version der Benutzerdatei, letzter Fehler):
   **Gerätedetails → Verschlüsselung**, rechte Spalte *Bibi PBA (Pilot)*.

**Passwortänderung im AD:** Die PBA kennt weiterhin das alte Passwort, bis sich der Benutzer einmal im Webportal
anmeldet. Danach verteilt der Server die neue Benutzerdatei; der Agent hält BitLocker dafür wieder einmalig für einen
Neustart an.

**Deaktivieren:** **Bibi PBA deaktivieren…** – der Agent entfernt PBA und Booteintrag und bindet den TPM-Schutz
wieder an das Standardprofil (wieder ein Neustart mit angehaltenem BitLocker). Ist eine PIN gefordert, muss der
Benutzer danach im Portal wieder eine BitLocker-PIN festlegen.

**Fehlersuche / Wiederherstellung**

| Symptom | Ursache / Lösung |
|---|---|
| *Nicht unterstützt: …* | Legacy-BIOS, Secure Boot an oder BitLocker nicht aktiv – Grund steht in der Spalte |
| *Nicht aktiv: …* | Installation, Booteintrag oder TPM-Bindung fehlgeschlagen – *Letzter Fehler* in den Gerätedetails |
| BitLocker-Wiederherstellungsbildschirm statt PBA | Secure Boot wieder eingeschaltet, Bootreihenfolge geändert (z.B. durch ein Windows-Feature-Update) oder Firmware-Update. Schlüssel per **Wiederherstellungsschlüssel suchen…** heraussuchen; nach dem Start stellt der Agent Booteintrag und Bindung wieder her. |
| Benutzer kennt sein PBA-Passwort nicht | Es gilt das Passwort der letzten Portal-Anmeldung. Notfalls über einen Admin-Notfallzugang anmelden oder Wiederherstellungsschlüssel verwenden. |
| Gesperrt nach Fehlversuchen | Wartezeit abwarten (*PBA: Fehlversuche bis Sperre*). |

> Die PBA ist ein **Pilot**: nur auf einzeln freigeschalteten Testgeräten verwenden. Vor BIOS-Updates und vor dem
> Einschalten von Secure Boot das Gerät zuerst **für einen Neustart anhalten** bzw. die PBA deaktivieren.
