# Active-Directory-Anmeldung (LDAP) und PBA-Kennwörter

Bente24 kann Portal- und Konsolen-Anmeldungen gegen das Active Directory prüfen. Damit gilt:

- Benutzer melden sich im Self-Service-Portal mit ihrem **Windows-/AD-Konto** an (`benutzer`, `DOMÄNE\benutzer`
  oder `benutzer@domäne.local`). Ein lokales Bente24-Passwort ist nicht nötig.
- Beim ersten erfolgreichen Login wird der Benutzer **automatisch angelegt** – mit Anzeigename, E-Mail und
  Windows-Konto `DOMÄNE\benutzer` (für „Admin auf Zeit“).
- Bei **jeder** Anmeldung (AD oder lokal) erzeugt der Server aus dem eingegebenen Passwort einen
  **PBA-Kennwort-Verifier** (PBKDF2-HMAC-SHA256). Diesen verteilt er an Geräte mit aktivierter
  **Bibi PBA**, damit sich der Benutzer vor dem Windows-Start mit demselben Passwort anmelden kann
  (siehe `docs/ENCRYPTION.md`).

## Einrichtung (Konsole → Einstellungen → AD-Anmeldung)

| Einstellung | Beispiel | Hinweis |
|---|---|---|
| AD-Anmeldung aktiv | Ja | |
| Server | `dc01.ad.example.local` | Hostname oder IP eines Domänencontrollers |
| Port | `389` bzw. `636` | 0 = Standard (389, bei LDAPS 636) |
| LDAPS (SSL) | Nein/Ja | siehe unten |
| Domäne (DNS) | `ad.example.local` | Pflicht; UPN-Suffix für die Anmeldung |
| Domäne (NetBIOS) | `AD` | für das Windows-Konto `AD\benutzer` (leer = erster Teil des DNS-Namens) |
| Suchbasis (Base DN) | `DC=ad,DC=example,DC=local` | leer = aus dem DNS-Namen abgeleitet |
| Benutzergruppe (DN) | `CN=Bente24-Benutzer,OU=Gruppen,DC=ad,DC=example,DC=local` | optional: nur Mitglieder dürfen sich anmelden |
| Admin-Gruppe (DN) | `CN=Bente24-Admins,OU=Gruppen,DC=ad,DC=example,DC=local` | optional: Mitglieder erhalten die Rolle *Admin* |

Mit **„AD-Anbindung testen“** prüfen Sie die gespeicherten Einstellungen mit einem beliebigen AD-Konto – es wird dabei
**kein** Benutzer angelegt. Das Ergebnis zeigt Anzeigename, Windows-Konto und die Gruppenzuordnung.

### Kein Dienstkonto nötig

Der Server bindet sich **mit den Anmeldedaten des Benutzers selbst** an das AD (User-Bind) und liest danach nur das
eigene Benutzerobjekt (Anzeigename, E-Mail, Gruppen). Gruppen werden auch **verschachtelt** ausgewertet
(LDAP_MATCHING_RULE_IN_CHAIN).

### LDAP (389) oder LDAPS (636)?

- **Port 389 (Standard):** Anmeldung per Kerberos/NTLM (Negotiate) mit Signierung und Versiegelung – das Passwort
  geht nicht im Klartext übers Netz, und es funktioniert auch bei erzwungener LDAP-Signierung.
  Voraussetzung: der Bente24-Server ist ein Windows-Rechner (Domänenmitgliedschaft ist nicht erforderlich).
- **Port 636 (LDAPS):** einfacher Bind mit `benutzer@domäne` über TLS. Der Domänencontroller braucht ein
  Zertifikat, dem der Bente24-Server vertraut (z.B. aus Ihrer Unternehmens-CA). Meldet der DC
  „stärkere Authentifizierung erforderlich“, LDAPS verwenden.

### Firewall

Vom Bente24-Server zum Domänencontroller: **TCP 389** (LDAP) bzw. **TCP 636** (LDAPS); bei Negotiate zusätzlich
Kerberos **TCP/UDP 88**.

## Regeln bei der Anmeldung

1. Gibt es ein **lokales** Bente24-Konto mit diesem Namen und Passwort (z.B. `admin`), wird nur lokal geprüft –
   das AD wird nicht gefragt. Der lokale Admin funktioniert also auch, wenn der DC nicht erreichbar ist.
2. Sonst wird – falls aktiviert – gegen das AD geprüft. Ein AD-Konto, dessen Name einem **lokalen Konto mit
   Passwort** entspricht, wird abgelehnt (kein „Übernehmen“ lokaler Konten).
3. Vom Admin **deaktivierte** Benutzer werden abgelehnt, auch wenn das AD-Passwort stimmt.
4. Ist eine **Admin-Gruppe** gesetzt, folgt die Rolle bei jeder Anmeldung der Gruppenmitgliedschaft
   (der letzte aktive Administrator wird nie herabgestuft). Ohne Admin-Gruppe bleibt die in der Konsole gesetzte Rolle.
5. AD-Benutzer ändern ihr Passwort in Windows – im Portal ist das gesperrt; in der Konsole kann für sie kein
   lokales Passwort gesetzt werden.

Sie können AD-Benutzer auch **vorab** in der Konsole anlegen (Haken „AD-Benutzer“, ohne Passwort), z.B. um Geräte
zuzuweisen oder Limits für „Admin auf Zeit“ zu setzen, bevor sich der Benutzer zum ersten Mal anmeldet.

## PBA-Kennwörter

- Der Verifier entsteht nur beim Login (bzw. bei einer lokalen Passwortänderung) – der Server kennt das Passwort
  sonst nie und speichert es nicht.
- **Nach einer Passwortänderung im AD** kennt die PBA weiterhin das alte Passwort, bis sich der Benutzer einmal
  im Portal anmeldet. Das Portal zeigt den „Passwortstand“ an.
- Die Verifier liegen in `db\pbacredentials.json` (Salt + Hash, PBKDF2 mit einstellbaren Iterationen,
  Standard 60 000). Sie sind wie Passwort-Hashes zu behandeln: das Datenverzeichnis schützen und sichern.

## Sicherheitshinweise

- Portal per **HTTPS** betreiben (`docs/SERVER.md`) – sonst geht das AD-Passwort beim Portal-Login im Klartext durchs LAN.
- AD-Gruppen für Bente24 schlank halten; die Admin-Gruppe erhält volle Kontrolle über alle Clients
  (Software, Skripte, Wiederherstellungsschlüssel).
- Fehlgeschlagene Anmeldungen und automatisch angelegte Benutzer stehen im Audit-Protokoll.

## Test ohne AD (nur Entwicklung)

Für automatisierte Tests kann das AD simuliert werden: Umgebungsvariable `BENTE24_FAKE_LDAP` auf eine JSON-Datei
setzen (`{ "unavailable": false, "users": [ { "sam": "…", "password": "…", "displayName": "…", "groups": ["CN=…"] } ] }`).
**Nur für Tests** – ist die Variable nicht gesetzt, wird sie ignoriert; der Server protokolliert den Testmodus beim Start.
