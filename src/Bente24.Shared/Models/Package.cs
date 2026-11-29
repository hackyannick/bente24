using System;
using System.Collections.Generic;

namespace Bente24.Shared.Models
{
    /// <summary>Ein Softwarepaket im Repository / Self-Service-Katalog.</summary>
    public class Package
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        /// <summary>Optional: Bild-URL oder data:-URI für das Katalog-Icon.</summary>
        public string IconUrl { get; set; }

        public InstallerType InstallerType { get; set; }

        /// <summary>Dateiname der hochgeladenen Installationsdatei (Server-Repository).</summary>
        public string FileName { get; set; }
        public string FileSha256 { get; set; }
        public long FileSize { get; set; }

        /// <summary>Alternative zur hochgeladenen Datei: Download-URL (Agent lädt direkt).</summary>
        public string SourceUrl { get; set; }

        /// <summary>winget- bzw. Chocolatey-Paket-ID.</summary>
        public string PackageManagerId { get; set; }

        /// <summary>Zusätzliche Parameter. MSI: werden an "/qn /norestart" angehängt. EXE: komplette Silent-Parameter.</summary>
        public string InstallArguments { get; set; }

        /// <summary>
        /// Deinstallation: kompletter Befehl (z.B. "msiexec /x {GUID} /qn").
        /// Leer = automatisch (MSI ProductCode aus Erkennungsregel, winget/choco uninstall).
        /// </summary>
        public string UninstallCommand { get; set; }

        /// <summary>PowerShell-Pakete: Skriptinhalt (alternativ zur hochgeladenen .ps1).</summary>
        public string ScriptContent { get; set; }

        public DetectionType DetectionType { get; set; }
        public string DetectionValue { get; set; }

        public List<int> SuccessExitCodes { get; set; } = new List<int> { 0, 3010, 1641 };
        public int TimeoutMinutes { get; set; } = 60;

        /// <summary>Im Self-Service-Webportal sichtbar.</summary>
        public bool InCatalog { get; set; } = true;
        /// <summary>Self-Service-Anfragen benötigen eine Admin-Genehmigung.</summary>
        public bool RequiresApproval { get; set; }

        public DateTime CreatedUtc { get; set; }
        public DateTime ModifiedUtc { get; set; }

        public bool HasFile
        {
            get { return !string.IsNullOrEmpty(FileName); }
        }

        public override string ToString()
        {
            return string.IsNullOrEmpty(Version) ? Name : Name + " " + Version;
        }
    }
}
