using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using Microsoft.Win32;

namespace Bente24.Agent
{
    /// <summary>Hardware-, Betriebssystem- und Software-Informationen über WMI und Registry.</summary>
    public static class SystemInfo
    {
        private static readonly string[] JunkSerials =
        {
            "to be filled by o.e.m.", "default string", "system serial number", "none", "0", "00000000",
            "not specified", "not applicable", "chassis serial number", "123456789", "o.e.m."
        };

        public class OsInfo
        {
            public string Name { get; set; }
            public string Version { get; set; }
            public string Build { get; set; }
        }

        private static OsInfo _osCache;
        private static DateTime _osCacheUtc;

        // ------------------------------------------------------------ WMI-Helfer

        private static List<ManagementBaseObject> Query(string wql)
        {
            var list = new List<ManagementBaseObject>();
            try
            {
                using (var searcher = new ManagementObjectSearcher(@"root\CIMV2", wql))
                using (var results = searcher.Get())
                {
                    foreach (var o in results) list.Add(o);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("WMI-Abfrage fehlgeschlagen (" + wql + "): " + ex.Message);
            }
            return list;
        }

        private static ManagementBaseObject First(string wql)
        {
            return Query(wql).FirstOrDefault();
        }

        private static string Str(ManagementBaseObject o, string prop)
        {
            if (o == null) return null;
            try
            {
                var v = o[prop];
                return v == null ? null : Convert.ToString(v).Trim();
            }
            catch
            {
                return null;
            }
        }

        private static long Long(ManagementBaseObject o, string prop)
        {
            try
            {
                var v = o == null ? null : o[prop];
                return v == null ? 0 : Convert.ToInt64(v);
            }
            catch
            {
                return 0;
            }
        }

        // ------------------------------------------------------------ Basisdaten

        public static string Hostname
        {
            get { return Environment.MachineName; }
        }

        public static OsInfo GetOsInfo()
        {
            if (_osCache != null && DateTime.UtcNow - _osCacheUtc < TimeSpan.FromHours(1)) return _osCache;
            var os = First("SELECT Caption, Version, BuildNumber FROM Win32_OperatingSystem");
            var info = new OsInfo
            {
                Name = Str(os, "Caption") ?? Environment.OSVersion.VersionString,
                Version = Str(os, "Version") ?? Environment.OSVersion.Version.ToString(),
                Build = Str(os, "BuildNumber")
            };
            try
            {
                using (var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
                using (var k = hklm.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    if (k != null)
                    {
                        var ubr = k.GetValue("UBR");
                        var display = k.GetValue("DisplayVersion") as string;
                        if (ubr != null && !string.IsNullOrEmpty(info.Build)) info.Build = info.Build + "." + ubr;
                        if (!string.IsNullOrEmpty(display) && info.Name != null && info.Name.IndexOf(display, StringComparison.OrdinalIgnoreCase) < 0)
                            info.Name = info.Name + " " + display;
                    }
                }
            }
            catch
            {
                // optional
            }
            _osCache = info;
            _osCacheUtc = DateTime.UtcNow;
            return info;
        }

        public static string GetLoggedOnUser()
        {
            return Str(First("SELECT UserName FROM Win32_ComputerSystem"), "UserName");
        }

        /// <summary>IPv4 des Adapters mit Default-Gateway (sonst erste nicht-Loopback-IPv4).</summary>
        public static string GetPrimaryIpv4()
        {
            try
            {
                string fallback = null;
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) continue;
                    var props = ni.GetIPProperties();
                    var ip = props.UnicastAddresses
                        .Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork)
                        .Select(a => a.Address.ToString())
                        .FirstOrDefault(a => !a.StartsWith("169.254."));
                    if (ip == null) continue;
                    if (props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.ToString().Equals("0.0.0.0")))
                        return ip;
                    if (fallback == null) fallback = ip;
                }
                return fallback;
            }
            catch
            {
                return null;
            }
        }

        /// <summary>
        /// MAC-Adressen physischer Adapter (aktive zuerst). Auch nicht verbundene LAN-Adapter werden gemeldet,
        /// damit PXE-Deployments (meist per LAN) dem Gerät zugeordnet werden können.
        /// </summary>
        public static List<string> GetMacAddresses()
        {
            var result = new List<string>();
            var adapters = Query("SELECT MACAddress, NetEnabled, PNPDeviceID FROM Win32_NetworkAdapter WHERE PhysicalAdapter = True AND MACAddress IS NOT NULL");
            foreach (var a in adapters.OrderByDescending(a => Str(a, "NetEnabled") == "True"))
            {
                var pnp = Str(a, "PNPDeviceID") ?? string.Empty;
                if (pnp.StartsWith("ROOT\\", StringComparison.OrdinalIgnoreCase) || pnp.StartsWith("SWD\\", StringComparison.OrdinalIgnoreCase)) continue;
                var mac = MacAddress.Normalize(Str(a, "MACAddress"));
                if (mac != null && !result.Contains(mac)) result.Add(mac);
            }
            if (result.Count == 0)
            {
                foreach (var c in Query("SELECT MACAddress FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True"))
                {
                    var mac = MacAddress.Normalize(Str(c, "MACAddress"));
                    if (mac != null && !result.Contains(mac)) result.Add(mac);
                }
            }
            return result;
        }

        public static string GetSerialNumber()
        {
            var s = Str(First("SELECT SerialNumber FROM Win32_BIOS"), "SerialNumber");
            if (string.IsNullOrWhiteSpace(s) || JunkSerials.Contains(s.Trim().ToLowerInvariant())) return null;
            return s.Trim();
        }

        public static string GetSmbiosUuid()
        {
            var u = Str(First("SELECT UUID FROM Win32_ComputerSystemProduct"), "UUID");
            if (string.IsNullOrWhiteSpace(u) || u.Trim('0', '-', 'F', 'f').Length == 0) return null;
            return u.ToUpperInvariant();
        }

        public static AgentRegisterRequest BuildRegisterRequest(string enrollmentKey, string deploymentId)
        {
            var cs = First("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            var os = GetOsInfo();
            return new AgentRegisterRequest
            {
                EnrollmentKey = enrollmentKey,
                Hostname = Hostname,
                MacAddresses = GetMacAddresses(),
                SerialNumber = GetSerialNumber(),
                SmbiosUuid = GetSmbiosUuid(),
                Manufacturer = Str(cs, "Manufacturer"),
                Model = Str(cs, "Model"),
                OsName = os.Name,
                OsVersion = os.Version,
                OsBuild = os.Build,
                AgentVersion = ProductInfo.Version,
                DeploymentId = string.IsNullOrWhiteSpace(deploymentId) ? null : deploymentId
            };
        }

        public static AgentHeartbeatRequest BuildHeartbeat(List<string> runningJobIds)
        {
            var os = GetOsInfo();
            return new AgentHeartbeatRequest
            {
                Hostname = Hostname,
                IpAddress = GetPrimaryIpv4(),
                LoggedOnUser = GetLoggedOnUser(),
                AgentVersion = ProductInfo.Version,
                OsName = os.Name,
                OsVersion = os.Version,
                OsBuild = os.Build,
                RunningJobIds = runningJobIds ?? new List<string>()
            };
        }

        // ------------------------------------------------------------ Inventar

        public static Inventory CollectInventory()
        {
            var inv = new Inventory();

            var cs = First("SELECT Domain, TotalPhysicalMemory FROM Win32_ComputerSystem");
            inv.Domain = Str(cs, "Domain");
            inv.TotalMemoryBytes = Long(cs, "TotalPhysicalMemory");

            inv.BiosVersion = Str(First("SELECT SMBIOSBIOSVersion FROM Win32_BIOS"), "SMBIOSBIOSVersion");

            var cpus = Query("SELECT Name, NumberOfCores FROM Win32_Processor");
            inv.CpuName = cpus.Select(c => Str(c, "Name")).FirstOrDefault(n => !string.IsNullOrEmpty(n));
            inv.CpuCores = (int)cpus.Sum(c => Long(c, "NumberOfCores"));

            var os = First("SELECT LastBootUpTime FROM Win32_OperatingSystem");
            var boot = Str(os, "LastBootUpTime");
            if (!string.IsNullOrEmpty(boot))
            {
                try { inv.LastBootUtc = ManagementDateTimeConverter.ToDateTime(boot).ToUniversalTime(); }
                catch { /* ungültiges Format */ }
            }

            foreach (var d in Query("SELECT DeviceID, FileSystem, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3"))
            {
                inv.Disks.Add(new DiskInfo
                {
                    Drive = Str(d, "DeviceID"),
                    FileSystem = Str(d, "FileSystem"),
                    SizeBytes = Long(d, "Size"),
                    FreeBytes = Long(d, "FreeSpace")
                });
            }

            foreach (var n in Query("SELECT Description, MACAddress, IPAddress FROM Win32_NetworkAdapterConfiguration WHERE IPEnabled = True"))
            {
                var info = new NetworkAdapterInfo
                {
                    Description = Str(n, "Description"),
                    MacAddress = MacAddress.Normalize(Str(n, "MACAddress"))
                };
                try
                {
                    var ips = n["IPAddress"] as string[];
                    if (ips != null) info.IpAddresses.AddRange(ips);
                }
                catch
                {
                    // ignorieren
                }
                inv.NetworkAdapters.Add(info);
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in Detection.GetUninstallEntries()
                         .Where(e => !e.SystemComponent && !string.IsNullOrWhiteSpace(e.DisplayName))
                         .OrderBy(e => e.DisplayName, StringComparer.OrdinalIgnoreCase))
            {
                var key = e.DisplayName.Trim() + "|" + e.DisplayVersion;
                if (!seen.Add(key)) continue;
                inv.Software.Add(new InstalledSoftware
                {
                    Name = e.DisplayName.Trim(),
                    Version = e.DisplayVersion,
                    Publisher = e.Publisher,
                    ProductCode = Detection.NormalizeProductCode(e.KeyName),
                    InstallDate = e.InstallDate
                });
            }

            try
            {
                inv.LocalAdministrators = LocalAdminGroup.GetMemberNames();
            }
            catch (Exception ex)
            {
                Log.Warn("Lokale Administratoren nicht ermittelbar: " + ex.Message);
            }
            return inv;
        }
    }
}
