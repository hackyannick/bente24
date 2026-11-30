using System;
using System.Collections.Generic;
using Bente24.Shared.Models;

namespace Bente24.Shared.Contracts
{
    // ------------------------------------------------------------------
    // Allgemein
    // ------------------------------------------------------------------

    public class ErrorResponse
    {
        public string Error { get; set; }
    }

    public class OkResponse
    {
        public bool Ok { get; set; } = true;
        public string Message { get; set; }
    }

    // ------------------------------------------------------------------
    // Authentifizierung (Portal + Konsole)
    // ------------------------------------------------------------------

    public class LoginRequest
    {
        public string UserName { get; set; }
        public string Password { get; set; }
    }

    public class LoginResponse
    {
        public string Token { get; set; }
        public string UserName { get; set; }
        public string DisplayName { get; set; }
        public UserRole Role { get; set; }
        public DateTime ExpiresUtc { get; set; }
    }

    public class ChangePasswordRequest
    {
        public string OldPassword { get; set; }
        public string NewPassword { get; set; }
    }

    public class SetPasswordRequest
    {
        public string NewPassword { get; set; }
    }

    /// <summary>Anlegen/Ändern eines Benutzers (Admin). Password nur beim Anlegen nötig.</summary>
    public class UserUpsertRequest
    {
        public PortalUser User { get; set; }
        public string Password { get; set; }
    }

    // ------------------------------------------------------------------
    // Self-Service-Portal
    // ------------------------------------------------------------------

    public class CatalogItem
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Version { get; set; }
        public string Publisher { get; set; }
        public string Description { get; set; }
        public string Category { get; set; }
        public string IconUrl { get; set; }
        public bool RequiresApproval { get; set; }
        public bool CanUninstall { get; set; }
    }

    public class PortalInstallRequest
    {
        public string DeviceId { get; set; }
        public string PackageId { get; set; }
        /// <summary>true = Deinstallation anfordern.</summary>
        public bool Uninstall { get; set; }
    }

    public class TempAdminRequest
    {
        public string DeviceId { get; set; }
        public int DurationMinutes { get; set; }
        public string Reason { get; set; }
        /// <summary>Nur Admins: abweichendes Windows-Konto. Normale Benutzer: immer PortalUser.WindowsAccount.</summary>
        public string Account { get; set; }
    }

    public class PortalInfo
    {
        public string Title { get; set; }
        public int TempAdminMaxMinutes { get; set; }
        public int TempAdminDefaultMinutes { get; set; }
        public string ServerVersion { get; set; }
    }

    // ------------------------------------------------------------------
    // Administration
    // ------------------------------------------------------------------

    public class DashboardStats
    {
        public int DeviceCount { get; set; }
        public int DevicesOnline { get; set; }
        public int PackageCount { get; set; }
        public int JobsPending { get; set; }
        public int JobsRunning { get; set; }
        public int JobsFailed24h { get; set; }
        public int JobsSucceeded24h { get; set; }
        public int ApprovalsWaiting { get; set; }
        public int TempAdminActive { get; set; }
        public int TempAdminRequested { get; set; }
        public int DeploymentsPending { get; set; }
        /// <summary>Geräte mit Compliance = Compliant.</summary>
        public int DevicesEncrypted { get; set; }
        /// <summary>Geräte, die die Verschlüsselungsrichtlinie (noch) nicht erfüllen (ohne NotApplicable/InProgress).</summary>
        public int EncryptionNonCompliant { get; set; }
        public string ServerVersion { get; set; }
        public DateTime ServerTimeUtc { get; set; }
    }

    public class CreateJobRequest
    {
        public JobType Type { get; set; }
        public string PackageId { get; set; }
        public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();
    }

    public class DeviceUpdateRequest
    {
        public string OwnerUserName { get; set; }
        public string Notes { get; set; }
        /// <summary>null = unverändert lassen.</summary>
        public bool? EncryptionExempt { get; set; }
        /// <summary>null = unverändert lassen. Pilot: Bibi PBA für dieses Gerät.</summary>
        public bool? PbaEnabled { get; set; }
    }

    public class PxeStatus
    {
        public bool PxeEnabled { get; set; }
        public bool ProxyDhcpRunning { get; set; }
        public bool TftpRunning { get; set; }
        public string TftpRoot { get; set; }
        public string HttpRoot { get; set; }
        /// <summary>Erwartete Dateien (ipxe.efi, undionly.kpxe, wimboot, boot.wim ...) und ob sie vorhanden sind.</summary>
        public Dictionary<string, bool> RequiredFiles { get; set; } = new Dictionary<string, bool>();
        public List<string> RecentLog { get; set; } = new List<string>();
    }

    // ------------------------------------------------------------------
    // Agent <-> Server
    // ------------------------------------------------------------------

    public class AgentRegisterRequest
    {
        public string EnrollmentKey { get; set; }
        public string Hostname { get; set; }
        public List<string> MacAddresses { get; set; } = new List<string>();
        public string SerialNumber { get; set; }
        public string SmbiosUuid { get; set; }
        public string Manufacturer { get; set; }
        public string Model { get; set; }
        public string OsName { get; set; }
        public string OsVersion { get; set; }
        public string OsBuild { get; set; }
        public string AgentVersion { get; set; }
        /// <summary>Gesetzt, wenn der Agent während eines PXE-Deployments installiert wurde.</summary>
        public string DeploymentId { get; set; }
    }

    public class AgentRegisterResponse
    {
        public string DeviceId { get; set; }
        /// <summary>Geheimnis, mit dem sich der Agent künftig authentifiziert (Header X-Agent-Token).</summary>
        public string AgentToken { get; set; }
    }

    public class AgentHeartbeatRequest
    {
        public string Hostname { get; set; }
        public string IpAddress { get; set; }
        public string LoggedOnUser { get; set; }
        public string AgentVersion { get; set; }
        public string OsName { get; set; }
        public string OsVersion { get; set; }
        public string OsBuild { get; set; }
        /// <summary>IDs der Auftraege, die der Agent gerade lokal bearbeitet.</summary>
        public List<string> RunningJobIds { get; set; } = new List<string>();
    }

    public class AgentHeartbeatResponse
    {
        public DateTime ServerTimeUtc { get; set; }
        public int PollIntervalSeconds { get; set; }
        /// <summary>Neue Aufträge (Status wechselt serverseitig auf Delivered).</summary>
        public List<AgentJob> Jobs { get; set; } = new List<AgentJob>();
        /// <summary>
        /// Soll-Zustand "Admin auf Zeit": alle aktuell aktiven Freigaben für dieses Gerät.
        /// Der Agent entfernt lokal angewendete Freigaben, die hier nicht (mehr) auftauchen oder abgelaufen sind.
        /// </summary>
        public List<AgentAdminGrant> AdminGrants { get; set; } = new List<AgentAdminGrant>();
        /// <summary>Server bittet um ein frisches Inventar.</summary>
        public bool InventoryRequested { get; set; }
        /// <summary>Verschlüsselungsrichtlinie und offene Befehle (immer gesetzt).</summary>
        public AgentEncryptionInstructions Encryption { get; set; }
    }

    public class AgentJob
    {
        public string JobId { get; set; }
        public JobType Type { get; set; }
        public Dictionary<string, string> Parameters { get; set; } = new Dictionary<string, string>();
        /// <summary>Bei Install/Uninstall: vollständige Paketdefinition.</summary>
        public Package Package { get; set; }
        /// <summary>Relative URL zum Download der Paketdatei (falls Package.HasFile), z.B. /api/agent/packages/{id}/content</summary>
        public string DownloadPath { get; set; }
    }

    public class AgentAdminGrant
    {
        public string GrantId { get; set; }
        public string Account { get; set; }
        public DateTime ExpiresUtc { get; set; }
    }

    public class AgentJobStatusRequest
    {
        public JobStatus Status { get; set; }
        public int? ExitCode { get; set; }
        public string Message { get; set; }
        public string Log { get; set; }
    }

    public class AgentGrantStatusRequest
    {
        public AgentGrantState State { get; set; }
        public string Message { get; set; }
    }

    // ------------------------------------------------------------------
    // Bibi Endpoint Protection – Festplattenverschlüsselung
    // ------------------------------------------------------------------

    /// <summary>Teil der Heartbeat-Antwort.</summary>
    public class AgentEncryptionInstructions
    {
        public EncryptionPolicy Policy { get; set; }
        /// <summary>Gerät ist ausgenommen: Agent erzwingt nichts (entschlüsselt aber auch nichts).</summary>
        public bool Exempt { get; set; }
        /// <summary>Neue Pre-Boot-PIN (wird so lange mitgeschickt, bis der Agent sie quittiert).</summary>
        public AgentPinChange PinChange { get; set; }
        /// <summary>Gesetzt = Wiederherstellungsschlüssel des Systemlaufwerks ersetzen; Wert = RequestId für die Quittung.</summary>
        public string RotateRecoveryKeyRequestId { get; set; }
        /// <summary>Gesetzt = BitLocker für einen Neustart anhalten; Wert = RequestId für die Quittung.</summary>
        public string SuspendRequestId { get; set; }
        /// <summary>Soll-Zustand der Bibi PBA (immer gesetzt; Enabled=false = PBA entfernen, falls installiert).</summary>
        public AgentPbaConfig Pba { get; set; }
    }

    public class AgentPinChange
    {
        public string RequestId { get; set; }
        public string Pin { get; set; }
    }

    public class AgentRecoveryKey
    {
        public string MountPoint { get; set; }
        public string VolumeId { get; set; }
        /// <summary>Key-Protector-ID {GUID}.</summary>
        public string KeyId { get; set; }
        public string RecoveryPassword { get; set; }
    }

    /// <summary>Sicherung von Wiederherstellungsschlüsseln. Der Server antwortet erst nach dauerhafter Speicherung mit 200.</summary>
    public class AgentRecoveryKeyEscrowRequest
    {
        public List<AgentRecoveryKey> Keys { get; set; } = new List<AgentRecoveryKey>();
    }

    public class AgentEncryptionAckRequest
    {
        public string RequestId { get; set; }
        public EncryptionCommandKind Kind { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; }
    }

    /// <summary>Portal: Verschlüsselungsübersicht für ein eigenes Gerät.</summary>
    public class PortalEncryptionDevice
    {
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public bool IsOnline { get; set; }
        public DeviceEncryptionStatus Status { get; set; }
        public bool Exempt { get; set; }
        public bool PolicyEnabled { get; set; }
        public bool PinRequired { get; set; }
        /// <summary>Systemlaufwerk ist bereits mit TPM+PIN geschützt.</summary>
        public bool PinSet { get; set; }
        public bool PinChangePending { get; set; }
        public int MinPinLength { get; set; }
        public bool AllowEnhancedPin { get; set; }

        /// <summary>Bibi PBA ist für dieses Gerät freigeschaltet (ersetzt die PIN).</summary>
        public bool PbaEnabled { get; set; }
        public bool PbaActive { get; set; }
        /// <summary>Anmeldename an der PBA (für den aktuellen Benutzer).</summary>
        public string PbaUserName { get; set; }
        /// <summary>Stand des PBA-Kennworts des aktuellen Benutzers (= letzte Portal-Anmeldung).</summary>
        public DateTime? PbaCredentialUtc { get; set; }
    }

    /// <summary>Konsole: AD-Anbindung testen.</summary>
    public class DirectoryTestRequest
    {
        public string UserName { get; set; }
        public string Password { get; set; }
    }

    public class DirectoryTestResponse
    {
        public bool Success { get; set; }
        public string Message { get; set; }
        public string DisplayName { get; set; }
        public string WindowsAccount { get; set; }
        public bool IsAdmin { get; set; }
        public List<string> Groups { get; set; } = new List<string>();
    }

    public class SetPinRequest
    {
        public string DeviceId { get; set; }
        public string Pin { get; set; }
    }

    public class RecoveryKeyRequest
    {
        public string DeviceId { get; set; }
        /// <summary>Optional: Schlüssel-ID bzw. deren Anfang (8 Zeichen) vom Wiederherstellungsbildschirm.</summary>
        public string KeyId { get; set; }
        public string Reason { get; set; }
    }
}
