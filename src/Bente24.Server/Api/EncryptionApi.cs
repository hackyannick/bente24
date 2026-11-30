using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using Bente24.Server.Data;
using Bente24.Server.Hosting;
using Bente24.Server.Http;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    /// <summary>
    /// Bibi Endpoint Protection – Festplattenverschlüsselung (BitLocker + Pre-Boot-PIN).
    /// Wiederherstellungsschlüssel-Escrow, Compliance-Bewertung, PIN-/Rotations-/Anhalte-Befehle, Portal-Selbstbedienung.
    /// </summary>
    public partial class ServerApp
    {
        private static readonly Regex RecoveryPasswordPattern = new Regex(@"^\d{6}(-\d{6}){7}$", RegexOptions.Compiled);
        private static readonly TimeSpan PinLifetime = TimeSpan.FromHours(24);
        private const int MaxRecoveryRetrievalsPerHour = 5;

        /// <summary>Benutzer → Zeitpunkte der letzten Schlüsselabrufe im Portal (Ratenbegrenzung, nur im Speicher).</summary>
        private readonly Dictionary<string, List<DateTime>> _recoveryRetrievals =
            new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);

        private void MapEncryptionRoutes()
        {
            // Agent
            _router.Post("/api/agent/encryption/status", AuthLevel.Agent, AgentEncryptionStatus);
            _router.Post("/api/agent/encryption/escrow", AuthLevel.Agent, AgentEscrowKeys);
            _router.Post("/api/agent/encryption/ack", AuthLevel.Agent, AgentEncryptionAck);

            // Administration
            _router.Get("/api/devices/{id}/recoverykeys", AuthLevel.Admin, AdminDeviceRecoveryKeys);
            _router.Get("/api/recoverykeys/search", AuthLevel.Admin, AdminSearchRecoveryKeys);
            _router.Post("/api/devices/{id}/encryption/rotate", AuthLevel.Admin, ctx => AdminEncryptionCommand(ctx, EncryptionCommandKind.RotateRecoveryKey));
            _router.Post("/api/devices/{id}/encryption/suspend", AuthLevel.Admin, ctx => AdminEncryptionCommand(ctx, EncryptionCommandKind.Suspend));

            // Portal
            _router.Get("/api/portal/encryption", AuthLevel.User, PortalEncryption);
            _router.Post("/api/portal/encryption/pin", AuthLevel.User, PortalSetPin);
            _router.Post("/api/portal/encryption/recoverykey", AuthLevel.User, PortalRecoveryKey);
        }

        // ==================================================================
        // Agent
        // ==================================================================

        private object AgentEncryptionStatus(RequestContext ctx)
        {
            var st = ctx.Body<DeviceEncryptionStatus>();
            var now = DateTime.UtcNow;
            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.AgentDeviceId);
                st.ReportedUtc = now;
                st.Volumes = st.Volumes ?? new List<VolumeEncryptionInfo>();
                foreach (var v in st.Volumes)
                {
                    v.KeyProtectors = v.KeyProtectors ?? new List<string>();
                    v.RecoveryProtectorIds = (v.RecoveryProtectorIds ?? new List<string>())
                        .Select(NormalizeKeyId).Where(k => k != null).Distinct().ToList();
                }

                // Schlüssel, die auf dem Gerät nicht mehr existieren, als ausgemustert markieren (bzw. reaktivieren)
                bool keysChanged = false;
                if (st.BitLockerAvailable && st.Volumes.Count > 0)
                {
                    var present = new HashSet<string>(st.Volumes.SelectMany(v => v.RecoveryProtectorIds), StringComparer.OrdinalIgnoreCase);
                    foreach (var k in _db.RecoveryKeys.Where(k => k.DeviceId == device.Id))
                    {
                        bool isPresent = present.Contains(k.KeyId);
                        if (!isPresent && !k.RetiredUtc.HasValue) { k.RetiredUtc = now; keysChanged = true; }
                        else if (isPresent && k.RetiredUtc.HasValue) { k.RetiredUtc = null; keysChanged = true; }
                    }
                }

                device.Encryption = st;
                device.LastSeenUtc = now;
                ApplyCompliance(device);
                if (keysChanged) _db.Save(N.RecoveryKeys);
                _db.Save(N.Devices);
                return new OkResponse();
            }
        }

        private object AgentEscrowKeys(RequestContext ctx)
        {
            var req = ctx.Body<AgentRecoveryKeyEscrowRequest>();
            var keys = req.Keys ?? new List<AgentRecoveryKey>();
            if (keys.Count == 0) throw HttpError.BadRequest("Keine Schlüssel übermittelt.");

            // Erst alles prüfen, dann speichern (alles oder nichts)
            var normalized = new List<KeyValuePair<AgentRecoveryKey, string>>();
            foreach (var k in keys)
            {
                var keyId = NormalizeKeyId(k.KeyId);
                if (keyId == null) throw HttpError.BadRequest("Ungültige Schlüssel-ID.");
                if (!IsValidRecoveryPassword(k.RecoveryPassword))
                    throw HttpError.BadRequest("Ungültiges Wiederherstellungskennwort für " + keyId + ".");
                normalized.Add(new KeyValuePair<AgentRecoveryKey, string>(k, keyId));
            }

            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.AgentDeviceId);
                var now = DateTime.UtcNow;
                int added = 0, updated = 0;
                foreach (var pair in normalized)
                {
                    var k = pair.Key;
                    var rec = _db.RecoveryKeys.FirstOrDefault(r => r.DeviceId == device.Id &&
                                                                   string.Equals(r.KeyId, pair.Value, StringComparison.OrdinalIgnoreCase));
                    if (rec == null)
                    {
                        rec = new RecoveryKeyRecord { Id = Ids.New(), DeviceId = device.Id, KeyId = pair.Value, CreatedUtc = now };
                        _db.RecoveryKeys.Add(rec);
                        added++;
                    }
                    else
                    {
                        updated++;
                    }
                    rec.DeviceName = device.Hostname;
                    rec.MountPoint = string.IsNullOrWhiteSpace(k.MountPoint) ? rec.MountPoint : k.MountPoint.Trim();
                    rec.VolumeId = string.IsNullOrWhiteSpace(k.VolumeId) ? rec.VolumeId : k.VolumeId.Trim();
                    rec.ProtectedPassword = _secrets.Protect(k.RecoveryPassword.Trim());
                    rec.RetiredUtc = null;
                }
                // Dauerhaft speichern, BEVOR mit 200 geantwortet wird – der Agent verschlüsselt erst danach.
                _db.Save(N.RecoveryKeys);
                if (device.Encryption != null)
                {
                    ApplyCompliance(device);
                    _db.Save(N.Devices);
                }
                _db.AddAudit("agent", "Wiederherstellungsschlüssel gesichert", device.Hostname,
                    added + " neu, " + updated + " aktualisiert: " + string.Join(", ", normalized.Select(p => ShortKeyId(p.Value))));
                Log.Info("Wiederherstellungsschlüssel gesichert für " + device.Hostname + " (" + normalized.Count + ")");
                return new OkResponse { Message = normalized.Count + " Schlüssel gesichert." };
            }
        }

        private object AgentEncryptionAck(RequestContext ctx)
        {
            var req = ctx.Body<AgentEncryptionAckRequest>();
            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.AgentDeviceId);
                EncryptionCommandState state;
                if (!_db.EncryptionCommands.TryGetValue(device.Id, out state) || string.IsNullOrEmpty(req.RequestId))
                    return new OkResponse { Message = "Kein offener Befehl." };

                string action = null;
                switch (req.Kind)
                {
                    case EncryptionCommandKind.SetPin:
                        if (state.PinRequestId == req.RequestId)
                        {
                            state.PinRequestId = null;
                            state.PendingPinProtected = null;
                            state.PinRequestedBy = null;
                            state.PinRequestedUtc = null;
                            action = req.Success ? "Pre-Boot-PIN gesetzt" : "Pre-Boot-PIN fehlgeschlagen";
                        }
                        break;
                    case EncryptionCommandKind.RotateRecoveryKey:
                        if (state.RotateRequestId == req.RequestId)
                        {
                            state.RotateRequestId = null;
                            state.RotateRequestedBy = null;
                            action = req.Success ? "Wiederherstellungsschlüssel rotiert" : "Schlüsselrotation fehlgeschlagen";
                        }
                        break;
                    case EncryptionCommandKind.Suspend:
                        if (state.SuspendRequestId == req.RequestId)
                        {
                            state.SuspendRequestId = null;
                            state.SuspendRequestedBy = null;
                            action = req.Success ? "BitLocker angehalten (1 Neustart)" : "Anhalten von BitLocker fehlgeschlagen";
                        }
                        break;
                }
                if (action == null) return new OkResponse { Message = "Befehl nicht (mehr) offen." };

                if (state.IsEmpty) _db.EncryptionCommands.Remove(device.Id);
                SyncPinPending(device);
                _db.Save(N.EncryptionCommands, N.Devices);
                _db.AddAudit("agent", action, device.Hostname, req.Message);
                return new OkResponse();
            }
        }

        /// <summary>Teil der Heartbeat-Antwort (innerhalb von lock (_db.Sync) aufrufen).</summary>
        private AgentEncryptionInstructions BuildEncryptionInstructions(Device device)
        {
            var policy = Json.Clone(EncryptionPolicyOrDefault());
            var instr = new AgentEncryptionInstructions { Policy = policy, Exempt = device.EncryptionExempt };

            EncryptionCommandState state;
            if (_db.EncryptionCommands.TryGetValue(device.Id, out state))
            {
                if (state.PinRequestId != null)
                {
                    if (state.PinRequestedUtc.HasValue && DateTime.UtcNow - state.PinRequestedUtc.Value > PinLifetime)
                    {
                        state.PinRequestId = null;
                        state.PendingPinProtected = null;
                        state.PinRequestedBy = null;
                        state.PinRequestedUtc = null;
                        if (state.IsEmpty) _db.EncryptionCommands.Remove(device.Id);
                        SyncPinPending(device);
                        _db.Save(N.EncryptionCommands);
                        _db.AddAudit("system", "Pre-Boot-PIN verworfen", device.Hostname, "Nicht innerhalb von 24 Stunden vom Agent übernommen.");
                    }
                    else
                    {
                        try
                        {
                            instr.PinChange = new AgentPinChange { RequestId = state.PinRequestId, Pin = _secrets.Unprotect(state.PendingPinProtected) };
                        }
                        catch (Exception ex)
                        {
                            Log.Error("Ausstehende PIN für " + device.Hostname + " konnte nicht entschlüsselt werden", ex);
                        }
                    }
                }
                instr.RotateRecoveryKeyRequestId = state.RotateRequestId;
                instr.SuspendRequestId = state.SuspendRequestId;
            }
            string pbaReason;
            instr.Pba = BuildPbaConfig(device, EncryptionPolicyOrDefault(), out pbaReason);
            return instr;
        }

        // ==================================================================
        // Administration
        // ==================================================================

        private object AdminDeviceRecoveryKeys(RequestContext ctx)
        {
            var id = ctx.Route("id");
            bool secrets = string.Equals(ctx.Q("includeSecrets"), "true", StringComparison.OrdinalIgnoreCase);
            lock (_db.Sync)
            {
                var device = _db.FindDevice(id);
                var records = _db.RecoveryKeys.Where(k => k.DeviceId == id).OrderByDescending(k => k.CreatedUtc).ToList();
                if (device == null && records.Count == 0) throw HttpError.NotFound("Gerät nicht gefunden.");
                var name = device != null ? device.Hostname : records[0].DeviceName;
                if (secrets && records.Count > 0)
                    return RevealKeys(ctx, records, "Wiederherstellungsschlüssel angezeigt", name, "Konsole");
                return records.Select(r => ToKeyInfo(r, false)).ToList();
            }
        }

        private object AdminSearchRecoveryKeys(RequestContext ctx)
        {
            var hex = HexOnly(ctx.Q("keyId"));
            var reason = (ctx.Q("reason") ?? "").Trim();
            if (hex.Length < 8) throw HttpError.BadRequest("Bitte mindestens die ersten 8 Zeichen der Schlüssel-ID angeben.");
            if (reason.Length == 0) throw HttpError.BadRequest("Bitte einen Grund angeben.");
            lock (_db.Sync)
            {
                var records = _db.RecoveryKeys.Where(k => HexOnly(k.KeyId).StartsWith(hex, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(k => k.RetiredUtc.HasValue).ThenByDescending(k => k.CreatedUtc).Take(20).ToList();
                if (records.Count == 0)
                {
                    _db.AddAudit(ctx.UserName, "Schlüsselsuche ohne Treffer", hex, reason);
                    return new List<RecoveryKeyInfo>();
                }
                return RevealKeys(ctx, records, "Wiederherstellungsschlüssel gesucht und angezeigt", "Key-ID " + hex, reason);
            }
        }

        /// <summary>Entschlüsselt und protokolliert Schlüssel; löst ggf. die Rotation aus. Innerhalb des Locks aufrufen.</summary>
        private List<RecoveryKeyInfo> RevealKeys(RequestContext ctx, List<RecoveryKeyRecord> records, string action, string target, string reason)
        {
            var now = DateTime.UtcNow;
            var result = new List<RecoveryKeyInfo>();
            var rotateDevices = new HashSet<string>();
            foreach (var r in records)
            {
                result.Add(ToKeyInfo(r, true));
                r.LastViewedUtc = now;
                r.LastViewedBy = ctx.UserName;
                if (!r.RetiredUtc.HasValue) rotateDevices.Add(r.DeviceId);
                _db.AddAudit(ctx.UserName, action, r.DeviceName,
                    "Schlüssel " + ShortKeyId(r.KeyId) + " (" + (r.MountPoint ?? "?") + ")" + (string.IsNullOrEmpty(reason) ? "" : " – Grund: " + reason));
            }
            _db.Save(N.RecoveryKeys);
            if (EncryptionPolicyOrDefault().RotateRecoveryKeyAfterUse)
            {
                foreach (var deviceId in rotateDevices)
                {
                    var d = _db.FindDevice(deviceId);
                    if (d != null) RequestCommand(d, EncryptionCommandKind.RotateRecoveryKey, "system (nach Abruf durch " + ctx.UserName + ")");
                }
            }
            return result;
        }

        private object AdminEncryptionCommand(RequestContext ctx, EncryptionCommandKind kind)
        {
            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.Route("id"));
                if (device == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                if (device.Encryption != null && !device.Encryption.BitLockerAvailable)
                    throw HttpError.BadRequest("BitLocker ist auf diesem Gerät nicht verfügbar.");
                RequestCommand(device, kind, ctx.UserName);
                return new OkResponse
                {
                    Message = kind == EncryptionCommandKind.Suspend
                        ? "BitLocker wird beim nächsten Abgleich des Agents für einen Neustart angehalten."
                        : "Der Wiederherstellungsschlüssel wird beim nächsten Abgleich des Agents ersetzt."
                };
            }
        }

        private void RequestCommand(Device device, EncryptionCommandKind kind, string by)
        {
            var state = GetCommandState(device.Id);
            string action;
            if (kind == EncryptionCommandKind.Suspend)
            {
                state.SuspendRequestId = Ids.New();
                state.SuspendRequestedBy = by;
                action = "BitLocker anhalten angefordert";
            }
            else
            {
                // Eine bereits offene Rotation deckt weitere Abrufe ab (sonst passt die Quittung des Agents nicht mehr).
                if (state.RotateRequestId != null) return;
                state.RotateRequestId = Ids.New();
                state.RotateRequestedBy = by;
                action = "Schlüsselrotation angefordert";
            }
            _db.Save(N.EncryptionCommands);
            _db.AddAudit(by, action, device.Hostname);
        }

        private EncryptionCommandState GetCommandState(string deviceId)
        {
            EncryptionCommandState state;
            if (!_db.EncryptionCommands.TryGetValue(deviceId, out state))
            {
                state = new EncryptionCommandState();
                _db.EncryptionCommands[deviceId] = state;
            }
            return state;
        }

        // ==================================================================
        // Portal
        // ==================================================================

        private object PortalEncryption(RequestContext ctx)
        {
            lock (_db.Sync)
            {
                var policy = EncryptionPolicyOrDefault();
                var me = _db.FindUser(ctx.User.UserName);
                return VisibleDevices(ctx).OrderBy(d => d.Hostname).Select(d =>
                {
                    SyncPinPending(d);
                    return new PortalEncryptionDevice
                    {
                        DeviceId = d.Id,
                        DeviceName = d.Hostname,
                        IsOnline = IsOnline(d),
                        Status = d.Encryption != null ? Json.Clone(d.Encryption) : null,
                        Exempt = d.EncryptionExempt,
                        PolicyEnabled = policy.Enabled,
                        PinRequired = policy.Enabled && policy.RequirePin && !d.EncryptionExempt && !d.PbaEnabled,
                        PinSet = HasPinProtector(OsVolume(d.Encryption)),
                        PinChangePending = d.Encryption != null && d.Encryption.PinChangePending,
                        MinPinLength = policy.MinPinLength,
                        AllowEnhancedPin = policy.AllowEnhancedPin,
                        PbaEnabled = d.PbaEnabled,
                        PbaActive = IsPbaActive(d, policy),
                        PbaUserName = PbaUsersFile.NormalizeUserName(ctx.User.UserName),
                        PbaCredentialUtc = me != null ? me.PbaCredentialUtc : null
                    };
                }).ToList();
            }
        }

        private object PortalSetPin(RequestContext ctx)
        {
            var req = ctx.Body<SetPinRequest>();
            lock (_db.Sync)
            {
                var device = GetOwnDevice(ctx, Required(req.DeviceId, "deviceId"));
                var policy = EncryptionPolicyOrDefault();
                if (device.PbaEnabled)
                    throw HttpError.BadRequest("Für dieses Gerät ist die Anmeldung vor dem Start (Bibi PBA) freigeschaltet – eine BitLocker-PIN wird nicht verwendet.");
                var st = device.Encryption;
                if (st == null || !st.BitLockerAvailable)
                    throw HttpError.BadRequest("BitLocker ist auf diesem Gerät nicht verfügbar (oder der Agent hat noch keinen Status gemeldet).");
                var os = OsVolume(st);
                // Ohne aktive Richtlinie nur, wenn das Systemlaufwerk bereits verschlüsselt ist und einen TPM-Schutz hat
                // (sonst lehnt der Agent die PIN ab).
                bool bitLockerActive = os != null && os.ConversionStatus != VolumeConversionStatus.FullyDecrypted &&
                                       os.ConversionStatus != VolumeConversionStatus.Unknown && HasTpmProtector(os);
                if (!policy.Enabled && !bitLockerActive)
                    throw HttpError.BadRequest("Die Verschlüsselungsrichtlinie ist nicht aktiv – eine PIN kann erst gesetzt werden, wenn BitLocker mit TPM eingeschaltet ist.");
                if (device.EncryptionExempt && !bitLockerActive)
                    throw HttpError.BadRequest("Dieses Gerät ist von der Verschlüsselung ausgenommen.");
                if (!st.TpmReady)
                    throw HttpError.BadRequest("Das TPM des Geräts ist nicht bereit – eine Pre-Boot-PIN benötigt ein TPM.");

                var error = ValidatePin(req.Pin, policy);
                if (error != null) throw HttpError.BadRequest(error);

                var state = GetCommandState(device.Id);
                state.PendingPinProtected = _secrets.Protect(req.Pin);
                state.PinRequestId = Ids.New();
                state.PinRequestedBy = ctx.UserName;
                state.PinRequestedUtc = DateTime.UtcNow;
                SyncPinPending(device);
                _db.Save(N.EncryptionCommands, N.Devices);
                _db.AddAudit(ctx.UserName, HasPinProtector(os) ? "Pre-Boot-PIN geändert" : "Pre-Boot-PIN festgelegt", device.Hostname,
                    "Wird beim nächsten Abgleich vom Agent übernommen.");
                return new OkResponse { Message = "Die PIN wird beim nächsten Abgleich des Agents aktiv und beim nächsten Neustart abgefragt." };
            }
        }

        private object PortalRecoveryKey(RequestContext ctx)
        {
            var req = ctx.Body<RecoveryKeyRequest>();
            var reason = (req.Reason ?? "").Trim();
            lock (_db.Sync)
            {
                var device = GetOwnDevice(ctx, Required(req.DeviceId, "deviceId"));
                if (reason.Length == 0) throw HttpError.BadRequest("Bitte einen Grund angeben.");

                // Ratenbegrenzung (zählt jeden gültigen Versuch)
                var now = DateTime.UtcNow;
                List<DateTime> hist;
                if (!_recoveryRetrievals.TryGetValue(ctx.User.UserName, out hist))
                {
                    hist = new List<DateTime>();
                    _recoveryRetrievals[ctx.User.UserName] = hist;
                }
                hist.RemoveAll(t => now - t > TimeSpan.FromHours(1));
                if (hist.Count >= MaxRecoveryRetrievalsPerHour && !ctx.IsAdmin)
                {
                    _db.AddAudit(ctx.UserName, "Schlüsselabruf blockiert", device.Hostname, "Zu viele Abrufe pro Stunde");
                    throw new HttpError(429, "Zu viele Abrufe – bitte in einer Stunde erneut versuchen oder den Administrator kontaktieren.");
                }
                hist.Add(now);

                var records = _db.RecoveryKeys.Where(k => k.DeviceId == device.Id).OrderByDescending(k => k.CreatedUtc).ToList();
                RecoveryKeyRecord match = null;
                var hex = HexOnly(req.KeyId);
                if (hex.Length > 0)
                {
                    if (hex.Length < 8) throw HttpError.BadRequest("Bitte die ersten 8 Zeichen der Schlüssel-ID angeben.");
                    match = records.Where(k => HexOnly(k.KeyId).StartsWith(hex, StringComparison.OrdinalIgnoreCase))
                        .OrderBy(k => k.RetiredUtc.HasValue).FirstOrDefault();
                    if (match == null)
                    {
                        _db.AddAudit(ctx.UserName, "Schlüsselabruf ohne Treffer", device.Hostname, "Key-ID " + hex);
                        throw HttpError.NotFound("Kein Wiederherstellungsschlüssel mit dieser Schlüssel-ID für dieses Gerät gefunden.");
                    }
                }
                else
                {
                    var os = OsVolume(device.Encryption);
                    var active = records.Where(k => !k.RetiredUtc.HasValue).ToList();
                    match = (os != null ? active.FirstOrDefault(k => string.Equals(k.MountPoint, os.MountPoint, StringComparison.OrdinalIgnoreCase)) : null)
                            ?? active.FirstOrDefault();
                    if (match == null) throw HttpError.NotFound("Für dieses Gerät ist kein aktiver Wiederherstellungsschlüssel gesichert.");
                }
                return RevealKeys(ctx, new List<RecoveryKeyRecord> { match }, "Wiederherstellungsschlüssel im Portal abgerufen", device.Hostname, reason)[0];
            }
        }

        // ==================================================================
        // Compliance
        // ==================================================================

        private EncryptionPolicy EncryptionPolicyOrDefault()
        {
            if (_db.Settings.Encryption == null) _db.Settings.Encryption = new EncryptionPolicy();
            return _db.Settings.Encryption;
        }

        /// <summary>Bewertet alle Geräte neu (nach Änderung der Richtlinie). Innerhalb des Locks aufrufen.</summary>
        private void RecomputeAllCompliance()
        {
            bool changed = false;
            foreach (var d in _db.Devices.Where(d => d.Encryption != null))
            {
                var before = d.Encryption.Compliance;
                ApplyCompliance(d);
                changed |= before != d.Encryption.Compliance;
            }
            if (changed) _db.Save(N.Devices);
        }

        private void ApplyCompliance(Device d)
        {
            if (d.Encryption == null) return;
            string message;
            d.Encryption.Compliance = EvaluateCompliance(d, EncryptionPolicyOrDefault(), out message);
            d.Encryption.ComplianceMessage = message;
            SyncPinPending(d);
        }

        private void SyncPinPending(Device d)
        {
            if (d.Encryption == null) return;
            EncryptionCommandState state;
            d.Encryption.PinChangePending = _db.EncryptionCommands.TryGetValue(d.Id, out state) && state.PinRequestId != null;
        }

        private EncryptionCompliance EvaluateCompliance(Device d, EncryptionPolicy policy, out string message)
        {
            var st = d.Encryption;
            if (st == null) { message = "Noch kein Status vom Agent."; return EncryptionCompliance.Unknown; }
            if (!policy.Enabled) { message = "Verschlüsselungsrichtlinie ist deaktiviert."; return EncryptionCompliance.NotApplicable; }
            if (d.EncryptionExempt) { message = "Gerät ist von der Verschlüsselung ausgenommen."; return EncryptionCompliance.NotApplicable; }
            if (!st.BitLockerAvailable)
            {
                message = "BitLocker ist nicht verfügbar" + (string.IsNullOrEmpty(st.UnavailableReason) ? "." : ": " + st.UnavailableReason);
                return EncryptionCompliance.NotSupported;
            }
            var os = OsVolume(st);
            if (os == null) { message = "Systemlaufwerk wurde nicht gemeldet."; return EncryptionCompliance.Unknown; }

            bool osEncrypted = os.ConversionStatus == VolumeConversionStatus.FullyEncrypted;
            if (!string.IsNullOrEmpty(st.LastError) && !osEncrypted &&
                os.ConversionStatus != VolumeConversionStatus.EncryptionInProgress && os.ConversionStatus != VolumeConversionStatus.EncryptionPaused)
            {
                message = "Fehler: " + st.LastError;
                return EncryptionCompliance.Error;
            }
            if (os.ConversionStatus == VolumeConversionStatus.EncryptionInProgress)
            {
                message = "Systemlaufwerk wird verschlüsselt (" + os.EncryptionPercentage + " %).";
                return EncryptionCompliance.InProgress;
            }
            if (os.ConversionStatus == VolumeConversionStatus.EncryptionPaused)
            {
                message = "Verschlüsselung des Systemlaufwerks pausiert (" + os.EncryptionPercentage + " %).";
                return EncryptionCompliance.InProgress;
            }
            if (!osEncrypted)
            {
                if (!st.TpmReady)
                {
                    message = st.TpmPresent ? "Das TPM ist nicht bereit (im BIOS/UEFI aktivieren bzw. initialisieren)." : "Kein TPM vorhanden.";
                    return EncryptionCompliance.TpmNotReady;
                }
                message = os.ConversionStatus == VolumeConversionStatus.FullyDecrypted
                    ? "Systemlaufwerk ist nicht verschlüsselt."
                    : "Systemlaufwerk ist nicht vollständig verschlüsselt (" + os.ConversionStatus + ").";
                return EncryptionCompliance.NotEncrypted;
            }
            bool pbaMode = d.PbaEnabled;
            if (pbaMode && st.Pba != null && st.Pba.AwaitingReboot)
            {
                message = "PBA wird beim nächsten Neustart aktiviert.";
                return EncryptionCompliance.InProgress;
            }
            if (!os.ProtectionOn)
            {
                message = "BitLocker ist auf dem Systemlaufwerk angehalten (Schutz aus).";
                return EncryptionCompliance.ProtectionSuspended;
            }

            // Wiederherstellungsschlüssel gesichert?
            var escrowed = new HashSet<string>(_db.RecoveryKeys.Where(k => k.DeviceId == d.Id && !k.RetiredUtc.HasValue).Select(k => k.KeyId),
                StringComparer.OrdinalIgnoreCase);
            var relevant = st.Volumes.Where(v => v.Kind == VolumeKind.OperatingSystem ||
                                                 (policy.EncryptFixedDataDrives && v.Kind == VolumeKind.FixedData)).ToList();
            foreach (var v in relevant)
            {
                var ids = v.RecoveryProtectorIds ?? new List<string>();
                bool encryptedOrBusy = v.ConversionStatus != VolumeConversionStatus.FullyDecrypted;
                if (encryptedOrBusy && ids.Count == 0)
                {
                    message = "Laufwerk " + v.MountPoint + " hat kein Wiederherstellungskennwort.";
                    return EncryptionCompliance.RecoveryKeyNotEscrowed;
                }
                var missing = ids.FirstOrDefault(id => !escrowed.Contains(id));
                if (missing != null)
                {
                    message = "Wiederherstellungsschlüssel " + ShortKeyId(missing) + " (" + v.MountPoint + ") ist nicht auf dem Server gesichert.";
                    return EncryptionCompliance.RecoveryKeyNotEscrowed;
                }
            }

            if (pbaMode)
            {
                // Bibi PBA ersetzt die BitLocker-PIN
                string pbaMessage;
                var pba = EvaluatePbaCompliance(d, policy, out pbaMessage);
                if (pba.HasValue)
                {
                    message = pbaMessage;
                    return pba.Value;
                }
            }
            else if (policy.RequirePin && !HasPinProtector(os))
            {
                message = st.PinChangePending
                    ? "Pre-Boot-PIN wurde festgelegt und wartet auf den Agent."
                    : "Pre-Boot-PIN fehlt – bitte im Self-Service-Portal festlegen.";
                return EncryptionCompliance.PinMissing;
            }

            if (policy.EncryptFixedDataDrives)
            {
                foreach (var v in st.Volumes.Where(v => v.Kind == VolumeKind.FixedData))
                {
                    if (v.ConversionStatus == VolumeConversionStatus.EncryptionInProgress || v.ConversionStatus == VolumeConversionStatus.EncryptionPaused)
                    {
                        message = "Datenlaufwerk " + v.MountPoint + " wird verschlüsselt (" + v.EncryptionPercentage + " %).";
                        return EncryptionCompliance.InProgress;
                    }
                    if (v.ConversionStatus != VolumeConversionStatus.FullyEncrypted)
                    {
                        message = "Datenlaufwerk " + v.MountPoint + " ist nicht verschlüsselt.";
                        return EncryptionCompliance.NotEncrypted;
                    }
                }
            }

            message = "Verschlüsselt und geschützt (" + FormatMethod(os.EncryptionMethod) +
                      (pbaMode ? ", TPM + Bibi PBA" : HasPinProtector(os) ? ", TPM+PIN" : ", TPM") + ").";
            return EncryptionCompliance.Compliant;
        }

        private static string FormatMethod(string method)
        {
            if (string.IsNullOrEmpty(method)) return "BitLocker";
            var m = Regex.Match(method, @"^(Xts)?Aes(\d+)$", RegexOptions.IgnoreCase);
            return m.Success ? (m.Groups[1].Success ? "XTS-AES " : "AES ") + m.Groups[2].Value : method;
        }

        private static VolumeEncryptionInfo OsVolume(DeviceEncryptionStatus st)
        {
            if (st == null || st.Volumes == null) return null;
            return st.Volumes.FirstOrDefault(v => v.Kind == VolumeKind.OperatingSystem);
        }

        private static bool HasPinProtector(VolumeEncryptionInfo v)
        {
            return v != null && v.KeyProtectors != null &&
                   v.KeyProtectors.Any(p => string.Equals(p, "TpmPin", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(p, "TpmPinStartupKey", StringComparison.OrdinalIgnoreCase));
        }

        private static bool HasTpmProtector(VolumeEncryptionInfo v)
        {
            return v != null && v.KeyProtectors != null &&
                   v.KeyProtectors.Any(p => p != null && p.StartsWith("Tpm", StringComparison.OrdinalIgnoreCase));
        }

        private static bool IsNonCompliant(EncryptionCompliance c)
        {
            return c == EncryptionCompliance.PinMissing || c == EncryptionCompliance.NotEncrypted ||
                   c == EncryptionCompliance.ProtectionSuspended || c == EncryptionCompliance.RecoveryKeyNotEscrowed ||
                   c == EncryptionCompliance.TpmNotReady || c == EncryptionCompliance.Error ||
                   c == EncryptionCompliance.PbaNotActive;
        }

        // ==================================================================
        // Hilfsfunktionen
        // ==================================================================

        private RecoveryKeyInfo ToKeyInfo(RecoveryKeyRecord r, bool withSecret)
        {
            var device = _db.FindDevice(r.DeviceId);
            string secret = null;
            if (withSecret)
            {
                try { secret = _secrets.Unprotect(r.ProtectedPassword); }
                catch (Exception ex)
                {
                    Log.Error("Wiederherstellungsschlüssel " + ShortKeyId(r.KeyId) + " konnte nicht entschlüsselt werden", ex);
                    throw new HttpError(500, "Der Schlüssel konnte nicht entschlüsselt werden (anderer Server oder beschädigte Daten?).");
                }
            }
            return new RecoveryKeyInfo
            {
                Id = r.Id,
                DeviceId = r.DeviceId,
                DeviceName = device != null ? device.Hostname : r.DeviceName,
                MountPoint = r.MountPoint,
                VolumeId = r.VolumeId,
                KeyId = r.KeyId,
                RecoveryPassword = secret,
                CreatedUtc = r.CreatedUtc,
                RetiredUtc = r.RetiredUtc,
                LastViewedUtc = r.LastViewedUtc,
                LastViewedBy = r.LastViewedBy
            };
        }

        /// <summary>"{guid}" / "guid" → "{XXXXXXXX-XXXX-XXXX-XXXX-XXXXXXXXXXXX}" oder null.</summary>
        private static string NormalizeKeyId(string keyId)
        {
            Guid g;
            if (string.IsNullOrWhiteSpace(keyId) || !Guid.TryParse(keyId.Trim(), out g)) return null;
            return g.ToString("B").ToUpperInvariant();
        }

        private static string HexOnly(string s)
        {
            if (string.IsNullOrEmpty(s)) return string.Empty;
            var sb = new StringBuilder(s.Length);
            foreach (var c in s) if (Uri.IsHexDigit(c)) sb.Append(char.ToUpperInvariant(c));
            return sb.ToString();
        }

        private static string ShortKeyId(string keyId)
        {
            var h = HexOnly(keyId);
            return h.Length >= 8 ? h.Substring(0, 8) : h;
        }

        /// <summary>48 Ziffern in 8 Blöcken; jeder Block ist durch 11 teilbar (BitLocker-Prüfregel).</summary>
        private static bool IsValidRecoveryPassword(string pw)
        {
            if (string.IsNullOrWhiteSpace(pw)) return false;
            pw = pw.Trim();
            if (!RecoveryPasswordPattern.IsMatch(pw)) return false;
            foreach (var block in pw.Split('-'))
            {
                int n = int.Parse(block);
                if (n % 11 != 0) return false;
            }
            return true;
        }

        /// <summary>Prüft eine Pre-Boot-PIN gegen die Richtlinie. Rückgabe: Fehlermeldung oder null.</summary>
        internal static string ValidatePin(string pin, EncryptionPolicy policy)
        {
            if (string.IsNullOrEmpty(pin)) return "Bitte eine PIN eingeben.";
            int min = Math.Max(4, Math.Min(20, policy.MinPinLength));
            if (pin.Length < min) return "Die PIN muss mindestens " + min + " Zeichen lang sein.";
            if (pin.Length > 20) return "Die PIN darf höchstens 20 Zeichen lang sein.";
            if (policy.AllowEnhancedPin)
            {
                if (pin.Any(c => c < 0x20 || c > 0x7E))
                    return "Die PIN darf nur Buchstaben A–Z, Ziffern und einfache Sonderzeichen enthalten (keine Umlaute).";
                if (pin != pin.Trim()) return "Die PIN darf nicht mit einem Leerzeichen beginnen oder enden.";
            }
            else if (pin.Any(c => c < '0' || c > '9'))
            {
                return "Die PIN darf nur Ziffern enthalten.";
            }
            if (pin.All(c => c == pin[0])) return "Die PIN ist zu einfach (nur gleiche Zeichen).";
            bool asc = true, desc = true;
            for (int i = 1; i < pin.Length; i++)
            {
                int diff = char.ToLowerInvariant(pin[i]) - char.ToLowerInvariant(pin[i - 1]);
                if (diff != 1) asc = false;
                if (diff != -1) desc = false;
            }
            if (asc || desc) return "Die PIN ist zu einfach (aufeinanderfolgende Zeichen wie 123456).";
            return null;
        }
    }
}
