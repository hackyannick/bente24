using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Bente24.Server.Hosting;
using Bente24.Server.Http;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    public partial class ServerApp
    {
        private const int MaxLogLength = 64 * 1024;

        private static readonly HashSet<string> JunkSerials = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "0", "none", "n/a", "na", "default string", "to be filled by o.e.m.", "system serial number",
            "123456789", "0123456789", "not specified", "not applicable", "chassis serial number", "serial number",
            "invalid", "unknown", "oem", "xxxxxxxx"
        };

        private static readonly HashSet<string> JunkUuids = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "", "00000000-0000-0000-0000-000000000000", "FFFFFFFF-FFFF-FFFF-FFFF-FFFFFFFFFFFF", "03000200-0400-0500-0006-000700080009"
        };

        private static string Keep(string newValue, string oldValue)
        {
            return string.IsNullOrWhiteSpace(newValue) ? oldValue : newValue.Trim();
        }

        private static bool ValidSerial(string s) { return s != null && !JunkSerials.Contains(s.Trim()); }
        private static bool ValidUuid(string s) { return s != null && !JunkUuids.Contains(s.Trim()); }

        private void MapAgentRoutes()
        {
            _router.Post("/api/agent/register", AuthLevel.Anonymous, AgentRegister);
            _router.Post("/api/agent/heartbeat", AuthLevel.Agent, AgentHeartbeat);
            _router.Post("/api/agent/inventory", AuthLevel.Agent, AgentInventory);
            _router.Post("/api/agent/jobs/{id}/status", AuthLevel.Agent, AgentJobStatus);
            _router.Post("/api/agent/admingrants/{id}/status", AuthLevel.Agent, AgentGrantStatus);
            _router.Get("/api/agent/packages/{id}/content", AuthLevel.Agent, AgentDownloadPackage);
        }

        private object AgentRegister(RequestContext ctx)
        {
            var req = ctx.Body<AgentRegisterRequest>();
            var macs = (req.MacAddresses ?? new List<string>()).Select(MacAddress.Normalize).Where(m => m != null).Distinct().ToList();
            var remote = ctx.Request.RemoteEndPoint != null ? ctx.Request.RemoteEndPoint.Address.ToString() : null;

            lock (_db.Sync)
            {
                if (!Hashing.SecureEquals(req.EnrollmentKey ?? "", _db.Settings.EnrollmentKey ?? "\0"))
                {
                    _db.AddAudit("agent", "Registrierung abgelehnt", req.Hostname, "Falscher Registrierungsschlüssel von " + remote);
                    throw HttpError.Unauthorized("Ungültiger Registrierungsschlüssel.");
                }
                Required(req.Hostname, "hostname");

                // Passendes Deployment suchen
                OsDeployment deployment = null;
                if (!string.IsNullOrEmpty(req.DeploymentId))
                    deployment = _db.Deployments.FirstOrDefault(d => d.Id == req.DeploymentId);
                if (deployment == null)
                    deployment = _db.Deployments.FirstOrDefault(d => (d.Status == DeploymentStatus.Started || d.Status == DeploymentStatus.Pending) &&
                                                                     macs.Contains(d.MacAddress));
                if (deployment != null && deployment.Status == DeploymentStatus.Completed && deployment.CompletedUtc < DateTime.UtcNow.AddHours(-12))
                    deployment = null; // altes Deployment, nicht erneut auswerten

                // Vorhandenes Gerät wiederverwenden
                Device device = null;
                if (deployment != null && !string.IsNullOrEmpty(deployment.DeviceId))
                    device = _db.FindDevice(deployment.DeviceId);
                if (device == null && ValidUuid(req.SmbiosUuid))
                    device = _db.Devices.FirstOrDefault(d => string.Equals(d.SmbiosUuid, req.SmbiosUuid, StringComparison.OrdinalIgnoreCase));
                if (device == null && ValidSerial(req.SerialNumber))
                    device = _db.Devices.FirstOrDefault(d => string.Equals(d.SerialNumber, req.SerialNumber, StringComparison.OrdinalIgnoreCase));
                if (device == null && macs.Count > 0)
                    device = _db.Devices.FirstOrDefault(d => d.MacAddresses != null && d.MacAddresses.Any(macs.Contains));

                bool isNew = device == null;
                if (isNew)
                {
                    device = new Device { Id = Ids.New(), RegisteredUtc = DateTime.UtcNow };
                    _db.Devices.Add(device);
                }
                device.Hostname = req.Hostname.Trim();
                if (macs.Count > 0) device.MacAddresses = macs;
                device.SerialNumber = Keep(req.SerialNumber, device.SerialNumber);
                device.SmbiosUuid = Keep(req.SmbiosUuid, device.SmbiosUuid);
                device.Manufacturer = Keep(req.Manufacturer, device.Manufacturer);
                device.Model = Keep(req.Model, device.Model);
                device.OsName = Keep(req.OsName, device.OsName);
                device.OsVersion = Keep(req.OsVersion, device.OsVersion);
                device.OsBuild = Keep(req.OsBuild, device.OsBuild);
                device.AgentVersion = Keep(req.AgentVersion, device.AgentVersion);
                device.IpAddress = remote;
                device.LastSeenUtc = DateTime.UtcNow;

                var token = Hashing.NewToken(32);
                _db.AgentCredentials[device.Id] = Hashing.Sha256String(token);
                _db.InventoryRequested.Add(device.Id);

                // Hostname in offenen Aufträgen/Freigaben aktualisieren
                foreach (var j in _db.Jobs.Where(j => j.DeviceId == device.Id && !j.IsFinished)) j.DeviceName = device.Hostname;

                if (deployment != null && deployment.Status != DeploymentStatus.Completed && deployment.Status != DeploymentStatus.Cancelled)
                {
                    deployment.Status = DeploymentStatus.Completed;
                    deployment.CompletedUtc = DateTime.UtcNow;
                    deployment.DeviceId = device.Id;
                    deployment.StatusMessage = "Agent registriert als " + device.Hostname;
                    if (!string.IsNullOrEmpty(deployment.OwnerUserName)) device.OwnerUserName = deployment.OwnerUserName;
                    foreach (var pkgId in deployment.PackageIds ?? new List<string>())
                    {
                        var pkg = _db.FindPackage(pkgId);
                        if (pkg != null)
                            CreateJobInternal(device, JobType.InstallPackage, pkg, null, "deployment", false, JobStatus.Pending);
                    }
                    _db.AddAudit("agent", "Deployment abgeschlossen", device.Hostname, deployment.OsImageName);
                }

                _db.Save(N.Devices, N.AgentCredentials, N.Flags, N.Jobs, N.Deployments);
                _db.AddAudit("agent", isNew ? "Gerät registriert" : "Gerät neu registriert", device.Hostname, remote);
                Log.Info("Agent registriert: " + device.Hostname + " (" + device.Id + ")" + (isNew ? " [neu]" : ""));
                return new AgentRegisterResponse { DeviceId = device.Id, AgentToken = token };
            }
        }

        private object AgentHeartbeat(RequestContext ctx)
        {
            var req = ctx.Body<AgentHeartbeatRequest>();
            var now = DateTime.UtcNow;
            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.AgentDeviceId);
                if (!string.IsNullOrWhiteSpace(req.Hostname)) device.Hostname = req.Hostname.Trim();
                device.IpAddress = !string.IsNullOrWhiteSpace(req.IpAddress)
                    ? req.IpAddress
                    : (ctx.Request.RemoteEndPoint != null ? ctx.Request.RemoteEndPoint.Address.ToString() : device.IpAddress);
                device.LoggedOnUser = req.LoggedOnUser;
                if (!string.IsNullOrWhiteSpace(req.AgentVersion)) device.AgentVersion = req.AgentVersion;
                if (!string.IsNullOrWhiteSpace(req.OsName)) device.OsName = req.OsName;
                if (!string.IsNullOrWhiteSpace(req.OsVersion)) device.OsVersion = req.OsVersion;
                if (!string.IsNullOrWhiteSpace(req.OsBuild)) device.OsBuild = req.OsBuild;
                device.LastSeenUtc = now;

                var resp = new AgentHeartbeatResponse
                {
                    ServerTimeUtc = now,
                    PollIntervalSeconds = Math.Max(10, _db.Settings.AgentPollIntervalSeconds)
                };

                bool jobsChanged = false;
                foreach (var job in _db.Jobs.Where(j => j.DeviceId == device.Id && j.Status == JobStatus.Pending).OrderBy(j => j.CreatedUtc).ToList())
                {
                    Package pkg = null;
                    if (job.Type == JobType.InstallPackage || job.Type == JobType.UninstallPackage)
                    {
                        pkg = job.PackageId != null ? _db.FindPackage(job.PackageId) : null;
                        if (pkg == null)
                        {
                            job.Status = JobStatus.Failed;
                            job.CompletedUtc = now;
                            job.ResultMessage = "Paket existiert nicht mehr.";
                            jobsChanged = true;
                            continue;
                        }
                    }
                    job.Status = JobStatus.Delivered;
                    job.DeliveredUtc = now;
                    job.DeviceName = device.Hostname;
                    jobsChanged = true;
                    resp.Jobs.Add(new AgentJob
                    {
                        JobId = job.Id,
                        Type = job.Type,
                        Parameters = new Dictionary<string, string>(job.Parameters ?? new Dictionary<string, string>()),
                        Package = pkg != null ? Json.Clone(pkg) : null,
                        DownloadPath = pkg != null && pkg.HasFile ? "/api/agent/packages/" + pkg.Id + "/content" : null
                    });
                }

                resp.AdminGrants = _db.AdminGrants
                    .Where(g => g.DeviceId == device.Id && g.Status == TempAdminStatus.Active && g.ExpiresUtc.HasValue && g.ExpiresUtc.Value > now)
                    .Select(g => new AgentAdminGrant { GrantId = g.Id, Account = g.Account, ExpiresUtc = g.ExpiresUtc.Value })
                    .ToList();

                resp.Encryption = BuildEncryptionInstructions(device);

                if (_db.InventoryRequested.Contains(device.Id))
                {
                    resp.InventoryRequested = true;
                    _db.InventoryRequested.Remove(device.Id);
                    _db.Save(N.Flags);
                }

                // Geräte-Datei nicht bei jedem Heartbeat schreiben: nur bei Änderungen an Aufträgen sofort,
                // ansonsten höchstens alle 5 Minuten (LastSeen ist nicht kritisch).
                if (jobsChanged) _db.Save(N.Jobs);
                if (jobsChanged || (now - _lastDeviceSave).TotalMinutes >= 5)
                {
                    _db.Save(N.Devices);
                    _lastDeviceSave = now;
                }
                return resp;
            }
        }

        private DateTime _lastDeviceSave = DateTime.MinValue;

        private object AgentInventory(RequestContext ctx)
        {
            var inv = ctx.Body<Inventory>();
            lock (_db.Sync)
            {
                var device = _db.FindDevice(ctx.AgentDeviceId);
                device.Inventory = inv;
                device.InventoryUtc = DateTime.UtcNow;
                device.LastSeenUtc = DateTime.UtcNow;
                if (inv.NetworkAdapters != null)
                {
                    var macs = new List<string>(device.MacAddresses ?? new List<string>());
                    foreach (var a in inv.NetworkAdapters)
                    {
                        var m = MacAddress.Normalize(a.MacAddress);
                        if (m != null && !macs.Contains(m)) macs.Add(m);
                    }
                    device.MacAddresses = macs;
                }
                _db.Save(N.Devices);
                return new OkResponse();
            }
        }

        private object AgentJobStatus(RequestContext ctx)
        {
            var req = ctx.Body<AgentJobStatusRequest>();
            var now = DateTime.UtcNow;
            lock (_db.Sync)
            {
                var job = _db.Jobs.FirstOrDefault(j => j.Id == ctx.Route("id"));
                if (job == null || job.DeviceId != ctx.AgentDeviceId) throw HttpError.NotFound("Auftrag nicht gefunden.");

                bool final = req.Status == JobStatus.Succeeded || req.Status == JobStatus.Failed || req.Status == JobStatus.Cancelled;
                if (req.Status == JobStatus.Running || req.Status == JobStatus.Delivered)
                {
                    if (!job.IsFinished)
                    {
                        job.Status = req.Status;
                        if (req.Status == JobStatus.Running && !job.StartedUtc.HasValue) job.StartedUtc = now;
                    }
                }
                else if (final)
                {
                    job.Status = req.Status;
                    job.CompletedUtc = now;
                    if (!job.StartedUtc.HasValue) job.StartedUtc = now;
                }
                else
                {
                    throw HttpError.BadRequest("Ungültiger Status vom Agent: " + req.Status);
                }
                if (req.ExitCode.HasValue) job.ExitCode = req.ExitCode;
                if (req.Message != null) job.ResultMessage = req.Message;
                if (req.Log != null) job.Log = req.Log.Length > MaxLogLength ? Format.Truncate(req.Log, MaxLogLength) : req.Log;
                _db.Save(N.Jobs);
                if (final)
                    Log.Info("Auftrag " + job.Type + " " + (job.PackageName ?? "") + " auf " + job.DeviceName + ": " + job.Status +
                             (job.ExitCode.HasValue ? " (Exit " + job.ExitCode + ")" : ""));
                return new OkResponse();
            }
        }

        private object AgentGrantStatus(RequestContext ctx)
        {
            var req = ctx.Body<AgentGrantStatusRequest>();
            lock (_db.Sync)
            {
                var g = _db.AdminGrants.FirstOrDefault(x => x.Id == ctx.Route("id"));
                if (g == null || g.DeviceId != ctx.AgentDeviceId) throw HttpError.NotFound("Freigabe nicht gefunden.");
                g.AgentState = req.State;
                g.AgentMessage = req.Message;
                g.AgentStateUtc = DateTime.UtcNow;
                _db.Save(N.AdminGrants);
                if (req.State == Bente24.Shared.Models.AgentGrantState.Failed)
                    _db.AddAudit("agent", "Admin auf Zeit fehlgeschlagen", g.DeviceName, g.Account + ": " + req.Message);
                return new OkResponse();
            }
        }

        private object AgentDownloadPackage(RequestContext ctx)
        {
            string path;
            string fileName;
            lock (_db.Sync)
            {
                var pkg = _db.FindPackage(ctx.Route("id"));
                if (pkg == null || !pkg.HasFile) throw HttpError.NotFound("Paketdatei nicht gefunden.");
                // Nur Geräte mit einem Auftrag für dieses Paket dürfen herunterladen
                if (!_db.Jobs.Any(j => j.DeviceId == ctx.AgentDeviceId && j.PackageId == pkg.Id))
                    throw HttpError.Forbidden("Kein Auftrag für dieses Paket.");
                fileName = pkg.FileName;
                path = Path.Combine(PackageDir(pkg.Id), pkg.FileName);
            }
            if (!File.Exists(path)) throw HttpError.NotFound("Paketdatei fehlt auf dem Server.");
            FileSender.Send(ctx, path, "application/octet-stream", true, fileName);
            return Handled.Instance;
        }
    }
}
