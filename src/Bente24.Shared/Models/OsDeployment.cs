using System;
using System.Collections.Generic;

namespace Bente24.Shared.Models
{
    /// <summary>Ein Windows-Image (install.wim) auf der Deployment-Freigabe.</summary>
    public class OsImage
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        /// <summary>Pfad zur WIM relativ zur Deployment-Freigabe, z.B. "images\\win11-23h2\\install.wim".</summary>
        public string WimPath { get; set; }
        /// <summary>Index in der WIM (dism /Get-WimInfo), z.B. 6 = Pro bei Consumer-Medien.</summary>
        public int ImageIndex { get; set; } = 1;
        /// <summary>Optionaler Produktschlüssel (z.B. generischer KMS/Installationsschlüssel).</summary>
        public string ProductKey { get; set; }
        public bool ShowInPxeMenu { get; set; } = true;
        public DateTime CreatedUtc { get; set; }

        public override string ToString()
        {
            return Name;
        }
    }

    /// <summary>Geplante Betriebssystem-Installation für einen Rechner (über MAC-Adresse identifiziert).</summary>
    public class OsDeployment
    {
        public string Id { get; set; }
        /// <summary>Normalisiert: AA:BB:CC:DD:EE:FF</summary>
        public string MacAddress { get; set; }
        /// <summary>Neuer Computername.</summary>
        public string ComputerName { get; set; }
        public string OsImageId { get; set; }
        public string OsImageName { get; set; }
        /// <summary>Optional: vorhandenes Gerät, das neu installiert wird.</summary>
        public string DeviceId { get; set; }
        /// <summary>Portal-Benutzer, dem der Rechner nach der Installation gehört.</summary>
        public string OwnerUserName { get; set; }

        public string Locale { get; set; }
        public string TimeZone { get; set; }
        public string LocalAdminUser { get; set; }
        /// <summary>Leer = Server-Standard.</summary>
        public string LocalAdminPassword { get; set; }
        public bool InstallAgent { get; set; } = true;
        /// <summary>Pakete, die nach der Registrierung des Agents automatisch installiert werden.</summary>
        public List<string> PackageIds { get; set; } = new List<string>();

        public DeploymentStatus Status { get; set; }
        public string CreatedBy { get; set; }
        public DateTime CreatedUtc { get; set; }
        public DateTime? StartedUtc { get; set; }
        public DateTime? CompletedUtc { get; set; }
        public string StatusMessage { get; set; }
    }
}
