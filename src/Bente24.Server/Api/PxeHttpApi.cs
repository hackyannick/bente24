using System;
using System.Linq;
using System.Text;
using Bente24.Pxe;
using Bente24.Server.Hosting;
using Bente24.Server.Http;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    public partial class ServerApp
    {
        private void MapPxeRoutes()
        {
            _router.Get("/pxe/boot.ipxe", AuthLevel.Anonymous, PxeBootScript);
            _router.Get("/pxe/files/{*path}", AuthLevel.Anonymous, ctx =>
            {
                var file = ServerPaths.SafeCombine(_paths.PxeHttpDir, ctx.Route("path"));
                if (file == null || !System.IO.File.Exists(file))
                {
                    _pxe.AddLog("HTTP: Datei nicht gefunden: " + ctx.Route("path"));
                    throw HttpError.NotFound("Datei nicht gefunden.");
                }
                if (ctx.Request.HttpMethod == "GET" && string.IsNullOrEmpty(ctx.Request.Headers["Range"]))
                    _pxe.AddLog("HTTP: " + ClientIp(ctx) + " lädt " + ctx.Route("path"));
                FileSender.Send(ctx, file, "application/octet-stream", true);
                return Handled.Instance;
            });
            _router.Get("/pxe/deploy/{id}/{file}", AuthLevel.Anonymous, PxeDeployFile);
        }

        private static string ClientIp(RequestContext ctx)
        {
            return ctx.Request.RemoteEndPoint != null ? ctx.Request.RemoteEndPoint.Address.ToString() : "?";
        }

        private static TextResult Script(string text)
        {
            return new TextResult(text, "text/plain; charset=utf-8");
        }

        private string SanitizeComputerNameSafe(string name, string mac)
        {
            try
            {
                return PxeScripts.SanitizeComputerName(name, mac);
            }
            catch (NotImplementedException)
            {
                // Fallback, solange die PXE-Bibliothek nicht vollständig ist
                var sb = new StringBuilder();
                foreach (var c in (name ?? "").ToUpperInvariant())
                {
                    if ((c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-') sb.Append(c);
                }
                var clean = sb.ToString().Trim('-');
                if (clean.Length > 15) clean = clean.Substring(0, 15).TrimEnd('-');
                if (clean.Length == 0 || clean.All(char.IsDigit))
                {
                    var hex = (mac ?? "").Replace(":", "").PadLeft(6, '0');
                    clean = "PC-" + hex.Substring(hex.Length - 6);
                }
                return clean;
            }
        }

        private object PxeBootScript(RequestContext ctx)
        {
            ServerSettings s;
            lock (_db.Sync) s = Json.Clone(_db.Settings);
            var baseUrl = (s.PublicBaseUrl ?? "").TrimEnd('/');

            if (!s.PxeEnabled)
            {
                _pxe.AddLog("iPXE-Anfrage von " + ClientIp(ctx) + ", PXE deaktiviert → lokaler Start");
                return Script(PxeScripts.LocalBoot());
            }

            var rawMac = ctx.Q("mac");
            if (string.IsNullOrEmpty(rawMac))
            {
                _pxe.AddLog("iPXE-Bootstrap für " + ClientIp(ctx));
                return Script(PxeScripts.Bootstrap(baseUrl));
            }
            var mac = MacAddress.Normalize(rawMac);
            if (mac == null)
                return Script(PxeScripts.Message("Ungültige MAC-Adresse: " + rawMac, true));

            lock (_db.Sync)
            {
                var pending = _db.Deployments.FirstOrDefault(d => d.MacAddress == mac && d.Status == DeploymentStatus.Pending);
                if (pending != null)
                {
                    var img = _db.FindOsImage(pending.OsImageId);
                    if (img == null)
                    {
                        pending.Status = DeploymentStatus.Failed;
                        pending.StatusMessage = "OS-Image existiert nicht mehr.";
                        _db.Save(N.Deployments);
                        _pxe.AddLog(mac + ": Deployment fehlgeschlagen – Image fehlt");
                        return Script(PxeScripts.Message("Das zugewiesene Betriebssystem-Image existiert nicht mehr.", true));
                    }
                    var script = PxeScripts.Deploy(baseUrl, pending);
                    pending.Status = DeploymentStatus.Started;
                    pending.StartedUtc = DateTime.UtcNow;
                    pending.StatusMessage = "PXE-Boot von " + ClientIp(ctx) + " – WinPE wird geladen";
                    _db.Save(N.Deployments);
                    _db.AddAudit("pxe", "Deployment gestartet", pending.ComputerName, mac + ", " + pending.OsImageName);
                    _pxe.AddLog(mac + ": Deployment " + pending.ComputerName + " (" + pending.OsImageName + ") gestartet");
                    return Script(script);
                }

                if (_db.Deployments.Any(d => d.MacAddress == mac && d.Status == DeploymentStatus.Started))
                {
                    _pxe.AddLog(mac + ": Deployment läuft bereits → lokaler Start");
                    return Script(PxeScripts.LocalBoot());
                }

                if (s.PxeUnknownClientAction == PxeUnknownClientAction.Menu)
                {
                    var imageId = ctx.Q("image");
                    if (!string.IsNullOrEmpty(imageId) && ctx.Q("confirm") == "1")
                    {
                        var img = _db.FindOsImage(imageId);
                        if (img == null || !img.ShowInPxeMenu)
                            return Script(PxeScripts.Message("Unbekanntes Betriebssystem-Image.", true));
                        var device = _db.Devices.FirstOrDefault(d => d.MacAddresses != null && d.MacAddresses.Contains(mac));
                        var dep = new OsDeployment
                        {
                            Id = Ids.New(),
                            MacAddress = mac,
                            ComputerName = SanitizeComputerNameSafe(ctx.Q("name"), mac),
                            OsImageId = img.Id,
                            OsImageName = img.Name,
                            DeviceId = device != null ? device.Id : null,
                            OwnerUserName = device != null ? device.OwnerUserName : null,
                            Locale = s.DefaultLocale,
                            TimeZone = s.DefaultTimeZone,
                            LocalAdminUser = s.DefaultLocalAdminUser,
                            InstallAgent = true,
                            Status = DeploymentStatus.Started,
                            CreatedBy = "pxe-menu",
                            CreatedUtc = DateTime.UtcNow,
                            StartedUtc = DateTime.UtcNow,
                            StatusMessage = "Über PXE-Menü gestartet von " + ClientIp(ctx)
                        };
                        var script = PxeScripts.Deploy(baseUrl, dep);
                        _db.Deployments.Add(dep);
                        _db.Save(N.Deployments);
                        _db.AddAudit("pxe", "Deployment über PXE-Menü", dep.ComputerName, mac + ", " + img.Name);
                        _pxe.AddLog(mac + ": Deployment über Menü gestartet – " + dep.ComputerName + " / " + img.Name);
                        return Script(script);
                    }
                    _pxe.AddLog(mac + ": unbekannter Client → Menü");
                    return Script(PxeScripts.Menu(baseUrl, _db.OsImages.Where(i => i.ShowInPxeMenu).OrderBy(i => i.Name).ToList(), mac));
                }

                _pxe.AddLog(mac + ": kein Deployment → lokaler Start");
                return Script(PxeScripts.LocalBoot());
            }
        }

        private object PxeDeployFile(RequestContext ctx)
        {
            var file = ctx.Route("file");
            var name = PxeFiles.DeployFiles.FirstOrDefault(f => string.Equals(f, file, StringComparison.OrdinalIgnoreCase));
            if (name == null) throw HttpError.NotFound("Unbekannte Datei.");

            OsDeployment dep;
            OsImage img;
            ServerSettings s;
            lock (_db.Sync)
            {
                dep = _db.Deployments.FirstOrDefault(d => d.Id == ctx.Route("id"));
                if (dep == null || (dep.Status != DeploymentStatus.Started && dep.Status != DeploymentStatus.Pending))
                    throw HttpError.NotFound("Deployment nicht gefunden oder nicht aktiv.");
                img = _db.FindOsImage(dep.OsImageId);
                if (img == null) throw HttpError.NotFound("OS-Image nicht gefunden.");
                dep = Json.Clone(dep);
                img = Json.Clone(img);
                s = Json.Clone(_db.Settings);
            }
            _pxe.AddLog(dep.MacAddress + ": " + ClientIp(ctx) + " lädt " + name);

            switch (name.ToLowerInvariant())
            {
                case "winpeshl.ini": return Script(PxeScripts.WinpeshlIni());
                case "install.cmd": return Script(PxeScripts.InstallCmd(dep, img, s));
                case "unattend.xml": return new TextResult(PxeScripts.Unattend(dep, img, s), "application/xml; charset=utf-8");
                case "setupcomplete.cmd": return Script(PxeScripts.SetupComplete(dep, s));
            }
            throw HttpError.NotFound("Unbekannte Datei.");
        }
    }
}
