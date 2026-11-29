using System;
using System.Collections.Generic;
using System.Linq;
using Bente24.Server.Data;
using Bente24.Server.Http;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    public partial class ServerApp
    {
        private void MapAuthAndPortalRoutes()
        {
            // ---------------- Auth ----------------
            _router.Post("/api/auth/login", AuthLevel.Anonymous, Login);
            _router.Post("/api/auth/logout", AuthLevel.User, ctx =>
            {
                _sessions.Remove(ctx.Token);
                return new OkResponse { Message = "Abgemeldet." };
            });
            _router.Get("/api/auth/me", AuthLevel.User, ctx => ctx.User);
            _router.Post("/api/auth/password", AuthLevel.User, ChangePassword);

            // ---------------- Portal ----------------
            _router.Get("/api/portal/info", AuthLevel.Anonymous, ctx =>
            {
                lock (_db.Sync)
                {
                    var s = _db.Settings;
                    return new PortalInfo
                    {
                        Title = s.PortalTitle,
                        TempAdminMaxMinutes = s.TempAdminMaxMinutes,
                        TempAdminDefaultMinutes = s.TempAdminDefaultMinutes,
                        ServerVersion = ProductInfo.Version
                    };
                }
            });
            _router.Get("/api/portal/catalog", AuthLevel.User, ctx =>
            {
                lock (_db.Sync)
                {
                    return _db.Packages.Where(p => p.InCatalog)
                        .OrderBy(p => p.Category ?? "").ThenBy(p => p.Name)
                        .Select(ToCatalogItem).ToList();
                }
            });
            _router.Get("/api/portal/devices", AuthLevel.User, ctx =>
            {
                lock (_db.Sync)
                {
                    return VisibleDevices(ctx).OrderBy(d => d.Hostname).Select(DeviceListView).ToList();
                }
            });
            _router.Post("/api/portal/install", AuthLevel.User, PortalInstall);
            _router.Get("/api/portal/jobs", AuthLevel.User, ctx =>
            {
                lock (_db.Sync)
                {
                    return _db.Jobs.Where(j => string.Equals(j.CreatedBy, ctx.User.UserName, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(j => j.CreatedUtc).Take(Take(ctx, 200, 1000))
                        .Select(Json.Clone).ToList();
                }
            });
            _router.Get("/api/portal/admingrants", AuthLevel.User, ctx =>
            {
                lock (_db.Sync)
                {
                    return _db.AdminGrants.Where(g => string.Equals(g.RequestedBy, ctx.User.UserName, StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(g => g.RequestedUtc).Take(Take(ctx, 100, 1000))
                        .Select(Json.Clone).ToList();
                }
            });
            _router.Post("/api/portal/admingrants", AuthLevel.User, PortalRequestTempAdmin);
            _router.Post("/api/portal/admingrants/{id}/end", AuthLevel.User, ctx =>
            {
                lock (_db.Sync)
                {
                    var g = _db.AdminGrants.FirstOrDefault(x => x.Id == ctx.Route("id"));
                    if (g == null) throw HttpError.NotFound("Freigabe nicht gefunden.");
                    if (!ctx.IsAdmin && !string.Equals(g.RequestedBy, ctx.User.UserName, StringComparison.OrdinalIgnoreCase))
                        throw HttpError.Forbidden();
                    if (g.Status != TempAdminStatus.Active && g.Status != TempAdminStatus.Requested)
                        throw HttpError.BadRequest("Die Freigabe ist nicht mehr aktiv.");
                    g.Status = TempAdminStatus.Revoked;
                    g.EndedUtc = DateTime.UtcNow;
                    _db.Save(N.AdminGrants);
                    _db.AddAudit(ctx.UserName, "Admin auf Zeit beendet", g.DeviceName, g.Account);
                    return Json.Clone(g);
                }
            });
        }

        private IEnumerable<Device> VisibleDevices(RequestContext ctx)
        {
            if (ctx.IsAdmin) return _db.Devices;
            return _db.Devices.Where(d => string.Equals(d.OwnerUserName, ctx.User.UserName, StringComparison.OrdinalIgnoreCase));
        }

        private Device GetOwnDevice(RequestContext ctx, string deviceId)
        {
            var device = _db.FindDevice(deviceId);
            if (device == null) throw HttpError.NotFound("Gerät nicht gefunden.");
            if (!ctx.IsAdmin && !string.Equals(device.OwnerUserName, ctx.User.UserName, StringComparison.OrdinalIgnoreCase))
                throw HttpError.Forbidden("Dieses Gerät ist Ihnen nicht zugeordnet.");
            return device;
        }

        private object Login(RequestContext ctx)
        {
            var req = ctx.Body<LoginRequest>();
            if (string.IsNullOrWhiteSpace(req.UserName) || string.IsNullOrEmpty(req.Password))
                throw HttpError.BadRequest("Benutzername und Passwort angeben.");

            PortalUser user;
            string hash;
            lock (_db.Sync)
            {
                user = _db.FindUser(req.UserName.Trim());
                hash = user != null ? user.PasswordHash : null;
            }
            // Verifikation außerhalb des Locks (PBKDF2 ist absichtlich langsam)
            bool ok = user != null && user.Enabled && PasswordHasher.Verify(req.Password, hash);
            if (!ok)
            {
                System.Threading.Thread.Sleep(400);
                lock (_db.Sync) _db.AddAudit(req.UserName, "Anmeldung fehlgeschlagen", "Portal", ctx.Request.RemoteEndPoint != null ? ctx.Request.RemoteEndPoint.Address.ToString() : null);
                throw HttpError.Unauthorized("Benutzername oder Passwort falsch.");
            }
            lock (_db.Sync)
            {
                user.LastLoginUtc = DateTime.UtcNow;
                _db.Save(N.Users);
            }
            var session = _sessions.Create(user);
            return new LoginResponse
            {
                Token = session.Token,
                UserName = user.UserName,
                DisplayName = user.DisplayName,
                Role = user.Role,
                ExpiresUtc = session.ExpiresUtc
            };
        }

        private object ChangePassword(RequestContext ctx)
        {
            var req = ctx.Body<ChangePasswordRequest>();
            ValidatePassword(req.NewPassword);
            lock (_db.Sync)
            {
                var user = _db.FindUser(ctx.User.UserName);
                if (user == null || !PasswordHasher.Verify(req.OldPassword, user.PasswordHash))
                    throw HttpError.BadRequest("Das bisherige Passwort ist falsch.");
                user.PasswordHash = PasswordHasher.Hash(req.NewPassword);
                _db.Save(N.Users);
                _db.AddAudit(ctx.UserName, "Passwort geändert", user.UserName);
            }
            _sessions.RemoveUser(ctx.User.UserName, ctx.Token);
            return new OkResponse { Message = "Passwort geändert." };
        }

        private static void ValidatePassword(string pw)
        {
            if (string.IsNullOrEmpty(pw) || pw.Length < 8)
                throw HttpError.BadRequest("Das Passwort muss mindestens 8 Zeichen lang sein.");
        }

        private object PortalInstall(RequestContext ctx)
        {
            var req = ctx.Body<PortalInstallRequest>();
            lock (_db.Sync)
            {
                var device = GetOwnDevice(ctx, Required(req.DeviceId, "deviceId"));
                var pkg = _db.FindPackage(Required(req.PackageId, "packageId"));
                if (pkg == null || (!pkg.InCatalog && !ctx.IsAdmin)) throw HttpError.NotFound("Paket nicht im Katalog.");
                if (req.Uninstall && !CanUninstall(pkg))
                    throw HttpError.BadRequest("Für dieses Paket ist keine Deinstallation hinterlegt.");

                var type = req.Uninstall ? JobType.UninstallPackage : JobType.InstallPackage;
                var open = _db.Jobs.FirstOrDefault(j => j.DeviceId == device.Id && j.PackageId == pkg.Id && j.Type == type && !j.IsFinished);
                if (open != null)
                    throw HttpError.BadRequest("Für dieses Paket gibt es auf " + device.Hostname + " bereits einen offenen Auftrag.");

                bool needsApproval = !ctx.IsAdmin && (pkg.RequiresApproval || !_db.Settings.AutoApproveCatalogRequests);
                var job = CreateJobInternal(device, type, pkg, null, ctx.User.UserName, true,
                    needsApproval ? JobStatus.WaitingForApproval : JobStatus.Pending);
                if (!needsApproval) job.ApprovedBy = ctx.IsAdmin ? ctx.User.UserName : "auto";
                _db.Save(N.Jobs);
                _db.AddAudit(ctx.UserName, req.Uninstall ? "Deinstallation angefordert" : "Installation angefordert",
                    device.Hostname, pkg.ToString() + (needsApproval ? " (wartet auf Genehmigung)" : ""));
                return Json.Clone(job);
            }
        }

        private object PortalRequestTempAdmin(RequestContext ctx)
        {
            var req = ctx.Body<TempAdminRequest>();
            lock (_db.Sync)
            {
                var device = GetOwnDevice(ctx, Required(req.DeviceId, "deviceId"));
                var user = _db.FindUser(ctx.User.UserName);
                var s = _db.Settings;
                if (!ctx.IsAdmin && !user.CanRequestTempAdmin)
                    throw HttpError.Forbidden("Sie dürfen keine Administratorrechte auf Zeit anfordern.");

                string account = ctx.IsAdmin && !string.IsNullOrWhiteSpace(req.Account) ? req.Account.Trim() : user.WindowsAccount;
                if (string.IsNullOrWhiteSpace(account))
                    throw HttpError.BadRequest("Für Ihr Konto ist kein Windows-Konto hinterlegt. Bitte wenden Sie sich an den Administrator.");
                account = account.Trim();

                int max = Math.Max(1, Math.Min(user.MaxTempAdminMinutes > 0 ? user.MaxTempAdminMinutes : s.TempAdminMaxMinutes, s.TempAdminMaxMinutes));
                if (ctx.IsAdmin) max = Math.Max(max, s.TempAdminMaxMinutes);
                int duration = req.DurationMinutes > 0 ? req.DurationMinutes : s.TempAdminDefaultMinutes;
                duration = Math.Max(5, Math.Min(duration, max));

                if (_db.AdminGrants.Any(g => g.DeviceId == device.Id &&
                                             string.Equals(g.Account, account, StringComparison.OrdinalIgnoreCase) &&
                                             (g.Status == TempAdminStatus.Active || g.Status == TempAdminStatus.Requested)))
                    throw HttpError.BadRequest("Für dieses Gerät besteht bereits eine aktive oder angefragte Freigabe.");

                var grant = new TempAdminGrant
                {
                    Id = Ids.New(),
                    DeviceId = device.Id,
                    DeviceName = device.Hostname,
                    Account = account,
                    Reason = req.Reason,
                    DurationMinutes = duration,
                    Status = TempAdminStatus.Requested,
                    RequestedBy = user.UserName,
                    RequestedUtc = DateTime.UtcNow
                };
                if (ctx.IsAdmin || s.AutoApproveTempAdmin)
                    ActivateGrant(grant, ctx.IsAdmin ? user.UserName : "auto");
                _db.AdminGrants.Add(grant);
                _db.Save(N.AdminGrants);
                _db.AddAudit(ctx.UserName, "Admin auf Zeit angefordert", device.Hostname,
                    account + ", " + duration + " min" + (grant.Status == TempAdminStatus.Active ? " (aktiv)" : " (wartet auf Genehmigung)") +
                    (string.IsNullOrEmpty(req.Reason) ? "" : ", Grund: " + req.Reason));
                return Json.Clone(grant);
            }
        }
    }
}
