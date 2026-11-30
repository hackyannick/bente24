using System;

namespace Bente24.Shared.Models
{
    public class ServerSettings
    {
        /// <summary>Basis-URL, unter der Agents und iPXE den Server erreichen, z.B. http://192.168.178.10:8080</summary>
        public string PublicBaseUrl { get; set; } = "http://localhost:8080";
        /// <summary>Schlüssel, mit dem sich neue Agents registrieren dürfen.</summary>
        public string EnrollmentKey { get; set; }

        public int AgentPollIntervalSeconds { get; set; } = 60;
        public int InventoryIntervalHours { get; set; } = 6;

        // Self-Service
        public bool AutoApproveCatalogRequests { get; set; } = true;
        public bool AutoApproveTempAdmin { get; set; }
        public int TempAdminMaxMinutes { get; set; } = 240;
        public int TempAdminDefaultMinutes { get; set; } = 60;
        public string PortalTitle { get; set; } = "Bente24 Self-Service";

        // PXE / OS-Deployment
        public bool PxeEnabled { get; set; }
        /// <summary>ProxyDHCP (für Router wie FRITZ!Box, bei denen man keine DHCP-Optionen 66/67 setzen kann).</summary>
        public bool ProxyDhcpEnabled { get; set; }
        public bool TftpEnabled { get; set; } = true;
        /// <summary>IP-Adresse, an die ProxyDHCP/TFTP gebunden werden und die als Boot-Server angekündigt wird.</summary>
        public string PxeServerIp { get; set; }
        public PxeUnknownClientAction PxeUnknownClientAction { get; set; } = PxeUnknownClientAction.LocalBoot;
        /// <summary>UNC-Pfad der Deployment-Freigabe, z.B. \\\\SERVER\\Bente24Deploy (enthält images\\ und agent\\).</summary>
        public string DeployShareUnc { get; set; }
        public string DeployShareUser { get; set; }
        public string DeploySharePassword { get; set; }
        public string DefaultLocale { get; set; } = "de-DE";
        public string DefaultTimeZone { get; set; } = "W. Europe Standard Time";
        public string DefaultLocalAdminUser { get; set; } = "Admin";
        public string DefaultLocalAdminPassword { get; set; }
        public string DefaultOrganization { get; set; } = "Homelab";

        // Bibi Endpoint Protection – Festplattenverschlüsselung
        public EncryptionPolicy Encryption { get; set; } = new EncryptionPolicy();

        // AD-/LDAP-Anmeldung (Portal/Konsole, Quelle der PBA-Kennwörter)
        public DirectorySettings Directory { get; set; } = new DirectorySettings();

        public DateTime ModifiedUtc { get; set; }
    }
}
