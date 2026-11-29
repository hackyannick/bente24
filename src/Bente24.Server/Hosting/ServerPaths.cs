using System;
using System.Collections.Generic;
using System.IO;
using Bente24.Shared.Util;

namespace Bente24.Server.Hosting
{
    public static class Platform
    {
        public static bool IsWindows
        {
            get
            {
                var p = Environment.OSVersion.Platform;
                return p == PlatformID.Win32NT || p == PlatformID.Win32Windows;
            }
        }
    }

    /// <summary>Alle Verzeichnisse des Servers.</summary>
    public class ServerPaths
    {
        public string DataDir { get; private set; }
        public string DbDir { get { return Path.Combine(DataDir, "db"); } }
        public string LogsDir { get { return Path.Combine(DataDir, "logs"); } }
        public string PackagesDir { get { return Path.Combine(DataDir, "packages"); } }
        public string PxeTftpDir { get { return Path.Combine(DataDir, "pxe", "tftp"); } }
        public string PxeHttpDir { get { return Path.Combine(DataDir, "pxe", "http"); } }
        public string AppDir { get { return AppDomain.CurrentDomain.BaseDirectory; } }

        /// <summary>data\wwwroot überschreibt das mitgelieferte wwwroot, falls vorhanden.</summary>
        public string WwwRoot
        {
            get
            {
                var custom = Path.Combine(DataDir, "wwwroot");
                return Directory.Exists(custom) ? custom : Path.Combine(AppDir, "wwwroot");
            }
        }

        public ServerPaths(string dataDir)
        {
            DataDir = Path.GetFullPath(dataDir);
        }

        public static string DefaultDataDir()
        {
            if (Platform.IsWindows)
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Bente24", "Server");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".bente24-server");
        }

        public void EnsureCreated()
        {
            foreach (var d in new[] { DataDir, DbDir, LogsDir, PackagesDir, PxeTftpDir, PxeHttpDir, Path.Combine(PxeHttpDir, "winpe") })
                Directory.CreateDirectory(d);

            WriteReadme(PxeTftpDir,
                "Bente24 – TFTP-Verzeichnis" + Environment.NewLine +
                "==========================" + Environment.NewLine +
                "Hier die iPXE-Bootloader ablegen (https://boot.ipxe.org/):" + Environment.NewLine +
                "  undionly.kpxe   – für BIOS/Legacy-Clients" + Environment.NewLine +
                "  ipxe.efi        – für UEFI x64-Clients" + Environment.NewLine +
                "Bei eigenem DHCP-Server (statt ProxyDHCP) Option 66 = IP dieses Servers," + Environment.NewLine +
                "Option 67 = undionly.kpxe bzw. ipxe.efi setzen." + Environment.NewLine);
            WriteReadme(PxeHttpDir,
                "Bente24 – HTTP-Bootverzeichnis (ausgeliefert unter /pxe/files/...)" + Environment.NewLine +
                "=================================================================" + Environment.NewLine +
                "  wimboot             – https://github.com/ipxe/wimboot/releases" + Environment.NewLine +
                "  winpe\\BCD           – aus WinPE (Windows ADK, copype amd64): media\\Boot\\BCD" + Environment.NewLine +
                "  winpe\\boot.sdi      – media\\Boot\\boot.sdi" + Environment.NewLine +
                "  winpe\\boot.wim      – media\\sources\\boot.wim" + Environment.NewLine +
                "Details siehe docs/PXE.md." + Environment.NewLine);
        }

        private static void WriteReadme(string dir, string text)
        {
            var path = Path.Combine(dir, "README.txt");
            if (!File.Exists(path)) File.WriteAllText(path, text);
        }

        /// <summary>
        /// Löst einen relativen Pfad sicher innerhalb von root auf (Schutz gegen Path-Traversal). Null = ungültig.
        /// </summary>
        public static string SafeCombine(string root, string relative)
        {
            if (relative == null) return null;
            relative = relative.Replace('\\', '/').TrimStart('/');
            var parts = new List<string>();
            foreach (var part in relative.Split('/'))
            {
                if (part.Length == 0 || part == ".") continue;
                if (part == ".." || part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || part.Contains(":")) return null;
                parts.Add(part);
            }
            if (parts.Count == 0) return null;
            var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            var full = Path.GetFullPath(Path.Combine(rootFull, Path.Combine(parts.ToArray())));
            return full.StartsWith(rootFull, Platform.IsWindows ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal)
                ? full
                : null;
        }
    }

    /// <summary>Bootstrap-Konfiguration (data\server.config.json).</summary>
    public class BootstrapConfig
    {
        public int HttpPort { get; set; } = 8080;
        public List<string> HttpPrefixes { get; set; } = new List<string>();

        public static BootstrapConfig LoadOrCreate(string dataDir, int? portOverride)
        {
            var path = Path.Combine(dataDir, "server.config.json");
            BootstrapConfig cfg = null;
            if (File.Exists(path))
            {
                try { cfg = Json.Deserialize<BootstrapConfig>(File.ReadAllText(path)); }
                catch (Exception ex) { Log.Warn("server.config.json ungültig, verwende Standardwerte: " + ex.Message); }
            }
            bool created = cfg == null;
            if (cfg == null) cfg = new BootstrapConfig();
            if (portOverride.HasValue)
            {
                cfg.HttpPort = portOverride.Value;
                cfg.HttpPrefixes = new List<string>();
            }
            if (cfg.HttpPrefixes == null || cfg.HttpPrefixes.Count == 0)
                cfg.HttpPrefixes = new List<string> { "http://+:" + cfg.HttpPort + "/" };
            if (created) File.WriteAllText(path, Json.Serialize(cfg, true));
            return cfg;
        }
    }
}
