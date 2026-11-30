using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Bente24.Server.Data;
using Bente24.Server.Hosting;
using Bente24.Server.Http;
using Bente24.Server.Services;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    public partial class ServerApp
    {
        private void MapAdminRoutes()
        {
            const AuthLevel A = AuthLevel.Admin;

            _router.Get("/api/dashboard", A, Dashboard);
            _router.Get("/api/audit", A, ctx =>
            {
                lock (_db.Sync)
                {
                    var take = Take(ctx, 500, Database.AuditCap);
                    return Enumerable.Reverse(_db.Audit).Take(take).Select(Json.Clone).ToList();
                }
            });

            // ---------------- Geräte ----------------
            _router.Get("/api/devices", A, ctx =>
            {
                lock (_db.Sync) return _db.Devices.OrderBy(d => d.Hostname).Select(DeviceListView).ToList();
            });
            _router.Get("/api/devices/{id}", A, ctx =>
            {
                lock (_db.Sync)
                {
                    var d = _db.FindDevice(ctx.Route("id"));
                    if (d == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                    return DeviceView(d);
                }
            });
            _router.Put("/api/devices/{id}", A, UpdateDevice);
            _router.Delete("/api/devices/{id}", A, DeleteDevice);
            _router.Post("/api/devices/{id}/jobs", A, AdminCreateJob);

            // ---------------- Pakete ----------------
            _router.Get("/api/packages", A, ctx =>
            {
                lock (_db.Sync) return _db.Packages.OrderBy(p => p.Name).Select(Json.Clone).ToList();
            });
            _router.Get("/api/packages/{id}", A, ctx =>
            {
                lock (_db.Sync)
                {
                    var p = _db.FindPackage(ctx.Route("id"));
                    if (p == null) throw HttpError.NotFound("Paket nicht gefunden.");
                    return Json.Clone(p);
                }
            });
            _router.Post("/api/packages", A, CreatePackage);
            _router.Put("/api/packages/{id}", A, UpdatePackage);
            _router.Delete("/api/packages/{id}", A, DeletePackage);
            _router.Put("/api/packages/{id}/file", A, UploadPackageFile);

            // ---------------- Aufträge ----------------
            _router.Get("/api/jobs", A, ListJobs);
            _router.Post("/api/jobs/{id}/approve", A, ctx => ChangeJob(ctx, "genehmigt", j =>
            {
                if (j.Status != JobStatus.WaitingForApproval) throw HttpError.BadRequest("Der Auftrag wartet nicht auf Genehmigung.");
                j.Status = JobStatus.Pending;
                j.ApprovedBy = ctx.User.UserName;
            }));
            _router.Post("/api/jobs/{id}/reject", A, ctx => ChangeJob(ctx, "abgelehnt", j =>
            {
                if (j.Status != JobStatus.WaitingForApproval) throw HttpError.BadRequest("Der Auftrag wartet nicht auf Genehmigung.");
                j.Status = JobStatus.Rejected;
                j.ApprovedBy = ctx.User.UserName;
                j.CompletedUtc = DateTime.UtcNow;
                j.ResultMessage = "Abgelehnt von " + ctx.User.UserName;
            }));
            _router.Post("/api/jobs/{id}/cancel", A, ctx => ChangeJob(ctx, "abgebrochen", j =>
            {
                if (j.IsFinished) throw HttpError.BadRequest("Der Auftrag ist bereits abgeschlossen.");
                j.Status = JobStatus.Cancelled;
                j.CompletedUtc = DateTime.UtcNow;
                j.ResultMessage = "Abgebrochen von " + ctx.User.UserName;
            }));
            _router.Post("/api/jobs/{id}/retry", A, RetryJob);

            // ---------------- Admin auf Zeit ----------------
            _router.Get("/api/admingrants", A, ctx =>
            {
                lock (_db.Sync)
                    return _db.AdminGrants.OrderByDescending(g => g.RequestedUtc).Take(Take(ctx, 1000, 10000)).Select(Json.Clone).ToList();
            });
            _router.Post("/api/admingrants", A, AdminCreateGrant);
            _router.Post("/api/admingrants/{id}/approve", A, ctx => ChangeGrant(ctx, "genehmigt", g =>
            {
                if (g.Status != TempAdminStatus.Requested) throw HttpError.BadRequest("Die Freigabe wartet nicht auf Genehmigung.");
                ActivateGrant(g, ctx.User.UserName);
            }));
            _router.Post("/api/admingrants/{id}/reject", A, ctx => ChangeGrant(ctx, "abgelehnt", g =>
            {
                if (g.Status != TempAdminStatus.Requested) throw HttpError.BadRequest("Die Freigabe wartet nicht auf Genehmigung.");
                g.Status = TempAdminStatus.Rejected;
                g.DecidedBy = ctx.User.UserName;
                g.DecidedUtc = DateTime.UtcNow;
                g.EndedUtc = DateTime.UtcNow;
            }));
            _router.Post("/api/admingrants/{id}/revoke", A, ctx => ChangeGrant(ctx, "widerrufen", g =>
            {
                if (g.Status != TempAdminStatus.Active && g.Status != TempAdminStatus.Requested)
                    throw HttpError.BadRequest("Die Freigabe ist nicht aktiv.");
                g.Status = TempAdminStatus.Revoked;
                g.DecidedBy = g.DecidedBy ?? ctx.User.UserName;
                g.EndedUtc = DateTime.UtcNow;
            }));

            // ---------------- Benutzer ----------------
            _router.Get("/api/users", A, ctx =>
            {
                lock (_db.Sync) return _db.Users.OrderBy(u => u.UserName).Select(StripUser).ToList();
            });
            _router.Post("/api/users", A, CreateUser);
            _router.Put("/api/users/{name}", A, UpdateUser);
            _router.Delete("/api/users/{name}", A, DeleteUser);
            _router.Post("/api/users/{name}/password", A, SetUserPassword);

            // ---------------- OS-Images ----------------
            _router.Get("/api/osimages", A, ctx =>
            {
                lock (_db.Sync) return _db.OsImages.OrderBy(i => i.Name).Select(Json.Clone).ToList();
            });
            _router.Post("/api/osimages", A, ctx => SaveOsImage(ctx, true));
            _router.Put("/api/osimages/{id}", A, ctx => SaveOsImage(ctx, false));
            _router.Delete("/api/osimages/{id}", A, ctx =>
            {
                lock (_db.Sync)
                {
                    var img = _db.FindOsImage(ctx.Route("id"));
                    if (img == null) throw HttpError.NotFound("Image nicht gefunden.");
                    if (_db.Deployments.Any(d => d.OsImageId == img.Id && (d.Status == DeploymentStatus.Pending || d.Status == DeploymentStatus.Started)))
                        throw HttpError.BadRequest("Das Image wird von offenen Deployments verwendet.");
                    _db.OsImages.Remove(img);
                    _db.Save(N.OsImages);
                    _db.AddAudit(ctx.UserName, "OS-Image gelöscht", img.Name);
                    return new OkResponse();
                }
            });

            // ---------------- Deployments ----------------
            _router.Get("/api/deployments", A, ctx =>
            {
                lock (_db.Sync) return _db.Deployments.OrderByDescending(d => d.CreatedUtc).Select(Json.Clone).ToList();
            });
            _router.Post("/api/deployments", A, ctx => SaveDeployment(ctx, true));
            _router.Put("/api/deployments/{id}", A, ctx => SaveDeployment(ctx, false));
            _router.Delete("/api/deployments/{id}", A, ctx =>
            {
                lock (_db.Sync)
                {
                    var d = _db.Deployments.FirstOrDefault(x => x.Id == ctx.Route("id"));
                    if (d == null) throw HttpError.NotFound("Deployment nicht gefunden.");
                    _db.Deployments.Remove(d);
                    _db.Save(N.Deployments);
                    _db.AddAudit(ctx.UserName, "Deployment gelöscht", d.ComputerName, d.MacAddress);
                    return new OkResponse();
                }
            });
            _router.Post("/api/deployments/{id}/reset", A, ctx => ChangeDeployment(ctx, "zurückgesetzt", d =>
            {
                if (_db.Deployments.Any(x => x.Id != d.Id && x.MacAddress == d.MacAddress &&
                                             (x.Status == DeploymentStatus.Pending || x.Status == DeploymentStatus.Started)))
                    throw HttpError.BadRequest("Für diese MAC-Adresse existiert bereits ein offenes Deployment.");
                d.Status = DeploymentStatus.Pending;
                d.StartedUtc = null;
                d.CompletedUtc = null;
                d.StatusMessage = null;
            }));
            _router.Post("/api/deployments/{id}/cancel", A, ctx => ChangeDeployment(ctx, "abgebrochen", d =>
            {
                if (d.Status == DeploymentStatus.Completed) throw HttpError.BadRequest("Das Deployment ist bereits abgeschlossen.");
                d.Status = DeploymentStatus.Cancelled;
                d.StatusMessage = "Abgebrochen von " + ctx.User.UserName;
            }));

            // ---------------- PXE / Einstellungen ----------------
            _router.Get("/api/pxe/status", A, ctx =>
            {
                ServerSettings s;
                lock (_db.Sync) s = Json.Clone(_db.Settings);
                return _pxe.GetStatus(s);
            });
            _router.Get("/api/settings", A, ctx =>
            {
                lock (_db.Sync) return Json.Clone(_db.Settings);
            });
            _router.Put("/api/settings", A, UpdateSettings);
        }

        // ------------------------------------------------------------------

        private object Dashboard(RequestContext ctx)
        {
            lock (_db.Sync)
            {
                var since = DateTime.UtcNow.AddHours(-24);
                var now = DateTime.UtcNow;
                return new DashboardStats
                {
                    DeviceCount = _db.Devices.Count,
                    DevicesOnline = _db.Devices.Count(IsOnline),
                    PackageCount = _db.Packages.Count,
                    JobsPending = _db.Jobs.Count(j => j.Status == JobStatus.Pending || j.Status == JobStatus.Delivered),
                    JobsRunning = _db.Jobs.Count(j => j.Status == JobStatus.Running),
                    JobsFailed24h = _db.Jobs.Count(j => j.Status == JobStatus.Failed && j.CompletedUtc >= since),
                    JobsSucceeded24h = _db.Jobs.Count(j => j.Status == JobStatus.Succeeded && j.CompletedUtc >= since),
                    ApprovalsWaiting = _db.Jobs.Count(j => j.Status == JobStatus.WaitingForApproval),
                    TempAdminActive = _db.AdminGrants.Count(g => g.Status == TempAdminStatus.Active && g.ExpiresUtc > now),
                    TempAdminRequested = _db.AdminGrants.Count(g => g.Status == TempAdminStatus.Requested),
                    DeploymentsPending = _db.Deployments.Count(d => d.Status == DeploymentStatus.Pending || d.Status == DeploymentStatus.Started),
                    DevicesEncrypted = _db.Devices.Count(d => d.Encryption != null && d.Encryption.Compliance == EncryptionCompliance.Compliant),
                    EncryptionNonCompliant = _db.Devices.Count(d => d.Encryption != null && IsNonCompliant(d.Encryption.Compliance)),
                    ServerVersion = ProductInfo.Version,
                    ServerTimeUtc = now
                };
            }
        }

        // ---------------- Geräte ----------------

        private object UpdateDevice(RequestContext ctx)
        {
            var req = ctx.Body<DeviceUpdateRequest>();
            lock (_db.Sync)
            {
                var d = _db.FindDevice(ctx.Route("id"));
                if (d == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                var owner = string.IsNullOrWhiteSpace(req.OwnerUserName) ? null : req.OwnerUserName.Trim();
                if (owner != null)
                {
                    var u = _db.FindUser(owner);
                    if (u == null) throw HttpError.BadRequest("Benutzer '" + owner + "' existiert nicht.");
                    owner = u.UserName;
                }
                d.OwnerUserName = owner;
                d.Notes = req.Notes;
                if (req.EncryptionExempt.HasValue && req.EncryptionExempt.Value != d.EncryptionExempt)
                {
                    d.EncryptionExempt = req.EncryptionExempt.Value;
                    ApplyCompliance(d);
                    _db.AddAudit(ctx.UserName, d.EncryptionExempt ? "Gerät von Verschlüsselung ausgenommen" : "Ausnahme von Verschlüsselung aufgehoben", d.Hostname);
                }
                if (req.PbaEnabled.HasValue && req.PbaEnabled.Value != d.PbaEnabled)
                {
                    d.PbaEnabled = req.PbaEnabled.Value;
                    _db.AddAudit(ctx.UserName, d.PbaEnabled ? "PBA aktiviert (Pilot)" : "PBA deaktiviert (Pilot)", d.Hostname);
                }
                ApplyCompliance(d); // Besitzer/Ausnahme/PBA beeinflussen die Bewertung
                _db.Save(N.Devices);
                _db.AddAudit(ctx.UserName, "Gerät geändert", d.Hostname, "Besitzer: " + (owner ?? "-"));
                return DeviceView(d);
            }
        }

        private object DeleteDevice(RequestContext ctx)
        {
            lock (_db.Sync)
            {
                var d = _db.FindDevice(ctx.Route("id"));
                if (d == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                var now = DateTime.UtcNow;
                foreach (var j in _db.Jobs.Where(j => j.DeviceId == d.Id && !j.IsFinished))
                {
                    j.Status = JobStatus.Cancelled;
                    j.CompletedUtc = now;
                    j.ResultMessage = "Gerät gelöscht.";
                }
                foreach (var g in _db.AdminGrants.Where(g => g.DeviceId == d.Id &&
                                                              (g.Status == TempAdminStatus.Active || g.Status == TempAdminStatus.Requested)))
                {
                    g.Status = TempAdminStatus.Revoked;
                    g.EndedUtc = now;
                }
                _db.Devices.Remove(d);
                _db.AgentCredentials.Remove(d.Id);
                _db.InventoryRequested.Remove(d.Id);
                _db.EncryptionCommands.Remove(d.Id);
                // Wiederherstellungsschlüssel bleiben erhalten (Suche per Key-ID weiterhin möglich).
                _db.Save(N.Devices, N.Jobs, N.AdminGrants, N.AgentCredentials, N.Flags, N.EncryptionCommands);
                _db.AddAudit(ctx.UserName, "Gerät gelöscht", d.Hostname);
                return new OkResponse();
            }
        }

        private object AdminCreateJob(RequestContext ctx)
        {
            var req = ctx.Body<CreateJobRequest>();
            lock (_db.Sync)
            {
                var d = _db.FindDevice(ctx.Route("id"));
                if (d == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                Package pkg = null;
                if (req.Type == JobType.InstallPackage || req.Type == JobType.UninstallPackage)
                {
                    pkg = _db.FindPackage(Required(req.PackageId, "packageId"));
                    if (pkg == null) throw HttpError.NotFound("Paket nicht gefunden.");
                    if (req.Type == JobType.UninstallPackage && !CanUninstall(pkg))
                        throw HttpError.BadRequest("Für dieses Paket ist keine Deinstallation hinterlegt.");
                }
                if (req.Type == JobType.RunScript &&
                    (req.Parameters == null || !req.Parameters.ContainsKey("script") || string.IsNullOrWhiteSpace(req.Parameters["script"])))
                    throw HttpError.BadRequest("Parameter 'script' fehlt.");
                if (req.Type == JobType.RefreshInventory)
                {
                    _db.InventoryRequested.Add(d.Id);
                    _db.Save(N.Flags);
                }

                var job = CreateJobInternal(d, req.Type, pkg, req.Parameters, ctx.User.UserName, false, JobStatus.Pending);
                _db.Save(N.Jobs);
                _db.AddAudit(ctx.UserName, "Auftrag erstellt", d.Hostname, req.Type + (pkg != null ? ": " + pkg : ""));
                return Json.Clone(job);
            }
        }

        // ---------------- Pakete ----------------

        private static void ValidatePackage(Package p)
        {
            Required(p.Name, "name");
            if ((p.InstallerType == InstallerType.Winget || p.InstallerType == InstallerType.Chocolatey) &&
                string.IsNullOrWhiteSpace(p.PackageManagerId))
                throw HttpError.BadRequest("Für winget/Chocolatey muss eine Paket-ID angegeben werden.");
            if (p.SuccessExitCodes == null || p.SuccessExitCodes.Count == 0) p.SuccessExitCodes = new List<int> { 0, 3010, 1641 };
            if (p.TimeoutMinutes <= 0) p.TimeoutMinutes = 60;
            p.Name = p.Name.Trim();
        }

        private object CreatePackage(RequestContext ctx)
        {
            var p = ctx.Body<Package>();
            ValidatePackage(p);
            lock (_db.Sync)
            {
                p.Id = Ids.New();
                p.FileName = null;
                p.FileSha256 = null;
                p.FileSize = 0;
                p.CreatedUtc = p.ModifiedUtc = DateTime.UtcNow;
                _db.Packages.Add(p);
                _db.Save(N.Packages);
                _db.AddAudit(ctx.UserName, "Paket angelegt", p.ToString());
                return Json.Clone(p);
            }
        }

        private object UpdatePackage(RequestContext ctx)
        {
            var p = ctx.Body<Package>();
            ValidatePackage(p);
            lock (_db.Sync)
            {
                var existing = _db.FindPackage(ctx.Route("id"));
                if (existing == null) throw HttpError.NotFound("Paket nicht gefunden.");
                p.Id = existing.Id;
                p.FileName = existing.FileName;
                p.FileSha256 = existing.FileSha256;
                p.FileSize = existing.FileSize;
                p.CreatedUtc = existing.CreatedUtc;
                p.ModifiedUtc = DateTime.UtcNow;
                _db.Packages[_db.Packages.IndexOf(existing)] = p;
                _db.Save(N.Packages);
                _db.AddAudit(ctx.UserName, "Paket geändert", p.ToString());
                return Json.Clone(p);
            }
        }

        private object DeletePackage(RequestContext ctx)
        {
            Package p;
            lock (_db.Sync)
            {
                p = _db.FindPackage(ctx.Route("id"));
                if (p == null) throw HttpError.NotFound("Paket nicht gefunden.");
                if (_db.Jobs.Any(j => j.PackageId == p.Id && (j.Status == JobStatus.Delivered || j.Status == JobStatus.Running)))
                    throw HttpError.BadRequest("Das Paket wird gerade installiert. Bitte später erneut versuchen.");
                foreach (var j in _db.Jobs.Where(j => j.PackageId == p.Id && (j.Status == JobStatus.Pending || j.Status == JobStatus.WaitingForApproval)))
                {
                    j.Status = JobStatus.Cancelled;
                    j.CompletedUtc = DateTime.UtcNow;
                    j.ResultMessage = "Paket gelöscht.";
                }
                _db.Packages.Remove(p);
                _db.Save(N.Packages, N.Jobs);
                _db.AddAudit(ctx.UserName, "Paket gelöscht", p.ToString());
            }
            try
            {
                var dir = PackageDir(p.Id);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                Log.Warn("Paketordner konnte nicht gelöscht werden: " + ex.Message);
            }
            return new OkResponse();
        }

        private string PackageDir(string packageId)
        {
            var dir = ServerPaths.SafeCombine(_paths.PackagesDir, packageId);
            if (dir == null) throw HttpError.BadRequest("Ungültige Paket-ID.");
            return dir;
        }

        private static string SanitizeFileName(string name)
        {
            name = Path.GetFileName((name ?? "").Replace('\\', '/').Split('/').Last());
            var invalid = Path.GetInvalidFileNameChars();
            var clean = new string(name.Select(c => invalid.Contains(c) || c < 32 ? '_' : c).ToArray()).Trim().Trim('.');
            if (clean.Length == 0) clean = "installer.bin";
            if (clean.Length > 150) clean = clean.Substring(clean.Length - 150);
            return clean;
        }

        private object UploadPackageFile(RequestContext ctx)
        {
            var id = ctx.Route("id");
            var fileName = SanitizeFileName(ctx.Q("fileName"));
            lock (_db.Sync)
            {
                if (_db.FindPackage(id) == null) throw HttpError.NotFound("Paket nicht gefunden.");
            }
            var dir = PackageDir(id);
            Directory.CreateDirectory(dir);
            var tmp = Path.Combine(dir, ".upload-" + Ids.New());
            string sha;
            long size = 0;
            try
            {
                using (var hasher = SHA256.Create())
                using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920))
                {
                    var buffer = new byte[81920];
                    int read;
                    var input = ctx.Request.InputStream;
                    while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                    {
                        hasher.TransformBlock(buffer, 0, read, null, 0);
                        fs.Write(buffer, 0, read);
                        size += read;
                    }
                    hasher.TransformFinalBlock(new byte[0], 0, 0);
                    sha = Hashing.ToHex(hasher.Hash);
                }
                if (size == 0) throw HttpError.BadRequest("Die hochgeladene Datei ist leer.");

                lock (_db.Sync)
                {
                    var p = _db.FindPackage(id);
                    if (p == null) throw HttpError.NotFound("Paket nicht gefunden.");
                    // Alte Dateien entfernen, neue an Ort und Stelle bewegen
                    foreach (var f in Directory.GetFiles(dir))
                    {
                        if (f != tmp) File.Delete(f);
                    }
                    File.Move(tmp, Path.Combine(dir, fileName));
                    p.FileName = fileName;
                    p.FileSha256 = sha;
                    p.FileSize = size;
                    p.ModifiedUtc = DateTime.UtcNow;
                    _db.Save(N.Packages);
                    _db.AddAudit(ctx.UserName, "Paketdatei hochgeladen", p.ToString(), fileName + " (" + Format.Bytes(size) + ")");
                    return Json.Clone(p);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }

        // ---------------- Aufträge ----------------

        private object ListJobs(RequestContext ctx)
        {
            var deviceId = ctx.Q("deviceId");
            JobStatus status;
            bool hasStatus = Enum.TryParse(ctx.Q("status") ?? "", true, out status) && !string.IsNullOrEmpty(ctx.Q("status"));
            lock (_db.Sync)
            {
                IEnumerable<Job> q = _db.Jobs;
                if (!string.IsNullOrEmpty(deviceId)) q = q.Where(j => j.DeviceId == deviceId);
                if (hasStatus) q = q.Where(j => j.Status == status);
                return q.OrderByDescending(j => j.CreatedUtc).Take(Take(ctx, 500, 20000)).Select(Json.Clone).ToList();
            }
        }

        private object ChangeJob(RequestContext ctx, string verb, Action<Job> change)
        {
            lock (_db.Sync)
            {
                var j = _db.Jobs.FirstOrDefault(x => x.Id == ctx.Route("id"));
                if (j == null) throw HttpError.NotFound("Auftrag nicht gefunden.");
                change(j);
                _db.Save(N.Jobs);
                _db.AddAudit(ctx.UserName, "Auftrag " + verb, j.DeviceName, j.Type + (j.PackageName != null ? ": " + j.PackageName : ""));
                return Json.Clone(j);
            }
        }

        private object RetryJob(RequestContext ctx)
        {
            lock (_db.Sync)
            {
                var old = _db.Jobs.FirstOrDefault(x => x.Id == ctx.Route("id"));
                if (old == null) throw HttpError.NotFound("Auftrag nicht gefunden.");
                var d = _db.FindDevice(old.DeviceId);
                if (d == null) throw HttpError.BadRequest("Das Gerät existiert nicht mehr.");
                Package pkg = null;
                if (old.PackageId != null)
                {
                    pkg = _db.FindPackage(old.PackageId);
                    if (pkg == null) throw HttpError.BadRequest("Das Paket existiert nicht mehr.");
                }
                var job = CreateJobInternal(d, old.Type, pkg, new Dictionary<string, string>(old.Parameters ?? new Dictionary<string, string>()),
                    ctx.User.UserName, false, JobStatus.Pending);
                _db.Save(N.Jobs);
                _db.AddAudit(ctx.UserName, "Auftrag wiederholt", d.Hostname, old.Type + (pkg != null ? ": " + pkg : ""));
                return Json.Clone(job);
            }
        }

        // ---------------- Admin auf Zeit ----------------

        private object AdminCreateGrant(RequestContext ctx)
        {
            var req = ctx.Body<TempAdminRequest>();
            lock (_db.Sync)
            {
                var d = _db.FindDevice(Required(req.DeviceId, "deviceId"));
                if (d == null) throw HttpError.NotFound("Gerät nicht gefunden.");
                var account = req.Account;
                if (string.IsNullOrWhiteSpace(account) && d.OwnerUserName != null)
                {
                    var owner = _db.FindUser(d.OwnerUserName);
                    if (owner != null) account = owner.WindowsAccount;
                }
                account = Required(account, "account");
                int duration = req.DurationMinutes > 0 ? req.DurationMinutes : _db.Settings.TempAdminDefaultMinutes;
                duration = Math.Max(1, Math.Min(duration, 7 * 24 * 60));
                if (_db.AdminGrants.Any(g => g.DeviceId == d.Id && string.Equals(g.Account, account, StringComparison.OrdinalIgnoreCase) &&
                                             (g.Status == TempAdminStatus.Active || g.Status == TempAdminStatus.Requested)))
                    throw HttpError.BadRequest("Für dieses Konto besteht auf dem Gerät bereits eine aktive oder angefragte Freigabe.");

                var grant = new TempAdminGrant
                {
                    Id = Ids.New(),
                    DeviceId = d.Id,
                    DeviceName = d.Hostname,
                    Account = account,
                    Reason = req.Reason,
                    DurationMinutes = duration,
                    RequestedBy = ctx.User.UserName,
                    RequestedUtc = DateTime.UtcNow
                };
                ActivateGrant(grant, ctx.User.UserName);
                _db.AdminGrants.Add(grant);
                _db.Save(N.AdminGrants);
                _db.AddAudit(ctx.UserName, "Admin auf Zeit erteilt", d.Hostname, account + ", " + duration + " min");
                return Json.Clone(grant);
            }
        }

        private object ChangeGrant(RequestContext ctx, string verb, Action<TempAdminGrant> change)
        {
            lock (_db.Sync)
            {
                var g = _db.AdminGrants.FirstOrDefault(x => x.Id == ctx.Route("id"));
                if (g == null) throw HttpError.NotFound("Freigabe nicht gefunden.");
                change(g);
                _db.Save(N.AdminGrants);
                _db.AddAudit(ctx.UserName, "Admin auf Zeit " + verb, g.DeviceName, g.Account);
                return Json.Clone(g);
            }
        }

        // ---------------- Benutzer ----------------

        private static void ApplyUserFields(PortalUser target, PortalUser src)
        {
            target.DisplayName = src.DisplayName;
            target.Email = src.Email;
            target.Role = src.Role;
            target.Enabled = src.Enabled;
            target.WindowsAccount = string.IsNullOrWhiteSpace(src.WindowsAccount) ? null : src.WindowsAccount.Trim();
            target.CanRequestTempAdmin = src.CanRequestTempAdmin;
            target.MaxTempAdminMinutes = src.MaxTempAdminMinutes > 0 ? src.MaxTempAdminMinutes : 60;
        }

        private object CreateUser(RequestContext ctx)
        {
            var req = ctx.Body<UserUpsertRequest>();
            if (req.User == null) throw HttpError.BadRequest("Benutzerdaten fehlen.");
            var name = Required(req.User.UserName, "userName");
            bool directory = req.User.IsDirectoryUser;
            if (directory) name = DirectoryAuth.ToSam(name).ToLowerInvariant();
            if (name.Length == 0 || name.Length > 64 || name.Any(c => char.IsWhiteSpace(c) || c == '/' || c == '\\'))
                throw HttpError.BadRequest("Ungültiger Benutzername (keine Leerzeichen oder Schrägstriche).");
            string hash = null;
            if (directory)
            {
                if (!string.IsNullOrEmpty(req.Password))
                    throw HttpError.BadRequest("AD-Benutzer haben kein lokales Passwort – die Anmeldung erfolgt mit dem AD-Kennwort.");
            }
            else
            {
                ValidatePassword(req.Password);
                hash = PasswordHasher.Hash(req.Password);
            }
            lock (_db.Sync)
            {
                if (_db.FindUser(name) != null) throw HttpError.BadRequest("Der Benutzer '" + name + "' existiert bereits.");
                var u = new PortalUser { UserName = name, CreatedUtc = DateTime.UtcNow, PasswordHash = hash, IsDirectoryUser = directory };
                ApplyUserFields(u, req.User);
                _db.Users.Add(u);
                _db.Save(N.Users);
                _db.AddAudit(ctx.UserName, "Benutzer angelegt", name, u.Role.ToString());
                return StripUser(u);
            }
        }

        private object UpdateUser(RequestContext ctx)
        {
            var req = ctx.Body<UserUpsertRequest>();
            if (req.User == null) throw HttpError.BadRequest("Benutzerdaten fehlen.");
            PortalUser result;
            string newHash = null;
            if (!string.IsNullOrEmpty(req.Password))
            {
                ValidatePassword(req.Password);
                newHash = PasswordHasher.Hash(req.Password);
            }
            lock (_db.Sync)
            {
                var u = _db.FindUser(ctx.Route("name"));
                if (u == null) throw HttpError.NotFound("Benutzer nicht gefunden.");
                if (u.IsDirectoryUser && newHash != null)
                    throw HttpError.BadRequest("AD-Benutzer haben kein lokales Passwort.");
                bool isSelf = string.Equals(u.UserName, ctx.User.UserName, StringComparison.OrdinalIgnoreCase);
                if (isSelf && (req.User.Role != UserRole.Admin || !req.User.Enabled))
                    throw HttpError.BadRequest("Sie können sich nicht selbst die Administratorrechte entziehen oder sich deaktivieren.");
                if (u.Role == UserRole.Admin && (req.User.Role != UserRole.Admin || !req.User.Enabled) &&
                    _db.Users.Count(x => x.Role == UserRole.Admin && x.Enabled) <= 1)
                    throw HttpError.BadRequest("Es muss mindestens ein aktiver Administrator existieren.");
                ApplyUserFields(u, req.User);
                if (newHash != null) u.PasswordHash = newHash;
                _db.Save(N.Users);
                _db.AddAudit(ctx.UserName, "Benutzer geändert", u.UserName);
                if (!u.Enabled || newHash != null) _sessions.RemoveUser(u.UserName, isSelf ? ctx.Token : null);
                RecomputeAllCompliance(); // Rolle/Aktiv-Status beeinflussen die PBA-Benutzerlisten
                result = StripUser(u);
            }
            if (newHash != null) CapturePbaCredential(result.UserName, req.Password);
            return result;
        }

        private object DeleteUser(RequestContext ctx)
        {
            lock (_db.Sync)
            {
                var u = _db.FindUser(ctx.Route("name"));
                if (u == null) throw HttpError.NotFound("Benutzer nicht gefunden.");
                if (string.Equals(u.UserName, ctx.User.UserName, StringComparison.OrdinalIgnoreCase))
                    throw HttpError.BadRequest("Sie können sich nicht selbst löschen.");
                if (u.Role == UserRole.Admin && _db.Users.Count(x => x.Role == UserRole.Admin && x.Enabled) <= 1 && u.Enabled)
                    throw HttpError.BadRequest("Der letzte Administrator kann nicht gelöscht werden.");
                _db.Users.Remove(u);
                foreach (var d in _db.Devices.Where(d => string.Equals(d.OwnerUserName, u.UserName, StringComparison.OrdinalIgnoreCase)))
                    d.OwnerUserName = null;
                _db.Save(N.Users, N.Devices);
                _sessions.RemoveUser(u.UserName);
                RemovePbaCredential(u.UserName);
                RecomputeAllCompliance();
                _db.AddAudit(ctx.UserName, "Benutzer gelöscht", u.UserName);
                return new OkResponse();
            }
        }

        private object SetUserPassword(RequestContext ctx)
        {
            var req = ctx.Body<SetPasswordRequest>();
            lock (_db.Sync)
            {
                var existing = _db.FindUser(ctx.Route("name"));
                if (existing != null && existing.IsDirectoryUser)
                    throw HttpError.BadRequest("AD-Benutzer haben kein lokales Passwort – das Kennwort wird im Active Directory verwaltet.");
            }
            ValidatePassword(req.NewPassword);
            var hash = PasswordHasher.Hash(req.NewPassword);
            string userName;
            lock (_db.Sync)
            {
                var u = _db.FindUser(ctx.Route("name"));
                if (u == null) throw HttpError.NotFound("Benutzer nicht gefunden.");
                userName = u.UserName;
                u.PasswordHash = hash;
                _db.Save(N.Users);
                _db.AddAudit(ctx.UserName, "Passwort zurückgesetzt", u.UserName);
                bool isSelf = string.Equals(u.UserName, ctx.User.UserName, StringComparison.OrdinalIgnoreCase);
                _sessions.RemoveUser(u.UserName, isSelf ? ctx.Token : null);
            }
            CapturePbaCredential(userName, req.NewPassword);
            return new OkResponse { Message = "Passwort gesetzt." };
        }

        // ---------------- OS-Images / Deployments ----------------

        private object SaveOsImage(RequestContext ctx, bool create)
        {
            var img = ctx.Body<OsImage>();
            img.Name = Required(img.Name, "name");
            img.WimPath = Required(img.WimPath, "wimPath").Replace('/', '\\').TrimStart('\\');
            if (img.ImageIndex <= 0) img.ImageIndex = 1;
            lock (_db.Sync)
            {
                if (create)
                {
                    img.Id = Ids.New();
                    img.CreatedUtc = DateTime.UtcNow;
                    _db.OsImages.Add(img);
                }
                else
                {
                    var existing = _db.FindOsImage(ctx.Route("id"));
                    if (existing == null) throw HttpError.NotFound("Image nicht gefunden.");
                    img.Id = existing.Id;
                    img.CreatedUtc = existing.CreatedUtc;
                    _db.OsImages[_db.OsImages.IndexOf(existing)] = img;
                    foreach (var d in _db.Deployments.Where(d => d.OsImageId == img.Id)) d.OsImageName = img.Name;
                }
                _db.Save(N.OsImages, N.Deployments);
                _db.AddAudit(ctx.UserName, create ? "OS-Image angelegt" : "OS-Image geändert", img.Name, img.WimPath + " #" + img.ImageIndex);
                return Json.Clone(img);
            }
        }

        private object SaveDeployment(RequestContext ctx, bool create)
        {
            var d = ctx.Body<OsDeployment>();
            var mac = MacAddress.Normalize(d.MacAddress);
            if (mac == null) throw HttpError.BadRequest("Ungültige MAC-Adresse.");
            d.MacAddress = mac;
            lock (_db.Sync)
            {
                var img = _db.FindOsImage(Required(d.OsImageId, "osImageId"));
                if (img == null) throw HttpError.BadRequest("Das gewählte Betriebssystem-Image existiert nicht.");
                d.OsImageName = img.Name;
                d.ComputerName = SanitizeComputerNameSafe(d.ComputerName, mac);
                var s = _db.Settings;
                if (string.IsNullOrWhiteSpace(d.Locale)) d.Locale = s.DefaultLocale;
                if (string.IsNullOrWhiteSpace(d.TimeZone)) d.TimeZone = s.DefaultTimeZone;
                if (string.IsNullOrWhiteSpace(d.LocalAdminUser)) d.LocalAdminUser = s.DefaultLocalAdminUser;
                if (d.PackageIds == null) d.PackageIds = new List<string>();
                d.PackageIds = d.PackageIds.Where(pid => _db.FindPackage(pid) != null).Distinct().ToList();
                if (!string.IsNullOrWhiteSpace(d.OwnerUserName))
                {
                    var u = _db.FindUser(d.OwnerUserName.Trim());
                    if (u == null) throw HttpError.BadRequest("Benutzer '" + d.OwnerUserName + "' existiert nicht.");
                    d.OwnerUserName = u.UserName;
                }
                else d.OwnerUserName = null;
                if (!string.IsNullOrEmpty(d.DeviceId) && _db.FindDevice(d.DeviceId) == null) d.DeviceId = null;

                string id = create ? null : ctx.Route("id");
                if (_db.Deployments.Any(x => x.Id != id && x.MacAddress == mac &&
                                             (x.Status == DeploymentStatus.Pending || x.Status == DeploymentStatus.Started)))
                    throw HttpError.BadRequest("Für die MAC-Adresse " + mac + " existiert bereits ein offenes Deployment.");

                if (create)
                {
                    d.Id = Ids.New();
                    d.Status = DeploymentStatus.Pending;
                    d.CreatedBy = ctx.User.UserName;
                    d.CreatedUtc = DateTime.UtcNow;
                    d.StartedUtc = d.CompletedUtc = null;
                    d.StatusMessage = null;
                    _db.Deployments.Add(d);
                }
                else
                {
                    var existing = _db.Deployments.FirstOrDefault(x => x.Id == id);
                    if (existing == null) throw HttpError.NotFound("Deployment nicht gefunden.");
                    d.Id = existing.Id;
                    d.Status = existing.Status;
                    d.CreatedBy = existing.CreatedBy;
                    d.CreatedUtc = existing.CreatedUtc;
                    d.StartedUtc = existing.StartedUtc;
                    d.CompletedUtc = existing.CompletedUtc;
                    d.StatusMessage = existing.StatusMessage;
                    _db.Deployments[_db.Deployments.IndexOf(existing)] = d;
                }
                _db.Save(N.Deployments);
                _db.AddAudit(ctx.UserName, create ? "Deployment geplant" : "Deployment geändert", d.ComputerName, mac + ", " + img.Name);
                return Json.Clone(d);
            }
        }

        private object ChangeDeployment(RequestContext ctx, string verb, Action<OsDeployment> change)
        {
            lock (_db.Sync)
            {
                var d = _db.Deployments.FirstOrDefault(x => x.Id == ctx.Route("id"));
                if (d == null) throw HttpError.NotFound("Deployment nicht gefunden.");
                change(d);
                _db.Save(N.Deployments);
                _db.AddAudit(ctx.UserName, "Deployment " + verb, d.ComputerName, d.MacAddress);
                return Json.Clone(d);
            }
        }

        // ---------------- Einstellungen ----------------

        private object UpdateSettings(RequestContext ctx)
        {
            var s = ctx.Body<ServerSettings>();
            ServerSettings copy;
            lock (_db.Sync)
            {
                var old = _db.Settings;
                if (string.IsNullOrWhiteSpace(s.EnrollmentKey)) s.EnrollmentKey = old.EnrollmentKey;
                if (string.IsNullOrWhiteSpace(s.PublicBaseUrl)) throw HttpError.BadRequest("Die öffentliche Server-URL ist erforderlich.");
                Uri uri;
                if (!Uri.TryCreate(s.PublicBaseUrl.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https"))
                    throw HttpError.BadRequest("Die öffentliche Server-URL muss mit http:// oder https:// beginnen.");
                s.PublicBaseUrl = s.PublicBaseUrl.Trim().TrimEnd('/');
                if (!string.IsNullOrWhiteSpace(s.PxeServerIp))
                {
                    System.Net.IPAddress ip;
                    if (!System.Net.IPAddress.TryParse(s.PxeServerIp.Trim(), out ip)) throw HttpError.BadRequest("Ungültige PXE-Server-IP.");
                    s.PxeServerIp = ip.ToString();
                }
                if (s.AgentPollIntervalSeconds < 10) s.AgentPollIntervalSeconds = 10;
                if (s.InventoryIntervalHours < 1) s.InventoryIntervalHours = 1;
                if (s.TempAdminMaxMinutes < 5) s.TempAdminMaxMinutes = 5;
                if (s.TempAdminDefaultMinutes < 5) s.TempAdminDefaultMinutes = 5;
                if (s.TempAdminDefaultMinutes > s.TempAdminMaxMinutes) s.TempAdminDefaultMinutes = s.TempAdminMaxMinutes;
                if (s.Encryption == null) s.Encryption = old.Encryption ?? new EncryptionPolicy();
                s.Encryption.MinPinLength = Math.Max(4, Math.Min(20, s.Encryption.MinPinLength));
                if (s.Encryption.Method != BitLockerEncryptionMethod.XtsAes128 && s.Encryption.Method != BitLockerEncryptionMethod.XtsAes256)
                    s.Encryption.Method = BitLockerEncryptionMethod.XtsAes256;
                if (s.Encryption.PbaIterations < 10000 || s.Encryption.PbaIterations > 1000000)
                    throw HttpError.BadRequest("PBA-Iterationen müssen zwischen 10.000 und 1.000.000 liegen.");
                if (s.Encryption.PbaMaxFailedAttempts < 3 || s.Encryption.PbaMaxFailedAttempts > 20)
                    throw HttpError.BadRequest("PBA-Fehlversuche bis zur Sperre müssen zwischen 3 und 20 liegen.");
                s.Encryption.PbaOrganization = (s.Encryption.PbaOrganization ?? string.Empty).Trim();
                s.Encryption.PbaMessage = (s.Encryption.PbaMessage ?? string.Empty).Trim();

                if (s.Directory == null) s.Directory = old.Directory ?? new DirectorySettings();
                var dir = s.Directory;
                dir.Server = Trim(dir.Server);
                dir.DomainDns = Trim(dir.DomainDns);
                dir.DomainNetbios = Trim(dir.DomainNetbios);
                dir.BaseDn = Trim(dir.BaseDn);
                dir.UserGroupDn = Trim(dir.UserGroupDn);
                dir.AdminGroupDn = Trim(dir.AdminGroupDn);
                if (dir.Port == 0) dir.Port = dir.UseSsl ? 636 : 389;
                if (dir.Port < 1 || dir.Port > 65535) throw HttpError.BadRequest("Ungültiger LDAP-Port (1–65535).");
                if (dir.Enabled)
                {
                    if (string.IsNullOrEmpty(dir.Server)) throw HttpError.BadRequest("Für die AD-Anmeldung ist ein Domänencontroller (Server) erforderlich.");
                    if (string.IsNullOrEmpty(dir.DomainDns)) throw HttpError.BadRequest("Für die AD-Anmeldung ist der DNS-Name der Domäne erforderlich.");
                }
                var oldDir = Json.Serialize(old.Directory ?? new DirectorySettings());
                var oldEnc = Json.Serialize(old.Encryption);
                s.ModifiedUtc = DateTime.UtcNow;
                _db.Settings = s;
                _db.Save(N.Settings);
                _db.AddAudit(ctx.UserName, "Einstellungen geändert", "Server");
                if (oldDir != Json.Serialize(s.Directory))
                    _db.AddAudit(ctx.UserName, "AD-Anbindung geändert", "Server",
                        s.Directory.Enabled ? "aktiv: " + s.Directory.Server + ":" + s.Directory.Port + (s.Directory.UseSsl ? " (LDAPS)" : "") : "inaktiv");
                if (oldEnc != Json.Serialize(s.Encryption))
                {
                    _db.AddAudit(ctx.UserName, "Verschlüsselungsrichtlinie geändert", "Bibi Endpoint Protection",
                        (s.Encryption.Enabled ? "aktiv" : "inaktiv") + ", " + s.Encryption.Method + (s.Encryption.RequirePin ? ", TPM+PIN" : ", nur TPM"));
                    RecomputeAllCompliance();
                }
                copy = Json.Clone(s);
            }
            _pxe.Apply(copy);
            return copy;
        }
    
        private static string Trim(string v)
        {
            return string.IsNullOrWhiteSpace(v) ? null : v.Trim();
        }
    }
}
