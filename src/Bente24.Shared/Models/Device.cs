using System;
using System.Collections.Generic;

namespace Bente24.Shared.Models
{
    /// <summary>Ein verwalteter Client (Laptop/PC) mit installiertem Agent.</summary>
    public class Device
    {
        public string Id { get; set; }
        public string Hostname { get; set; }
        /// <summary>Normalisiert: AA:BB:CC:DD:EE:FF</summary>
        public List<string> MacAddresses { get; set; } = new List<string>();
        public string SerialNumber { get; set; }
        public string SmbiosUuid { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string OsName { get; set; }
        public string OsVersion { get; set; }
        public string OsBuild { get; set; }
        public string IpAddress { get; set; }
        public string LoggedOnUser { get; set; }
        public string AgentVersion { get; set; }
        public DateTime RegisteredUtc { get; set; }
        public DateTime? LastSeenUtc { get; set; }
        /// <summary>Portal-Benutzer, dem das Gerät gehört (darf darauf Software anfordern / Admin auf Zeit).</summary>
        public string OwnerUserName { get; set; }
        public string Notes { get; set; }
        public Inventory Inventory { get; set; }
        public DateTime? InventoryUtc { get; set; }

        /// <summary>BitLocker-Zustand (Bibi Endpoint Protection), vom Agent gemeldet und vom Server bewertet.</summary>
        public DeviceEncryptionStatus Encryption { get; set; }
        /// <summary>Gerät von der Verschlüsselungsrichtlinie ausnehmen.</summary>
        public bool EncryptionExempt { get; set; }
        /// <summary>Pilot: eigene grafische Pre-Boot-Authentifizierung (Bibi PBA) statt BitLocker-PIN.</summary>
        public bool PbaEnabled { get; set; }

        /// <summary>Vom Server berechnet (LastSeen innerhalb von 3 Poll-Intervallen).</summary>
        public bool IsOnline { get; set; }
    }

    public class Inventory
    {
        public string CpuName { get; set; }
        public int CpuCores { get; set; }
        public long TotalMemoryBytes { get; set; }
        public string BiosVersion { get; set; }
        public string Domain { get; set; }
        public DateTime? LastBootUtc { get; set; }
        public List<DiskInfo> Disks { get; set; } = new List<DiskInfo>();
        public List<NetworkAdapterInfo> NetworkAdapters { get; set; } = new List<NetworkAdapterInfo>();
        public List<InstalledSoftware> Software { get; set; } = new List<InstalledSoftware>();
        public List<string> LocalAdministrators { get; set; } = new List<string>();
    }

    public class DiskInfo
    {
        public string Drive { get; set; }
        public string FileSystem { get; set; }
        public long SizeBytes { get; set; }
        public long FreeBytes { get; set; }
    }

    public class NetworkAdapterInfo
    {
        public string Description { get; set; }
        public string MacAddress { get; set; }
        public List<string> IpAddresses { get; set; } = new List<string>();
    }

    public class InstalledSoftware
    {
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string ProductCode { get; set; }
        public string InstallDate { get; set; }
    }
}
