using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>Deutsche Anzeigetexte und Statusfarben für Enums.</summary>
    internal static class Texts
    {
        private static readonly Dictionary<Type, Dictionary<int, string>> Map = new Dictionary<Type, Dictionary<int, string>>
        {
            {
                typeof(JobStatus), new Dictionary<int, string>
                {
                    { (int)JobStatus.WaitingForApproval, "Wartet auf Genehmigung" },
                    { (int)JobStatus.Pending, "Ausstehend" },
                    { (int)JobStatus.Delivered, "Zugestellt" },
                    { (int)JobStatus.Running, "Läuft" },
                    { (int)JobStatus.Succeeded, "Erfolgreich" },
                    { (int)JobStatus.Failed, "Fehlgeschlagen" },
                    { (int)JobStatus.Cancelled, "Abgebrochen" },
                    { (int)JobStatus.Rejected, "Abgelehnt" }
                }
            },
            {
                typeof(JobType), new Dictionary<int, string>
                {
                    { (int)JobType.InstallPackage, "Installation" },
                    { (int)JobType.UninstallPackage, "Deinstallation" },
                    { (int)JobType.RunScript, "Skript" },
                    { (int)JobType.Reboot, "Neustart" },
                    { (int)JobType.RefreshInventory, "Inventar" }
                }
            },
            {
                typeof(TempAdminStatus), new Dictionary<int, string>
                {
                    { (int)TempAdminStatus.Requested, "Angefragt" },
                    { (int)TempAdminStatus.Active, "Aktiv" },
                    { (int)TempAdminStatus.Rejected, "Abgelehnt" },
                    { (int)TempAdminStatus.Expired, "Abgelaufen" },
                    { (int)TempAdminStatus.Revoked, "Widerrufen" }
                }
            },
            {
                typeof(AgentGrantState), new Dictionary<int, string>
                {
                    { (int)AgentGrantState.Unknown, "–" },
                    { (int)AgentGrantState.Applied, "Angewendet" },
                    { (int)AgentGrantState.Removed, "Entfernt" },
                    { (int)AgentGrantState.Failed, "Fehler" }
                }
            },
            {
                typeof(DeploymentStatus), new Dictionary<int, string>
                {
                    { (int)DeploymentStatus.Pending, "Wartet auf PXE-Boot" },
                    { (int)DeploymentStatus.Started, "Läuft" },
                    { (int)DeploymentStatus.Completed, "Abgeschlossen" },
                    { (int)DeploymentStatus.Failed, "Fehlgeschlagen" },
                    { (int)DeploymentStatus.Cancelled, "Abgebrochen" }
                }
            },
            {
                typeof(InstallerType), new Dictionary<int, string>
                {
                    { (int)InstallerType.Msi, "MSI-Paket" },
                    { (int)InstallerType.Exe, "EXE-Setup" },
                    { (int)InstallerType.Winget, "winget" },
                    { (int)InstallerType.Chocolatey, "Chocolatey" },
                    { (int)InstallerType.PowerShell, "PowerShell-Skript" }
                }
            },
            {
                typeof(DetectionType), new Dictionary<int, string>
                {
                    { (int)DetectionType.None, "Keine Erkennung" },
                    { (int)DetectionType.MsiProductCode, "MSI-ProductCode" },
                    { (int)DetectionType.RegistryKey, "Registry-Schlüssel" },
                    { (int)DetectionType.File, "Datei vorhanden" },
                    { (int)DetectionType.DisplayName, "Anzeigename (Programme und Features)" }
                }
            },
            {
                typeof(UserRole), new Dictionary<int, string>
                {
                    { (int)UserRole.User, "Benutzer" },
                    { (int)UserRole.Admin, "Administrator" }
                }
            },
            {
                typeof(PxeUnknownClientAction), new Dictionary<int, string>
                {
                    { (int)PxeUnknownClientAction.LocalBoot, "Lokal booten" },
                    { (int)PxeUnknownClientAction.Menu, "iPXE-Menü anzeigen" }
                }
            },
            {
                typeof(EncryptionCompliance), new Dictionary<int, string>
                {
                    { (int)EncryptionCompliance.Unknown, "Unbekannt" },
                    { (int)EncryptionCompliance.NotApplicable, "Ausgenommen/inaktiv" },
                    { (int)EncryptionCompliance.Compliant, "Konform" },
                    { (int)EncryptionCompliance.InProgress, "Wird verschlüsselt" },
                    { (int)EncryptionCompliance.PinMissing, "PIN fehlt" },
                    { (int)EncryptionCompliance.NotEncrypted, "Nicht verschlüsselt" },
                    { (int)EncryptionCompliance.ProtectionSuspended, "Angehalten" },
                    { (int)EncryptionCompliance.RecoveryKeyNotEscrowed, "Schlüssel nicht gesichert" },
                    { (int)EncryptionCompliance.TpmNotReady, "TPM nicht bereit" },
                    { (int)EncryptionCompliance.NotSupported, "Nicht unterstützt" },
                    { (int)EncryptionCompliance.Error, "Fehler" },
                    { (int)EncryptionCompliance.PbaNotActive, "PBA nicht aktiv" }
                }
            },
            {
                typeof(VolumeConversionStatus), new Dictionary<int, string>
                {
                    { (int)VolumeConversionStatus.Unknown, "Unbekannt" },
                    { (int)VolumeConversionStatus.FullyDecrypted, "Nicht verschlüsselt" },
                    { (int)VolumeConversionStatus.FullyEncrypted, "Verschlüsselt" },
                    { (int)VolumeConversionStatus.EncryptionInProgress, "Verschlüsselung läuft" },
                    { (int)VolumeConversionStatus.DecryptionInProgress, "Entschlüsselung läuft" },
                    { (int)VolumeConversionStatus.EncryptionPaused, "Verschlüsselung pausiert" },
                    { (int)VolumeConversionStatus.DecryptionPaused, "Entschlüsselung pausiert" }
                }
            },
            {
                typeof(VolumeKind), new Dictionary<int, string>
                {
                    { (int)VolumeKind.OperatingSystem, "Systemlaufwerk" },
                    { (int)VolumeKind.FixedData, "Datenlaufwerk" },
                    { (int)VolumeKind.Removable, "Wechseldatenträger" }
                }
            },
            {
                typeof(BitLockerEncryptionMethod), new Dictionary<int, string>
                {
                    { (int)BitLockerEncryptionMethod.XtsAes128, "XTS-AES 128" },
                    { (int)BitLockerEncryptionMethod.XtsAes256, "XTS-AES 256" }
                }
            }
        };

        private static readonly Dictionary<string, string> ProtectorNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "Tpm", "TPM" },
            { "TpmPin", "TPM + PIN" },
            { "TpmStartupKey", "TPM + Systemstartschlüssel" },
            { "TpmPinStartupKey", "TPM + PIN + Systemstartschlüssel" },
            { "RecoveryPassword", "Wiederherstellungskennwort" },
            { "NumericalPassword", "Wiederherstellungskennwort" },
            { "ExternalKey", "Externer Schlüssel" },
            { "Password", "Kennwort" },
            { "PublicKey", "Zertifikat" },
            { "TpmNetworkKey", "Netzwerkentsperrung" },
            { "AdAccountOrGroup", "AD-Konto/Gruppe" }
        };

        /// <summary>Deutscher Name eines BitLocker-Schlüsselschutzes ("TpmPin" → "TPM + PIN").</summary>
        public static string Protector(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            string s;
            return ProtectorNames.TryGetValue(name, out s) ? s : name;
        }

        public static string Protectors(IEnumerable<string> names)
        {
            if (names == null) return "";
            return string.Join(", ", names.Where(n => !string.IsNullOrEmpty(n)).Select(Protector).Distinct());
        }

        /// <summary>Anzeigename einer Verschlüsselungsmethode ("XtsAes256" → "XTS-AES 256").</summary>
        public static string Method(string method)
        {
            if (string.IsNullOrEmpty(method)) return "";
            BitLockerEncryptionMethod m;
            if (Enum.TryParse(method, true, out m) && Enum.IsDefined(typeof(BitLockerEncryptionMethod), m)) return Of(m);
            switch (method.ToLowerInvariant())
            {
                case "aes128": return "AES 128";
                case "aes256": return "AES 256";
                case "aes128diffuser": return "AES 128 (Diffuser)";
                case "aes256diffuser": return "AES 256 (Diffuser)";
                case "none": return "–";
                default: return method;
            }
        }

        public static Color? ColorOf(EncryptionCompliance c)
        {
            switch (c)
            {
                case EncryptionCompliance.Compliant: return Theme.Ok;
                case EncryptionCompliance.InProgress: return Theme.Info;
                case EncryptionCompliance.PinMissing:
                case EncryptionCompliance.ProtectionSuspended:
                case EncryptionCompliance.TpmNotReady:
                case EncryptionCompliance.PbaNotActive: return Theme.Warn;
                case EncryptionCompliance.NotEncrypted:
                case EncryptionCompliance.RecoveryKeyNotEscrowed:
                case EncryptionCompliance.Error: return Theme.Error;
                default: return Theme.Neutral;
            }
        }

        public static string Of(Enum value)
        {
            if (value == null) return "";
            Dictionary<int, string> d;
            string s;
            if (Map.TryGetValue(value.GetType(), out d) && d.TryGetValue(Convert.ToInt32(value), out s)) return s;
            return value.ToString();
        }

        public static Color? ColorOf(JobStatus s)
        {
            switch (s)
            {
                case JobStatus.WaitingForApproval: return Theme.Warn;
                case JobStatus.Pending:
                case JobStatus.Delivered:
                case JobStatus.Running: return Theme.Info;
                case JobStatus.Succeeded: return Theme.Ok;
                case JobStatus.Failed: return Theme.Error;
                default: return Theme.Neutral;
            }
        }

        public static Color? ColorOf(TempAdminStatus s)
        {
            switch (s)
            {
                case TempAdminStatus.Requested: return Theme.Warn;
                case TempAdminStatus.Active: return Theme.Ok;
                default: return Theme.Neutral;
            }
        }

        public static Color? ColorOf(DeploymentStatus s)
        {
            switch (s)
            {
                case DeploymentStatus.Pending: return Theme.Warn;
                case DeploymentStatus.Started: return Theme.Info;
                case DeploymentStatus.Completed: return Theme.Ok;
                case DeploymentStatus.Failed: return Theme.Error;
                default: return Theme.Neutral;
            }
        }

        public static Color? ColorOf(AgentGrantState s)
        {
            switch (s)
            {
                case AgentGrantState.Applied: return Theme.Ok;
                case AgentGrantState.Failed: return Theme.Error;
                default: return null;
            }
        }
    }

    /// <summary>Eintrag für Enum-ComboBoxen mit deutschem Text.</summary>
    internal class EnumItem<T> where T : struct
    {
        public T Value { get; private set; }

        public EnumItem(T value)
        {
            Value = value;
        }

        public override string ToString()
        {
            return Texts.Of((Enum)(object)Value);
        }
    }

    internal static class EnumCombo
    {
        public static ComboBox Create<T>(T selected) where T : struct
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (T v in Enum.GetValues(typeof(T))) cb.Items.Add(new EnumItem<T>(v));
            Select(cb, selected);
            return cb;
        }

        public static void Select<T>(ComboBox cb, T value) where T : struct
        {
            for (int i = 0; i < cb.Items.Count; i++)
            {
                var item = cb.Items[i] as EnumItem<T>;
                if (item != null && item.Value.Equals(value)) { cb.SelectedIndex = i; return; }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        public static T Get<T>(ComboBox cb) where T : struct
        {
            var item = cb.SelectedItem as EnumItem<T>;
            return item != null ? item.Value : default(T);
        }
    }

    /// <summary>TypeConverter für PropertyGrid: zeigt Enums mit deutschen Texten.</summary>
    internal class LabeledEnumConverter<T> : EnumConverter where T : struct
    {
        public LabeledEnumConverter() : base(typeof(T))
        {
        }

        public override object ConvertTo(ITypeDescriptorContext context, CultureInfo culture, object value, Type destinationType)
        {
            if (destinationType == typeof(string) && value is T) return Texts.Of((Enum)value);
            return base.ConvertTo(context, culture, value, destinationType);
        }

        public override object ConvertFrom(ITypeDescriptorContext context, CultureInfo culture, object value)
        {
            var s = value as string;
            if (s != null)
            {
                foreach (T v in Enum.GetValues(typeof(T)))
                    if (string.Equals(Texts.Of((Enum)(object)v), s, StringComparison.OrdinalIgnoreCase)) return v;
            }
            return base.ConvertFrom(context, culture, value);
        }

        public override StandardValuesCollection GetStandardValues(ITypeDescriptorContext context)
        {
            return new StandardValuesCollection(Enum.GetValues(typeof(T)).Cast<T>().ToArray());
        }
    }
}

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>TypeConverter für PropertyGrid: zeigt bool als „Ja“/„Nein“.</summary>
    internal class JaNeinConverter : BooleanConverter
    {
        public override object ConvertTo(ITypeDescriptorContext context, CultureInfo culture, object value, Type destinationType)
        {
            if (destinationType == typeof(string) && value is bool) return (bool)value ? "Ja" : "Nein";
            return base.ConvertTo(context, culture, value, destinationType);
        }

        public override object ConvertFrom(ITypeDescriptorContext context, CultureInfo culture, object value)
        {
            var s = value as string;
            if (s != null)
            {
                if (string.Equals(s, "Ja", StringComparison.OrdinalIgnoreCase)) return true;
                if (string.Equals(s, "Nein", StringComparison.OrdinalIgnoreCase)) return false;
            }
            return base.ConvertFrom(context, culture, value);
        }
    }
}
