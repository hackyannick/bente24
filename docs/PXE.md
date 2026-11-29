# Betriebssystem-Installation per PXE

Bente24 kann Windows 10/11 vollautomatisch über das Netzwerk installieren. Der Server bringt dafür alles Nötige mit:

- **ProxyDHCP** (UDP 67 + 4011) – kündigt den Boot-Server an, ohne IP-Adressen zu vergeben. Ideal für Router wie die FRITZ!Box, bei denen man keine DHCP-Optionen setzen kann.
- **TFTP-Server** (UDP 69) – liefert den iPXE-Bootloader aus.
- **HTTP** (Port des Bente24-Servers, Standard 8080) – liefert iPXE-Skripte, wimboot, WinPE und die pro Deployment generierten Dateien.

> ⚠️ **Achtung:** Ein Deployment **löscht die erste Festplatte (Disk 0) vollständig**. Prüfen Sie MAC-Adresse und Zielrechner sorgfältig.

## Ablauf

```
Laptop (PXE-Boot)
  │ 1. DHCPDISCOVER ───────────► Router (IP-Adresse)  +  Bente24 ProxyDHCP (Bootdatei)
  │ 2. TFTP: undionly.kpxe (BIOS) bzw. ipxe.efi (UEFI)
  │ 3. iPXE startet, fragt erneut per DHCP → ProxyDHCP erkennt "iPXE" und liefert
  │    http://SERVER:8080/pxe/boot.ipxe
  │ 4. boot.ipxe chaint mit ?mac=…&uuid=…&serial=… zurück zum Server
  │ 5. Server entscheidet:
  │      • geplantes Deployment für diese MAC  → wimboot-Skript (Status "Started")
  │      • kein Deployment                     → lokal von Festplatte starten
  │        (oder Auswahlmenü, wenn "PxeUnknownClientAction = Menu")
  │ 6. wimboot lädt WinPE (boot.wim) und injiziert winpeshl.ini, install.cmd,
  │    unattend.xml und SetupComplete.cmd nach X:\Windows\System32
  │ 7. install.cmd: Netzwerk → Freigabe Z: verbinden → Disk 0 partitionieren
  │    (GPT/UEFI oder MBR/BIOS automatisch) → DISM Apply-Image → bcdboot
  │    → unattend.xml + Agent kopieren → Neustart
  │ 8. Windows-Setup (specialize/OOBE ohne Rückfragen), SetupComplete.cmd installiert
  │    den Bente24-Agent; der Agent registriert sich → Deployment "Completed",
  │    zugeordnete Softwarepakete werden automatisch installiert
```

Ein Deployment wird beim ersten Abruf des Boot-Skripts auf **Started** gesetzt. Weitere PXE-Boots desselben Rechners starten danach lokal – dadurch entsteht keine Installationsschleife, auch wenn PXE in der Bootreihenfolge an erster Stelle steht. Schlägt eine Installation fehl, setzen Sie das Deployment in der Konsole zurück („Zurücksetzen“).

## Verzeichnisse auf dem Server

Standard-Datenverzeichnis: `%ProgramData%\Bente24\Server`

| Pfad | Inhalt |
|------|--------|
| `pxe\tftp\undionly.kpxe` | iPXE für BIOS/Legacy |
| `pxe\tftp\ipxe.efi` | iPXE für UEFI x64 |
| `pxe\http\wimboot` | wimboot-Bootloader |
| `pxe\http\winpe\BCD` | aus WinPE `media\Boot\BCD` |
| `pxe\http\winpe\boot.sdi` | aus WinPE `media\Boot\boot.sdi` |
| `pxe\http\winpe\boot.wim` | aus WinPE `media\sources\boot.wim` |

Die Konsole zeigt unter **PXE-Status**, welche Dateien fehlen.

### iPXE und wimboot herunterladen

- <https://boot.ipxe.org/undionly.kpxe> → `pxe\tftp\undionly.kpxe`
- <https://boot.ipxe.org/x86_64-efi/ipxe.efi> → `pxe\tftp\ipxe.efi`
- <https://github.com/ipxe/wimboot/releases/latest/download/wimboot> → `pxe\http\wimboot`

> **Secure Boot:** Die offiziellen `ipxe.efi`-Builds sind nicht von Microsoft signiert. Für UEFI-PXE muss Secure Boot im BIOS des Clients **deaktiviert** sein (oder Sie verwenden einen signierten Shim/iPXE-Build). Nach der Installation kann Secure Boot wieder aktiviert werden.

### WinPE erstellen (Windows ADK)

1. **Windows ADK** und das **WinPE-Add-on** installieren (passend zur Windows-Version).
2. „Umgebung für Bereitstellungs- und Imageerstellungstools“ als Administrator öffnen:

   ```bat
   copype amd64 C:\WinPE_amd64
   dism /Mount-Image /ImageFile:C:\WinPE_amd64\media\sources\boot.wim /Index:1 /MountDir:C:\WinPE_amd64\mount
   ```

3. Optionale Komponenten hinzufügen (empfohlen, `de-de` nach Bedarf):

   ```bat
   set OC=C:\Program Files (x86)\Windows Kits\10\Assessment and Deployment Kit\Windows Preinstallation Environment\amd64\WinPE_OCs
   dism /Image:C:\WinPE_amd64\mount /Add-Package /PackagePath:"%OC%\WinPE-WMI.cab"
   dism /Image:C:\WinPE_amd64\mount /Add-Package /PackagePath:"%OC%\WinPE-NetFx.cab"
   dism /Image:C:\WinPE_amd64\mount /Add-Package /PackagePath:"%OC%\WinPE-Scripting.cab"
   dism /Image:C:\WinPE_amd64\mount /Add-Package /PackagePath:"%OC%\WinPE-PowerShell.cab"
   ```

4. Netzwerk-/Storage-Treiber (z.B. Intel I219, Realtek USB-LAN, Intel RST/VMD) einbinden:

   ```bat
   dism /Image:C:\WinPE_amd64\mount /Add-Driver /Driver:C:\Treiber /Recurse
   ```

5. Image speichern und Dateien kopieren:

   ```bat
   dism /Unmount-Image /MountDir:C:\WinPE_amd64\mount /Commit
   copy C:\WinPE_amd64\media\Boot\BCD       %ProgramData%\Bente24\Server\pxe\http\winpe\BCD
   copy C:\WinPE_amd64\media\Boot\boot.sdi  %ProgramData%\Bente24\Server\pxe\http\winpe\boot.sdi
   copy C:\WinPE_amd64\media\sources\boot.wim %ProgramData%\Bente24\Server\pxe\http\winpe\boot.wim
   ```

`winpeshl.ini`, `install.cmd` usw. müssen **nicht** ins WinPE-Image – wimboot injiziert sie bei jedem Boot.

## Deployment-Freigabe (SMB)

Legen Sie eine Freigabe an, z.B. `\\SERVER\Bente24Deploy`:

```
Bente24Deploy\
├─ images\
│  └─ win11-24h2\install.wim
└─ agent\
   ├─ Bente24.Agent.exe
   ├─ Bente24.Shared.dll
   ├─ Newtonsoft.Json.dll
   └─ … (gesamte Build-Ausgabe des Agents)
```

- **install.wim** aus der Windows-ISO (`sources\install.wim`). Enthält die ISO nur eine `install.esd` (Media Creation Tool), exportieren Sie die gewünschte Edition:

  ```bat
  dism /Get-WimInfo /WimFile:D:\sources\install.esd
  dism /Export-Image /SourceImageFile:D:\sources\install.esd /SourceIndex:6 /DestinationImageFile:C:\Deploy\images\win11-24h2\install.wim /Compress:max /CheckIntegrity
  ```

  Nach einem Export ist der Index in der neuen WIM **1**. Den passenden Index tragen Sie beim OS-Image in der Konsole ein (`dism /Get-WimInfo` zeigt alle Editionen).
- **agent\\** enthält die komplette Build-Ausgabe von `Bente24.Agent`. Fehlt der Ordner, wird Windows trotzdem installiert, aber ohne Agent.
- Legen Sie einen **eigenen lokalen Benutzer mit Nur-Lese-Rechten** (Freigabe + NTFS) an und tragen Sie ihn in den Einstellungen ein (`DeployShareUnc`, `DeployShareUser`, `DeploySharePassword`). Bei lokalen Konten als `SERVER\benutzer` angeben.

OS-Image in der Konsole: **WimPath** relativ zur Freigabe, z.B. `images\win11-24h2\install.wim`.

## Netzwerk

### Variante A: ProxyDHCP (FRITZ!Box & Co.)

In den Einstellungen `PxeEnabled`, `ProxyDhcpEnabled` und `TftpEnabled` aktivieren und `PxeServerIp` auf die feste IP des Servers setzen. Am Router muss nichts geändert werden. Es darf kein zweiter ProxyDHCP (z.B. WDS, Serva, FOG) im selben Netz laufen.

### Variante B: DHCP-Optionen am eigenen DHCP-Server

`ProxyDhcpEnabled` deaktivieren (TFTP bleibt an) und am DHCP-Server einstellen:

| Option | Wert |
|--------|------|
| 66 (next-server / TFTP-Server) | IP des Bente24-Servers |
| 67 (Bootdatei) BIOS | `undionly.kpxe` |
| 67 (Bootdatei) UEFI x64 (Arch 7/9) | `ipxe.efi` |
| 67 wenn User-Class = `iPXE` | `http://SERVER:8080/pxe/boot.ipxe` |

Die User-Class-Regel ist wichtig, sonst lädt iPXE sich endlos selbst.

**dnsmasq:**

```
dhcp-match=set:bios,option:client-arch,0
dhcp-match=set:efi64,option:client-arch,7
dhcp-match=set:efi64,option:client-arch,9
dhcp-userclass=set:ipxe,iPXE
dhcp-boot=tag:bios,tag:!ipxe,undionly.kpxe,,192.168.178.10
dhcp-boot=tag:efi64,tag:!ipxe,ipxe.efi,,192.168.178.10
dhcp-boot=tag:ipxe,http://192.168.178.10:8080/pxe/boot.ipxe
```

**OPNsense / pfSense** (Dienste → DHCPv4 → Netzwerk-Boot): „Next Server“ = Server-IP, „Default BIOS file name“ = `undionly.kpxe`, „UEFI 64 bit file name“ = `ipxe.efi`, „iPXE boot filename“ = `http://192.168.178.10:8080/pxe/boot.ipxe`.

### Firewall auf dem Server

```bat
netsh advfirewall firewall add rule name="Bente24 DHCP" dir=in action=allow protocol=UDP localport=67
netsh advfirewall firewall add rule name="Bente24 PXE"  dir=in action=allow protocol=UDP localport=4011
netsh advfirewall firewall add rule name="Bente24 TFTP" dir=in action=allow protocol=UDP localport=69
netsh advfirewall firewall add rule name="Bente24 HTTP" dir=in action=allow protocol=TCP localport=8080
```

TFTP-Datenübertragungen laufen über zufällige Ports; die Windows-Firewall lässt die Antworten zu, solange `Bente24.Server.exe` als Programm erlaubt ist. Ggf. zusätzlich eine Programmregel anlegen:

```bat
netsh advfirewall firewall add rule name="Bente24 Server" dir=in action=allow program="C:\Program Files\Bente24\Server\Bente24.Server.exe"
```

Auf dem Server darf kein anderer Dienst UDP 67/69/4011 belegen (Windows-DHCP-Server, WDS, tftpd32).

## Unbekannte Clients: Auswahlmenü

Mit `PxeUnknownClientAction = Menu` erhalten Rechner ohne geplantes Deployment ein iPXE-Menü mit allen OS-Images, bei denen „Im PXE-Menü anzeigen“ aktiv ist. Nach Eingabe eines Computernamens und einer ausdrücklichen Bestätigung („Ja, Festplatte löschen und installieren“) legt der Server ein Deployment an und startet die Installation. Ohne Eingabe startet der Rechner nach 30 Sekunden lokal.

## Antwortdatei (unattend.xml)

Generiert pro Deployment:

- Computername (max. 15 Zeichen, wird automatisch bereinigt), Zeitzone, Organisation, optional Produktschlüssel
- Sprache/Gebietsschema (`Locale`, Standard `de-DE`) – das Sprachpaket muss im Image enthalten sein
- OOBE ohne Rückfragen, Datenschutzeinstellungen auf „minimal“ (ProtectYourPC 3), `BypassNRO`
- Lokales Administratorkonto (`LocalAdminUser`/`LocalAdminPassword` bzw. Server-Standard)

`SetupComplete.cmd` installiert den Agent mit `--server`, `--key` und `--deployment`. Hinweis: Windows führt `SetupComplete.cmd` nicht aus, wenn das Image mit einem **OEM-Produktschlüssel** aktiviert wird.

## Fehlersuche

| Problem | Lösung |
|---------|--------|
| Client bekommt keine PXE-Antwort | ProxyDHCP läuft? (PXE-Status) – Firewall UDP 67/4011 – Server-IP korrekt – PXE im BIOS aktiviert |
| `PXE-E32: TFTP open timeout` | Firewall UDP 69, Programmregel für zufällige Ports |
| iPXE lädt sich in Schleife | Bei Variante B fehlt die User-Class-Regel |
| UEFI: „Secure Boot Violation“ | Secure Boot deaktivieren |
| WinPE startet, „Freigabe nicht erreichbar“ | Netzwerktreiber fehlt in boot.wim (`ipconfig` in der Eingabeaufforderung), Benutzer/Kennwort, SMB-Freigabe |
| „diskpart ist fehlgeschlagen“ | Storage-Treiber (Intel RST/VMD) in boot.wim einbinden oder im BIOS auf AHCI umstellen |
| „DISM /Apply-Image ist fehlgeschlagen“ | Index falsch (`dism /Get-WimInfo`) |
| Rechner installiert nicht erneut | Deployment steht auf „Started“ – in der Konsole zurücksetzen |

Im Fehlerfall öffnet WinPE eine Eingabeaufforderung (rote Konsole). Das Protokoll liegt in `X:\bente24-install.log`, nach erfolgreicher Installation in `C:\Windows\Temp\bente24-winpe.log` und `C:\Windows\Temp\bente24-setupcomplete.log`.

## Sicherheitshinweise

- Das Kennwort der Deployment-Freigabe steht im Klartext in `install.cmd`, die per HTTP ausgeliefert wird. Verwenden Sie ein **eigenes Konto nur mit Leserechten** auf der Freigabe und betreiben Sie PXE nur in vertrauenswürdigen Netzen.
- Das lokale Administratorkennwort steht im Klartext in `unattend.xml` (auch in `C:\Windows\Panther` des installierten Rechners – Windows entfernt Kennwörter dort nach dem Setup normalerweise, prüfen Sie das). Ändern Sie das Kennwort nach der Installation oder nutzen Sie LAPS.
- Der Enrollment-Key steht in `SetupComplete.cmd`. Wer ihn kennt, kann Geräte registrieren – erneuern Sie ihn bei Bedarf in den Einstellungen.
- Ein Deployment **löscht Disk 0 ohne Rückfrage**. Das Auswahlmenü für unbekannte Clients ist standardmäßig deaktiviert.
