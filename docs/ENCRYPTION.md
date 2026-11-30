# Bibi Endpoint Protection – Festplattenverschlüsselung

Das Modul verschlüsselt die Clients mit **BitLocker** und erzwingt eine **Pre-Boot-Authentifizierung (PBA)**
per **TPM + PIN**. Wiederherstellungsschlüssel werden zentral und verschlüsselt auf dem Bente24-Server gesichert,
Benutzer verwalten ihre PIN und rufen ihren Wiederherstellungsschlüssel selbst im Webportal ab.

## Konzept

```
Einschalten ──► BitLocker-Pre-Boot-Bildschirm (PIN)  ──► Windows startet ──► Windows-Anmeldung (AD/lokal)
                 └─ TPM prüft Boot-Kette + PIN            └─ Festplatte entsperrt
```

- **PBA = BitLocker-eigener PIN-Bildschirm.** Das TPM gibt den Schlüssel nur frei, wenn die Boot-Kette
  unverändert ist **und** die richtige PIN eingegeben wurde (Schutz gegen Diebstahl, Ausbau der Platte,
  Manipulation am Bootloader). Wiederholte Fehleingaben lösen den Wörterbuchangriffsschutz des TPM aus.
- **Die AD-Anmeldung erfolgt danach wie gewohnt bei Windows.** Eine AD-Anmeldung *vor* dem Windows-Start gibt
  es bewusst nicht: In der Pre-Boot-Umgebung steht weder ein Netzwerkstack noch Kerberos/LDAP zur Verfügung,
  und kommerzielle Lösungen, die „AD-Login vor dem Start“ anbieten, verwenden in Wirklichkeit lokal
  zwischengespeicherte Anmeldedaten mit eigenem UEFI-Bootloader. Das wäre ein eigenes, sicherheitskritisches
  Firmware-Projekt – BitLocker mit TPM+PIN ist die robuste, von Microsoft gepflegte Variante.
- **Windows Home** enthält kein vollwertiges BitLocker und wird als *Nicht unterstützt* gemeldet.

## Richtlinie (Konsole → Einstellungen → Festplattenverschlüsselung)

| Einstellung | Standard | Bedeutung |
|---|---|---|
| Aktiviert | aus | BitLocker auf allen nicht ausgenommenen Geräten erzwingen |
| Verschlüsselungsmethode | XTS-AES 256 | auch XTS-AES 128 möglich |
| Nur belegten Speicher | an | deutlich schneller; für neue/neu installierte Geräte unbedenklich |
| PIN erforderlich (PBA) | an | TPM + PIN statt nur TPM |
| Erweiterte PIN | an | Buchstaben/Sonderzeichen zulassen (sonst nur Ziffern) |
| Mindestlänge PIN | 6 | 4–20 Zeichen |
| Feste Datenlaufwerke verschlüsseln | an | z.B. `D:`, automatisch entsperrt |
| Schlüssel nach Abruf ersetzen | an | Wiederherstellungsschlüssel wird nach Anzeige automatisch rotiert |

Einzelne Geräte lassen sich in der Konsole **ausnehmen** (z.B. Testgeräte). Eine Ausnahme entschlüsselt nichts –
der Agent erzwingt nur nichts mehr.

## Was der Agent tut

1. Setzt die BitLocker-Gruppenrichtlinienwerte (TPM+PIN zulassen, erweiterte PIN, Mindestlänge, Methode).
2. Legt ein **Wiederherstellungskennwort** an und sichert es auf dem Server.
   **Die Verschlüsselung startet erst, nachdem der Server die Sicherung bestätigt hat.**
3. Fügt den TPM-Schutz hinzu und startet die Verschlüsselung (im Hintergrund, Windows bleibt benutzbar).
4. Sobald der Benutzer im Portal eine PIN festlegt, ersetzt der Agent den TPM-Schutz durch **TPM + PIN**.
   Ab dem nächsten Neustart wird die PIN vor Windows abgefragt.
5. Meldet regelmäßig den Zustand (Laufwerke, Fortschritt, Schutzvorrichtungen, TPM).

Befehle vom Server (werden beim nächsten Abgleich, standardmäßig ≤ 1 Minute, ausgeführt und quittiert):

| Befehl | Wirkung |
|---|---|
| PIN setzen/ändern | aus dem Portal; die PIN wird bis zur Quittung verschlüsselt auf dem Server gehalten (max. 24 h) |
| Schlüssel rotieren | neues Wiederherstellungskennwort anlegen → sichern → alte Kennwörter löschen |
| BitLocker anhalten | Schutz für **einen** Neustart aussetzen (BIOS-/Firmware-Update), danach automatisch wieder aktiv |

## Compliance (Konsole und Portal)

| Zustand | Bedeutung |
|---|---|
| Geschützt | verschlüsselt, Schutz an, Schlüssel gesichert, PIN vorhanden (falls gefordert) |
| Wird verschlüsselt | Verschlüsselung läuft/pausiert (mit Prozent) |
| PIN fehlt | verschlüsselt, aber noch keine Pre-Boot-PIN – Benutzer muss sie im Portal festlegen |
| Nicht verschlüsselt | Systemlaufwerk (oder Datenlaufwerk) nicht verschlüsselt |
| Angehalten | BitLocker-Schutz ist ausgesetzt |
| Schlüssel nicht gesichert | ein Wiederherstellungskennwort existiert nur auf dem Gerät |
| TPM nicht bereit | TPM fehlt oder ist im BIOS/UEFI deaktiviert |
| Nicht unterstützt | BitLocker nicht verfügbar (z.B. Windows Home) |
| Nicht erforderlich | Richtlinie aus oder Gerät ausgenommen |
| Fehler | der Agent konnte die Richtlinie nicht umsetzen (Meldung beachten) |
| PBA nicht aktiv | Bibi PBA ist für das Gerät freigeschaltet, aber nicht (vollständig) eingerichtet – Meldung beachten |

Die Übersicht in der Konsole zählt *Geschützt* sowie alle „nicht konformen“ Zustände
(PIN fehlt, Nicht verschlüsselt, Angehalten, Schlüssel nicht gesichert, TPM nicht bereit, Fehler, PBA nicht aktiv).

## Self-Service im Portal (Reiter „Verschlüsselung“)

- **PIN festlegen/ändern:** zwei Eingabefelder, Prüfung von Länge, erlaubten Zeichen und trivialen Folgen
  (`123456`, `111111`, …). **Achtung:** Vor dem Windows-Start gilt das **US-Tastaturlayout** – Y/Z sowie
  Sonderzeichen liegen anders. Das Portal warnt, wenn die PIN solche Zeichen enthält; am sichersten sind Ziffern
  und Buchstaben ohne Y/Z.
- **Wiederherstellungsschlüssel anzeigen:** optional die ersten 8 Zeichen der **Schlüssel-ID** vom blauen
  BitLocker-Wiederherstellungsbildschirm eingeben (dann wird genau dieser Schlüssel angezeigt, auch ein bereits
  ersetzter), sonst der aktuelle Schlüssel des Systemlaufwerks. Ein Grund ist Pflicht, jeder Abruf wird
  protokolliert, höchstens 5 Abrufe pro Stunde und Benutzer. Danach wird der Schlüssel (Standard) automatisch ersetzt.

## Helpdesk: Gerät verlangt den Wiederherstellungsschlüssel

1. Benutzer nennt die **Schlüssel-ID** vom Wiederherstellungsbildschirm (erste 8 Zeichen genügen).
2. Konsole → **Verschlüsselung** → *Schlüssel suchen* → Key-ID + Grund eingeben.
   (API: `GET /api/recoverykeys/search?keyId=1A2B3C4D&reason=…`)
3. 48-stelligen Schlüssel durchgeben. Die Suche funktioniert auch für Geräte, die bereits gelöscht wurden.
4. Nach dem Abruf wird der Schlüssel automatisch rotiert, sobald das Gerät wieder online ist.

Typische Auslöser: BIOS-/Firmware-Update ohne vorheriges Anhalten, Secure-Boot-Änderung, TPM-Reset,
Umbau der Festplatte, zu viele PIN-Fehleingaben.

## Bibi PBA – grafische Anmeldung vor dem Start (Pilot)

Statt der BitLocker-PIN kann pro Gerät die **Bibi PBA** freigeschaltet werden (Konsole → Gerät → Verschlüsselung →
„PBA aktivieren (Pilot)“). Die PBA ist ein UEFI-Programm vor dem Windows Boot Manager mit grafischer Anmeldung
(Benutzername + Passwort, deutsches Tastaturlayout). Die Kennwörter stammen aus den **Portal-Anmeldungen** –
mit AD-Anbindung also das AD-Passwort (`docs/AD.md`).

**Wer darf sich anmelden?** Der Besitzer des Geräts und – wenn „Administratoren an jeder PBA zulassen“ aktiv ist – alle
aktiven Administratoren (Notfallzugang). Voraussetzung: Die Person hat sich mindestens einmal im Portal angemeldet.
Hat der **Besitzer** noch keinen PBA-Verifier, verteilt der Server die PBA **nicht** (sonst wäre er ausgesperrt);
die Compliance meldet dann „Kein PBA-Kennwort vorhanden – der Besitzer muss sich einmal im Portal anmelden“.

**Server-Logik:** Jeder Heartbeat enthält den Soll-Zustand (`AgentEncryptionInstructions.Pba`) mit Benutzerliste und
`ConfigVersion` (Hash der Benutzerdatei `\EFI\Bibi\users.dat`). Meldet der Agent eine andere Version
(z.B. nach einem neuen Portal-Login → neuer Verifier), ist das Gerät bis zur Aktualisierung *PBA nicht aktiv*;
während der Agent BitLocker für den Übergang anhält, zeigt die Compliance „PBA wird beim nächsten Neustart aktiviert“.
Bei aktiver PBA ist **keine PIN** erforderlich (die PIN-Eingabe im Portal ist für solche Geräte gesperrt).

| Einstellung (Konsole) | Standard | Bedeutung |
|---|---|---|
| PBA-Iterationen | 60 000 | PBKDF2-Iterationen der Verifier (10 000 – 1 000 000) |
| Administratoren an jeder PBA zulassen | Ja | Notfallzugang |
| Organisation / Hinweistext | „Bibi Endpoint Protection“ | Anzeige auf dem Anmeldebildschirm |
| Fehlversuche bis zur Sperre | 5 | 3 – 20 |

## Sicherheitshinweise

- **HTTPS verwenden.** PIN und Wiederherstellungsschlüssel werden zwischen Portal/Agent und Server übertragen.
  Im Homelab-LAN ist HTTP möglich, das Portal zeigt dann einen Hinweis. HTTPS-Einrichtung: `docs/SERVER.md`.
- Wiederherstellungsschlüssel und ausstehende PINs sind auf dem Server per **DPAPI (LocalMachine)**
  verschlüsselt (`db\recoverykeys.json`, `db\encryptioncommands.json`). Sie lassen sich nur auf derselben
  Windows-Installation entschlüsseln. **Sichern Sie den Server als komplettes System/VM-Image** – ein reines
  Kopieren des Datenverzeichnisses auf einen neu installierten Server macht die Schlüssel unlesbar.
- Server-Administratoren können alle Schlüssel einsehen – Admin-Konten entsprechend schützen; jeder Abruf
  steht im Audit-Protokoll.
- **Gruppenrichtlinien (GPO) haben Vorrang.** Wenn eine Domänen-GPO BitLocker anders konfiguriert
  (z.B. „Wiederherstellungsinformationen in AD DS speichern erforderlich“ oder PIN verboten), kann der Agent die
  Richtlinie nicht umsetzen → Zustand *Fehler* mit Meldung.
- **Vor BIOS-/Firmware-Updates** BitLocker in der Konsole für einen Neustart **anhalten**, sonst verlangt das Gerät
  den Wiederherstellungsschlüssel.
- Tablets/Convertibles ohne Tastatur: Die PIN-Eingabe vor dem Start benötigt eine Tastatur (bzw. die
  Richtlinie „Pre-Boot-Eingabe auf Slates zulassen“) – vor dem Ausrollen an einem solchen Gerät testen.

## Fehlersuche

| Symptom | Ursache / Lösung |
|---|---|
| Zustand „TPM nicht bereit“ | TPM/PTT/fTPM im BIOS/UEFI aktivieren; `tpm.msc` prüfen |
| „Schlüssel nicht gesichert“ bleibt | Server nicht erreichbar oder Fehler beim Escrow → Agent-Log prüfen |
| PIN bleibt „wird übernommen“ | Gerät offline; nach 24 h verwirft der Server die PIN, dann erneut festlegen |
| PIN wird beim Start nicht akzeptiert | US-Tastaturlayout beachten (Y↔Z, Sonderzeichen) – ggf. Wiederherstellungsschlüssel verwenden und neue PIN aus Ziffern setzen |
| Zustand „Fehler“ | Meldung in Konsole/Portal; häufig GPO-Konflikt oder Windows Home |
| Verschlüsselung startet nicht | Richtlinie aktiviert? Gerät ausgenommen? Agent-Log unter `C:\ProgramData\Bente24\Agent\logs\` |
