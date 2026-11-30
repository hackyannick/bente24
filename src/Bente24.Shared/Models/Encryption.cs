using System;
using System.Collections.Generic;

namespace Bente24.Shared.Models
{
    // =====================================================================
    // Bibi Endpoint Protection – Festplattenverschlüsselung (BitLocker + PBA)
    // =====================================================================

    /// <summary>BitLocker-Verschlüsselungsmethode (Werte = WMI Win32_EncryptableVolume.EncryptionMethod).</summary>
    public enum BitLockerEncryptionMethod
    {
        XtsAes128 = 6,
        XtsAes256 = 7
    }

    public enum VolumeKind
    {
        OperatingSystem = 0,
        FixedData = 1,
        Removable = 2
    }

    /// <summary>Werte = WMI Win32_EncryptableVolume.GetConversionStatus.</summary>
    public enum VolumeConversionStatus
    {
        Unknown = -1,
        FullyDecrypted = 0,
        FullyEncrypted = 1,
        EncryptionInProgress = 2,
        DecryptionInProgress = 3,
        EncryptionPaused = 4,
        DecryptionPaused = 5
    }

    /// <summary>Vom Server bewerteter Verschlüsselungszustand eines Geräts.</summary>
    public enum EncryptionCompliance
    {
        Unknown = 0,
        /// <summary>Richtlinie aus oder Gerät ausgenommen.</summary>
        NotApplicable = 1,
        Compliant = 2,
        InProgress = 3,
        /// <summary>Verschlüsselt, aber die geforderte Pre-Boot-PIN fehlt noch.</summary>
        PinMissing = 4,
        NotEncrypted = 5,
        /// <summary>BitLocker ist angehalten (Schutz aus).</summary>
        ProtectionSuspended = 6,
        /// <summary>Für einen aktiven Wiederherstellungsschlüssel liegt keine Sicherung auf dem Server.</summary>
        RecoveryKeyNotEscrowed = 7,
        TpmNotReady = 8,
        /// <summary>BitLocker nicht verfügbar (z.B. Windows Home).</summary>
        NotSupported = 9,
        Error = 10,
        /// <summary>Bibi PBA ist für das Gerät freigeschaltet, aber (noch) nicht vollständig aktiv.</summary>
        PbaNotActive = 11
    }

    public enum EncryptionCommandKind
    {
        SetPin = 0,
        RotateRecoveryKey = 1,
        Suspend = 2
    }

    /// <summary>Globale Verschlüsselungsrichtlinie (Teil der ServerSettings).</summary>
    public class EncryptionPolicy
    {
        /// <summary>BitLocker auf allen (nicht ausgenommenen) Geräten erzwingen.</summary>
        public bool Enabled { get; set; }
        public BitLockerEncryptionMethod Method { get; set; } = BitLockerEncryptionMethod.XtsAes256;
        /// <summary>Nur belegten Speicher verschlüsseln (deutlich schneller, für neue Geräte unbedenklich).</summary>
        public bool UsedSpaceOnly { get; set; } = true;
        /// <summary>Pre-Boot-Authentifizierung: TPM + PIN vor dem Windows-Start.</summary>
        public bool RequirePin { get; set; } = true;
        /// <summary>Erweiterte PIN (Buchstaben, Sonderzeichen) erlauben.</summary>
        public bool AllowEnhancedPin { get; set; } = true;
        /// <summary>Mindestlänge der PIN (BitLocker: 4–20).</summary>
        public int MinPinLength { get; set; } = 6;
        /// <summary>Feste Datenlaufwerke ebenfalls verschlüsseln (automatisch entsperrt).</summary>
        public bool EncryptFixedDataDrives { get; set; } = true;
        /// <summary>Wiederherstellungsschlüssel nach Anzeige/Abruf automatisch durch einen neuen ersetzen.</summary>
        public bool RotateRecoveryKeyAfterUse { get; set; } = true;

        // ---- Bibi PBA (nur für Geräte mit Device.PbaEnabled) ----
        /// <summary>PBKDF2-Iterationen für PBA-Kennwort-Verifier.</summary>
        public int PbaIterations { get; set; } = PbaHash.DefaultIterations;
        /// <summary>Administratoren (mit PBA-Verifier) dürfen sich an jeder PBA anmelden (Notfallzugang).</summary>
        public bool PbaIncludeAdmins { get; set; } = true;
        /// <summary>Organisationsname auf dem PBA-Anmeldebildschirm.</summary>
        public string PbaOrganization { get; set; } = "Bibi Endpoint Protection";
        /// <summary>Hinweistext auf dem PBA-Anmeldebildschirm.</summary>
        public string PbaMessage { get; set; } = "Bitte mit Ihrem Windows-Benutzernamen und Passwort anmelden.";
        /// <summary>Fehlversuche bis zur Sperrzeit.</summary>
        public int PbaMaxFailedAttempts { get; set; } = 5;
    }

    /// <summary>Vom Agent gemeldeter BitLocker-Zustand (+ serverseitige Bewertung).</summary>
    public class DeviceEncryptionStatus
    {
        public bool BitLockerAvailable { get; set; }
        public string UnavailableReason { get; set; }
        public bool TpmPresent { get; set; }
        public bool TpmReady { get; set; }
        public string TpmVersion { get; set; }
        public List<VolumeEncryptionInfo> Volumes { get; set; } = new List<VolumeEncryptionInfo>();
        /// <summary>Letzter Fehler des Agents bei der Durchsetzung der Richtlinie.</summary>
        public string LastError { get; set; }
        public DateTime ReportedUtc { get; set; }

        // ---- serverseitig berechnet ----
        public EncryptionCompliance Compliance { get; set; }
        public string ComplianceMessage { get; set; }
        /// <summary>Eine neue PIN wurde im Portal gesetzt und wartet auf den Agent.</summary>
        public bool PinChangePending { get; set; }

        /// <summary>Zustand der Bibi PBA (null, wenn der Agent nichts meldet).</summary>
        public PbaStatus Pba { get; set; }
    }

    public class VolumeEncryptionInfo
    {
        /// <summary>z.B. "C:"</summary>
        public string MountPoint { get; set; }
        /// <summary>BitLocker PersistentVolumeID bzw. DeviceID.</summary>
        public string VolumeId { get; set; }
        public VolumeKind Kind { get; set; }
        public VolumeConversionStatus ConversionStatus { get; set; }
        public int EncryptionPercentage { get; set; }
        public bool ProtectionOn { get; set; }
        /// <summary>z.B. "XtsAes256"</summary>
        public string EncryptionMethod { get; set; }
        /// <summary>Schlüsselschutz-Typen: Tpm, TpmPin, TpmStartupKey, TpmPinStartupKey, RecoveryPassword, ExternalKey, Password, …</summary>
        public List<string> KeyProtectors { get; set; } = new List<string>();
        /// <summary>IDs ({GUID}) aller Wiederherstellungskennwort-Schutzvorrichtungen.</summary>
        public List<string> RecoveryProtectorIds { get; set; } = new List<string>();
        public bool AutoUnlock { get; set; }
        public long SizeBytes { get; set; }
    }

    /// <summary>Gesicherter BitLocker-Wiederherstellungsschlüssel.</summary>
    public class RecoveryKeyInfo
    {
        public string Id { get; set; }
        public string DeviceId { get; set; }
        public string DeviceName { get; set; }
        public string MountPoint { get; set; }
        public string VolumeId { get; set; }
        /// <summary>Schlüssel-ID im Format {XXXXXXXX-XXXX-…}; die ersten 8 Zeichen zeigt der BitLocker-Wiederherstellungsbildschirm an.</summary>
        public string KeyId { get; set; }
        /// <summary>48-stelliges Wiederherstellungskennwort – nur gefüllt, wenn ausdrücklich angefordert (wird protokolliert).</summary>
        public string RecoveryPassword { get; set; }
        public DateTime CreatedUtc { get; set; }
        /// <summary>Gesetzt, sobald der Schlüssel auf dem Gerät nicht mehr existiert (z.B. nach Rotation).</summary>
        public DateTime? RetiredUtc { get; set; }
        public DateTime? LastViewedUtc { get; set; }
        public string LastViewedBy { get; set; }

        public bool IsActive
        {
            get { return !RetiredUtc.HasValue; }
        }
    }
}
