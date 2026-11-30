using System;
using System.Collections.Generic;
using Bente24.Shared.Models;
using Microsoft.Win32;

namespace Bente24.Agent.Encryption
{
    /// <summary>
    /// Schreibt die BitLocker-Richtlinie nach HKLM\SOFTWARE\Policies\Microsoft\FVE (entspricht den Gruppenrichtlinien
    /// unter "Computerkonfiguration › Administrative Vorlagen › Windows-Komponenten › BitLocker-Laufwerkverschlüsselung").
    /// Domänen-GPOs können diese Werte beim nächsten gpupdate überschreiben.
    /// </summary>
    public static class BitLockerPolicyWriter
    {
        private const string KeyPath = @"SOFTWARE\Policies\Microsoft\FVE";
        private static bool _gpoHintLogged;

        public static Dictionary<string, int> BuildValues(EncryptionPolicy policy)
        {
            int method = (int)policy.Method;
            int minPin = Math.Max(4, Math.Min(20, policy.MinPinLength));
            return new Dictionary<string, int>
            {
                // Zusätzliche Authentifizierung beim Start
                { "UseAdvancedStartup", 1 },
                { "EnableBDEWithNoTPM", 0 },
                { "UseTPM", 2 },          // erlaubt
                { "UseTPMPIN", 2 },       // erlaubt (nicht "erforderlich"), damit bis zur PIN-Vergabe TPM-only möglich ist
                { "UseTPMKey", 2 },
                { "UseTPMKeyPIN", 2 },
                { "UseEnhancedPin", policy.AllowEnhancedPin ? 1 : 0 },
                { "MinimumPIN", minPin },
                { "OSEnablePrebootInputProtectorsOnSlates", 1 }, // PIN auch auf Touch-Geräten
                // Verschlüsselungsmethode (Windows 10 1511+)
                { "EncryptionMethodWithXtsOs", method },
                { "EncryptionMethodWithXtsFdv", method },
                { "EncryptionMethodWithXtsRdv", 4 }, // AES-CBC 128 für Wechseldatenträger (kompatibel)
                // Wiederherstellung Systemlaufwerk – Sicherung erfolgt über Bente24, nicht AD
                { "OSRecovery", 1 },
                { "OSManageDRA", 1 },
                { "OSRecoveryPassword", 2 },
                { "OSRecoveryKey", 2 },
                { "OSHideRecoveryPage", 0 },
                { "OSActiveDirectoryBackup", 0 },
                { "OSRequireActiveDirectoryBackup", 0 },
                // Wiederherstellung feste Datenlaufwerke
                { "FDVRecovery", 1 },
                { "FDVManageDRA", 1 },
                { "FDVRecoveryPassword", 2 },
                { "FDVRecoveryKey", 2 },
                { "FDVActiveDirectoryBackup", 0 },
                { "FDVRequireActiveDirectoryBackup", 0 },
            };
        }

        /// <summary>Schreibt nur abweichende Werte. Rückgabe: Anzahl geänderter Werte.</summary>
        public static int Apply(EncryptionPolicy policy)
        {
            if (!_gpoHintLogged)
            {
                _gpoHintLogged = true;
                Log.Info("BitLocker-Richtlinie wird lokal unter HKLM\\" + KeyPath + " gesetzt. Hinweis: Domänen-Gruppenrichtlinien können diese Werte überschreiben.");
            }

            int changed = 0;
            using (var baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64))
            using (var key = baseKey.CreateSubKey(KeyPath, true))
            {
                if (key == null) throw new BitLockerException("Registry-Schlüssel HKLM\\" + KeyPath + " konnte nicht geöffnet werden");
                foreach (var kv in BuildValues(policy))
                {
                    var current = key.GetValue(kv.Key);
                    bool same = current is int && (int)current == kv.Value;
                    if (same) continue;
                    key.SetValue(kv.Key, kv.Value, RegistryValueKind.DWord);
                    changed++;
                }
            }
            if (changed > 0) Log.Info("BitLocker-Richtlinie aktualisiert (" + changed + " Werte geändert).");
            return changed;
        }
    }
}
