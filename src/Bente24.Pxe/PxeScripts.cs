using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using Bente24.Shared.Models;

namespace Bente24.Pxe
{
    /// <summary>Erzeugt iPXE-Skripte und WinPE-Dateien für das OS-Deployment.</summary>
    public static class PxeScripts
    {
        private const string Lf = "\n";
        private const string Crlf = "\r\n";

        // =====================================================================
        // iPXE
        // =====================================================================

        /// <summary>Antwort auf /pxe/boot.ipxe ohne Parameter: chaint mit mac/uuid/serial/arch zurück zum Server.</summary>
        public static string Bootstrap(string baseUrl)
        {
            var b = Base(baseUrl);
            var sb = new StringBuilder();
            sb.Append("#!ipxe").Append(Lf);
            sb.Append("echo Bente24 PXE - frage Server nach Boot-Anweisung ...").Append(Lf);
            sb.Append("chain --autofree --replace ").Append(b)
              .Append("/pxe/boot.ipxe?mac=${netX/mac}&uuid=${uuid}&serial=${serial:uristring}&arch=${buildarch}&platform=${platform} || goto failed")
              .Append(Lf);
            sb.Append("exit").Append(Lf);
            sb.Append(":failed").Append(Lf);
            sb.Append("echo Verbindung zum Bente24-Server fehlgeschlagen (").Append(IpxeText(b)).Append(").").Append(Lf);
            sb.Append("echo Starte in 10 Sekunden von der lokalen Festplatte ...").Append(Lf);
            sb.Append("sleep 10").Append(Lf);
            AppendLocalBoot(sb);
            return sb.ToString();
        }

        /// <summary>Von lokaler Festplatte booten.</summary>
        public static string LocalBoot()
        {
            var sb = new StringBuilder();
            sb.Append("#!ipxe").Append(Lf);
            sb.Append("echo Kein Deployment geplant - starte von lokaler Festplatte ...").Append(Lf);
            sb.Append("sleep 2").Append(Lf);
            AppendLocalBoot(sb);
            return sb.ToString();
        }

        /// <summary>Meldung anzeigen (einige Sekunden), danach lokal booten oder iPXE-Shell.</summary>
        public static string Message(string text, bool thenLocalBoot)
        {
            var sb = new StringBuilder();
            sb.Append("#!ipxe").Append(Lf);
            sb.Append("echo").Append(Lf);
            foreach (var line in (text ?? string.Empty).Replace("\r", "").Split('\n'))
                sb.Append("echo ").Append(IpxeText(line)).Append(Lf);
            sb.Append("echo").Append(Lf);
            if (thenLocalBoot)
            {
                sb.Append("echo Starte in 10 Sekunden von der lokalen Festplatte ...").Append(Lf);
                sb.Append("sleep 10").Append(Lf);
                AppendLocalBoot(sb);
            }
            else
            {
                sb.Append("echo Wechsle in die iPXE-Shell (\"reboot\" startet neu, \"exit\" bootet lokal).").Append(Lf);
                sb.Append("sleep 5").Append(Lf);
                sb.Append("shell").Append(Lf);
            }
            return sb.ToString();
        }

        /// <summary>Menü für unbekannte Clients. Auswahl chaint zu /pxe/boot.ipxe?mac=..&amp;image={id}&amp;name={hostname}&amp;confirm=1</summary>
        public static string Menu(string baseUrl, IEnumerable<OsImage> images, string mac)
        {
            var b = Base(baseUrl);
            var list = (images ?? Enumerable.Empty<OsImage>()).Where(i => i != null && !string.IsNullOrEmpty(i.Id)).ToList();
            var sb = new StringBuilder();
            sb.Append("#!ipxe").Append(Lf);
            sb.Append(":start").Append(Lf);
            sb.Append("menu Bente24 - Betriebssystem installieren").Append(Lf);
            sb.Append("item --gap -- Rechner: ").Append(string.IsNullOrEmpty(mac) ? "${netX/mac}" : IpxeText(mac)).Append(Lf);
            sb.Append("item --gap --").Append(Lf);
            if (list.Count > 0)
            {
                sb.Append("item --gap -- Betriebssysteme:").Append(Lf);
                for (int i = 0; i < list.Count; i++)
                    sb.Append("item img").Append(i).Append(' ').Append(IpxeText(list[i].Name)).Append(Lf);
            }
            else
            {
                sb.Append("item --gap -- (keine Images im Menue freigegeben)").Append(Lf);
            }
            sb.Append("item --gap --").Append(Lf);
            sb.Append("item local Lokal starten").Append(Lf);
            sb.Append("item shell iPXE-Shell").Append(Lf);
            sb.Append("item reboot Neustart").Append(Lf);
            sb.Append("choose --default local --timeout 30000 target || goto local").Append(Lf);
            sb.Append("goto ${target}").Append(Lf);
            sb.Append(Lf);

            for (int i = 0; i < list.Count; i++)
            {
                sb.Append(":img").Append(i).Append(Lf);
                sb.Append("set imageid ").Append(UrlToken(list[i].Id)).Append(Lf);
                sb.Append("set imagename ").Append(IpxeText(list[i].Name)).Append(Lf);
                sb.Append("goto askname").Append(Lf);
            }
            sb.Append(Lf);

            sb.Append(":askname").Append(Lf);
            sb.Append("clear hostname").Append(Lf);
            sb.Append("echo").Append(Lf);
            sb.Append("echo Computername (max. 15 Zeichen, leer = automatisch aus MAC):").Append(Lf);
            sb.Append("echo -n Computername: && read hostname || goto start").Append(Lf);
            sb.Append(Lf);
            sb.Append(":confirm").Append(Lf);
            sb.Append("menu ACHTUNG: Festplatte 0 wird vollstaendig geloescht!").Append(Lf);
            sb.Append("item --gap -- Image: ${imagename}").Append(Lf);
            sb.Append("item --gap -- Computername: ${hostname}").Append(Lf);
            sb.Append("item --gap -- Alle Daten auf der ersten Festplatte gehen verloren.").Append(Lf);
            sb.Append("item --gap --").Append(Lf);
            sb.Append("item cancel Abbrechen").Append(Lf);
            sb.Append("item install Ja, Festplatte loeschen und installieren").Append(Lf);
            sb.Append("choose --default cancel confirmchoice || goto start").Append(Lf);
            sb.Append("iseq ${confirmchoice} install || goto start").Append(Lf);
            sb.Append("chain --autofree --replace ").Append(b)
              .Append("/pxe/boot.ipxe?mac=${netX/mac}&image=${imageid}&name=${hostname:uristring}&confirm=1 || goto failed")
              .Append(Lf);
            sb.Append("goto start").Append(Lf);
            sb.Append(Lf);
            sb.Append(":failed").Append(Lf);
            sb.Append("echo Fehler beim Abruf vom Bente24-Server.").Append(Lf);
            sb.Append("sleep 10").Append(Lf);
            sb.Append("goto start").Append(Lf);
            sb.Append(Lf);
            sb.Append(":shell").Append(Lf);
            sb.Append("shell").Append(Lf);
            sb.Append("goto start").Append(Lf);
            sb.Append(Lf);
            sb.Append(":reboot").Append(Lf);
            sb.Append("reboot").Append(Lf);
            sb.Append(Lf);
            sb.Append(":local").Append(Lf);
            sb.Append("echo Starte von lokaler Festplatte ...").Append(Lf);
            AppendLocalBoot(sb);
            return sb.ToString();
        }

        /// <summary>wimboot-Skript: lädt WinPE aus /pxe/files/... und injiziert /pxe/deploy/{id}/... Dateien.</summary>
        public static string Deploy(string baseUrl, OsDeployment deployment)
        {
            if (deployment == null) throw new ArgumentNullException("deployment");
            var b = Base(baseUrl);
            var id = UrlToken(deployment.Id);
            var sb = new StringBuilder();
            sb.Append("#!ipxe").Append(Lf);
            sb.Append("echo ==================================================").Append(Lf);
            sb.Append("echo Bente24 OS-Deployment").Append(Lf);
            sb.Append("echo Computer: ").Append(IpxeText(SanitizeComputerName(deployment.ComputerName, deployment.MacAddress))).Append(Lf);
            sb.Append("echo Image:    ").Append(IpxeText(deployment.OsImageName)).Append(Lf);
            sb.Append("echo ==================================================").Append(Lf);
            sb.Append("kernel ").Append(b).Append("/pxe/files/wimboot || goto failed").Append(Lf);
            foreach (var f in PxeFiles.DeployFiles)
                sb.Append("initrd -n ").Append(f).Append(' ').Append(b).Append("/pxe/deploy/").Append(id).Append('/').Append(f)
                  .Append(' ').Append(f).Append(" || goto failed").Append(Lf);
            sb.Append("initrd -n BCD ").Append(b).Append("/pxe/files/winpe/BCD BCD || goto failed").Append(Lf);
            sb.Append("initrd -n boot.sdi ").Append(b).Append("/pxe/files/winpe/boot.sdi boot.sdi || goto failed").Append(Lf);
            sb.Append("initrd -n boot.wim ").Append(b).Append("/pxe/files/winpe/boot.wim boot.wim || goto failed").Append(Lf);
            sb.Append("boot || goto failed").Append(Lf);
            sb.Append(Lf);
            sb.Append(":failed").Append(Lf);
            sb.Append("echo").Append(Lf);
            sb.Append("echo FEHLER: WinPE konnte nicht geladen werden.").Append(Lf);
            sb.Append("echo Pruefen Sie wimboot und winpe/BCD, boot.sdi, boot.wim im PXE-HTTP-Verzeichnis.").Append(Lf);
            sb.Append("echo Wechsle in 30 Sekunden in die iPXE-Shell ...").Append(Lf);
            sb.Append("sleep 30").Append(Lf);
            sb.Append("shell").Append(Lf);
            return sb.ToString();
        }

        private static void AppendLocalBoot(StringBuilder sb)
        {
            // BIOS: erste Festplatte direkt starten; UEFI: zurück zur Firmware (nächstes Boot-Gerät)
            sb.Append("iseq ${platform} pcbios || goto bente24_exit").Append(Lf);
            sb.Append("sanboot --no-describe --drive 0x80 || goto bente24_exit").Append(Lf);
            sb.Append(":bente24_exit").Append(Lf);
            sb.Append("exit").Append(Lf);
        }

        // =====================================================================
        // WinPE
        // =====================================================================

        public static string WinpeshlIni()
        {
            return "[LaunchApps]" + Crlf +
                   "%SYSTEMROOT%\\System32\\cmd.exe, /c %SYSTEMROOT%\\System32\\install.cmd" + Crlf;
        }

        public static string InstallCmd(OsDeployment deployment, OsImage image, ServerSettings settings)
        {
            if (deployment == null) throw new ArgumentNullException("deployment");
            if (image == null) throw new ArgumentNullException("image");
            if (settings == null) settings = new ServerSettings();

            string share = (settings.DeployShareUnc ?? string.Empty).Trim().TrimEnd('\\');
            string shareHost = ShareHost(share);
            string wimRel = (image.WimPath ?? string.Empty).Replace('/', '\\').Trim().TrimStart('\\');
            int index = image.ImageIndex > 0 ? image.ImageIndex : 1;
            string computer = SanitizeComputerName(deployment.ComputerName, deployment.MacAddress);

            var l = new List<string>();
            l.Add("@echo off");
            l.Add("REM ==========================================================================");
            l.Add("REM  Bente24 OS-Deployment - automatisch generiert, NICHT bearbeiten");
            l.Add("REM");
            l.Add("REM  !!! ACHTUNG !!!  Dieses Skript LOESCHT DIE GESAMTE FESTPLATTE 0");
            l.Add("REM  (alle Partitionen und Daten) und installiert Windows neu.");
            l.Add("REM");
            l.Add("REM  Deployment: " + BatchRem(deployment.Id));
            l.Add("REM  Computer:   " + BatchRem(computer));
            l.Add("REM  Image:      " + BatchRem(image.Name) + " (Index " + index + ")");
            l.Add("REM  Erzeugt:    " + DateTime.UtcNow.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " UTC");
            l.Add("REM ==========================================================================");
            l.Add("setlocal EnableExtensions DisableDelayedExpansion");
            l.Add("set \"LOG=X:\\bente24-install.log\"");
            l.Add("set \"DEPLOYSHARE=" + BatchValue(share) + "\"");
            l.Add("set \"SHAREHOST=" + BatchValue(shareHost) + "\"");
            l.Add("set \"SHAREUSER=" + BatchValue(settings.DeployShareUser) + "\"");
            l.Add("set \"SHAREPW=" + BatchValue(settings.DeploySharePassword) + "\"");
            l.Add("set \"WIMFILE=Z:\\" + BatchValue(wimRel) + "\"");
            l.Add("set \"IMAGEINDEX=" + index + "\"");
            l.Add("set \"COMPUTERNAME_NEW=" + BatchValue(computer) + "\"");
            l.Add("set \"INSTALLAGENT=" + (deployment.InstallAgent ? "1" : "0") + "\"");
            l.Add("set \"ERRMSG=Unbekannter Fehler\"");
            l.Add("");
            l.Add("title Bente24 OS-Deployment - %COMPUTERNAME_NEW%");
            l.Add("call :log ==========================================================");
            l.Add("call :log Bente24 OS-Deployment fuer %COMPUTERNAME_NEW%");
            l.Add("call :log ==========================================================");
            l.Add("");
            l.Add("call :log Initialisiere WinPE (wpeinit) ...");
            l.Add("wpeinit");
            l.Add("wpeutil WaitForNetwork >nul 2>&1");
            l.Add("");
            l.Add("REM ---- Netzwerk abwarten ----");
            l.Add("set /a TRIES=0");
            l.Add(":netwait");
            l.Add("if \"%SHAREHOST%\"==\"\" goto netok");
            l.Add("ping -n 1 -w 1000 %SHAREHOST% >nul 2>&1");
            l.Add("if not errorlevel 1 goto netok");
            l.Add("set /a TRIES+=1");
            l.Add("if %TRIES% GEQ 30 goto netok");
            l.Add("call :log Warte auf Netzwerk (%TRIES%/30) ...");
            l.Add("ping -n 3 127.0.0.1 >nul");
            l.Add("goto netwait");
            l.Add(":netok");
            l.Add("ipconfig >>\"%LOG%\" 2>&1");
            l.Add("");
            l.Add("REM ---- Firmware erkennen (PEFirmwareType 0x1 = BIOS, 0x2 = UEFI) ----");
            l.Add("set \"FIRMWARE=BIOS\"");
            l.Add("for /f \"tokens=3\" %%a in ('reg query HKLM\\System\\CurrentControlSet\\Control /v PEFirmwareType 2^>nul ^| find \"PEFirmwareType\"') do if \"%%a\"==\"0x2\" set \"FIRMWARE=UEFI\"");
            l.Add("call :log Firmware: %FIRMWARE%");
            l.Add("");
            l.Add("REM ---- Deployment-Freigabe verbinden ----");
            l.Add("set \"ERRMSG=Keine Deployment-Freigabe konfiguriert (Einstellungen: DeployShareUnc)\"");
            l.Add("if \"%DEPLOYSHARE%\"==\"\" goto fail");
            l.Add("set /a TRIES=0");
            l.Add(":mount");
            l.Add("net use Z: /delete /y >nul 2>&1");
            l.Add("if \"%SHAREUSER%\"==\"\" (");
            l.Add("  net use Z: \"%DEPLOYSHARE%\" >>\"%LOG%\" 2>&1");
            l.Add(") else (");
            l.Add("  net use Z: \"%DEPLOYSHARE%\" /user:\"%SHAREUSER%\" \"%SHAREPW%\" >>\"%LOG%\" 2>&1");
            l.Add(")");
            l.Add("if not errorlevel 1 goto mounted");
            l.Add("set /a TRIES+=1");
            l.Add("set \"ERRMSG=Freigabe %DEPLOYSHARE% nicht erreichbar (Benutzer/Kennwort/Netzwerktreiber pruefen)\"");
            l.Add("if %TRIES% GEQ 10 goto fail");
            l.Add("call :log Freigabe nicht erreichbar, neuer Versuch in 5 Sekunden (%TRIES%/10) ...");
            l.Add("ping -n 6 127.0.0.1 >nul");
            l.Add("goto mount");
            l.Add(":mounted");
            l.Add("call :log Freigabe %DEPLOYSHARE% als Z: verbunden.");
            l.Add("");
            l.Add("set \"ERRMSG=Image nicht gefunden: %WIMFILE%\"");
            l.Add("if not exist \"%WIMFILE%\" goto fail");
            l.Add("");
            l.Add("REM ---- Festplatte 0 partitionieren (LOESCHT ALLE DATEN) ----");
            l.Add("call :log Partitioniere Festplatte 0 (%FIRMWARE%) ...");
            l.Add("if /i \"%FIRMWARE%\"==\"UEFI\" goto disk_uefi");
            l.Add(">X:\\diskpart.txt echo select disk 0");
            l.Add(">>X:\\diskpart.txt echo clean");
            l.Add(">>X:\\diskpart.txt echo convert mbr");
            l.Add(">>X:\\diskpart.txt echo create partition primary size=500");
            l.Add(">>X:\\diskpart.txt echo format quick fs=ntfs label=\"System\"");
            l.Add(">>X:\\diskpart.txt echo assign letter=\"S\"");
            l.Add(">>X:\\diskpart.txt echo active");
            l.Add(">>X:\\diskpart.txt echo create partition primary");
            l.Add(">>X:\\diskpart.txt echo format quick fs=ntfs label=\"Windows\"");
            l.Add(">>X:\\diskpart.txt echo assign letter=\"W\"");
            l.Add(">>X:\\diskpart.txt echo exit");
            l.Add("goto disk_run");
            l.Add(":disk_uefi");
            l.Add(">X:\\diskpart.txt echo select disk 0");
            l.Add(">>X:\\diskpart.txt echo clean");
            l.Add(">>X:\\diskpart.txt echo convert gpt");
            l.Add(">>X:\\diskpart.txt echo create partition efi size=260");
            l.Add(">>X:\\diskpart.txt echo format quick fs=fat32 label=\"System\"");
            l.Add(">>X:\\diskpart.txt echo assign letter=\"S\"");
            l.Add(">>X:\\diskpart.txt echo create partition msr size=16");
            l.Add(">>X:\\diskpart.txt echo create partition primary");
            l.Add(">>X:\\diskpart.txt echo format quick fs=ntfs label=\"Windows\"");
            l.Add(">>X:\\diskpart.txt echo assign letter=\"W\"");
            l.Add(">>X:\\diskpart.txt echo exit");
            l.Add(":disk_run");
            l.Add("diskpart /s X:\\diskpart.txt >>\"%LOG%\" 2>&1");
            l.Add("set \"ERRMSG=diskpart ist fehlgeschlagen (Festplatte 0 vorhanden? Speichertreiber in WinPE?)\"");
            l.Add("if errorlevel 1 goto fail");
            l.Add("if not exist W:\\ goto fail");
            l.Add("");
            l.Add("REM ---- Image anwenden ----");
            l.Add("call :log Wende Image an: %WIMFILE% (Index %IMAGEINDEX%) - das dauert einige Minuten ...");
            l.Add("dism /Apply-Image /ImageFile:\"%WIMFILE%\" /Index:%IMAGEINDEX% /ApplyDir:W:\\");
            l.Add("set \"ERRMSG=DISM /Apply-Image ist fehlgeschlagen (Index korrekt? siehe X:\\Windows\\Logs\\DISM\\dism.log)\"");
            l.Add("if errorlevel 1 goto fail");
            l.Add("");
            l.Add("REM ---- Bootloader ----");
            l.Add("call :log Erstelle Bootloader (bcdboot, %FIRMWARE%) ...");
            l.Add("bcdboot W:\\Windows /s S: /f %FIRMWARE% >>\"%LOG%\" 2>&1");
            l.Add("set \"ERRMSG=bcdboot ist fehlgeschlagen\"");
            l.Add("if errorlevel 1 goto fail");
            l.Add("");
            l.Add("REM ---- Antwortdatei ----");
            l.Add("mkdir W:\\Windows\\Panther >nul 2>&1");
            l.Add("copy /y \"%SYSTEMROOT%\\System32\\unattend.xml\" W:\\Windows\\Panther\\unattend.xml >>\"%LOG%\" 2>&1");
            l.Add("set \"ERRMSG=unattend.xml konnte nicht kopiert werden\"");
            l.Add("if errorlevel 1 goto fail");
            l.Add("call :log unattend.xml kopiert.");
            l.Add("");
            l.Add("REM ---- Bente24-Agent fuer die erste Anmeldung vorbereiten ----");
            l.Add("if not \"%INSTALLAGENT%\"==\"1\" goto agent_done");
            l.Add("if exist Z:\\agent\\Bente24.Agent.exe goto agent_copy");
            l.Add("call :log WARNUNG: Z:\\agent\\Bente24.Agent.exe nicht gefunden - Agent wird NICHT installiert.");
            l.Add("goto agent_done");
            l.Add(":agent_copy");
            l.Add("mkdir W:\\Windows\\Setup\\Scripts >nul 2>&1");
            l.Add("xcopy Z:\\agent\\* W:\\Windows\\Setup\\Scripts\\Bente24Agent\\ /e /i /y /q >>\"%LOG%\" 2>&1");
            l.Add("copy /y \"%SYSTEMROOT%\\System32\\SetupComplete.cmd\" W:\\Windows\\Setup\\Scripts\\SetupComplete.cmd >>\"%LOG%\" 2>&1");
            l.Add("call :log Agent nach W:\\Windows\\Setup\\Scripts\\Bente24Agent kopiert.");
            l.Add(":agent_done");
            l.Add("");
            l.Add("call :log Installation in WinPE abgeschlossen. Neustart ...");
            l.Add("mkdir W:\\Windows\\Temp >nul 2>&1");
            l.Add("copy /y \"%LOG%\" W:\\Windows\\Temp\\bente24-winpe.log >nul 2>&1");
            l.Add("net use Z: /delete /y >nul 2>&1");
            l.Add("wpeutil reboot");
            l.Add("exit /b 0");
            l.Add("");
            l.Add(":log");
            l.Add("echo %*");
            l.Add(">>\"%LOG%\" echo [%TIME%] %*");
            l.Add("exit /b 0");
            l.Add("");
            l.Add(":fail");
            l.Add("color 4F");
            l.Add("echo.");
            l.Add("echo ==========================================================");
            l.Add("echo  FEHLER: %ERRMSG%");
            l.Add("echo ==========================================================");
            l.Add(">>\"%LOG%\" echo [%TIME%] FEHLER: %ERRMSG%");
            l.Add("echo  Log: %LOG%");
            l.Add("echo  Eingabeaufforderung zur Fehlersuche.");
            l.Add("echo  \"wpeutil reboot\" startet neu, \"exit\" beendet WinPE.");
            l.Add("echo.");
            l.Add("cmd /k");
            l.Add("exit /b 1");
            return string.Join(Crlf, l) + Crlf;
        }

        public static string Unattend(OsDeployment deployment, OsImage image, ServerSettings settings)
        {
            if (deployment == null) throw new ArgumentNullException("deployment");
            if (settings == null) settings = new ServerSettings();

            XNamespace ns = "urn:schemas-microsoft-com:unattend";
            XNamespace wcm = "http://schemas.microsoft.com/WMIConfig/2002/State";

            string computer = SanitizeComputerName(deployment.ComputerName, deployment.MacAddress);
            string locale = FirstNonEmpty(deployment.Locale, settings.DefaultLocale, "de-DE");
            string timeZone = FirstNonEmpty(deployment.TimeZone, settings.DefaultTimeZone, "W. Europe Standard Time");
            string adminUser = FirstNonEmpty(deployment.LocalAdminUser, settings.DefaultLocalAdminUser, "Admin");
            string adminPw = FirstNonEmpty(deployment.LocalAdminPassword, settings.DefaultLocalAdminPassword, string.Empty);
            string org = FirstNonEmpty(settings.DefaultOrganization, "Homelab");
            string productKey = image != null ? (image.ProductKey ?? string.Empty).Trim() : string.Empty;

            Func<string, XElement> component = name => new XElement(ns + "component",
                new XAttribute("name", name),
                new XAttribute("processorArchitecture", "amd64"),
                new XAttribute("publicKeyToken", "31bf3856ad364e35"),
                new XAttribute("language", "neutral"),
                new XAttribute("versionScope", "nonSxS"),
                new XAttribute(XNamespace.Xmlns + "wcm", wcm.NamespaceName));

            // ---- specialize ----
            var shellSpecialize = component("Microsoft-Windows-Shell-Setup");
            shellSpecialize.Add(new XElement(ns + "ComputerName", computer));
            if (productKey.Length > 0) shellSpecialize.Add(new XElement(ns + "ProductKey", productKey));
            shellSpecialize.Add(new XElement(ns + "RegisteredOrganization", org));
            shellSpecialize.Add(new XElement(ns + "RegisteredOwner", org));
            shellSpecialize.Add(new XElement(ns + "TimeZone", timeZone));

            var deploymentComp = component("Microsoft-Windows-Deployment");
            deploymentComp.Add(new XElement(ns + "RunSynchronous",
                new XElement(ns + "RunSynchronousCommand",
                    new XAttribute(wcm + "action", "add"),
                    new XElement(ns + "Order", "1"),
                    new XElement(ns + "Description", "Bente24: OOBE ohne Netzwerkkonto erlauben (BypassNRO)"),
                    new XElement(ns + "Path", "reg add HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\OOBE /v BypassNRO /t REG_DWORD /d 1 /f"))));

            var specialize = new XElement(ns + "settings", new XAttribute("pass", "specialize"), shellSpecialize, deploymentComp);

            // ---- oobeSystem ----
            var intl = component("Microsoft-Windows-International-Core");
            intl.Add(new XElement(ns + "InputLocale", locale));
            intl.Add(new XElement(ns + "SystemLocale", locale));
            intl.Add(new XElement(ns + "UILanguage", locale));
            intl.Add(new XElement(ns + "UserLocale", locale));

            var shellOobe = component("Microsoft-Windows-Shell-Setup");
            shellOobe.Add(new XElement(ns + "OOBE",
                new XElement(ns + "HideEULAPage", "true"),
                new XElement(ns + "HideOEMRegistrationScreen", "true"),
                new XElement(ns + "HideOnlineAccountScreens", "true"),
                new XElement(ns + "HideWirelessSetupInOOBE", "true"),
                new XElement(ns + "HideLocalAccountScreen", "true"),
                new XElement(ns + "ProtectYourPC", "3")));
            shellOobe.Add(new XElement(ns + "UserAccounts",
                new XElement(ns + "LocalAccounts",
                    new XElement(ns + "LocalAccount",
                        new XAttribute(wcm + "action", "add"),
                        new XElement(ns + "Password",
                            new XElement(ns + "Value", adminPw),
                            new XElement(ns + "PlainText", "true")),
                        new XElement(ns + "Description", "Lokaler Administrator (Bente24)"),
                        new XElement(ns + "DisplayName", adminUser),
                        new XElement(ns + "Group", "Administrators"),
                        new XElement(ns + "Name", adminUser)))));
            shellOobe.Add(new XElement(ns + "RegisteredOrganization", org));
            shellOobe.Add(new XElement(ns + "RegisteredOwner", org));
            shellOobe.Add(new XElement(ns + "TimeZone", timeZone));

            var oobe = new XElement(ns + "settings", new XAttribute("pass", "oobeSystem"), intl, shellOobe);

            var root = new XElement(ns + "unattend",
                new XAttribute(XNamespace.Xmlns + "wcm", wcm.NamespaceName),
                new XComment(" Bente24 OS-Deployment " + (deployment.Id ?? string.Empty).Replace("--", "-") + " - automatisch generiert "),
                specialize,
                oobe);
            var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);

            using (var sw = new Utf8StringWriter())
            {
                using (var xw = XmlWriter.Create(sw, new XmlWriterSettings
                {
                    Indent = true,
                    Encoding = new UTF8Encoding(false),
                    NewLineChars = Crlf,
                    NewLineHandling = NewLineHandling.Replace
                }))
                {
                    doc.Save(xw);
                }
                return sw.ToString() + Crlf;
            }
        }

        public static string SetupComplete(OsDeployment deployment, ServerSettings settings)
        {
            if (deployment == null) throw new ArgumentNullException("deployment");
            if (settings == null) settings = new ServerSettings();

            var l = new List<string>();
            l.Add("@echo off");
            l.Add("REM Bente24 SetupComplete.cmd - automatisch generiert");
            l.Add("REM Wird von Windows Setup am Ende der Installation als SYSTEM ausgefuehrt.");
            l.Add("setlocal EnableExtensions DisableDelayedExpansion");
            l.Add("set \"LOG=%WINDIR%\\Temp\\bente24-setupcomplete.log\"");
            l.Add(">>\"%LOG%\" echo [%DATE% %TIME%] Bente24 SetupComplete gestartet");
            if (deployment.InstallAgent)
            {
                l.Add("set \"AGENTDIR=%WINDIR%\\Setup\\Scripts\\Bente24Agent\"");
                l.Add("if exist \"%AGENTDIR%\\Bente24.Agent.exe\" goto install");
                l.Add(">>\"%LOG%\" echo Agent nicht gefunden: %AGENTDIR%\\Bente24.Agent.exe");
                l.Add("goto done");
                l.Add(":install");
                l.Add("\"%AGENTDIR%\\Bente24.Agent.exe\" install --server \"" + BatchValue(settings.PublicBaseUrl) +
                      "\" --key \"" + BatchValue(settings.EnrollmentKey) +
                      "\" --deployment \"" + BatchValue(deployment.Id) + "\" >>\"%LOG%\" 2>&1");
                l.Add("set \"RC=%ERRORLEVEL%\"");
                l.Add(">>\"%LOG%\" echo Agent-Installation beendet mit Code %RC%");
                l.Add("if not \"%RC%\"==\"0\" goto done");
                l.Add("REM Der Agent hat sich nach Programme kopiert - temporaere Kopie entfernen");
                l.Add("rd /s /q \"%AGENTDIR%\" >nul 2>&1");
            }
            else
            {
                l.Add(">>\"%LOG%\" echo Agent-Installation fuer dieses Deployment deaktiviert.");
            }
            l.Add(":done");
            l.Add(">>\"%LOG%\" echo [%DATE% %TIME%] Bente24 SetupComplete beendet");
            l.Add("exit /b 0");
            return string.Join(Crlf, l) + Crlf;
        }

        /// <summary>Gültiger Windows-Computername (max. 15 Zeichen, A-Z 0-9 -) oder Ersatzname aus MAC.</summary>
        public static string SanitizeComputerName(string name, string mac)
        {
            var s = Transliterate(name ?? string.Empty).ToUpperInvariant();
            var sb = new StringBuilder();
            foreach (var c in s)
            {
                if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-') sb.Append(c);
                else if (c == ' ' || c == '_' || c == '.') sb.Append('-');
            }
            var result = sb.ToString().Trim('-');
            while (result.Contains("--")) result = result.Replace("--", "-");
            if (result.Length > 15) result = result.Substring(0, 15).TrimEnd('-');
            if (result.Length > 0 && result.All(char.IsDigit)) result = ("PC-" + result);
            if (result.Length > 15) result = result.Substring(0, 15).TrimEnd('-');
            if (result.Length > 0) return result;

            var hex = new string((mac ?? string.Empty).Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
            if (hex.Length >= 6) return "PC-" + hex.Substring(hex.Length - 6);
            var rnd = Guid.NewGuid().ToString("N").Substring(0, 6).ToUpperInvariant();
            return "PC-" + rnd;
        }

        // =====================================================================
        // Hilfsfunktionen
        // =====================================================================

        private static string Base(string baseUrl)
        {
            if (string.IsNullOrWhiteSpace(baseUrl)) throw new ArgumentException("Basis-URL fehlt.", "baseUrl");
            return baseUrl.Trim().TrimEnd('/');
        }

        private static string FirstNonEmpty(params string[] values)
        {
            foreach (var v in values) if (!string.IsNullOrWhiteSpace(v)) return v.Trim();
            return string.Empty;
        }

        private static string Transliterate(string s)
        {
            return s.Replace("ä", "ae").Replace("ö", "oe").Replace("ü", "ue")
                    .Replace("Ä", "Ae").Replace("Ö", "Oe").Replace("Ü", "Ue")
                    .Replace("ß", "ss").Replace("–", "-").Replace("—", "-")
                    .Replace("„", "\"").Replace("“", "\"").Replace("”", "\"");
        }

        /// <summary>
        /// Text für iPXE (echo/menu/item): nur ASCII, keine Variablen-Expansion und keine Operatoren.
        /// </summary>
        internal static string IpxeText(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            var t = Transliterate(s);
            var sb = new StringBuilder(t.Length);
            foreach (var c in t)
            {
                if (c == '\r' || c == '\n' || c == '\t') { sb.Append(' '); continue; }
                if (c < 32 || c > 126) { sb.Append('?'); continue; }
                if (c == '$' || c == '|' || c == '&' || c == '#' || c == '"' || c == '\'' || c == '\\') { sb.Append(c == '$' ? 'S' : ' '); continue; }
                sb.Append(c);
            }
            var r = sb.ToString().Trim();
            return r.Length == 0 ? "-" : r;
        }

        /// <summary>IDs in URLs/Variablen: nur [A-Za-z0-9_-].</summary>
        private static string UrlToken(string s)
        {
            var r = new string((s ?? string.Empty).Where(c => char.IsLetterOrDigit(c) && c < 128 || c == '-' || c == '_').ToArray());
            return r.Length == 0 ? "unknown" : r;
        }

        /// <summary>Wert für set "VAR=..." in Batch: % verdoppeln, Anführungszeichen und Zeilenumbrüche entfernen.</summary>
        private static string BatchValue(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            return s.Replace("\r", "").Replace("\n", "").Replace("\"", "").Replace("%", "%%");
        }

        private static string BatchRem(string s)
        {
            if (string.IsNullOrEmpty(s)) return "-";
            var t = Transliterate(s).Replace("\r", " ").Replace("\n", " ").Replace("%", "%%");
            var sb = new StringBuilder();
            foreach (var c in t)
            {
                if (c == '&' || c == '|' || c == '<' || c == '>' || c == '^') sb.Append('^');
                sb.Append(c < 128 ? c : '?');
            }
            return sb.ToString();
        }

        private static string ShareHost(string unc)
        {
            if (string.IsNullOrEmpty(unc) || !unc.StartsWith("\\\\")) return string.Empty;
            var rest = unc.Substring(2);
            int idx = rest.IndexOf('\\');
            return idx > 0 ? rest.Substring(0, idx) : rest;
        }

        private sealed class Utf8StringWriter : StringWriter
        {
            public Utf8StringWriter() : base(CultureInfo.InvariantCulture)
            {
            }

            public override Encoding Encoding
            {
                get { return new UTF8Encoding(false); }
            }
        }
    }
}
