using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using Microsoft.Win32;

namespace Bente24.Agent.Encryption
{
    /// <summary>
    /// Bibi PBA (Pilot): eigene grafische Pre-Boot-Authentifizierung vor dem Windows Boot Manager.
    ///
    /// Ablauf beim Aktivieren (idempotent, wird in jedem BitLocker-Durchlauf geprüft):
    ///  1. Wiederherstellungsschlüssel gesichert (Pflicht, sonst keine Änderung)
    ///  2. \EFI\Bibi\BibiPBA.efi + users.dat auf die EFI-Systempartition
    ///  3. Firmware-Booteintrag "Bibi PBA" an erster Stelle der Bootreihenfolge
    ///  4. TPM-Schutz des Systemlaufwerks an das PBA-PCR-Profil (0,2,4,8,11) binden
    ///  5. Jede Änderung an 2–4 verändert die TPM-Messwerte → BitLocker für genau einen Neustart anhalten,
    ///     damit Windows den TPM-Schutz beim ersten Start über die PBA neu versiegelt.
    ///
    /// Sicherheitsnetz: Startet die PBA nicht, bootet die Firmware den Windows Boot Manager direkt. Die TPM-Messwerte
    /// passen dann nicht → BitLocker verlangt den (auf dem Server gesicherten) Wiederherstellungsschlüssel. Kein Datenverlust.
    /// </summary>
    public class PbaManager
    {
        private const string EntryDescription = "Bibi PBA";
        private static readonly TimeSpan VerifyInterval = TimeSpan.FromHours(6);
        private static readonly Regex GuidRegex = new Regex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}", RegexOptions.Compiled);

        private readonly Func<EncryptableVolume, bool> _escrowGate;
        private readonly Action _markSuspended;
        private PbaState _state;
        private PbaStatus _last;

        /// <param name="escrowGate">Stellt sicher, dass ein Wiederherstellungskennwort existiert und gesichert ist (false = nicht bestätigt).</param>
        /// <param name="markSuspended">Teilt dem BitLockerManager mit, dass BitLocker von uns angehalten wurde (kein sofortiges Fortsetzen).</param>
        public PbaManager(Func<EncryptableVolume, bool> escrowGate, Action markSuspended)
        {
            _escrowGate = escrowGate;
            _markSuspended = markSuspended ?? (() => { });
            _state = PbaState.Load();
        }

        public static string StateFile
        {
            get { return Path.Combine(AgentPaths.DataDir, "pba.json"); }
        }

        /// <summary>Pfad der mit dem Agent ausgelieferten PBA-Binärdatei.</summary>
        public static string BinaryPath
        {
            get { return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "pba", PbaUsersFile.EfiFileName); }
        }

        public PbaStatus LastStatus
        {
            get { return _last; }
        }

        /// <summary>Zustand neu von der Platte lesen (z.B. nach "pba remove" über die Kommandozeile, während der Dienst läuft).</summary>
        public void Reload()
        {
            _state = PbaState.Load();
        }

        /// <summary>
        /// Ein Übergang (Installation, neue Benutzerdatei, Entfernen) wartet auf den nächsten Neustart.
        /// Solange darf BitLocker NICHT manuell fortgesetzt werden – sonst würde der TPM-Schutz an die Messwerte
        /// des aktuellen Starts (ohne PBA) gebunden und der nächste Start über die PBA verlangt den Wiederherstellungsschlüssel.
        /// </summary>
        public bool TransitionPending
        {
            get { return _state.TransitionRequired || (_state.TransitionUtc.HasValue && !BootedSince(_state.TransitionUtc.Value)); }
        }

        /// <summary>
        /// PBA ist (oder wird) auf diesem Gerät aktiv → BitLocker-PIN wird weder verlangt noch gesetzt,
        /// neue TPM-Schutzvorrichtungen erhalten das PBA-PCR-Profil.
        /// </summary>
        public bool PbaActiveOrPending(AgentPbaConfig config, TpmInfo tpm)
        {
            if (config == null || !config.Enabled || _state.LocalOverrideDisabled) return false;
            if (_state.Installed) return true;
            var fw = FirmwareInfo.Detect();
            return fw.Uefi && !fw.SecureBoot && File.Exists(BinaryPath) && tpm != null && tpm.Present && tpm.Ready &&
                   config.Users != null && config.Users.Count > 0;
        }

        // ------------------------------------------------------------------ Hauptlogik

        /// <summary>Wird im BitLocker-Durchlauf (unter dessen Lock) aufgerufen. os darf null sein.</summary>
        public PbaStatus Process(AgentPbaConfig config, EncryptableVolume os, TpmInfo tpm, string bitLockerUnavailable)
        {
            var errors = new List<string>();
            try
            {
                if (config != null && config.Enabled != _state.LastConfigEnabled)
                {
                    // Server hat umgeschaltet → lokale Notabschaltung (pba remove) gilt nicht mehr
                    if (!config.Enabled) _state.LocalOverrideDisabled = false;
                    _state.LastConfigEnabled = config.Enabled;
                    Save();
                }

                // Ohne PBA-Konfiguration (älterer Server) wird nichts verändert – insbesondere nichts entfernt.
                if (config != null)
                {
                    if (config.Enabled && !_state.LocalOverrideDisabled)
                        Enable(config, os, tpm, bitLockerUnavailable, errors);
                    else
                        Disable(os, errors, false);
                }
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                Log.Error("Bibi PBA: " + ex.Message, ex);
            }

            // Ein angeforderter Übergang wird so lange wiederholt, bis BitLocker erfolgreich für einen Neustart angehalten ist.
            try
            {
                CompleteTransitionIfRequired(os);
            }
            catch (Exception ex)
            {
                errors.Add(ex.Message);
                Log.Error("Bibi PBA: " + ex.Message, ex);
            }

            _last = DetectStatus(os, tpm, bitLockerUnavailable);
            if (errors.Count > 0) _last.LastError = string.Join(" | ", errors);
            return _last;
        }

        private void Enable(AgentPbaConfig config, EncryptableVolume os, TpmInfo tpm, string bitLockerUnavailable, List<string> errors)
        {
            var fw = FirmwareInfo.Detect();
            string reason = UnsupportedReason(fw, os, tpm, bitLockerUnavailable);
            if (reason != null)
            {
                // Bereits installiert, aber z.B. Secure Boot eingeschaltet: nichts verändern (Firmware überspringt die PBA → Wiederherstellung).
                if (_state.Installed) Log.Warn("Bibi PBA installiert, aber nicht lauffähig: " + reason);
                return;
            }

            if (config.Users == null || config.Users.Count == 0)
            {
                // Niemals eine leere Benutzerdatei schreiben (niemand könnte sich anmelden).
                errors.Add("Keine PBA-Benutzer – der Gerätebesitzer muss sich einmal im Self-Service-Portal anmelden");
                return;
            }

            var expected = PbaUsersFile.Version(config);
            if (!string.Equals(expected, config.ConfigVersion, StringComparison.OrdinalIgnoreCase))
            {
                errors.Add("PBA-Konfiguration inkonsistent (Version " + config.ConfigVersion + " ≠ " + expected + ") – Agent/Server-Version prüfen");
                return;
            }

            var agentHash = Hashing.Sha256File(BinaryPath);

            // 1. Sicherheitsnetz
            if (!_escrowGate(os))
            {
                errors.Add("Wiederherstellungsschlüssel nicht auf dem Server gesichert – PBA wird nicht verändert");
                return;
            }

            bool changed = false;

            // 2. Dateien auf der ESP
            bool espNeeded = !_state.Installed || !string.Equals(_state.InstalledEfiHash, agentHash, StringComparison.OrdinalIgnoreCase) ||
                             !string.Equals(_state.InstalledConfigVersion, config.ConfigVersion, StringComparison.OrdinalIgnoreCase) || VerifyDue();
            if (espNeeded)
            {
                using (var esp = EspAccess.Open())
                {
                    var dir = esp.Path(PbaUsersFile.EspDirectory);
                    Directory.CreateDirectory(dir);

                    var efiPath = Path.Combine(dir, PbaUsersFile.EfiFileName);
                    var currentEfiHash = File.Exists(efiPath) ? Hashing.Sha256File(efiPath) : null;
                    if (!string.Equals(currentEfiHash, agentHash, StringComparison.OrdinalIgnoreCase))
                    {
                        EnsureSpace(esp, new FileInfo(BinaryPath).Length + 128 * 1024);
                        EspFile.Write(efiPath, File.ReadAllBytes(BinaryPath));
                        if (!string.Equals(Hashing.Sha256File(efiPath), agentHash, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("BibiPBA.efi auf der EFI-Partition ist nach dem Kopieren beschädigt");
                        Log.Info("Bibi PBA: " + PbaUsersFile.EfiFileName + " auf die EFI-Systempartition kopiert (" + agentHash.Substring(0, 12) + ").");
                        changed = true;
                    }

                    var usersPath = Path.Combine(dir, PbaUsersFile.UsersFileName);
                    var currentContent = File.Exists(usersPath) ? File.ReadAllBytes(usersPath) : null;
                    var currentVersion = currentContent == null ? null : PbaUsersFile.VersionOfFile(currentContent);
                    if (!string.Equals(currentVersion, config.ConfigVersion, StringComparison.OrdinalIgnoreCase))
                    {
                        var bytes = PbaUsersFile.BuildBytes(config);
                        EspFile.Write(usersPath, bytes);
                        if (!string.Equals(PbaUsersFile.VersionOfFile(File.ReadAllBytes(usersPath)), config.ConfigVersion, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("users.dat auf der EFI-Partition ist nach dem Schreiben beschädigt");
                        Log.Info("Bibi PBA: Benutzerdatei geschrieben (Version " + config.ConfigVersion + ", " + config.Users.Count + " Benutzer).");
                        changed = true;
                    }

                    _state.Installed = true;
                    _state.InstalledEfiHash = agentHash;
                    _state.InstalledConfigVersion = config.ConfigVersion;
                    _state.UserCount = config.Users.Count;
                    _state.LastVerifyUtc = DateTime.UtcNow;
                    Save();
                }
            }

            // 3. Firmware-Booteintrag
            var bcd = BcdFirmware.Read();
            var entryId = EnsureBootEntry(bcd, ref changed);
            bcd = BcdFirmware.Read();
            if (!string.Equals(bcd.FirstInDisplayOrder, entryId, StringComparison.OrdinalIgnoreCase))
            {
                bool wasConfigured = _state.BootEntryFirstConfirmed;
                BcdFirmware.Run("/set {fwbootmgr} displayorder " + entryId + " /addfirst");
                if (wasConfigured)
                {
                    // Typisch nach Windows-Funktionsupdates. Messwerte des PBA-Pfads sind unverändert → kein Übergang nötig.
                    Log.Warn("Bibi PBA: Bootreihenfolge war zurückgesetzt (z.B. durch ein Windows-Update) und wurde repariert.");
                    errors.Add("Hinweis: Bootreihenfolge wurde repariert (PBA stand nicht an erster Stelle)");
                }
                else
                {
                    Log.Info("Bibi PBA: Booteintrag " + entryId + " an erste Stelle der Firmware-Bootreihenfolge gesetzt.");
                    changed = true;
                }
            }
            _state.BootEntryFirstConfirmed = true;
            Save();

            // 4. TPM-Schutz an PBA-Profil binden
            if (os != null && !IsProtectorBound(os))
            {
                if (!_escrowGate(os))
                {
                    errors.Add("Wiederherstellungsschlüssel nicht gesichert – TPM-Bindung zurückgestellt");
                    return;
                }
                BindProtector(os, PbaUsersFile.PcrProfile, "Bibi PBA");
                changed = true;
            }

            // 5. Übergang (wird in Process ausgeführt und bei Fehlern wiederholt)
            if (changed)
                RequireTransition("Die Anmeldung vor dem Systemstart (Bibi PBA) wird beim nächsten Neustart aktiviert. " +
                                  "Melden Sie sich dort mit Ihrem Windows-Benutzernamen und Passwort an.");
            else if (os != null && NeedsSuspendRefresh(os))
                RequireTransition(null);
        }

        /// <summary>Entfernt die PBA vollständig. force = ohne Prüfung der Schlüsselsicherung (nur Notfall-CLI nach Rückfrage).</summary>
        public void Disable(EncryptableVolume os, List<string> errors, bool force)
        {
            var bcd = BcdFirmware.Read();
            var entries = bcd.EntriesWithPath(PbaUsersFile.EspDirectory + "\\" + PbaUsersFile.EfiFileName);
            // Nichts von uns vorhanden → nichts tun (keine EFI-Partition einhängen, keine Schlüsselprüfung)
            bool anything = _state.Installed || entries.Count > 0 || !string.IsNullOrEmpty(_state.BootEntryId);
            if (!anything) return;

            if (!force && os != null && !_escrowGate(os))
            {
                errors.Add("Wiederherstellungsschlüssel nicht gesichert – PBA wird (noch) nicht entfernt");
                return;
            }

            Log.Info("Bibi PBA wird entfernt …");
            bool measuredChange = false;

            // TPM-Schutz zurück auf Standardprofil
            if (os != null && HasTpmProtectorWithProfile(os, PbaUsersFile.PcrProfile))
            {
                BindProtector(os, null, "Bente24 TPM");
                measuredChange = true;
            }

            // Booteinträge entfernen
            foreach (var id in entries)
            {
                try
                {
                    BcdFirmware.Run("/set {fwbootmgr} displayorder " + id + " /remove", allowFail: true);
                    BcdFirmware.Run("/delete " + id);
                    Log.Info("Bibi PBA: Firmware-Booteintrag " + id + " entfernt.");
                    measuredChange = true;
                }
                catch (Exception ex)
                {
                    errors.Add("Booteintrag " + id + " konnte nicht entfernt werden: " + ex.Message);
                }
            }
            _state.BootEntryId = null;
            _state.BootEntryFirstConfirmed = false;
            Save();

            // Dateien löschen
            try
            {
                using (var esp = EspAccess.Open())
                {
                    var dir = esp.Path(PbaUsersFile.EspDirectory);
                    if (Directory.Exists(dir))
                    {
                        Directory.Delete(dir, true);
                        Log.Info("Bibi PBA: " + PbaUsersFile.EspDirectory + " von der EFI-Systempartition gelöscht.");
                        measuredChange = true;
                    }
                }
                _state.Installed = false;
                _state.InstalledEfiHash = null;
                _state.InstalledConfigVersion = null;
                _state.UserCount = 0;
                _state.LastVerifyUtc = DateTime.UtcNow;
                Save();
            }
            catch (Exception ex)
            {
                errors.Add("PBA-Dateien konnten nicht gelöscht werden: " + ex.Message);
            }

            if (measuredChange)
                RequireTransition("Die Anmeldung vor dem Systemstart (Bibi PBA) wurde entfernt. Nach dem nächsten Neustart gilt wieder der normale BitLocker-Schutz.");
            CompleteTransitionIfRequired(os);
        }

        /// <summary>Notabschaltung über die Kommandozeile; verhindert erneute Installation, bis der Server die PBA deaktiviert.</summary>
        public void RemoveLocally(EncryptableVolume os, bool force, List<string> errors)
        {
            _state.LocalOverrideDisabled = true;
            Save();
            Disable(os, errors, force);
        }

        // ------------------------------------------------------------------ Bausteine

        private string EnsureBootEntry(BcdFirmware bcd, ref bool changed)
        {
            var path = PbaUsersFile.EspDirectory + "\\" + PbaUsersFile.EfiFileName;
            var entries = bcd.EntriesWithPath(path);
            string id;
            if (entries.Count == 0)
            {
                var output = BcdFirmware.Run("/copy {bootmgr} /d \"" + EntryDescription + "\"");
                var m = GuidRegex.Match(output);
                if (!m.Success) throw new InvalidOperationException("bcdedit /copy lieferte keine Kennung: " + output.Trim());
                id = m.Value.ToUpperInvariant();
                try
                {
                    BcdFirmware.Run("/set " + id + " path " + path);
                }
                catch
                {
                    // Halbfertigen Eintrag nicht stehen lassen
                    BcdFirmware.Run("/delete " + id, allowFail: true);
                    throw;
                }
                Log.Info("Bibi PBA: Firmware-Booteintrag " + id + " angelegt (" + path + ").");
                changed = true;
            }
            else
            {
                id = entries[0];
                foreach (var dup in entries.Skip(1))
                {
                    Log.Warn("Bibi PBA: doppelter Booteintrag " + dup + " wird entfernt.");
                    BcdFirmware.Run("/delete " + dup, allowFail: true);
                }
            }
            if (!string.Equals(_state.BootEntryId, id, StringComparison.OrdinalIgnoreCase))
            {
                _state.BootEntryId = id;
                Save();
            }
            return id;
        }

        private static bool IsProtectorBound(EncryptableVolume os)
        {
            return HasTpmProtectorWithProfile(os, PbaUsersFile.PcrProfile);
        }

        private static bool HasTpmProtectorWithProfile(EncryptableVolume os, byte[] profile)
        {
            foreach (var p in os.GetKeyProtectors().Where(x => x.Type == KeyProtectorTypes.Tpm))
            {
                byte[] actual = null;
                try
                {
                    actual = os.GetPlatformValidationProfile(p.Id);
                }
                catch (Exception ex)
                {
                    Log.Warn("PCR-Profil von " + p.Id + " nicht ermittelbar: " + ex.Message);
                }
                if (actual != null && SameSet(actual, profile)) return true;
            }
            return false;
        }

        private static bool SameSet(byte[] a, byte[] b)
        {
            return new HashSet<byte>(a).SetEquals(b);
        }

        /// <summary>Ersetzt alle TPM-basierten Schutzvorrichtungen durch einen TPM-Schutz mit dem angegebenen Profil (null = Windows-Standard).</summary>
        private static void BindProtector(EncryptableVolume os, byte[] profile, string friendlyName)
        {
            if (os.GetKeyProtectorIds(KeyProtectorTypes.NumericalPassword).Count == 0)
                throw new BitLockerException("Kein Wiederherstellungskennwort vorhanden – TPM-Schutz wird nicht verändert");

            var old = os.GetKeyProtectors().Where(p => KeyProtectorTypes.IsTpmBased(p.Type)).ToList();
            foreach (var p in old)
            {
                os.DeleteKeyProtector(p.Id);
                Log.Info("TPM-Schutzvorrichtung " + p.Id + " (" + KeyProtectorTypes.Name(p.Type) + ") entfernt.");
            }
            try
            {
                var id = os.AddTpm(profile, friendlyName);
                Log.Info("TPM-Schutz " + id + " hinzugefügt (PCR-Profil " +
                         (profile == null ? "Windows-Standard" : string.Join(",", profile)) + ").");
            }
            catch (Exception ex)
            {
                Log.Warn("TPM-Schutz mit PCR-Profil konnte nicht gesetzt werden: " + ex.Message + " – stelle Standard-TPM-Schutz wieder her.");
                try
                {
                    os.AddTpm();
                }
                catch (Exception rex)
                {
                    Log.Error("ACHTUNG: TPM-Schutz konnte nicht wiederhergestellt werden – beim nächsten Start wird der Wiederherstellungsschlüssel benötigt: " + rex.Message);
                }
                throw;
            }
        }

        /// <summary>Merkt einen nötigen Übergang dauerhaft vor (überlebt Fehler und Neustarts des Agents).</summary>
        private void RequireTransition(string notice)
        {
            _state.TransitionRequired = true;
            if (notice != null) _state.TransitionNotice = notice;
            Save();
        }

        /// <summary>
        /// Hält BitLocker für genau einen Neustart an. Auch wenn der Schutz bereits aus ist: DisableKeyProtectors(1) setzt den
        /// Neustartzähler, sodass Windows nach dem nächsten Start (über die neue Bootkette) automatisch neu versiegelt.
        /// </summary>
        private void CompleteTransitionIfRequired(EncryptableVolume os)
        {
            if (!_state.TransitionRequired || os == null) return;

            VolumeConversionStatus cs;
            int pct;
            os.GetConversionStatus(out cs, out pct);
            bool needed = cs != VolumeConversionStatus.FullyDecrypted && os.GetKeyProtectors().Any(p => KeyProtectorTypes.IsTpmBased(p.Type));
            if (needed)
            {
                os.DisableKeyProtectors(1);
                _markSuspended();
                _state.TransitionUtc = DateTime.UtcNow;
                Log.Info("BitLocker für einen Neustart angehalten (Bibi-PBA-Übergang) – der TPM-Schutz wird beim nächsten Start neu versiegelt.");
                if (!string.IsNullOrEmpty(_state.TransitionNotice)) UserNotifier.Notify(_state.TransitionNotice);
            }
            _state.TransitionRequired = false;
            _state.TransitionNotice = null;
            Save();
        }

        /// <summary>Übergang läuft, aber der Schutz ist wieder an (z.B. jemand hat fortgesetzt) → erneut für einen Neustart anhalten.</summary>
        private bool NeedsSuspendRefresh(EncryptableVolume os)
        {
            if (!TransitionPending) return false;
            try
            {
                return os.GetProtectionStatus() == 1;
            }
            catch
            {
                return false;
            }
        }

        private bool VerifyDue()
        {
            return !_state.LastVerifyUtc.HasValue || DateTime.UtcNow - _state.LastVerifyUtc.Value > VerifyInterval;
        }

        private static void EnsureSpace(EspAccess esp, long bytes)
        {
            try
            {
                var free = new DriveInfo(esp.Root.Substring(0, 1)).AvailableFreeSpace;
                if (free < bytes) throw new IOException("Zu wenig Platz auf der EFI-Systempartition (" + Format.Bytes(free) + " frei)");
            }
            catch (ArgumentException)
            {
                // DriveInfo nicht ermittelbar – Schreiben entscheidet
            }
        }

        // ------------------------------------------------------------------ Status

        private static string UnsupportedReason(FirmwareInfo fw, EncryptableVolume os, TpmInfo tpm, string bitLockerUnavailable)
        {
            if (!fw.Uefi) return "Kein UEFI (Legacy-BIOS) – Bibi PBA benötigt UEFI";
            if (fw.SecureBoot) return "Secure Boot ist aktiv – Bibi PBA kann nicht starten (Secure Boot im UEFI-Setup deaktivieren)";
            if (bitLockerUnavailable != null) return bitLockerUnavailable;
            if (tpm == null || !tpm.Present || !tpm.Ready) return "TPM nicht bereit" + (tpm != null && tpm.Problem != null ? " (" + tpm.Problem + ")" : "");
            if (!File.Exists(BinaryPath)) return "BibiPBA.efi fehlt im Agent-Verzeichnis (Agent aktualisieren)";
            if (os == null) return "Systemlaufwerk nicht gefunden";
            try
            {
                VolumeConversionStatus cs;
                int pct;
                os.GetConversionStatus(out cs, out pct);
                if (cs != VolumeConversionStatus.FullyEncrypted && cs != VolumeConversionStatus.EncryptionInProgress &&
                    cs != VolumeConversionStatus.EncryptionPaused)
                    return "Systemlaufwerk ist (noch) nicht mit BitLocker verschlüsselt";
                if (!os.GetKeyProtectors().Any(p => KeyProtectorTypes.IsTpmBased(p.Type)))
                    return "Systemlaufwerk hat noch keinen TPM-Schutz";
            }
            catch (Exception ex)
            {
                return "BitLocker-Status nicht ermittelbar: " + ex.Message;
            }
            return null;
        }

        private PbaStatus DetectStatus(EncryptableVolume os, TpmInfo tpm, string bitLockerUnavailable)
        {
            var fw = FirmwareInfo.Detect();
            var s = new PbaStatus
            {
                FirmwareUefi = fw.Uefi,
                SecureBootEnabled = fw.SecureBoot,
                Installed = _state.Installed,
                ConfigVersion = _state.InstalledConfigVersion,
                UserCount = _state.UserCount,
                AwaitingReboot = TransitionPending
            };
            var reason = UnsupportedReason(fw, os, tpm, bitLockerUnavailable);
            s.Supported = reason == null;
            s.UnsupportedReason = reason;

            if (fw.Uefi)
            {
                try
                {
                    var bcd = BcdFirmware.Read();
                    var entries = bcd.EntriesWithPath(PbaUsersFile.EspDirectory + "\\" + PbaUsersFile.EfiFileName);
                    s.BootEntryId = entries.FirstOrDefault();
                    s.BootEntryFirst = s.BootEntryId != null && string.Equals(bcd.FirstInDisplayOrder, s.BootEntryId, StringComparison.OrdinalIgnoreCase);
                }
                catch (Exception ex)
                {
                    s.LastError = "Bootkonfiguration nicht lesbar: " + ex.Message;
                }
            }

            if (os != null && bitLockerUnavailable == null)
            {
                try { s.ProtectorBound = IsProtectorBound(os); }
                catch (Exception ex) { Log.Warn("PCR-Profil konnte nicht geprüft werden: " + ex.Message); }
            }
            return s;
        }

        /// <summary>Nur lesender Status für die Kommandozeile (pba status).</summary>
        public static PbaStatus DetectForCli()
        {
            var mgr = new PbaManager(v => true, null);
            var availability = BitLockerWmi.CheckAvailability();
            var tpm = BitLockerWmi.GetTpm();
            if (availability != null) return mgr.DetectStatus(null, tpm, availability);
            List<EncryptableVolume> volumes = null;
            try
            {
                volumes = BitLockerWmi.GetVolumes();
                return mgr.DetectStatus(volumes.FirstOrDefault(v => v.Kind == VolumeKind.OperatingSystem), tpm, null);
            }
            finally
            {
                if (volumes != null) foreach (var v in volumes) v.Dispose();
            }
        }

        private static bool BootedSince(DateTime utc)
        {
            var boot = FirmwareInfo.LastBootUtc();
            // Startzeit nicht ermittelbar: Übergang nach 24 h als abgeschlossen betrachten (Windows setzt den Schutz nach dem
            // Neustart ohnehin selbst fort) – sonst würde BitLocker immer wieder angehalten.
            if (!boot.HasValue) return DateTime.UtcNow - utc > TimeSpan.FromHours(24);
            return boot.Value > utc;
        }

        private void Save()
        {
            try
            {
                AtomicFile.WriteAllText(StateFile, Json.Serialize(_state, true));
            }
            catch (Exception ex)
            {
                Log.Error("pba.json konnte nicht geschrieben werden", ex);
            }
        }
    }

    /// <summary>Lokaler PBA-Zustand (keine Geheimnisse).</summary>
    public class PbaState
    {
        public bool Installed { get; set; }
        public string InstalledEfiHash { get; set; }
        public string InstalledConfigVersion { get; set; }
        public int UserCount { get; set; }
        public string BootEntryId { get; set; }
        /// <summary>Der Eintrag stand bereits einmal an erster Stelle (spätere Abweichung = Reparatur, kein Übergang).</summary>
        public bool BootEntryFirstConfirmed { get; set; }
        public DateTime? LastVerifyUtc { get; set; }
        /// <summary>Zeitpunkt des letzten Übergangs (BitLocker für einen Neustart angehalten).</summary>
        public DateTime? TransitionUtc { get; set; }
        /// <summary>Messwerte haben sich geändert, BitLocker wurde aber noch nicht erfolgreich angehalten → in jedem Durchlauf erneut versuchen.</summary>
        public bool TransitionRequired { get; set; }
        public string TransitionNotice { get; set; }
        /// <summary>Notabschaltung per "pba remove" – keine Neuinstallation, bis der Server die PBA einmal deaktiviert.</summary>
        public bool LocalOverrideDisabled { get; set; }
        public bool LastConfigEnabled { get; set; }

        public static PbaState Load()
        {
            try
            {
                if (File.Exists(PbaManager.StateFile))
                {
                    var s = Json.Deserialize<PbaState>(File.ReadAllText(PbaManager.StateFile));
                    if (s != null) return s;
                }
            }
            catch (Exception ex)
            {
                Log.Error("pba.json konnte nicht gelesen werden", ex);
            }
            return new PbaState();
        }
    }

    /// <summary>Firmware-Typ, Secure-Boot-Zustand, letzter Systemstart.</summary>
    public class FirmwareInfo
    {
        public bool Uefi { get; private set; }
        public bool SecureBoot { get; private set; }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFirmwareType(out uint firmwareType);

        public static FirmwareInfo Detect()
        {
            var fi = new FirmwareInfo();
            try
            {
                uint type;
                if (GetFirmwareType(out type)) fi.Uefi = type == 2; // FirmwareTypeUefi
            }
            catch (EntryPointNotFoundException)
            {
                fi.Uefi = ReadDword(@"SYSTEM\CurrentControlSet\Control", "PEFirmwareType") == 2;
            }
            catch (DllNotFoundException)
            {
                fi.Uefi = false;
            }
            fi.SecureBoot = ReadDword(@"SYSTEM\CurrentControlSet\Control\SecureBoot\State", "UEFISecureBootEnabled") == 1;
            return fi;
        }

        private static int ReadDword(string path, string name)
        {
            try
            {
                using (var key = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64).OpenSubKey(path))
                {
                    var v = key == null ? null : key.GetValue(name);
                    return v == null ? -1 : Convert.ToInt32(v);
                }
            }
            catch
            {
                return -1;
            }
        }

        public static DateTime? LastBootUtc()
        {
            try
            {
                using (var searcher = new ManagementObjectSearcher("SELECT LastBootUpTime FROM Win32_OperatingSystem"))
                using (var results = searcher.Get())
                {
                    foreach (ManagementObject mo in results)
                    {
                        using (mo)
                        {
                            var s = mo["LastBootUpTime"] as string;
                            if (!string.IsNullOrEmpty(s)) return ManagementDateTimeConverter.ToDateTime(s).ToUniversalTime();
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Letzter Systemstart nicht ermittelbar: " + ex.Message);
            }
            return null;
        }
    }

    /// <summary>Zugriff auf die EFI-Systempartition über einen temporären Laufwerksbuchstaben (mountvol /S).</summary>
    public sealed class EspAccess : IDisposable
    {
        public string Root { get; private set; }
        private readonly bool _mountedByUs;

        private EspAccess(string root, bool mountedByUs)
        {
            Root = root;
            _mountedByUs = mountedByUs;
        }

        public string Path(string espRelative)
        {
            return System.IO.Path.Combine(Root, espRelative.TrimStart('\\'));
        }

        public static EspAccess Open()
        {
            // Bereits eingehängt (z.B. von einem Administrator)?
            var existing = FindMountedEsp();
            if (existing != null) return new EspAccess(existing, false);

            var used = new HashSet<char>(Directory.GetLogicalDrives().Select(d => char.ToUpperInvariant(d[0])));
            char letter = '\0';
            for (char c = 'Z'; c >= 'G'; c--)
            {
                if (!used.Contains(c)) { letter = c; break; }
            }
            if (letter == '\0') throw new IOException("Kein freier Laufwerksbuchstabe zum Einhängen der EFI-Systempartition");

            var r = ProcessRunner.Run(AgentPaths.System32("mountvol.exe"), letter + ": /S", TimeSpan.FromSeconds(60),
                CancellationToken.None, null, ProcessRunner.OemEncoding);
            var root = letter + ":\\";
            if (r.ExitCode != 0 || !Directory.Exists(System.IO.Path.Combine(root, "EFI")))
            {
                if (r.ExitCode == 0) Unmount(letter);
                throw new IOException("EFI-Systempartition konnte nicht eingehängt werden (mountvol " + r.ExitCode + "): " + (r.Output ?? "").Trim());
            }
            return new EspAccess(root, true);
        }

        private static string FindMountedEsp()
        {
            try
            {
                foreach (var d in DriveInfo.GetDrives())
                {
                    try
                    {
                        if (!d.IsReady || d.DriveType != DriveType.Fixed) continue;
                        if (!string.Equals(d.DriveFormat, "FAT32", StringComparison.OrdinalIgnoreCase)) continue;
                        if (File.Exists(System.IO.Path.Combine(d.RootDirectory.FullName, @"EFI\Microsoft\Boot\bootmgfw.efi")))
                            return d.RootDirectory.FullName;
                    }
                    catch
                    {
                        // Laufwerk nicht lesbar
                    }
                }
            }
            catch
            {
                // ignorieren
            }
            return null;
        }

        private static void Unmount(char letter)
        {
            try
            {
                var r = ProcessRunner.Run(AgentPaths.System32("mountvol.exe"), letter + ": /D", TimeSpan.FromSeconds(60),
                    CancellationToken.None, null, ProcessRunner.OemEncoding);
                if (r.ExitCode != 0) Log.Warn("EFI-Systempartition konnte nicht ausgehängt werden (" + letter + ":): " + (r.Output ?? "").Trim());
            }
            catch (Exception ex)
            {
                Log.Warn("mountvol /D fehlgeschlagen: " + ex.Message);
            }
        }

        public void Dispose()
        {
            if (_mountedByUs) Unmount(Root[0]);
        }
    }

    /// <summary>Schreiben auf die (FAT32-)EFI-Partition: erst temporäre Datei, dann ersetzen.</summary>
    public static class EspFile
    {
        public static void Write(string path, byte[] content)
        {
            var tmp = path + ".new";
            File.WriteAllBytes(tmp, content);
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, null);
                    return;
                }
                catch (Exception)
                {
                    // FAT32: ReplaceFile nicht immer möglich → löschen + umbenennen
                    File.Delete(path);
                }
            }
            File.Move(tmp, path);
        }
    }

    /// <summary>Lesen/Ändern der Firmware-Booteinträge über bcdedit (Ausgabe ist lokalisiert → nur GUIDs und Pfade auswerten).</summary>
    public class BcdFirmware
    {
        private static readonly Regex GuidRegex = new Regex(@"\{[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}\}", RegexOptions.Compiled);
        private const string FwBootMgrId = "{A5A30FA2-3D06-4E9F-B5F4-A01DF9D1FCFF}";

        private readonly List<List<string>> _blocks = new List<List<string>>();

        /// <summary>Erste Kennung in der Firmware-Bootreihenfolge (displayorder von {fwbootmgr}).</summary>
        public string FirstInDisplayOrder { get; private set; }
        public List<string> DisplayOrder { get; private set; }

        public static BcdFirmware Read()
        {
            var output = Run("/enum firmware /v");
            var bcd = new BcdFirmware { DisplayOrder = new List<string>() };
            var current = new List<string>();
            foreach (var raw in output.Replace("\r", "").Split('\n'))
            {
                if (raw.Trim().Length == 0)
                {
                    if (current.Count > 0) bcd._blocks.Add(current);
                    current = new List<string>();
                    continue;
                }
                current.Add(raw);
            }
            if (current.Count > 0) bcd._blocks.Add(current);

            var fw = bcd._blocks.FirstOrDefault(b => string.Equals(FirstGuid(b), FwBootMgrId, StringComparison.OrdinalIgnoreCase));
            if (fw != null) bcd.DisplayOrder = ParseDisplayOrder(fw);
            bcd.FirstInDisplayOrder = bcd.DisplayOrder.FirstOrDefault();
            return bcd;
        }

        private static string FirstGuid(List<string> block)
        {
            foreach (var line in block)
            {
                var m = GuidRegex.Match(line);
                if (m.Success) return m.Value.ToUpperInvariant();
            }
            return null;
        }

        /// <summary>
        /// displayorder: Zeile mit dem Elementnamen "displayorder" plus eingerückte Folgezeilen mit je einer GUID.
        /// Fallback (falls der Elementname lokalisiert ist): die erste GUID-Liste nach der eigenen Kennung.
        /// </summary>
        private static List<string> ParseDisplayOrder(List<string> block)
        {
            var result = new List<string>();
            int start = -1;
            for (int i = 0; i < block.Count; i++)
            {
                if (block[i].TrimStart().StartsWith("displayorder", StringComparison.OrdinalIgnoreCase)) { start = i; break; }
            }
            if (start < 0)
            {
                for (int i = 0; i < block.Count; i++)
                {
                    var m = GuidRegex.Match(block[i]);
                    if (m.Success && !string.Equals(m.Value, FwBootMgrId, StringComparison.OrdinalIgnoreCase)) { start = i; break; }
                }
            }
            if (start < 0) return result;

            var first = GuidRegex.Match(block[start]);
            if (first.Success) result.Add(first.Value.ToUpperInvariant());
            for (int i = start + 1; i < block.Count; i++)
            {
                var line = block[i];
                // Folgezeilen sind eingerückt und enthalten nur die GUID
                if (line.Length == 0 || !char.IsWhiteSpace(line[0])) break;
                var m = GuidRegex.Match(line);
                if (!m.Success || line.Trim() != m.Value) break;
                result.Add(m.Value.ToUpperInvariant());
            }
            return result;
        }

        /// <summary>Kennungen aller Firmware-Einträge, deren path-Element auf die angegebene Datei zeigt.</summary>
        public List<string> EntriesWithPath(string espPath)
        {
            var list = new List<string>();
            foreach (var b in _blocks)
            {
                if (!b.Any(l => l.IndexOf(espPath, StringComparison.OrdinalIgnoreCase) >= 0)) continue;
                var id = FirstGuid(b);
                if (id != null && !string.Equals(id, FwBootMgrId, StringComparison.OrdinalIgnoreCase) && !list.Contains(id)) list.Add(id);
            }
            return list;
        }

        public static string Run(string arguments, bool allowFail = false)
        {
            var r = ProcessRunner.Run(AgentPaths.System32("bcdedit.exe"), arguments, TimeSpan.FromSeconds(60),
                CancellationToken.None, null, ProcessRunner.OemEncoding);
            if (!r.Started) throw new InvalidOperationException("bcdedit konnte nicht gestartet werden: " + r.StartError);
            if (r.ExitCode != 0 && !allowFail)
                throw new InvalidOperationException("bcdedit " + arguments + " fehlgeschlagen (" + r.ExitCode + "): " + (r.Output ?? "").Trim());
            return r.Output ?? string.Empty;
        }
    }
}
