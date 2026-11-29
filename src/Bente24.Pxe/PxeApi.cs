// STUBS – werden durch die echte Implementierung ersetzt. Die öffentlichen Signaturen sind verbindlich.
using System;
using System.Collections.Generic;
using System.Net;
using Bente24.Shared.Models;

namespace Bente24.Pxe
{
    /// <summary>TFTP-Server (RFC 1350/2347/2348/2349), nur Lesen (RRQ).</summary>
    public sealed class TftpServer : IDisposable
    {
        public TftpServer(string rootDirectory, IPAddress bindAddress, Action<string> log) { throw new NotImplementedException(); }
        public bool IsRunning { get { return false; } }
        public void Start() { throw new NotImplementedException(); }
        public void Stop() { }
        public void Dispose() { Stop(); }
    }

    /// <summary>ProxyDHCP-Server (UDP 67 + 4011): liefert nur Boot-Informationen, keine IP-Adressen.</summary>
    public sealed class ProxyDhcpServer : IDisposable
    {
        /// <param name="serverAddress">Eigene IP (siaddr / TFTP-Server).</param>
        /// <param name="ipxeScriptUrl">URL des iPXE-Bootstrap-Skripts, z.B. http://192.168.178.10:8080/pxe/boot.ipxe</param>
        public ProxyDhcpServer(IPAddress serverAddress, string ipxeScriptUrl, Action<string> log) { throw new NotImplementedException(); }
        public bool IsRunning { get { return false; } }
        public void Start() { throw new NotImplementedException(); }
        public void Stop() { }
        public void Dispose() { Stop(); }
    }

    /// <summary>Erzeugt iPXE-Skripte und WinPE-Dateien für das OS-Deployment.</summary>
    public static class PxeScripts
    {
        /// <summary>Antwort auf /pxe/boot.ipxe ohne Parameter: chaint mit mac/uuid/serial/arch zurück zum Server.</summary>
        public static string Bootstrap(string baseUrl) { throw new NotImplementedException(); }
        /// <summary>Von lokaler Festplatte booten.</summary>
        public static string LocalBoot() { throw new NotImplementedException(); }
        /// <summary>Meldung anzeigen (einige Sekunden), danach lokal booten oder iPXE-Shell.</summary>
        public static string Message(string text, bool thenLocalBoot) { throw new NotImplementedException(); }
        /// <summary>Menü für unbekannte Clients. Auswahl chaint zu /pxe/boot.ipxe?mac=..&amp;image={id}&amp;name={hostname}&amp;confirm=1</summary>
        public static string Menu(string baseUrl, IEnumerable<OsImage> images, string mac) { throw new NotImplementedException(); }
        /// <summary>wimboot-Skript: lädt WinPE aus /pxe/files/... und injiziert /pxe/deploy/{id}/... Dateien.</summary>
        public static string Deploy(string baseUrl, OsDeployment deployment) { throw new NotImplementedException(); }

        public static string WinpeshlIni() { throw new NotImplementedException(); }
        public static string InstallCmd(OsDeployment deployment, OsImage image, ServerSettings settings) { throw new NotImplementedException(); }
        public static string Unattend(OsDeployment deployment, OsImage image, ServerSettings settings) { throw new NotImplementedException(); }
        public static string SetupComplete(OsDeployment deployment, ServerSettings settings) { throw new NotImplementedException(); }

        /// <summary>Gültiger Windows-Computername (max. 15 Zeichen, A-Z 0-9 -) oder Ersatzname aus MAC.</summary>
        public static string SanitizeComputerName(string name, string mac) { throw new NotImplementedException(); }
    }

    public static class PxeFiles
    {
        /// <summary>Dateien relativ zum TFTP-Root.</summary>
        public static readonly string[] TftpRequired = { "undionly.kpxe", "ipxe.efi" };
        /// <summary>Dateien relativ zum HTTP-Root (ausgeliefert unter /pxe/files/...).</summary>
        public static readonly string[] HttpRequired = { "wimboot", "winpe/BCD", "winpe/boot.sdi", "winpe/boot.wim" };
        /// <summary>Dateien, die unter /pxe/deploy/{id}/{name} generiert werden.</summary>
        public static readonly string[] DeployFiles = { "winpeshl.ini", "install.cmd", "unattend.xml", "SetupComplete.cmd" };
    }
}
