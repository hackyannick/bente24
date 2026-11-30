using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Threading;
using Bente24.Server.Data;
using Bente24.Server.Hosting;
using Bente24.Server.Http;
using Bente24.Server.Services;
using Bente24.Shared.Api;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;
using N = Bente24.Server.Data.Database.Names;

namespace Bente24.Server.Api
{
    /// <summary>Die Server-Anwendung: Datenbank, Sitzungen, HTTP-Routen, PXE-Dienste, Housekeeping.</summary>
    public partial class ServerApp : IDisposable
    {
        private readonly ServerPaths _paths;
        private readonly BootstrapConfig _config;
        private readonly Database _db;
        private readonly SessionManager _sessions = new SessionManager();
        private readonly Router _router = new Router();
        private readonly PxeManager _pxe;
        private readonly SecretProtector _secrets;
        private WebServer _web;
        private Timer _housekeeping;

        public ServerApp(ServerPaths paths, BootstrapConfig config)
        {
            _paths = paths;
            _config = config;
            _db = new Database(paths.DbDir);
            _pxe = new PxeManager(paths);
            _secrets = new SecretProtector(paths.DataDir);
        }

        public void Start()
        {
            Log.Info(ProductInfo.Name + " Server " + ProductInfo.Version + " startet, Datenverzeichnis: " + _paths.DataDir);
            _db.Load();
            InitializeFirstRun();

            MapAuthAndPortalRoutes();
            MapAdminRoutes();
            MapAgentRoutes();
            MapPxeRoutes();
            MapEncryptionRoutes();
            MapPbaRoutes();

            _web = new WebServer(_router, Authenticate, ServeStatic);
            _web.Start(_config.HttpPrefixes, _config.HttpPort);

            ServerSettings settings;
            lock (_db.Sync) settings = Json.Clone(_db.Settings);
            _pxe.Apply(settings);

            _housekeeping = new Timer(_ => Housekeeping(), null, TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30));
            Log.Info("Server gestartet. Webportal: " + settings.PublicBaseUrl);
        }

        public void Stop()
        {
            Log.Info("Server wird beendet …");
            if (_housekeeping != null) _housekeeping.Dispose();
            if (_web != null) _web.Dispose();
            _pxe.Dispose();
            _db.SaveAll();
        }

        public void Dispose()
        {
            Stop();
        }

        // ------------------------------------------------------------------
        // Erststart
        // ------------------------------------------------------------------

        private void InitializeFirstRun()
        {
            lock (_db.Sync)
            {
                var s = _db.Settings;
                bool settingsChanged = false;
                if (string.IsNullOrEmpty(s.EnrollmentKey))
                {
                    s.EnrollmentKey = Hashing.NewToken(18);
                    settingsChanged = true;
                }
                if (string.IsNullOrEmpty(s.DefaultLocalAdminPassword))
                {
                    s.DefaultLocalAdminPassword = PasswordHasher.RandomPassword(14);
                    settingsChanged = true;
                }
                if (s.ModifiedUtc == default(DateTime))
                {
                    var ip = GuessLocalIPv4();
                    s.PublicBaseUrl = "http://" + (ip ?? Dns.GetHostName()) + ":" + _config.HttpPort;
                    if (string.IsNullOrEmpty(s.PxeServerIp)) s.PxeServerIp = ip;
                    s.ModifiedUtc = DateTime.UtcNow;
                    settingsChanged = true;
                }
                if (settingsChanged) _db.Save(N.Settings);

                if (_db.Users.Count == 0)
                {
                    var password = PasswordHasher.RandomPassword(16);
                    _db.Users.Add(new PortalUser
                    {
                        UserName = "admin",
                        DisplayName = "Administrator",
                        Role = UserRole.Admin,
                        Enabled = true,
                        CanRequestTempAdmin = true,
                        MaxTempAdminMinutes = 480,
                        PasswordHash = PasswordHasher.Hash(password),
                        CreatedUtc = DateTime.UtcNow
                    });
                    _db.Save(N.Users);
                    var file = Path.Combine(_paths.DataDir, "initial-admin-password.txt");
                    File.WriteAllText(file,
                        "Bente24 – erster Administrator" + Environment.NewLine +
                        "Benutzer: admin" + Environment.NewLine +
                        "Passwort: " + password + Environment.NewLine +
                        "Bitte nach der ersten Anmeldung ändern und diese Datei löschen." + Environment.NewLine);
                    Log.Info("==========================================================");
                    Log.Info(" Erster Start: Benutzer 'admin' angelegt.");
                    Log.Info(" Passwort: " + password);
                    Log.Info(" (auch gespeichert in " + file + ")");
                    Log.Info("==========================================================");
                }
                Log.Info("Registrierungsschlüssel für Agents: " + s.EnrollmentKey);
            }
        }

        private static string GuessLocalIPv4()
        {
            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up || ni.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                        continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address) &&
                            !ua.Address.ToString().StartsWith("169.254."))
                            return ua.Address.ToString();
                    }
                }
            }
            catch
            {
                // ignorieren
            }
            return null;
        }

        // ------------------------------------------------------------------
        // Authentifizierung
        // ------------------------------------------------------------------

        private bool Authenticate(RequestContext ctx, Route route)
        {
            switch (route.Auth)
            {
                case AuthLevel.Anonymous:
                    TryAuthenticateUser(ctx);
                    return true;
                case AuthLevel.Agent:
                    AuthenticateAgent(ctx);
                    return true;
                case AuthLevel.User:
                    if (!TryAuthenticateUser(ctx)) throw HttpError.Unauthorized();
                    return true;
                case AuthLevel.Admin:
                    if (!TryAuthenticateUser(ctx)) throw HttpError.Unauthorized();
                    if (!ctx.IsAdmin) throw HttpError.Forbidden("Diese Funktion ist Administratoren vorbehalten.");
                    return true;
            }
            throw HttpError.Forbidden();
        }

        private bool TryAuthenticateUser(RequestContext ctx)
        {
            var header = ctx.Request.Headers["Authorization"];
            if (string.IsNullOrEmpty(header) || !header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;
            var token = header.Substring(7).Trim();
            var session = _sessions.Validate(token);
            if (session == null) return false;
            lock (_db.Sync)
            {
                var user = _db.FindUser(session.UserName);
                if (user == null || !user.Enabled)
                {
                    _sessions.Remove(token);
                    return false;
                }
                ctx.User = StripUser(user);
            }
            ctx.Token = token;
            return true;
        }

        private void AuthenticateAgent(RequestContext ctx)
        {
            var deviceId = ctx.Request.Headers[AgentHeaders.DeviceId];
            var token = ctx.Request.Headers[AgentHeaders.Token];
            if (string.IsNullOrEmpty(deviceId) || string.IsNullOrEmpty(token))
                throw HttpError.Unauthorized("Agent-Anmeldedaten fehlen.");
            string hash;
            lock (_db.Sync)
            {
                if (!_db.AgentCredentials.TryGetValue(deviceId, out hash) || _db.FindDevice(deviceId) == null)
                    throw HttpError.Unauthorized("Unbekanntes Gerät – bitte neu registrieren.");
            }
            if (!Hashing.SecureEquals(hash, Hashing.Sha256String(token)))
                throw HttpError.Unauthorized("Ungültiges Agent-Token.");
            ctx.AgentDeviceId = deviceId;
        }

        // ------------------------------------------------------------------
        // Statische Dateien (Webportal)
        // ------------------------------------------------------------------

        private bool ServeStatic(RequestContext ctx)
        {
            var method = ctx.Request.HttpMethod;
            if (method != "GET" && method != "HEAD") return false;
            var root = _paths.WwwRoot;
            var rel = ctx.Path == "/" ? "index.html" : ctx.Path;
            string file;
            try
            {
                file = ServerPaths.SafeCombine(root, Uri.UnescapeDataString(rel));
            }
            catch
            {
                return false;
            }
            if (file != null && Directory.Exists(file)) file = Path.Combine(file, "index.html");
            if (file == null || !File.Exists(file)) return false;
            var ext = Path.GetExtension(file).ToLowerInvariant();
            FileSender.Send(ctx, file, null, ext == ".html" || ext == ".js" || ext == ".css");
            return true;
        }

        // ------------------------------------------------------------------
        // Hilfsfunktionen (innerhalb von lock (_db.Sync) aufrufen, wo DB-Zugriff)
        // ------------------------------------------------------------------

        private static PortalUser StripUser(PortalUser user)
        {
            var c = Json.Clone(user);
            c.PasswordHash = null;
            return c;
        }

        private Device DeviceView(Device d)
        {
            var c = Json.Clone(d);
            c.IsOnline = IsOnline(d);
            return c;
        }

        /// <summary>Geräteliste ohne Inventar (kompakter für Listen).</summary>
        private Device DeviceListView(Device d)
        {
            var inv = d.Inventory;
            d.Inventory = null;
            try
            {
                var c = Json.Clone(d);
                c.IsOnline = IsOnline(d);
                // Kleines Inventar-Extrakt für Listen
                if (inv != null)
                {
                    c.Inventory = new Inventory
                    {
                        CpuName = inv.CpuName,
                        CpuCores = inv.CpuCores,
                        TotalMemoryBytes = inv.TotalMemoryBytes,
                        Domain = inv.Domain,
                        LastBootUtc = inv.LastBootUtc,
                        Disks = inv.Disks
                    };
                }
                return c;
            }
            finally
            {
                d.Inventory = inv;
            }
        }

        private bool IsOnline(Device d)
        {
            if (!d.LastSeenUtc.HasValue) return false;
            var window = Math.Max(90, _db.Settings.AgentPollIntervalSeconds * 3);
            return d.LastSeenUtc.Value >= DateTime.UtcNow.AddSeconds(-window);
        }

        private Job CreateJobInternal(Device device, JobType type, Package package, Dictionary<string, string> parameters,
            string createdBy, bool selfService, JobStatus status)
        {
            var job = new Job
            {
                Id = Ids.New(),
                DeviceId = device.Id,
                DeviceName = device.Hostname,
                Type = type,
                PackageId = package != null ? package.Id : null,
                PackageName = package != null ? package.ToString() : null,
                Parameters = parameters ?? new Dictionary<string, string>(),
                Status = status,
                CreatedBy = createdBy,
                IsSelfService = selfService,
                CreatedUtc = DateTime.UtcNow
            };
            if (status == JobStatus.Pending && !selfService) job.ApprovedBy = createdBy;
            _db.Jobs.Add(job);
            return job;
        }

        private static bool CanUninstall(Package p)
        {
            if (!string.IsNullOrWhiteSpace(p.UninstallCommand)) return true;
            if (p.InstallerType == InstallerType.Winget || p.InstallerType == InstallerType.Chocolatey)
                return !string.IsNullOrWhiteSpace(p.PackageManagerId);
            if (p.InstallerType == InstallerType.Msi && p.DetectionType == DetectionType.MsiProductCode)
                return !string.IsNullOrWhiteSpace(p.DetectionValue);
            return false;
        }

        private static CatalogItem ToCatalogItem(Package p)
        {
            return new CatalogItem
            {
                Id = p.Id,
                Name = p.Name,
                Version = p.Version,
                Publisher = p.Publisher,
                Description = p.Description,
                Category = p.Category,
                IconUrl = p.IconUrl,
                RequiresApproval = p.RequiresApproval,
                CanUninstall = CanUninstall(p)
            };
        }

        private void ActivateGrant(TempAdminGrant g, string decidedBy)
        {
            var now = DateTime.UtcNow;
            g.Status = TempAdminStatus.Active;
            g.DecidedBy = decidedBy;
            g.DecidedUtc = now;
            g.StartUtc = now;
            g.ExpiresUtc = now.AddMinutes(g.DurationMinutes);
        }

        private static int Take(RequestContext ctx, int def, int max)
        {
            int t;
            if (!int.TryParse(ctx.Q("take"), out t) || t <= 0) t = def;
            return Math.Min(t, max);
        }

        private static string Required(string value, string fieldName)
        {
            if (string.IsNullOrWhiteSpace(value)) throw HttpError.BadRequest("Feld '" + fieldName + "' ist erforderlich.");
            return value.Trim();
        }

        // ------------------------------------------------------------------
        // Housekeeping
        // ------------------------------------------------------------------

        private void Housekeeping()
        {
            try
            {
                lock (_db.Sync)
                {
                    var now = DateTime.UtcNow;
                    bool grantsChanged = false, jobsChanged = false;

                    foreach (var g in _db.AdminGrants.Where(g => g.Status == TempAdminStatus.Active && g.ExpiresUtc.HasValue && g.ExpiresUtc.Value <= now))
                    {
                        g.Status = TempAdminStatus.Expired;
                        g.EndedUtc = now;
                        grantsChanged = true;
                        Log.Info("Admin auf Zeit abgelaufen: " + g.Account + " auf " + g.DeviceName);
                    }

                    foreach (var j in _db.Jobs.Where(j => j.Status == JobStatus.Delivered || j.Status == JobStatus.Running))
                    {
                        var pkg = j.PackageId != null ? _db.FindPackage(j.PackageId) : null;
                        var timeout = TimeSpan.FromMinutes((pkg != null ? Math.Max(1, pkg.TimeoutMinutes) : 60) + 30);
                        var since = j.StartedUtc ?? j.DeliveredUtc ?? j.CreatedUtc;
                        if (now - since > timeout)
                        {
                            j.Status = JobStatus.Failed;
                            j.CompletedUtc = now;
                            j.ResultMessage = "Zeitüberschreitung – keine Rückmeldung vom Agent.";
                            jobsChanged = true;
                        }
                    }

                    // Alte, abgeschlossene Aufträge begrenzen (max. 20000)
                    if (_db.Jobs.Count > 20000)
                    {
                        var remove = _db.Jobs.Where(j => j.IsFinished).OrderBy(j => j.CreatedUtc).Take(_db.Jobs.Count - 20000).ToList();
                        foreach (var j in remove) _db.Jobs.Remove(j);
                        jobsChanged = true;
                    }

                    if (grantsChanged) _db.Save(N.AdminGrants);
                    if (jobsChanged) _db.Save(N.Jobs);
                }
            }
            catch (Exception ex)
            {
                Log.Error("Housekeeping", ex);
            }
        }
    }
}
