using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Bente24.Shared.Api;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Agent.Encryption
{
    /// <summary>
    /// Bibi Endpoint Protection – Festplattenverschlüsselung.
    /// Setzt die BitLocker-Richtlinie (TPM + Pre-Boot-PIN) durch, sichert Wiederherstellungsschlüssel auf dem Server
    /// und verarbeitet Befehle (PIN setzen, Schlüssel rotieren, Schutz anhalten).
    ///
    /// Grundregeln:
    ///  * Es wird nie verschlüsselt, bevor der Server die Sicherung des Wiederherstellungsschlüssels bestätigt hat.
    ///  * Es wird nie entschlüsselt und nie das letzte Wiederherstellungskennwort entfernt.
    ///  * Die PIN wird nie protokolliert oder auf die Festplatte geschrieben.
    /// </summary>
    public class BitLockerManager
    {
        private static readonly TimeSpan NormalInterval = TimeSpan.FromMinutes(5);
        private static readonly TimeSpan BusyInterval = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(30);
        private static readonly TimeSpan PinReminderInterval = TimeSpan.FromHours(8);
        private static readonly TimeSpan SuspendWindow = TimeSpan.FromHours(24);
        private static readonly TimeSpan FullEscrowInterval = TimeSpan.FromHours(24);
        private static readonly TimeSpan ReAckInterval = TimeSpan.FromMinutes(10);

        private readonly Func<AgentApiClient> _client;
        private readonly Func<string> _deviceId;
        private readonly Action<AgentEncryptionAckRequest> _ack;
        private readonly object _cycleSync = new object();
        private readonly object _instSync = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private readonly Dictionary<string, DateTime> _reAcked = new Dictionary<string, DateTime>();

        private AgentEncryptionInstructions _instructions;
        private string _instructionsKey;
        private EncryptionState _state;
        private readonly PbaManager _pba;
        private Thread _thread;
        private CancellationToken _ct;
        private string _lastReportHash;
        private DateTime _lastReportUtc = DateTime.MinValue;
        private bool _reportEndpointMissingLogged;
        private bool _busy;

        public static string StateFile
        {
            get { return Path.Combine(AgentPaths.DataDir, "encryption.json"); }
        }

        public BitLockerManager(Func<AgentApiClient> client, Func<string> deviceId, Action<AgentEncryptionAckRequest> ack)
        {
            _client = client;
            _deviceId = deviceId;
            _ack = ack ?? (a => { });
            _state = EncryptionState.Load();
            _pba = new PbaManager(vol => vol != null && EnsureRecoveryEscrowed(vol, true), () =>
            {
                _state.SuspendRequestedUtc = DateTime.UtcNow;
                SaveState();
            });
        }

        public void Start(CancellationToken ct)
        {
            _ct = ct;
            _thread = new Thread(Loop) { IsBackground = true, Name = "Bente24-BitLocker" };
            _thread.Start();
        }

        public void Stop()
        {
            _wake.Set();
            if (_thread != null) _thread.Join(TimeSpan.FromSeconds(20));
        }

        /// <summary>Wird nach jedem Heartbeat aufgerufen. Neue Richtlinie/Befehle lösen sofort einen Durchlauf aus.</summary>
        public void UpdateInstructions(AgentEncryptionInstructions inst)
        {
            if (inst == null) return;
            var key = Json.Serialize(new
            {
                inst.Policy,
                inst.Exempt,
                Pin = inst.PinChange != null ? inst.PinChange.RequestId : null,
                inst.RotateRecoveryKeyRequestId,
                inst.SuspendRequestId,
                PbaEnabled = inst.Pba != null && inst.Pba.Enabled,
                PbaVersion = inst.Pba != null ? inst.Pba.ConfigVersion : null
            });
            bool changed;
            lock (_instSync)
            {
                changed = key != _instructionsKey;
                _instructions = inst;
                _instructionsKey = key;
            }
            if (changed) _wake.Set();
        }

        private AgentEncryptionInstructions Instructions
        {
            get { lock (_instSync) return _instructions; }
        }

        // ------------------------------------------------------------------ Schleife

        private void Loop()
        {
            // Registrierung/ersten Heartbeat abwarten
            WaitHandle.WaitAny(new[] { _ct.WaitHandle, _wake }, TimeSpan.FromSeconds(30));
            while (!_ct.IsCancellationRequested)
            {
                try
                {
                    if (_client() != null) RunCycle();
                }
                catch (Exception ex)
                {
                    Log.Error("BitLocker-Durchlauf fehlgeschlagen", ex);
                }
                var wait = _client() == null ? TimeSpan.FromSeconds(30) : (_busy ? BusyInterval : NormalInterval);
                WaitHandle.WaitAny(new[] { _ct.WaitHandle, _wake }, wait);
            }
        }

        /// <summary>Ein vollständiger Durchlauf: Status erfassen, Befehle ausführen, Richtlinie durchsetzen, Status melden.</summary>
        public void RunCycle()
        {
            lock (_cycleSync)
            {
                _pba.Reload();
                var deviceId = _deviceId();
                if (!string.IsNullOrEmpty(deviceId) && _state.DeviceId != deviceId)
                {
                    // Neues Gerät am Server (Neuregistrierung) → alle Schlüssel erneut sichern
                    _state.DeviceId = deviceId;
                    _state.EscrowedKeyIds.Clear();
                    _state.LastFullEscrowUtc = null;
                    SaveState();
                }

                var inst = Instructions;
                string error = null;
                var availability = BitLockerWmi.CheckAvailability();
                PbaStatus pbaStatus = null;

                if (availability == null && inst != null)
                {
                    var policy = inst.Policy ?? new EncryptionPolicy();
                    bool enforce = policy.Enabled && !inst.Exempt;
                    try
                    {
                        if (enforce) BitLockerPolicyWriter.Apply(policy);
                    }
                    catch (Exception ex)
                    {
                        error = Append(error, "Richtlinie konnte nicht gesetzt werden: " + ex.Message);
                        Log.Error("BitLocker-Richtlinie konnte nicht gesetzt werden", ex);
                    }

                    var tpm = BitLockerWmi.GetTpm();
                    // Bibi PBA ersetzt die BitLocker-PIN (eine einzige Entscheidung für alle PIN-Pfade)
                    bool pbaMode = _pba.PbaActiveOrPending(inst.Pba, tpm);
                    List<EncryptableVolume> volumes = null;
                    try
                    {
                        volumes = BitLockerWmi.GetVolumes();
                        var os = volumes.FirstOrDefault(v => v.Kind == VolumeKind.OperatingSystem);

                        error = Append(error, Safe("PIN setzen", () => HandlePinChange(inst, policy, enforce, os, tpm, pbaMode)));
                        error = Append(error, Safe("Schlüssel rotieren", () => HandleRotate(inst, os)));
                        error = Append(error, Safe("Schutz anhalten", () => HandleSuspend(inst, os)));

                        if (enforce)
                        {
                            error = Append(error, Safe("Systemlaufwerk", () => EnforceOsVolume(os, policy, tpm, inst, pbaMode)));
                            error = Append(error, Safe("Datenlaufwerke", () => EnforceFixedVolumes(volumes, os, policy)));
                        }
                        else if (os != null)
                        {
                            // Auch ohne Richtlinie: vorhandene Schlüssel sichern (z.B. manuell aktiviertes BitLocker)
                            error = Append(error, Safe("Schlüsselsicherung", () => EnsureEscrowedIfProtected(os)));
                        }

                        // Bibi PBA (Pilot) – nach der Verschlüsselungslogik, damit ein frisch verschlüsseltes Laufwerk direkt übernommen wird
                        try
                        {
                            pbaStatus = _pba.Process(inst.Pba, os, tpm, null);
                        }
                        catch (Exception ex)
                        {
                            error = Append(error, "Bibi PBA: " + ex.Message);
                            Log.Error("Bibi PBA fehlgeschlagen", ex);
                        }
                    }
                    catch (Exception ex)
                    {
                        error = Append(error, ex.Message);
                        Log.Error("BitLocker-Volumes konnten nicht abgefragt werden", ex);
                    }
                    finally
                    {
                        if (volumes != null) foreach (var v in volumes) v.Dispose();
                    }
                }

                if (availability != null && inst != null)
                {
                    // Befehle auf Geräten ohne BitLocker sofort negativ quittieren, statt sie ewig offen zu lassen
                    if (inst.PinChange != null && !string.IsNullOrEmpty(inst.PinChange.RequestId) &&
                        !AlreadyProcessed(inst.PinChange.RequestId, EncryptionCommandKind.SetPin))
                        CompleteCommand(inst.PinChange.RequestId, EncryptionCommandKind.SetPin, false, availability);
                    if (!string.IsNullOrEmpty(inst.RotateRecoveryKeyRequestId) &&
                        !AlreadyProcessed(inst.RotateRecoveryKeyRequestId, EncryptionCommandKind.RotateRecoveryKey))
                        CompleteCommand(inst.RotateRecoveryKeyRequestId, EncryptionCommandKind.RotateRecoveryKey, false, availability);
                    if (!string.IsNullOrEmpty(inst.SuspendRequestId) &&
                        !AlreadyProcessed(inst.SuspendRequestId, EncryptionCommandKind.Suspend))
                        CompleteCommand(inst.SuspendRequestId, EncryptionCommandKind.Suspend, false, availability);
                }

                if (availability != null && inst != null)
                {
                    try { pbaStatus = _pba.Process(inst.Pba, null, BitLockerWmi.GetTpm(), availability); }
                    catch (Exception ex) { Log.Error("Bibi PBA fehlgeschlagen", ex); }
                }

                var status = CollectStatus(availability);
                status.LastError = error;
                status.Pba = pbaStatus ?? _pba.LastStatus;
                _busy = status.Volumes.Any(v => v.ConversionStatus == VolumeConversionStatus.EncryptionInProgress ||
                                                v.ConversionStatus == VolumeConversionStatus.DecryptionInProgress);
                Report(status);
            }
        }

        private static string Append(string existing, string add)
        {
            if (string.IsNullOrEmpty(add)) return existing;
            return string.IsNullOrEmpty(existing) ? add : existing + " | " + add;
        }

        private static string Safe(string step, Action action)
        {
            try
            {
                action();
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("BitLocker (" + step + "): " + ex.Message);
                return step + ": " + ex.Message;
            }
        }

        // ------------------------------------------------------------------ Status

        /// <summary>Kommandozeile: Status inkl. Bibi PBA.</summary>
        public static DeviceEncryptionStatus CollectStatusWithPba()
        {
            var s = CollectStatus();
            try { s.Pba = PbaManager.DetectForCli(); }
            catch (Exception ex) { Log.Warn("PBA-Status nicht ermittelbar: " + ex.Message); }
            return s;
        }

        public static DeviceEncryptionStatus CollectStatus(string availability = "")
        {
            if (availability == "") availability = BitLockerWmi.CheckAvailability();
            var status = new DeviceEncryptionStatus { ReportedUtc = DateTime.UtcNow };
            var tpm = BitLockerWmi.GetTpm();
            status.TpmPresent = tpm.Present;
            status.TpmReady = tpm.Ready;
            status.TpmVersion = tpm.Version;

            if (availability != null)
            {
                status.BitLockerAvailable = false;
                status.UnavailableReason = availability;
                return status;
            }

            status.BitLockerAvailable = true;
            List<EncryptableVolume> volumes = null;
            try
            {
                volumes = BitLockerWmi.GetVolumes();
                foreach (var v in volumes)
                {
                    if (string.IsNullOrEmpty(v.DriveLetter) && v.Kind != VolumeKind.OperatingSystem) continue;
                    status.Volumes.Add(Describe(v));
                }
            }
            catch (Exception ex)
            {
                status.LastError = "Volumes konnten nicht abgefragt werden: " + ex.Message;
            }
            finally
            {
                if (volumes != null) foreach (var v in volumes) v.Dispose();
            }
            status.Volumes = status.Volumes.OrderBy(v => v.Kind).ThenBy(v => v.MountPoint).ToList();
            return status;
        }

        private static VolumeEncryptionInfo Describe(EncryptableVolume v)
        {
            var info = new VolumeEncryptionInfo
            {
                MountPoint = v.Name,
                VolumeId = v.VolumeId,
                Kind = v.Kind,
                SizeBytes = v.SizeBytes(),
                ConversionStatus = VolumeConversionStatus.Unknown
            };
            try
            {
                VolumeConversionStatus cs;
                int pct;
                v.GetConversionStatus(out cs, out pct);
                info.ConversionStatus = cs;
                info.EncryptionPercentage = pct;
            }
            catch (Exception ex)
            {
                Log.Warn("Konvertierungsstatus " + v.Name + ": " + ex.Message);
            }
            try { info.ProtectionOn = v.GetProtectionStatus() == 1; }
            catch (Exception ex) { Log.Warn("Schutzstatus " + v.Name + ": " + ex.Message); }
            try { info.EncryptionMethod = BitLockerWmi.MethodName(v.GetEncryptionMethod()); }
            catch (Exception) { info.EncryptionMethod = null; }
            try
            {
                foreach (var p in v.GetKeyProtectors())
                {
                    info.KeyProtectors.Add(KeyProtectorTypes.Name(p.Type));
                    if (p.Type == KeyProtectorTypes.NumericalPassword) info.RecoveryProtectorIds.Add(p.Id);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Schlüsselschutzvorrichtungen " + v.Name + ": " + ex.Message);
            }
            if (v.Kind != VolumeKind.OperatingSystem && info.ConversionStatus != VolumeConversionStatus.FullyDecrypted)
            {
                try { info.AutoUnlock = v.IsAutoUnlockEnabled(); }
                catch (Exception) { info.AutoUnlock = false; }
            }
            return info;
        }

        private void Report(DeviceEncryptionStatus status)
        {
            var copy = Json.Clone(status);
            copy.ReportedUtc = default(DateTime);
            var hash = Hashing.Sha256String(Json.Serialize(copy));
            if (hash == _lastReportHash && DateTime.UtcNow - _lastReportUtc < ReportInterval) return;

            var client = _client();
            if (client == null) return;
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                    client.ReportEncryptionStatusAsync(status, cts.Token).GetAwaiter().GetResult();
                _lastReportHash = hash;
                _lastReportUtc = DateTime.UtcNow;
            }
            catch (ApiException ex) when ((int)ex.StatusCode == 404)
            {
                if (!_reportEndpointMissingLogged)
                {
                    _reportEndpointMissingLogged = true;
                    Log.Warn("Server unterstützt keine Verschlüsselungsmeldungen (404) – Server aktualisieren?");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("BitLocker-Status konnte nicht gemeldet werden: " + ex.Message);
            }
        }

        // ------------------------------------------------------------------ Schlüsselsicherung

        /// <summary>
        /// Stellt sicher, dass das Volume mindestens ein Wiederherstellungskennwort hat und alle auf dem Server gesichert sind.
        /// Rückgabe false = Sicherung (noch) nicht bestätigt → keine riskanten Schritte ausführen.
        /// </summary>
        private bool EnsureRecoveryEscrowed(EncryptableVolume vol, bool addIfMissing)
        {
            var ids = vol.GetKeyProtectorIds(KeyProtectorTypes.NumericalPassword);
            if (ids.Count == 0)
            {
                if (!addIfMissing) return true;
                var id = vol.AddRecoveryPassword();
                Log.Info("Wiederherstellungskennwort für " + vol.Name + " erstellt (Key-ID " + id + ").");
                ids.Add(id);
            }

            bool fullDue = !_state.LastFullEscrowUtc.HasValue || DateTime.UtcNow - _state.LastFullEscrowUtc.Value > FullEscrowInterval;
            var toEscrow = fullDue ? ids : ids.Where(i => !_state.EscrowedKeyIds.Contains(i, StringComparer.OrdinalIgnoreCase)).ToList();
            if (toEscrow.Count == 0) return true;
            return Escrow(vol, toEscrow, fullDue);
        }

        private bool Escrow(EncryptableVolume vol, List<string> keyIds, bool markFull)
        {
            var client = _client();
            if (client == null) return false;
            var req = new AgentRecoveryKeyEscrowRequest();
            foreach (var id in keyIds)
            {
                req.Keys.Add(new AgentRecoveryKey
                {
                    MountPoint = vol.Name,
                    VolumeId = vol.VolumeId,
                    KeyId = id,
                    RecoveryPassword = vol.GetNumericalPassword(id)
                });
            }
            try
            {
                using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60)))
                    client.EscrowRecoveryKeysAsync(req, cts.Token).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                Log.Warn("Wiederherstellungsschlüssel für " + vol.Name + " konnten nicht gesichert werden: " + ex.Message);
                return false;
            }
            foreach (var id in keyIds)
                if (!_state.EscrowedKeyIds.Contains(id, StringComparer.OrdinalIgnoreCase)) _state.EscrowedKeyIds.Add(id);
            if (markFull) _state.LastFullEscrowUtc = DateTime.UtcNow;
            SaveState();
            Log.Info(keyIds.Count + " Wiederherstellungsschlüssel für " + vol.Name + " auf dem Server gesichert.");
            return true;
        }

        private void EnsureEscrowedIfProtected(EncryptableVolume os)
        {
            VolumeConversionStatus cs;
            int pct;
            os.GetConversionStatus(out cs, out pct);
            if (cs == VolumeConversionStatus.FullyDecrypted) return;
            if (!EnsureRecoveryEscrowed(os, false))
                throw new BitLockerException("Wiederherstellungsschlüssel konnten nicht auf dem Server gesichert werden");
        }

        // ------------------------------------------------------------------ Systemlaufwerk

        private void EnforceOsVolume(EncryptableVolume os, EncryptionPolicy policy, TpmInfo tpm, AgentEncryptionInstructions inst, bool pbaMode)
        {
            if (os == null) throw new BitLockerException("Systemlaufwerk wurde nicht gefunden");

            VolumeConversionStatus cs;
            int pct;
            os.GetConversionStatus(out cs, out pct);
            var protectors = os.GetKeyProtectors();
            bool hasTpmBased = protectors.Any(p => KeyProtectorTypes.IsTpmBased(p.Type));
            bool hasTpmPin = protectors.Any(p => p.Type == KeyProtectorTypes.TpmPin || p.Type == KeyProtectorTypes.TpmPinStartupKey);
            int protection = os.GetProtectionStatus();

            // Geräteverschlüsselung "wartet auf Aktivierung": verschlüsselt mit Klartextschlüssel, ohne TPM-Schutz
            bool waitingForActivation = (cs == VolumeConversionStatus.FullyEncrypted || cs == VolumeConversionStatus.EncryptionInProgress ||
                                         cs == VolumeConversionStatus.EncryptionPaused) && protection == 0 && !hasTpmBased;

            if (cs == VolumeConversionStatus.FullyDecrypted || waitingForActivation)
            {
                if (!tpm.Present || !tpm.Ready)
                    throw new BitLockerException("TPM nicht bereit/aktiviert – bitte im BIOS/UEFI aktivieren (" + (tpm.Problem ?? "unbekannt") + ")");

                if (!EnsureRecoveryEscrowed(os, true))
                    throw new BitLockerException("Wiederherstellungsschlüssel konnte nicht auf dem Server gesichert werden – Verschlüsselung wird nicht gestartet");

                if (!hasTpmBased)
                {
                    hasTpmPin = AddTpmProtector(os, PendingPin(inst), pbaMode);
                }

                if (cs == VolumeConversionStatus.FullyDecrypted)
                {
                    os.Encrypt(policy.Method, policy.UsedSpaceOnly);
                    Log.Info("Verschlüsselung von " + os.Name + " gestartet (" + policy.Method + (policy.UsedSpaceOnly ? ", nur belegter Speicher" : "") + ").");
                    UserNotifier.Notify("Ihr Gerät wird jetzt mit BitLocker verschlüsselt. Sie können normal weiterarbeiten.");
                }
                else
                {
                    os.EnableKeyProtectors();
                    Log.Info("Geräteverschlüsselung von " + os.Name + " aktiviert (Schutzvorrichtungen eingeschaltet).");
                }
                RemindPin(policy, hasTpmPin, inst, pbaMode);
                return;
            }

            if (cs == VolumeConversionStatus.DecryptionInProgress || cs == VolumeConversionStatus.DecryptionPaused)
            {
                // Jemand entschlüsselt manuell – nicht dagegen arbeiten; nach Abschluss wird neu verschlüsselt.
                Log.Warn(os.Name + " wird gerade entschlüsselt – Richtlinie wird nach Abschluss erneut angewendet.");
                return;
            }

            // Verschlüsselt oder in Arbeit
            if (!EnsureRecoveryEscrowed(os, true))
                throw new BitLockerException("Wiederherstellungsschlüssel konnte nicht auf dem Server gesichert werden");

            if (!hasTpmBased)
            {
                if (tpm.Present && tpm.Ready)
                {
                    hasTpmPin = AddTpmProtector(os, PendingPin(inst), pbaMode);
                    hasTpmBased = true;
                }
                else
                {
                    throw new BitLockerException("Kein TPM-Schutz vorhanden und TPM nicht bereit (" + (tpm.Problem ?? "unbekannt") + ")");
                }
            }

            if (protection == 0 && cs == VolumeConversionStatus.FullyEncrypted && hasTpmBased)
            {
                // Während eines PBA-Übergangs niemals manuell fortsetzen: sonst würde der TPM-Schutz an die Messwerte
                // des aktuellen Starts (ohne bzw. mit alter PBA-Konfiguration) gebunden → Wiederherstellung beim nächsten Start.
                bool suspendedByUs = (_state.SuspendRequestedUtc.HasValue && DateTime.UtcNow - _state.SuspendRequestedUtc.Value < SuspendWindow) ||
                                     _pba.TransitionPending;
                if (!suspendedByUs)
                {
                    os.EnableKeyProtectors();
                    Log.Info("BitLocker-Schutz auf " + os.Name + " war angehalten und wurde wieder aktiviert.");
                }
            }

            RemindPin(policy, hasTpmPin, inst, pbaMode);
        }

        /// <summary>Fügt TPM+PIN (wenn eine PIN aussteht) oder TPM hinzu; bei Bibi PBA: TPM mit PBA-PCR-Profil. Rückgabe: TPM+PIN aktiv.</summary>
        private bool AddTpmProtector(EncryptableVolume os, AgentPinChange pin, bool pbaMode)
        {
            if (pbaMode)
            {
                var pbaId = os.AddTpm(PbaUsersFile.PcrProfile, "Bibi PBA");
                Log.Info("TPM-Schutz mit Bibi-PBA-Profil für " + os.Name + " hinzugefügt (" + pbaId + ").");
                return false;
            }
            if (pin != null && !string.IsNullOrEmpty(pin.Pin))
            {
                try
                {
                    var id = os.AddTpmAndPin(pin.Pin);
                    Log.Info("TPM+PIN-Schutz für " + os.Name + " hinzugefügt (" + id + ").");
                    CompleteCommand(pin.RequestId, EncryptionCommandKind.SetPin, true, "PIN gesetzt");
                    UserNotifier.Notify("Ihre BitLocker-PIN wurde gesetzt und wird beim nächsten Start abgefragt.");
                    return true;
                }
                catch (BitLockerException ex)
                {
                    Log.Warn("TPM+PIN konnte nicht hinzugefügt werden: " + ex.Message + " – verwende TPM ohne PIN.");
                    CompleteCommand(pin.RequestId, EncryptionCommandKind.SetPin, false, "PIN konnte nicht gesetzt werden: " + ex.Message);
                }
            }
            var tpmId = os.AddTpm();
            Log.Info("TPM-Schutz für " + os.Name + " hinzugefügt (" + tpmId + ").");
            return false;
        }

        private AgentPinChange PendingPin(AgentEncryptionInstructions inst)
        {
            var pc = inst == null ? null : inst.PinChange;
            if (pc == null || string.IsNullOrEmpty(pc.RequestId) || string.IsNullOrEmpty(pc.Pin)) return null;
            if (_state.FindProcessed(pc.RequestId) != null) return null;
            return pc;
        }

        private void RemindPin(EncryptionPolicy policy, bool hasTpmPin, AgentEncryptionInstructions inst, bool pbaMode)
        {
            if (pbaMode || !policy.RequirePin || hasTpmPin || PendingPin(inst) != null) return;
            if (_state.LastPinReminderUtc.HasValue && DateTime.UtcNow - _state.LastPinReminderUtc.Value < PinReminderInterval) return;
            _state.LastPinReminderUtc = DateTime.UtcNow;
            SaveState();
            UserNotifier.Notify("Bitte legen Sie im Self-Service-Portal eine Pre-Boot-PIN für BitLocker fest.");
        }

        // ------------------------------------------------------------------ Datenlaufwerke

        private void EnforceFixedVolumes(List<EncryptableVolume> volumes, EncryptableVolume os, EncryptionPolicy policy)
        {
            if (!policy.EncryptFixedDataDrives || os == null) return;

            VolumeConversionStatus osCs;
            int osPct;
            os.GetConversionStatus(out osCs, out osPct);
            // Automatische Entsperrung setzt ein geschütztes, vollständig verschlüsseltes Systemlaufwerk voraus
            if (osCs != VolumeConversionStatus.FullyEncrypted || os.GetProtectionStatus() != 1) return;

            var errors = new List<string>();
            foreach (var v in volumes.Where(x => x.Kind == VolumeKind.FixedData && !string.IsNullOrEmpty(x.DriveLetter)))
            {
                try
                {
                    // 2 = Schutzstatus unbekannt → Laufwerk gesperrt (z.B. fremder verschlüsselter Datenträger): nicht anfassen
                    if (v.GetProtectionStatus() == 2) continue;

                    VolumeConversionStatus cs;
                    int pct;
                    v.GetConversionStatus(out cs, out pct);
                    if (cs == VolumeConversionStatus.DecryptionInProgress || cs == VolumeConversionStatus.DecryptionPaused) continue;

                    if (!EnsureRecoveryEscrowed(v, true))
                    {
                        errors.Add(v.Name + ": Wiederherstellungsschlüssel nicht gesichert");
                        continue;
                    }

                    if (cs == VolumeConversionStatus.FullyDecrypted)
                    {
                        v.Encrypt(policy.Method, policy.UsedSpaceOnly);
                        Log.Info("Verschlüsselung von Datenlaufwerk " + v.Name + " gestartet.");
                    }
                    EnsureAutoUnlock(v);
                }
                catch (Exception ex)
                {
                    errors.Add(v.Name + ": " + ex.Message);
                    Log.Error("Datenlaufwerk " + v.Name + ": " + ex.Message);
                }
            }
            if (errors.Count > 0) throw new BitLockerException(string.Join("; ", errors));
        }

        private static void EnsureAutoUnlock(EncryptableVolume v)
        {
            try
            {
                if (v.IsAutoUnlockEnabled()) return;
            }
            catch (BitLockerException)
            {
                // z.B. noch nicht aktiviert – weiter unten versuchen
            }
            var id = v.AddExternalKey();
            try
            {
                v.EnableAutoUnlock(id);
                Log.Info("Automatische Entsperrung für " + v.Name + " aktiviert.");
            }
            catch
            {
                try { v.DeleteKeyProtector(id); }
                catch (Exception ex) { Log.Warn("Externer Schlüssel " + id + " konnte nicht entfernt werden: " + ex.Message); }
                throw;
            }
        }

        // ------------------------------------------------------------------ Befehle

        private bool AlreadyProcessed(string requestId, EncryptionCommandKind kind)
        {
            var done = _state.FindProcessed(requestId);
            if (done == null) return false;
            // Quittung erneut senden (Server schickt den Befehl, bis er die Quittung erhalten hat)
            DateTime last;
            if (!_reAcked.TryGetValue(requestId, out last) || DateTime.UtcNow - last > ReAckInterval)
            {
                _reAcked[requestId] = DateTime.UtcNow;
                _ack(new AgentEncryptionAckRequest { RequestId = requestId, Kind = kind, Success = done.Success, Message = done.Message });
            }
            return true;
        }

        private void CompleteCommand(string requestId, EncryptionCommandKind kind, bool success, string message)
        {
            _state.AddProcessed(new ProcessedCommand
            {
                RequestId = requestId,
                Kind = kind,
                Success = success,
                Message = message,
                Utc = DateTime.UtcNow
            });
            SaveState();
            _reAcked[requestId] = DateTime.UtcNow;
            _ack(new AgentEncryptionAckRequest { RequestId = requestId, Kind = kind, Success = success, Message = message });
            Log.Info("BitLocker-Befehl " + kind + " (" + requestId + "): " + (success ? "erfolgreich" : "fehlgeschlagen") + " – " + message);
        }

        private void HandlePinChange(AgentEncryptionInstructions inst, EncryptionPolicy policy, bool enforce, EncryptableVolume os, TpmInfo tpm, bool pbaMode)
        {
            var pc = inst.PinChange;
            if (pc == null || string.IsNullOrEmpty(pc.RequestId)) return;
            if (AlreadyProcessed(pc.RequestId, EncryptionCommandKind.SetPin)) return;
            if (pbaMode)
            {
                CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, false, "Gerät nutzt Bibi PBA – keine PIN erforderlich");
                return;
            }
            if (string.IsNullOrEmpty(pc.Pin))
            {
                CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, false, "Leere PIN");
                return;
            }
            if (os == null)
            {
                CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, false, "Systemlaufwerk nicht gefunden");
                return;
            }

            VolumeConversionStatus cs;
            int pct;
            os.GetConversionStatus(out cs, out pct);
            var protectors = os.GetKeyProtectors();
            var tpmBased = protectors.Where(p => KeyProtectorTypes.IsTpmBased(p.Type)).ToList();

            if (cs == VolumeConversionStatus.FullyDecrypted && tpmBased.Count == 0)
            {
                if (!enforce)
                    CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, false,
                        "BitLocker ist auf diesem Gerät nicht aktiv – die PIN kann erst bei aktivierter Verschlüsselung gesetzt werden.");
                // sonst: PIN bleibt im Speicher und wird beim Aktivieren verwendet (EnforceOsVolume)
                return;
            }

            if (!tpm.Present || !tpm.Ready)
                throw new BitLockerException("TPM nicht bereit – PIN kann nicht gesetzt werden (" + (tpm.Problem ?? "unbekannt") + ")");

            // Sicherheitsnetz: vor dem Entfernen des TPM-Schutzes muss ein gesichertes Wiederherstellungskennwort existieren
            if (!EnsureRecoveryEscrowed(os, true))
                throw new BitLockerException("Wiederherstellungsschlüssel nicht gesichert – PIN-Änderung zurückgestellt");

            // Pro Volume ist nur eine TPM-basierte Schutzvorrichtung erlaubt → alte entfernen, neue hinzufügen
            foreach (var p in tpmBased)
            {
                os.DeleteKeyProtector(p.Id);
                Log.Info("Alte TPM-Schutzvorrichtung " + p.Id + " (" + KeyProtectorTypes.Name(p.Type) + ") entfernt.");
            }

            try
            {
                var id = os.AddTpmAndPin(pc.Pin);
                Log.Info("TPM+PIN-Schutz für " + os.Name + " gesetzt (" + id + ").");
                CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, true, "PIN gesetzt");
                UserNotifier.Notify("Ihre BitLocker-PIN wurde gesetzt und wird beim nächsten Start abgefragt.");
            }
            catch (BitLockerException ex)
            {
                Log.Warn("TPM+PIN konnte nicht gesetzt werden: " + ex.Message + " – stelle TPM-Schutz wieder her.");
                string restore = null;
                try
                {
                    os.AddTpm();
                }
                catch (Exception rex)
                {
                    restore = rex.Message;
                    Log.Error("ACHTUNG: TPM-Schutz konnte nicht wiederhergestellt werden – beim nächsten Start wird der Wiederherstellungsschlüssel benötigt: " + rex.Message);
                }
                CompleteCommand(pc.RequestId, EncryptionCommandKind.SetPin, false, "PIN konnte nicht gesetzt werden: " + ex.Message +
                    (restore != null ? " (TPM-Schutz nicht wiederhergestellt: " + restore + ")" : ""));
            }
        }

        private void HandleRotate(AgentEncryptionInstructions inst, EncryptableVolume os)
        {
            var requestId = inst.RotateRecoveryKeyRequestId;
            if (string.IsNullOrEmpty(requestId)) return;
            if (AlreadyProcessed(requestId, EncryptionCommandKind.RotateRecoveryKey)) return;
            if (os == null)
            {
                CompleteCommand(requestId, EncryptionCommandKind.RotateRecoveryKey, false, "Systemlaufwerk nicht gefunden");
                return;
            }

            VolumeConversionStatus cs;
            int pct;
            os.GetConversionStatus(out cs, out pct);
            var oldIds = os.GetKeyProtectorIds(KeyProtectorTypes.NumericalPassword);
            if (cs == VolumeConversionStatus.FullyDecrypted && oldIds.Count == 0)
            {
                CompleteCommand(requestId, EncryptionCommandKind.RotateRecoveryKey, false, "Das Systemlaufwerk ist nicht verschlüsselt");
                return;
            }

            var newId = os.AddRecoveryPassword();
            if (!Escrow(os, new List<string> { newId }, false))
            {
                // Neuen Schlüssel wieder entfernen, damit kein ungesicherter Schlüssel existiert; nächster Versuch beim nächsten Durchlauf
                try { os.DeleteKeyProtector(newId); }
                catch (Exception ex) { Log.Warn("Ungesicherter neuer Schlüssel " + newId + " konnte nicht entfernt werden: " + ex.Message); }
                throw new BitLockerException("Neuer Wiederherstellungsschlüssel konnte nicht gesichert werden – Rotation wird wiederholt");
            }

            var failed = new List<string>();
            foreach (var old in oldIds.Where(i => !string.Equals(i, newId, StringComparison.OrdinalIgnoreCase)))
            {
                try
                {
                    os.DeleteKeyProtector(old);
                    _state.EscrowedKeyIds.RemoveAll(x => string.Equals(x, old, StringComparison.OrdinalIgnoreCase));
                }
                catch (Exception ex)
                {
                    failed.Add(old);
                    Log.Warn("Alter Wiederherstellungsschlüssel " + old + " konnte nicht entfernt werden: " + ex.Message);
                }
            }
            SaveState();
            var msg = "Neuer Wiederherstellungsschlüssel " + newId.Substring(0, Math.Min(9, newId.Length)) + "… aktiv";
            if (failed.Count > 0) msg += "; " + failed.Count + " alte(r) Schlüssel konnte(n) nicht entfernt werden";
            CompleteCommand(requestId, EncryptionCommandKind.RotateRecoveryKey, failed.Count == 0, msg);
            _lastReportHash = null; // Status sofort melden
        }

        private void HandleSuspend(AgentEncryptionInstructions inst, EncryptableVolume os)
        {
            var requestId = inst.SuspendRequestId;
            if (string.IsNullOrEmpty(requestId)) return;
            if (AlreadyProcessed(requestId, EncryptionCommandKind.Suspend)) return;
            if (os == null)
            {
                CompleteCommand(requestId, EncryptionCommandKind.Suspend, false, "Systemlaufwerk nicht gefunden");
                return;
            }
            if (os.GetProtectionStatus() != 1)
            {
                CompleteCommand(requestId, EncryptionCommandKind.Suspend, true, "BitLocker-Schutz war bereits angehalten");
                return;
            }
            os.DisableKeyProtectors(1);
            _state.SuspendRequestedUtc = DateTime.UtcNow;
            SaveState();
            CompleteCommand(requestId, EncryptionCommandKind.Suspend, true, "BitLocker bis zum nächsten Neustart angehalten");
            _lastReportHash = null;
        }

        // ------------------------------------------------------------------ Zustand

        private void SaveState()
        {
            try
            {
                AtomicFile.WriteAllText(StateFile, Json.Serialize(_state, true));
            }
            catch (Exception ex)
            {
                Log.Error("encryption.json konnte nicht geschrieben werden", ex);
            }
        }
    }

    /// <summary>Lokaler Zustand (nur IDs, nie Schlüssel oder PINs).</summary>
    public class EncryptionState
    {
        public string DeviceId { get; set; }
        public List<string> EscrowedKeyIds { get; set; } = new List<string>();
        public DateTime? LastFullEscrowUtc { get; set; }
        public List<ProcessedCommand> Processed { get; set; } = new List<ProcessedCommand>();
        public DateTime? SuspendRequestedUtc { get; set; }
        public DateTime? LastPinReminderUtc { get; set; }

        public ProcessedCommand FindProcessed(string requestId)
        {
            return Processed.FirstOrDefault(p => string.Equals(p.RequestId, requestId, StringComparison.Ordinal));
        }

        public void AddProcessed(ProcessedCommand cmd)
        {
            Processed.RemoveAll(p => p.RequestId == cmd.RequestId);
            Processed.Add(cmd);
            if (Processed.Count > 100) Processed.RemoveRange(0, Processed.Count - 100);
        }

        public static EncryptionState Load()
        {
            try
            {
                if (File.Exists(BitLockerManager.StateFile))
                {
                    var s = Json.Deserialize<EncryptionState>(File.ReadAllText(BitLockerManager.StateFile));
                    if (s != null)
                    {
                        if (s.EscrowedKeyIds == null) s.EscrowedKeyIds = new List<string>();
                        if (s.Processed == null) s.Processed = new List<ProcessedCommand>();
                        return s;
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("encryption.json konnte nicht gelesen werden", ex);
            }
            return new EncryptionState();
        }
    }

    public class ProcessedCommand
    {
        public string RequestId { get; set; }
        public EncryptionCommandKind Kind { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; }
        public DateTime Utc { get; set; }
    }
}
