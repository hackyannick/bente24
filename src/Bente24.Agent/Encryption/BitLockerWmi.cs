using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Management;
using Bente24.Shared.Models;
using Microsoft.Win32;

namespace Bente24.Agent.Encryption
{
    /// <summary>Fehler einer BitLocker-WMI-Methode (ReturnValue != 0) mit deutscher Meldung.</summary>
    public class BitLockerException : Exception
    {
        public uint Code { get; private set; }
        public string Method { get; private set; }

        public BitLockerException(string method, uint code)
            : base(BitLockerErrors.Describe(code) + " [" + method + ", 0x" + code.ToString("X8") + "]")
        {
            Method = method;
            Code = code;
        }

        public BitLockerException(string message) : base(message)
        {
        }
    }

    /// <summary>Übersetzung häufiger FVE-HRESULTs (fveapi.h) in verständliche Meldungen.</summary>
    public static class BitLockerErrors
    {
        public const uint LockedVolume = 0x80310000;
        public const uint NotActivated = 0x80310008;
        public const uint ProtectorExists = 0x80310031;
        public const uint ProtectorNotFound = 0x80310033;

        private static readonly Dictionary<uint, string> Messages = new Dictionary<uint, string>
        {
            { 0x80310000, "Das Laufwerk ist gesperrt" },
            { 0x80310001, "Das Laufwerk ist nicht verschlüsselt" },
            { 0x80310008, "BitLocker ist auf diesem Laufwerk nicht aktiviert" },
            { 0x80310009, "Die Aktion ist im aktuellen Zustand des Laufwerks nicht erlaubt" },
            { 0x80310015, "Das Laufwerk wird von BitLocker nicht unterstützt" },
            { 0x80310018, "Der TPM-Chip ist nicht initialisiert (kein Besitzer)" },
            { 0x80310020, "Das Systemlaufwerk ist nicht durch BitLocker geschützt (automatische Entsperrung nicht möglich)" },
            { 0x80310021, "Der BitLocker-Schutz ist angehalten" },
            { 0x80310027, "Authentifizierung fehlgeschlagen" },
            { 0x80310028, "Das Laufwerk ist kein Betriebssystemlaufwerk" },
            { 0x80310031, "Eine Schlüsselschutzvorrichtung dieses Typs existiert bereits" },
            { 0x80310033, "Die Schlüsselschutzvorrichtung wurde nicht gefunden" },
            { 0x80310035, "Ungültiges Format des Wiederherstellungskennworts" },
            { 0x80310039, "Das Laufwerk muss zuerst vollständig entschlüsselt sein" },
            { 0x8031003F, "Der TPM-Chip ist deaktiviert – bitte im BIOS/UEFI aktivieren" },
            { 0x80310043, "Die PIN ist ungültig" },
            { 0x80310049, "Diese Windows-Edition unterstützt BitLocker nicht" },
            { 0x8031004E, "Ein Neustart ist erforderlich, bevor BitLocker fortfahren kann" },
            { 0x80310053, "Diese Windows-Version unterstützt die Aktion nicht" },
            { 0x80310057, "BitLocker befindet sich in einem Übergangszustand – später erneut versuchen" },
            { 0x80310059, "Das Laufwerk wird gerade von einem anderen Prozess verwendet" },
            { 0x8031005C, "Die Richtlinie erlaubt kein Wiederherstellungskennwort" },
            { 0x8031005D, "Die Richtlinie verlangt ein Wiederherstellungskennwort" },
            { 0x80310060, "Die Richtlinie erlaubt keine Start-PIN (Gruppenrichtlinie prüfen)" },
            { 0x80310061, "Die Richtlinie verlangt eine Start-PIN" },
            { 0x80310066, "Die Richtlinie erlaubt keinen reinen TPM-Schutz" },
            { 0x80310067, "Die Richtlinie verlangt einen reinen TPM-Schutz" },
            { 0x80310068, "Die PIN-Länge entspricht nicht der Richtlinie" },
            { 0x80310069, "Diese Schlüsselschutzvorrichtung wird nicht unterstützt" },
            { 0x8031009A, "Die PIN enthält ungültige Zeichen (erweiterte PIN durch Richtlinie nicht erlaubt?)" },
            { 0x803100B5, "Keine Tastatur vor dem Systemstart erkannt – PIN-Eingabe auf diesem Gerät nicht möglich" },
            { 0x803100B6, "Keine Tastatur vor dem Systemstart und keine Windows-Wiederherstellungsumgebung erkannt" },
            { 0x80284008, "Der TPM-Basisdienst läuft nicht" },
            { 0x80290400, "Kein kompatibler TPM-Chip gefunden" },
        };

        public static string Describe(uint code)
        {
            string text;
            if (Messages.TryGetValue(code, out text)) return text;
            return "BitLocker-Fehler";
        }
    }

    public static class KeyProtectorTypes
    {
        public const uint All = 0;
        public const uint Tpm = 1;
        public const uint ExternalKey = 2;
        public const uint NumericalPassword = 3;
        public const uint TpmPin = 4;
        public const uint TpmStartupKey = 5;
        public const uint TpmPinStartupKey = 6;

        public static bool IsTpmBased(uint type)
        {
            return type == Tpm || type == TpmPin || type == TpmStartupKey || type == TpmPinStartupKey;
        }

        public static string Name(uint type)
        {
            switch (type)
            {
                case 1: return "Tpm";
                case 2: return "ExternalKey";
                case 3: return "RecoveryPassword";
                case 4: return "TpmPin";
                case 5: return "TpmStartupKey";
                case 6: return "TpmPinStartupKey";
                case 7: return "PublicKey";
                case 8: return "Password";
                case 9: return "TpmCertificate";
                case 10: return "AdAccountOrGroup";
                default: return "Unbekannt(" + type + ")";
            }
        }
    }

    public class KeyProtector
    {
        public string Id { get; set; }
        public uint Type { get; set; }
    }

    /// <summary>Wrapper um eine Instanz von Win32_EncryptableVolume.</summary>
    public sealed class EncryptableVolume : IDisposable
    {
        private readonly ManagementObject _obj;

        public string DriveLetter { get; private set; }
        public string DeviceId { get; private set; }
        public string PersistentVolumeId { get; private set; }
        public VolumeKind Kind { get; private set; }

        internal EncryptableVolume(ManagementObject obj)
        {
            _obj = obj;
            DriveLetter = (obj["DriveLetter"] as string ?? "").Trim();
            DeviceId = obj["DeviceID"] as string;
            PersistentVolumeId = GetOptional(obj, "PersistentVolumeID") as string;
            var vt = GetOptional(obj, "VolumeType");
            if (vt != null)
            {
                var v = Convert.ToInt32(vt, CultureInfo.InvariantCulture);
                Kind = v == 0 ? VolumeKind.OperatingSystem : v == 2 ? VolumeKind.Removable : VolumeKind.FixedData;
            }
            else
            {
                var sysDrive = (Environment.GetEnvironmentVariable("SystemDrive") ?? "C:").Trim().ToUpperInvariant();
                Kind = string.Equals(DriveLetter, sysDrive, StringComparison.OrdinalIgnoreCase) ? VolumeKind.OperatingSystem : VolumeKind.FixedData;
            }
        }

        public string VolumeId
        {
            get { return string.IsNullOrEmpty(PersistentVolumeId) ? DeviceId : PersistentVolumeId; }
        }

        public string Name
        {
            get { return string.IsNullOrEmpty(DriveLetter) ? (DeviceId ?? "?") : DriveLetter; }
        }

        private static object GetOptional(ManagementBaseObject o, string property)
        {
            try
            {
                foreach (PropertyData p in o.Properties)
                    if (string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase)) return p.Value;
            }
            catch (ManagementException)
            {
            }
            return null;
        }

        private static bool HasProperty(ManagementBaseObject o, string property)
        {
            foreach (PropertyData p in o.Properties)
                if (string.Equals(p.Name, property, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Ruft eine WMI-Methode auf. Argumente, die die Methode nicht kennt (ältere Windows-Versionen), werden ausgelassen.</summary>
        private ManagementBaseObject Invoke(string method, params KeyValuePair<string, object>[] args)
        {
            ManagementBaseObject inParams = null;
            try
            {
                inParams = _obj.GetMethodParameters(method);
            }
            catch (ManagementException)
            {
                inParams = null;
            }

            if (inParams != null && args != null)
            {
                foreach (var a in args)
                {
                    if (a.Value == null) continue;
                    if (HasProperty(inParams, a.Key)) inParams[a.Key] = a.Value;
                }
            }

            var outParams = _obj.InvokeMethod(method, inParams, null);
            if (outParams == null) throw new BitLockerException("WMI-Methode " + method + " lieferte kein Ergebnis");
            var rvObj = GetOptional(outParams, "ReturnValue");
            uint rv = rvObj == null ? 0u : Convert.ToUInt32(rvObj, CultureInfo.InvariantCulture);
            if (rv != 0) throw new BitLockerException(method, rv);
            return outParams;
        }

        private static KeyValuePair<string, object> Arg(string name, object value)
        {
            return new KeyValuePair<string, object>(name, value);
        }

        // ------------------------------------------------------------- Abfragen

        public void GetConversionStatus(out VolumeConversionStatus status, out int percentage)
        {
            var o = Invoke("GetConversionStatus", Arg("PrecisionFactor", 0u));
            var s = Convert.ToInt32(o["ConversionStatus"], CultureInfo.InvariantCulture);
            status = Enum.IsDefined(typeof(VolumeConversionStatus), s) ? (VolumeConversionStatus)s : VolumeConversionStatus.Unknown;
            var p = GetOptional(o, "EncryptionPercentage");
            percentage = p == null ? 0 : Convert.ToInt32(p, CultureInfo.InvariantCulture);
        }

        /// <summary>0 = ungeschützt, 1 = geschützt, 2 = unbekannt (gesperrt).</summary>
        public int GetProtectionStatus()
        {
            var o = Invoke("GetProtectionStatus");
            return Convert.ToInt32(o["ProtectionStatus"], CultureInfo.InvariantCulture);
        }

        public int GetEncryptionMethod()
        {
            var o = Invoke("GetEncryptionMethod");
            return Convert.ToInt32(o["EncryptionMethod"], CultureInfo.InvariantCulture);
        }

        public List<string> GetKeyProtectorIds(uint type)
        {
            var o = Invoke("GetKeyProtectors", Arg("KeyProtectorType", type));
            var ids = o["VolumeKeyProtectorID"] as string[];
            return (ids ?? new string[0]).Where(i => !string.IsNullOrWhiteSpace(i)).Select(NormalizeId).ToList();
        }

        public uint GetKeyProtectorType(string id)
        {
            var o = Invoke("GetKeyProtectorType", Arg("VolumeKeyProtectorID", id));
            return Convert.ToUInt32(o["KeyProtectorType"], CultureInfo.InvariantCulture);
        }

        public List<KeyProtector> GetKeyProtectors()
        {
            var list = new List<KeyProtector>();
            foreach (var id in GetKeyProtectorIds(KeyProtectorTypes.All))
                list.Add(new KeyProtector { Id = id, Type = GetKeyProtectorType(id) });
            return list;
        }

        public string GetNumericalPassword(string id)
        {
            var o = Invoke("GetKeyProtectorNumericalPassword", Arg("VolumeKeyProtectorID", id));
            return o["NumericalPassword"] as string;
        }

        public bool IsAutoUnlockEnabled()
        {
            var o = Invoke("IsAutoUnlockEnabled");
            var v = o["IsAutoUnlockEnabled"];
            return v != null && Convert.ToBoolean(v, CultureInfo.InvariantCulture);
        }

        // ------------------------------------------------------------- Änderungen

        /// <summary>Fügt ein (vom System erzeugtes) 48-stelliges Wiederherstellungskennwort hinzu.</summary>
        public string AddRecoveryPassword()
        {
            var o = Invoke("ProtectKeyWithNumericalPassword", Arg("FriendlyName", "Bente24 Wiederherstellung"));
            return NormalizeId(o["VolumeKeyProtectorID"] as string);
        }

        public string AddTpm()
        {
            var o = Invoke("ProtectKeyWithTPM", Arg("FriendlyName", "Bente24 TPM"));
            return NormalizeId(o["VolumeKeyProtectorID"] as string);
        }

        /// <summary>TPM-Schutz mit explizitem PCR-Profil (z.B. Bibi PBA: 0,2,4,8,11).</summary>
        public string AddTpm(byte[] platformValidationProfile, string friendlyName)
        {
            if (platformValidationProfile == null || platformValidationProfile.Length == 0) return AddTpm();
            var o = Invoke("ProtectKeyWithTPM", Arg("FriendlyName", friendlyName ?? "Bente24 TPM"),
                Arg("PlatformValidationProfile", platformValidationProfile));
            return NormalizeId(o["VolumeKeyProtectorID"] as string);
        }

        /// <summary>PCR-Profil einer TPM-basierten Schutzvorrichtung (null, wenn nicht ermittelbar).</summary>
        public byte[] GetPlatformValidationProfile(string protectorId)
        {
            var o = Invoke("GetKeyProtectorPlatformValidationProfile", Arg("VolumeKeyProtectorID", protectorId));
            var v = GetOptional(o, "PlatformValidationProfile");
            if (v == null) return null;
            var bytes = v as byte[];
            if (bytes != null) return bytes;
            var arr = v as Array;
            if (arr == null) return null;
            var result = new byte[arr.Length];
            for (int i = 0; i < arr.Length; i++) result[i] = Convert.ToByte(arr.GetValue(i), CultureInfo.InvariantCulture);
            return result;
        }

        /// <summary>Pre-Boot-Authentifizierung: TPM + PIN.</summary>
        public string AddTpmAndPin(string pin)
        {
            var o = Invoke("ProtectKeyWithTPMAndPIN", Arg("FriendlyName", "Bente24 TPM+PIN"), Arg("PIN", pin));
            return NormalizeId(o["VolumeKeyProtectorID"] as string);
        }

        public string AddExternalKey()
        {
            var o = Invoke("ProtectKeyWithExternalKey", Arg("FriendlyName", "Bente24 Auto-Unlock"));
            return NormalizeId(o["VolumeKeyProtectorID"] as string);
        }

        public void EnableAutoUnlock(string externalKeyProtectorId)
        {
            Invoke("EnableAutoUnlock", Arg("VolumeKeyProtectorID", externalKeyProtectorId));
        }

        public void DeleteKeyProtector(string id)
        {
            Invoke("DeleteKeyProtector", Arg("VolumeKeyProtectorID", id));
        }

        /// <summary>Startet die Verschlüsselung (EncryptionFlags 1 = nur belegter Speicher).</summary>
        public void Encrypt(BitLockerEncryptionMethod method, bool usedSpaceOnly)
        {
            Invoke("Encrypt", Arg("EncryptionMethod", (uint)method), Arg("EncryptionFlags", usedSpaceOnly ? 1u : 0u));
        }

        public void EnableKeyProtectors()
        {
            Invoke("EnableKeyProtectors");
        }

        /// <summary>Hält den Schutz an; Windows setzt ihn nach rebootCount Neustarts automatisch fort.</summary>
        public void DisableKeyProtectors(uint rebootCount)
        {
            // Parameter heißt ab Windows 8 "DisableCount"; ältere Versionen kennen ihn nicht (dann bis zum manuellen Fortsetzen).
            Invoke("DisableKeyProtectors", Arg("DisableCount", rebootCount));
        }

        public static string NormalizeId(string id)
        {
            if (string.IsNullOrWhiteSpace(id)) return id;
            var s = id.Trim().ToUpperInvariant();
            if (!s.StartsWith("{")) s = "{" + s;
            if (!s.EndsWith("}")) s += "}";
            return s;
        }

        public long SizeBytes()
        {
            try
            {
                if (string.IsNullOrEmpty(DriveLetter)) return 0;
                var di = new DriveInfo(DriveLetter + "\\");
                return di.IsReady ? di.TotalSize : 0;
            }
            catch
            {
                return 0;
            }
        }

        public void Dispose()
        {
            _obj.Dispose();
        }
    }

    public class TpmInfo
    {
        public bool Present { get; set; }
        public bool Ready { get; set; }
        public string Version { get; set; }
        public string Problem { get; set; }
    }

    /// <summary>Zugriff auf die BitLocker- und TPM-WMI-Namespaces.</summary>
    public static class BitLockerWmi
    {
        private const string VolumeNamespace = @"\\.\root\CIMV2\Security\MicrosoftVolumeEncryption";
        private const string TpmNamespace = @"\\.\root\CIMV2\Security\MicrosoftTpm";

        private static ManagementScope Connect(string ns)
        {
            var options = new ConnectionOptions
            {
                Impersonation = ImpersonationLevel.Impersonate,
                Authentication = AuthenticationLevel.PacketPrivacy,
                EnablePrivileges = true
            };
            var scope = new ManagementScope(ns, options);
            scope.Connect();
            return scope;
        }

        /// <summary>Prüft Edition und WMI-Namespace. null = verfügbar, sonst Begründung.</summary>
        public static string CheckAvailability()
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64)
                    .OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion"))
                {
                    var edition = key == null ? null : key.GetValue("EditionID") as string;
                    if (!string.IsNullOrEmpty(edition) && edition.StartsWith("Core", StringComparison.OrdinalIgnoreCase))
                        return "BitLocker ist auf dieser Windows-Edition nicht verfügbar (Windows Home, " + edition + "). " +
                               "Für Verschlüsselung mit Pre-Boot-PIN wird Windows Pro/Enterprise/Education benötigt.";
                }
            }
            catch
            {
                // Edition unbekannt – WMI entscheidet
            }

            try
            {
                var scope = Connect(VolumeNamespace);
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT DeviceID FROM Win32_EncryptableVolume")))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results) mo.Dispose();
                }
                return null;
            }
            catch (ManagementException ex)
            {
                if (ex.ErrorCode == ManagementStatus.InvalidNamespace || ex.ErrorCode == ManagementStatus.InvalidClass ||
                    ex.ErrorCode == ManagementStatus.NotFound)
                    return "BitLocker ist auf dieser Windows-Edition nicht verfügbar (z.B. Home).";
                return "BitLocker-WMI nicht erreichbar: " + ex.Message;
            }
            catch (UnauthorizedAccessException)
            {
                return "Kein Zugriff auf BitLocker-WMI (Agent muss als SYSTEM laufen).";
            }
        }

        /// <summary>Alle verschlüsselbaren Volumes. Aufrufer muss die Objekte freigeben.</summary>
        public static List<EncryptableVolume> GetVolumes()
        {
            var scope = Connect(VolumeNamespace);
            var list = new List<EncryptableVolume>();
            using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_EncryptableVolume")))
            {
                foreach (ManagementObject mo in searcher.Get())
                    list.Add(new EncryptableVolume(mo));
            }
            return list;
        }

        public static TpmInfo GetTpm()
        {
            var info = new TpmInfo();
            try
            {
                var scope = Connect(TpmNamespace);
                using (var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM Win32_Tpm")))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            info.Present = true;
                            var spec = mo["SpecVersion"] as string;
                            if (!string.IsNullOrEmpty(spec)) info.Version = spec.Split(',')[0].Trim();

                            bool enabled = ToBool(mo["IsEnabled_InitialValue"], true);
                            bool activated = ToBool(mo["IsActivated_InitialValue"], true);
                            bool owned = ToBool(mo["IsOwned_InitialValue"], true);
                            bool ready = enabled && activated && owned;
                            try
                            {
                                var o = mo.InvokeMethod("IsReady", null, null);
                                if (o != null && Convert.ToUInt32(o["ReturnValue"], CultureInfo.InvariantCulture) == 0 && o["IsReady"] != null)
                                    ready = Convert.ToBoolean(o["IsReady"], CultureInfo.InvariantCulture);
                            }
                            catch (ManagementException)
                            {
                                // IsReady erst ab Windows 8 – Fallback auf Einzelwerte
                            }
                            info.Ready = ready;
                            if (!ready)
                                info.Problem = !enabled ? "TPM ist deaktiviert" : !activated ? "TPM ist nicht aktiviert" :
                                    !owned ? "TPM ist nicht initialisiert" : "TPM ist nicht bereit";
                            break;
                        }
                    }
                }
                if (!info.Present) info.Problem = "Kein TPM-Chip gefunden";
            }
            catch (ManagementException ex)
            {
                info.Present = false;
                info.Problem = ex.ErrorCode == ManagementStatus.InvalidNamespace || ex.ErrorCode == ManagementStatus.InvalidClass
                    ? "Kein TPM-Chip gefunden" : "TPM-Abfrage fehlgeschlagen: " + ex.Message;
            }
            catch (Exception ex)
            {
                info.Present = false;
                info.Problem = "TPM-Abfrage fehlgeschlagen: " + ex.Message;
            }
            return info;
        }

        private static bool ToBool(object v, bool fallback)
        {
            if (v == null) return fallback;
            try { return Convert.ToBoolean(v, CultureInfo.InvariantCulture); }
            catch { return fallback; }
        }

        public static string MethodName(int method)
        {
            switch (method)
            {
                case 0: return "None";
                case 1: return "Aes128Diffuser";
                case 2: return "Aes256Diffuser";
                case 3: return "Aes128";
                case 4: return "Aes256";
                case 5: return "Hardware";
                case 6: return "XtsAes128";
                case 7: return "XtsAes256";
                default: return "Unbekannt(" + method + ")";
            }
        }
    }
}
