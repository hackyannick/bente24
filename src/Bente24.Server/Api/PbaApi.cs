using System;
using System.Collections.Generic;
using System.Linq;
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
    /// <summary>
    /// AD-/LDAP-Anmeldung und Bibi PBA: Erfassen der PBA-Kennwort-Verifier beim Login, Verteilung der
    /// Benutzerliste an die Agents, PBA-Compliance.
    /// </summary>
    public partial class ServerApp
    {
        private readonly IDirectoryAuthenticator _directory = DirectoryAuth.Create();

        private void MapPbaRoutes()
        {
            _router.Post("/api/settings/directory/test", AuthLevel.Admin, TestDirectory);
            _router.Get("/api/portal/loginhint", AuthLevel.Anonymous, ctx =>
            {
                lock (_db.Sync)
                {
                    var d = _db.Settings.Directory ?? new DirectorySettings();
                    return new
                    {
                        directoryEnabled = d.Enabled,
                        domain = d.Enabled ? (!string.IsNullOrWhiteSpace(d.DomainNetbios) ? d.DomainNetbios.Trim() : d.DomainDns) : null
                    };
                }
            });
        }

        // ==================================================================
        // Anmeldung (lokal oder AD)
        // ==================================================================

        private object Login(RequestContext ctx)
        {
            var req = ctx.Body<LoginRequest>();
            if (string.IsNullOrWhiteSpace(req.UserName) || string.IsNullOrEmpty(req.Password))
                throw HttpError.BadRequest("Benutzername und Passwort angeben.");
            var input = req.UserName.Trim();
            var remote = ctx.Request.RemoteEndPoint != null ? ctx.Request.RemoteEndPoint.Address.ToString() : null;

            PortalUser user;
            string hash;
            DirectorySettings dir;
            lock (_db.Sync)
            {
                user = _db.FindUser(input);
                hash = user != null ? user.PasswordHash : null;
                dir = Json.Clone(_db.Settings.Directory ?? new DirectorySettings());
            }

            bool localAccount = user != null && !user.IsDirectoryUser && !string.IsNullOrEmpty(hash);
            string source;
            if (localAccount)
            {
                // Verifikation außerhalb des Locks (PBKDF2 ist absichtlich langsam)
                if (!user.Enabled || !PasswordHasher.Verify(req.Password, hash)) FailLogin(input, remote, null);
                source = "lokal";
            }
            else if (dir.Enabled)
            {
                DirectoryUserInfo info;
                try
                {
                    info = _directory.Authenticate(dir, input, req.Password);
                }
                catch (DirectoryAuthException ex)
                {
                    if (ex.Kind == DirectoryErrorKind.InvalidCredentials) FailLogin(input, remote, "AD");
                    lock (_db.Sync) _db.AddAudit(input, "Anmeldung fehlgeschlagen", "Portal (AD)", ex.Message);
                    throw new HttpError(ex.Kind == DirectoryErrorKind.Unavailable ? 503 : 500, ex.Message);
                }
                if (!info.IsAllowed)
                {
                    lock (_db.Sync) _db.AddAudit(input, "Anmeldung abgelehnt", "Portal (AD)", "Nicht Mitglied der Benutzergruppe");
                    throw HttpError.Forbidden("Ihr AD-Konto ist für Bente24 nicht freigeschaltet (Gruppenmitgliedschaft fehlt).");
                }
                lock (_db.Sync) user = UpsertDirectoryUser(info, dir);
                source = "AD";
            }
            else
            {
                if (user != null && user.IsDirectoryUser)
                {
                    lock (_db.Sync) _db.AddAudit(input, "Anmeldung fehlgeschlagen", "Portal", "AD-Anmeldung ist deaktiviert");
                    throw HttpError.Unauthorized("Die AD-Anmeldung ist derzeit deaktiviert.");
                }
                FailLogin(input, remote, null);
                return null; // nicht erreichbar
            }

            CapturePbaCredential(user.UserName, req.Password);

            lock (_db.Sync)
            {
                user.LastLoginUtc = DateTime.UtcNow;
                _db.Save(N.Users);
                if (source == "AD") _db.AddAudit(user.UserName, "Anmeldung (AD)", "Portal", remote);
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

        private void FailLogin(string input, string remote, string source)
        {
            System.Threading.Thread.Sleep(400);
            lock (_db.Sync) _db.AddAudit(input, "Anmeldung fehlgeschlagen", source == null ? "Portal" : "Portal (" + source + ")", remote);
            throw HttpError.Unauthorized("Benutzername oder Passwort falsch.");
        }

        /// <summary>Legt einen AD-Benutzer an bzw. aktualisiert ihn. Innerhalb von lock (_db.Sync).</summary>
        private PortalUser UpsertDirectoryUser(DirectoryUserInfo info, DirectorySettings dir)
        {
            var sam = (info.SamAccountName ?? string.Empty).Trim().ToLowerInvariant();
            var u = _db.FindUser(sam);
            if (u != null && !u.IsDirectoryUser)
            {
                if (!string.IsNullOrEmpty(u.PasswordHash))
                {
                    _db.AddAudit(sam, "Anmeldung abgelehnt", "Portal (AD)", "Lokales Konto mit gleichem Namen vorhanden");
                    throw HttpError.Forbidden("Es existiert ein lokales Bente24-Konto mit diesem Namen – die AD-Anmeldung ist dafür nicht möglich.");
                }
                u.IsDirectoryUser = true; // vom Admin ohne Passwort vorbereitetes Konto übernehmen
            }

            bool created = false;
            if (u == null)
            {
                u = new PortalUser
                {
                    UserName = sam,
                    Role = UserRole.User,
                    Enabled = true,
                    IsDirectoryUser = true,
                    CanRequestTempAdmin = true,
                    MaxTempAdminMinutes = 60,
                    CreatedUtc = DateTime.UtcNow
                };
                _db.Users.Add(u);
                created = true;
            }
            if (!u.Enabled)
            {
                _db.AddAudit(sam, "Anmeldung abgelehnt", "Portal (AD)", "Konto in Bente24 deaktiviert");
                throw HttpError.Forbidden("Ihr Konto ist in Bente24 deaktiviert.");
            }

            if (!string.IsNullOrWhiteSpace(info.DisplayName)) u.DisplayName = info.DisplayName.Trim();
            else if (string.IsNullOrWhiteSpace(u.DisplayName)) u.DisplayName = info.SamAccountName;
            if (!string.IsNullOrWhiteSpace(info.Email)) u.Email = info.Email.Trim();
            if (string.IsNullOrWhiteSpace(u.WindowsAccount)) u.WindowsAccount = DirectoryAuth.WindowsAccount(dir, info.SamAccountName);
            u.PasswordHash = null;

            if (info.IsAdmin.HasValue)
            {
                var role = info.IsAdmin.Value ? UserRole.Admin : UserRole.User;
                if (u.Role != role)
                {
                    if (u.Role == UserRole.Admin && _db.Users.Count(x => x.Role == UserRole.Admin && x.Enabled) <= 1)
                    {
                        Log.Warn("AD-Benutzer " + sam + " ist nicht mehr in der Admin-Gruppe, bleibt aber Admin (letzter aktiver Administrator).");
                    }
                    else
                    {
                        _db.AddAudit("system", "Rolle aus AD-Gruppe übernommen", sam, role.ToString());
                        u.Role = role;
                    }
                }
            }

            _db.Save(N.Users);
            if (created) _db.AddAudit("system", "Benutzer aus AD angelegt", sam, u.Role.ToString());
            return u;
        }

        private object TestDirectory(RequestContext ctx)
        {
            var req = ctx.Body<DirectoryTestRequest>();
            if (string.IsNullOrWhiteSpace(req.UserName) || string.IsNullOrEmpty(req.Password))
                throw HttpError.BadRequest("Benutzername und Passwort für den Test angeben.");
            DirectorySettings dir;
            lock (_db.Sync) dir = Json.Clone(_db.Settings.Directory ?? new DirectorySettings());
            var resp = new DirectoryTestResponse();
            try
            {
                var info = _directory.Authenticate(dir, req.UserName, req.Password);
                resp.Success = true;
                resp.DisplayName = info.DisplayName;
                resp.WindowsAccount = DirectoryAuth.WindowsAccount(dir, info.SamAccountName);
                resp.IsAdmin = info.IsAdmin == true;
                resp.Groups = info.Groups ?? new List<string>();
                var parts = new List<string> { "Anmeldung erfolgreich: " + (info.DisplayName ?? info.SamAccountName) + " (" + resp.WindowsAccount + ")." };
                if (!info.IsAllowed) parts.Add("ACHTUNG: Nicht Mitglied der Benutzergruppe – Anmeldung würde abgelehnt.");
                if (info.IsAdmin.HasValue) parts.Add(info.IsAdmin.Value ? "Mitglied der Admin-Gruppe (Rolle Admin)." : "Kein Mitglied der Admin-Gruppe (Rolle Benutzer).");
                if (!dir.Enabled) parts.Add("Hinweis: Die AD-Anmeldung ist noch nicht aktiviert.");
                resp.Message = string.Join(" ", parts);
            }
            catch (DirectoryAuthException ex)
            {
                resp.Success = false;
                resp.Message = ex.Message;
            }
            lock (_db.Sync) _db.AddAudit(ctx.UserName, "AD-Anbindung getestet", DirectoryAuth.ToSam(req.UserName), resp.Success ? "erfolgreich" : resp.Message);
            return resp;
        }

        // ==================================================================
        // PBA-Kennwort-Verifier
        // ==================================================================

        /// <summary>Erzeugt nach erfolgreicher Anmeldung (bzw. Passwortänderung) den PBA-Verifier. Nicht im Lock aufrufen.</summary>
        private void CapturePbaCredential(string userName, string password)
        {
            int iterations;
            string display;
            lock (_db.Sync)
            {
                iterations = ClampIterations(EncryptionPolicyOrDefault().PbaIterations);
                var u = _db.FindUser(userName);
                display = u != null ? u.DisplayName : null;
            }
            AgentPbaUser cred;
            try
            {
                cred = PbaHash.Create(userName, display, password, iterations);
            }
            catch (Exception ex)
            {
                Log.Error("PBA-Verifier für " + userName + " konnte nicht erzeugt werden", ex);
                return;
            }
            lock (_db.Sync)
            {
                var u = _db.FindUser(userName);
                if (u == null) return;
                _db.PbaCredentials[cred.UserName] = cred;
                u.PbaCredentialUtc = DateTime.UtcNow;
                _db.Save(N.PbaCredentials, N.Users);
                RecomputeAllCompliance();
            }
        }

        private static int ClampIterations(int iterations)
        {
            if (iterations < 10000) return PbaHash.DefaultIterations;
            return Math.Min(iterations, 1000000);
        }

        private void RemovePbaCredential(string userName)
        {
            if (_db.PbaCredentials.Remove(PbaUsersFile.NormalizeUserName(userName))) _db.Save(N.PbaCredentials);
        }

        /// <summary>
        /// Soll-Konfiguration der PBA für ein Gerät. Enabled=false, wenn die PBA nicht freigeschaltet ist oder
        /// (noch) keine verwendbaren Kennwörter vorliegen (reason). Innerhalb von lock (_db.Sync).
        /// </summary>
        private AgentPbaConfig BuildPbaConfig(Device d, EncryptionPolicy policy, out string reason)
        {
            reason = null;
            var cfg = new AgentPbaConfig
            {
                Enabled = false,
                Organization = policy.PbaOrganization,
                Message = policy.PbaMessage,
                MaxFailedAttempts = Math.Max(3, Math.Min(20, policy.PbaMaxFailedAttempts)),
                Users = new List<AgentPbaUser>()
            };

            if (!d.PbaEnabled) reason = "Bibi PBA ist für dieses Gerät nicht freigeschaltet.";
            else if (!policy.Enabled) reason = "Die Verschlüsselungsrichtlinie ist deaktiviert.";
            else if (d.EncryptionExempt) reason = "Das Gerät ist von der Verschlüsselung ausgenommen.";

            if (reason == null)
            {
                var users = new Dictionary<string, AgentPbaUser>(StringComparer.OrdinalIgnoreCase);
                bool ownerMissing = false;
                if (!string.IsNullOrEmpty(d.OwnerUserName))
                {
                    var owner = _db.FindUser(d.OwnerUserName);
                    var cred = owner != null && owner.Enabled ? FindPbaCredential(owner.UserName) : null;
                    if (cred != null) users[cred.UserName] = WithDisplayName(cred, owner);
                    else ownerMissing = true;
                }
                if (policy.PbaIncludeAdmins)
                {
                    foreach (var admin in _db.Users.Where(u => u.Role == UserRole.Admin && u.Enabled))
                    {
                        var cred = FindPbaCredential(admin.UserName);
                        if (cred != null && !users.ContainsKey(cred.UserName)) users[cred.UserName] = WithDisplayName(cred, admin);
                    }
                }

                if (ownerMissing)
                    reason = "Kein PBA-Kennwort vorhanden – der Besitzer (" + d.OwnerUserName + ") muss sich einmal im Self-Service-Portal anmelden.";
                else if (users.Count == 0)
                    reason = "Kein PBA-Kennwort vorhanden – dem Gerät einen Besitzer zuweisen, der sich einmal im Portal anmeldet.";
                else
                {
                    cfg.Enabled = true;
                    cfg.Users = users.Values.OrderBy(u => u.UserName, StringComparer.Ordinal).ToList();
                }
            }
            cfg.ConfigVersion = PbaUsersFile.Version(cfg);
            return cfg;
        }

        private AgentPbaUser FindPbaCredential(string userName)
        {
            AgentPbaUser cred;
            return _db.PbaCredentials.TryGetValue(PbaUsersFile.NormalizeUserName(userName), out cred) ? cred : null;
        }

        private static AgentPbaUser WithDisplayName(AgentPbaUser cred, PortalUser u)
        {
            var c = Json.Clone(cred);
            if (u != null && !string.IsNullOrWhiteSpace(u.DisplayName)) c.DisplayName = u.DisplayName;
            return c;
        }

        /// <summary>
        /// PBA-Bewertung für Geräte mit PbaEnabled (Richtlinie aktiv, nicht ausgenommen). null = PBA in Ordnung.
        /// </summary>
        private EncryptionCompliance? EvaluatePbaCompliance(Device d, EncryptionPolicy policy, out string message)
        {
            message = null;
            string reason;
            var cfg = BuildPbaConfig(d, policy, out reason);
            if (!cfg.Enabled)
            {
                message = "PBA nicht aktiv: " + reason;
                return EncryptionCompliance.PbaNotActive;
            }
            var p = d.Encryption != null ? d.Encryption.Pba : null;
            if (p == null)
            {
                message = "PBA nicht aktiv: Der Agent meldet keinen PBA-Status (Agent aktualisieren?).";
                return EncryptionCompliance.PbaNotActive;
            }
            if (!p.Supported)
            {
                message = "PBA nicht möglich: " + (string.IsNullOrEmpty(p.UnsupportedReason) ? "Voraussetzungen nicht erfüllt." : p.UnsupportedReason);
                return EncryptionCompliance.PbaNotActive;
            }
            if (p.AwaitingReboot)
            {
                message = "PBA wird beim nächsten Neustart aktiviert.";
                return EncryptionCompliance.InProgress;
            }
            var missing = new List<string>();
            if (!p.Installed) missing.Add("nicht installiert");
            else
            {
                if (!p.BootEntryFirst) missing.Add("Booteintrag steht nicht an erster Stelle");
                if (!p.ProtectorBound) missing.Add("TPM-Schutz ist nicht an die PBA gebunden");
                if (!string.Equals(p.ConfigVersion, cfg.ConfigVersion, StringComparison.OrdinalIgnoreCase))
                    missing.Add("Benutzerliste veraltet (wird aktualisiert)");
            }
            if (missing.Count > 0)
            {
                message = "PBA nicht aktiv: " + string.Join(", ", missing) + "." +
                          (string.IsNullOrEmpty(p.LastError) ? "" : " Fehler: " + p.LastError);
                return EncryptionCompliance.PbaNotActive;
            }
            return null;
        }

        /// <summary>PBA erwartet und vollständig aktiv (inkl. aktueller Benutzerliste)? Innerhalb von lock (_db.Sync).</summary>
        private bool IsPbaActive(Device d, EncryptionPolicy policy)
        {
            if (!d.PbaEnabled || d.Encryption == null || d.Encryption.Pba == null || !d.Encryption.Pba.IsActive) return false;
            string reason;
            var cfg = BuildPbaConfig(d, policy, out reason);
            return cfg.Enabled && string.Equals(d.Encryption.Pba.ConfigVersion, cfg.ConfigVersion, StringComparison.OrdinalIgnoreCase);
        }
    }
}
