using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Bente24.Shared.Models;
using Microsoft.Win32;

namespace Bente24.Agent
{
    public class UninstallEntry
    {
        public string KeyName { get; set; }
        public string DisplayName { get; set; }
        public string DisplayVersion { get; set; }
        public string Publisher { get; set; }
        public string InstallDate { get; set; }
        public string UninstallString { get; set; }
        public string QuietUninstallString { get; set; }
        public bool SystemComponent { get; set; }
        public bool Is32Bit { get; set; }
    }

    /// <summary>Erkennungsregeln und Auswertung der Uninstall-Registry (64- und 32-Bit-Ansicht).</summary>
    public static class Detection
    {
        private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        private static readonly Regex GuidRegex = new Regex(@"\{[0-9A-Fa-f]{8}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{4}-[0-9A-Fa-f]{12}\}");

        [DllImport("msi.dll", CharSet = CharSet.Unicode)]
        private static extern int MsiQueryProductState(string szProduct);

        private const int InstallStateDefault = 5;

        private static IEnumerable<RegistryView> Views()
        {
            if (Environment.Is64BitOperatingSystem)
            {
                yield return RegistryView.Registry64;
                yield return RegistryView.Registry32;
            }
            else
            {
                yield return RegistryView.Default;
            }
        }

        public static List<UninstallEntry> GetUninstallEntries()
        {
            var list = new List<UninstallEntry>();
            foreach (var view in Views())
            {
                try
                {
                    using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                    using (var root = hklm.OpenSubKey(UninstallPath))
                    {
                        if (root == null) continue;
                        foreach (var name in root.GetSubKeyNames())
                        {
                            try
                            {
                                using (var k = root.OpenSubKey(name))
                                {
                                    if (k == null) continue;
                                    list.Add(new UninstallEntry
                                    {
                                        KeyName = name,
                                        DisplayName = k.GetValue("DisplayName") as string,
                                        DisplayVersion = Convert.ToString(k.GetValue("DisplayVersion")),
                                        Publisher = k.GetValue("Publisher") as string,
                                        InstallDate = Convert.ToString(k.GetValue("InstallDate")),
                                        UninstallString = k.GetValue("UninstallString") as string,
                                        QuietUninstallString = k.GetValue("QuietUninstallString") as string,
                                        SystemComponent = Convert.ToInt32(k.GetValue("SystemComponent") ?? 0) == 1,
                                        Is32Bit = view == RegistryView.Registry32
                                    });
                                }
                            }
                            catch
                            {
                                // einzelner defekter Schlüssel
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn("Uninstall-Registry (" + view + ") nicht lesbar: " + ex.Message);
                }
            }
            return list;
        }

        public static UninstallEntry FindByDisplayName(string namePart)
        {
            if (string.IsNullOrWhiteSpace(namePart)) return null;
            return GetUninstallEntries().FirstOrDefault(e => e.DisplayName != null &&
                e.DisplayName.IndexOf(namePart.Trim(), StringComparison.OrdinalIgnoreCase) >= 0);
        }

        public static string NormalizeProductCode(string code)
        {
            if (string.IsNullOrWhiteSpace(code)) return null;
            var m = GuidRegex.Match(code.Trim());
            if (m.Success) return m.Value.ToUpperInvariant();
            Guid g;
            if (Guid.TryParse(code.Trim(), out g)) return g.ToString("B").ToUpperInvariant();
            return null;
        }

        /// <summary>Extrahiert die erste {GUID} aus einem Text (z.B. UninstallString "MsiExec.exe /I{...}").</summary>
        public static string ExtractGuid(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            var m = GuidRegex.Match(text);
            return m.Success ? m.Value.ToUpperInvariant() : null;
        }

        public static bool HasRule(Package p)
        {
            return p != null && p.DetectionType != DetectionType.None && !string.IsNullOrWhiteSpace(p.DetectionValue);
        }

        /// <summary>Prüft die Erkennungsregel. Ohne Regel: false.</summary>
        public static bool IsDetected(Package p, out string detail)
        {
            detail = null;
            if (!HasRule(p)) return false;
            var value = p.DetectionValue.Trim();
            try
            {
                switch (p.DetectionType)
                {
                    case DetectionType.MsiProductCode:
                        return IsMsiInstalled(value, out detail);
                    case DetectionType.RegistryKey:
                        return RegistryExists(value, out detail);
                    case DetectionType.File:
                        var path = Environment.ExpandEnvironmentVariables(value);
                        if (File.Exists(path) || Directory.Exists(path)) { detail = "Gefunden: " + path; return true; }
                        detail = "Nicht vorhanden: " + path;
                        return false;
                    case DetectionType.DisplayName:
                        var e = FindByDisplayName(value);
                        if (e != null) { detail = "Gefunden: " + e.DisplayName + " " + e.DisplayVersion; return true; }
                        detail = "Kein Eintrag mit DisplayName '" + value + "'";
                        return false;
                }
            }
            catch (Exception ex)
            {
                detail = "Erkennung fehlgeschlagen: " + ex.Message;
                Log.Warn(detail);
            }
            return false;
        }

        public static bool IsMsiInstalled(string productCode, out string detail)
        {
            var code = NormalizeProductCode(productCode);
            if (code == null) { detail = "Ungültiger ProductCode: " + productCode; return false; }
            try
            {
                if (MsiQueryProductState(code) == InstallStateDefault) { detail = "MSI installiert: " + code; return true; }
            }
            catch (Exception ex)
            {
                Log.Warn("MsiQueryProductState fehlgeschlagen: " + ex.Message);
            }
            foreach (var view in Views())
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (var k = hklm.OpenSubKey(UninstallPath + "\\" + code))
                {
                    if (k != null) { detail = "Uninstall-Schlüssel vorhanden: " + code; return true; }
                }
            }
            detail = "MSI nicht installiert: " + code;
            return false;
        }

        /// <summary>Format: "HKLM\SOFTWARE\Vendor\App" oder "HKLM\SOFTWARE\Vendor\App|ValueName".</summary>
        public static bool RegistryExists(string spec, out string detail)
        {
            string valueName = null;
            var pipe = spec.IndexOf('|');
            if (pipe >= 0)
            {
                valueName = spec.Substring(pipe + 1).Trim();
                spec = spec.Substring(0, pipe).Trim();
            }
            var slash = spec.IndexOf('\\');
            var hiveName = (slash < 0 ? spec : spec.Substring(0, slash)).ToUpperInvariant();
            var subPath = slash < 0 ? string.Empty : spec.Substring(slash + 1);
            RegistryHive hive;
            switch (hiveName)
            {
                case "HKLM": case "HKEY_LOCAL_MACHINE": hive = RegistryHive.LocalMachine; break;
                case "HKCR": case "HKEY_CLASSES_ROOT": hive = RegistryHive.ClassesRoot; break;
                case "HKU": case "HKEY_USERS": hive = RegistryHive.Users; break;
                case "HKCU": case "HKEY_CURRENT_USER": hive = RegistryHive.CurrentUser; break;
                default:
                    detail = "Unbekannter Registry-Hive: " + hiveName;
                    return false;
            }
            foreach (var view in Views())
            {
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var k = string.IsNullOrEmpty(subPath) ? b : b.OpenSubKey(subPath))
                {
                    if (k == null) continue;
                    if (string.IsNullOrEmpty(valueName) || k.GetValue(valueName) != null)
                    {
                        detail = "Registry gefunden (" + view + "): " + spec + (valueName != null ? "|" + valueName : "");
                        return true;
                    }
                }
            }
            detail = "Registry nicht gefunden: " + spec + (valueName != null ? "|" + valueName : "");
            return false;
        }
    }
}
