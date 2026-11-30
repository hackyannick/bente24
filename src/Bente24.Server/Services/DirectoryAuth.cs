using System;
using System.Collections.Generic;
using System.DirectoryServices.Protocols;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using Bente24.Server.Hosting;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Server.Services
{
    public enum DirectoryErrorKind
    {
        InvalidCredentials,
        Unavailable,
        NotAllowed,
        Configuration,
        Error
    }

    /// <summary>Fehler bei der AD-Anmeldung mit deutscher, anzeigbarer Meldung.</summary>
    public class DirectoryAuthException : Exception
    {
        public DirectoryErrorKind Kind { get; private set; }

        public DirectoryAuthException(DirectoryErrorKind kind, string message) : base(message)
        {
            Kind = kind;
        }
    }

    /// <summary>Ergebnis einer erfolgreichen AD-Anmeldung.</summary>
    public class DirectoryUserInfo
    {
        public string SamAccountName { get; set; }
        public string DisplayName { get; set; }
        public string Email { get; set; }
        public string DistinguishedName { get; set; }
        public List<string> Groups { get; set; } = new List<string>();
        /// <summary>Mitglied der Admin-Gruppe (null = keine Admin-Gruppe konfiguriert).</summary>
        public bool? IsAdmin { get; set; }
        /// <summary>Mitglied der Benutzergruppe (true, wenn keine Benutzergruppe konfiguriert ist).</summary>
        public bool IsAllowed { get; set; } = true;
    }

    public interface IDirectoryAuthenticator
    {
        /// <summary>Prüft Benutzername/Passwort gegen das AD. Wirft DirectoryAuthException.</summary>
        DirectoryUserInfo Authenticate(DirectorySettings settings, string userInput, string password);
    }

    public static class DirectoryAuth
    {
        /// <summary>Nur für Tests: Pfad zu einer JSON-Datei mit Fake-Benutzern. Wird ignoriert, wenn nicht gesetzt.</summary>
        public const string FakeEnvironmentVariable = "BENTE24_FAKE_LDAP";

        public static IDirectoryAuthenticator Create()
        {
            var fake = Environment.GetEnvironmentVariable(FakeEnvironmentVariable);
            if (!string.IsNullOrWhiteSpace(fake) && File.Exists(fake))
            {
                Log.Warn("TESTMODUS: AD-Anmeldung wird durch " + fake + " simuliert (" + FakeEnvironmentVariable + ").");
                return new FakeDirectoryAuthenticator(fake);
            }
            return new LdapDirectoryAuthenticator();
        }

        /// <summary>"AD\user", "user@domain", "user" → "user" (ohne Domäne).</summary>
        public static string ToSam(string input)
        {
            var u = (input ?? string.Empty).Trim();
            int bs = u.LastIndexOf('\\');
            if (bs >= 0) u = u.Substring(bs + 1);
            int at = u.IndexOf('@');
            if (at > 0) u = u.Substring(0, at);
            return u.Trim();
        }

        /// <summary>"ad.example.local" → "DC=ad,DC=example,DC=local"</summary>
        public static string BaseDnFromDomain(string domainDns)
        {
            if (string.IsNullOrWhiteSpace(domainDns)) return null;
            return string.Join(",", domainDns.Trim().Trim('.').Split('.').Where(p => p.Length > 0).Select(p => "DC=" + p));
        }

        public static string EffectiveBaseDn(DirectorySettings s)
        {
            return string.IsNullOrWhiteSpace(s.BaseDn) ? BaseDnFromDomain(s.DomainDns) : s.BaseDn.Trim();
        }

        /// <summary>Windows-Konto im Format NETBIOS\sam (Fallback: erster Teil des DNS-Namens).</summary>
        public static string WindowsAccount(DirectorySettings s, string sam)
        {
            var netbios = !string.IsNullOrWhiteSpace(s.DomainNetbios)
                ? s.DomainNetbios.Trim()
                : (s.DomainDns ?? string.Empty).Split('.').FirstOrDefault();
            return string.IsNullOrEmpty(netbios) ? sam : netbios.ToUpperInvariant() + "\\" + sam;
        }

        /// <summary>RFC 4515: Sonderzeichen in Filterwerten maskieren.</summary>
        public static string EscapeFilter(string value)
        {
            var sb = new StringBuilder();
            foreach (var c in value ?? string.Empty)
            {
                switch (c)
                {
                    case '\\': sb.Append(@"\5c"); break;
                    case '*': sb.Append(@"\2a"); break;
                    case '(': sb.Append(@"\28"); break;
                    case ')': sb.Append(@"\29"); break;
                    case '\0': sb.Append(@"\00"); break;
                    default: sb.Append(c); break;
                }
            }
            return sb.ToString();
        }

        public static void Validate(DirectorySettings s)
        {
            if (s == null || string.IsNullOrWhiteSpace(s.Server))
                throw new DirectoryAuthException(DirectoryErrorKind.Configuration, "Kein Domänencontroller (Server) konfiguriert.");
            if (string.IsNullOrWhiteSpace(s.DomainDns))
                throw new DirectoryAuthException(DirectoryErrorKind.Configuration, "Kein DNS-Name der Domäne konfiguriert.");
        }
    }

    /// <summary>AD-Anmeldung per LDAP-Bind des Benutzers selbst (kein Dienstkonto nötig).</summary>
    public class LdapDirectoryAuthenticator : IDirectoryAuthenticator
    {
        private const string InChainRule = "1.2.840.113556.1.4.1941"; // LDAP_MATCHING_RULE_IN_CHAIN
        private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

        public DirectoryUserInfo Authenticate(DirectorySettings s, string userInput, string password)
        {
            DirectoryAuth.Validate(s);
            var sam = DirectoryAuth.ToSam(userInput);
            if (string.IsNullOrEmpty(sam) || string.IsNullOrEmpty(password))
                throw new DirectoryAuthException(DirectoryErrorKind.InvalidCredentials, "Benutzername oder Passwort falsch.");
            var domain = s.DomainDns.Trim();
            int port = s.Port > 0 ? s.Port : (s.UseSsl ? 636 : 389);

            try
            {
                var id = new LdapDirectoryIdentifier(s.Server.Trim(), port, false, false);
                using (var conn = new LdapConnection(id))
                {
                    conn.Timeout = Timeout;
                    conn.SessionOptions.ProtocolVersion = 3;
                    conn.SessionOptions.ReferralChasing = ReferralChasingOptions.None;
                    if (s.UseSsl)
                    {
                        // LDAPS: einfacher Bind mit UPN, Kanal ist TLS-verschlüsselt
                        conn.SessionOptions.SecureSocketLayer = true;
                        conn.AuthType = AuthType.Basic;
                        conn.Credential = new NetworkCredential(sam + "@" + domain, password);
                    }
                    else
                    {
                        // LDAP 389: Kerberos/NTLM mit Signierung + Versiegelung (kein Klartext-Passwort im Netz,
                        // funktioniert auch bei erzwungener LDAP-Signierung)
                        conn.AuthType = AuthType.Negotiate;
                        conn.SessionOptions.Signing = true;
                        conn.SessionOptions.Sealing = true;
                        conn.Credential = new NetworkCredential(sam, password, domain);
                    }
                    conn.Bind();

                    var baseDn = DirectoryAuth.EffectiveBaseDn(s);
                    var filter = "(&(objectCategory=person)(objectClass=user)(sAMAccountName=" + DirectoryAuth.EscapeFilter(sam) + "))";
                    var req = new SearchRequest(baseDn, filter, SearchScope.Subtree,
                        "sAMAccountName", "displayName", "mail", "memberOf", "distinguishedName");
                    req.TimeLimit = Timeout;
                    var resp = (SearchResponse)conn.SendRequest(req, Timeout);
                    if (resp.Entries.Count == 0)
                        throw new DirectoryAuthException(DirectoryErrorKind.Error,
                            "Anmeldung erfolgreich, aber das Benutzerobjekt wurde unter '" + baseDn + "' nicht gefunden (Suchbasis prüfen).");
                    var e = resp.Entries[0];
                    var info = new DirectoryUserInfo
                    {
                        SamAccountName = Attr(e, "sAMAccountName") ?? sam,
                        DisplayName = Attr(e, "displayName"),
                        Email = Attr(e, "mail"),
                        DistinguishedName = e.DistinguishedName,
                        Groups = AttrAll(e, "memberOf")
                    };

                    if (!string.IsNullOrWhiteSpace(s.UserGroupDn))
                        info.IsAllowed = IsMember(conn, baseDn, sam, s.UserGroupDn.Trim(), info.Groups);
                    if (!string.IsNullOrWhiteSpace(s.AdminGroupDn))
                        info.IsAdmin = IsMember(conn, baseDn, sam, s.AdminGroupDn.Trim(), info.Groups);
                    return info;
                }
            }
            catch (DirectoryAuthException)
            {
                throw;
            }
            catch (LdapException ex)
            {
                throw Map(ex.ErrorCode, ex.Message);
            }
            catch (DirectoryOperationException ex)
            {
                int code = ex.Response != null ? (int)ex.Response.ResultCode : -1;
                throw Map(code, ex.Message);
            }
            catch (Exception ex)
            {
                Log.Error("AD-Anmeldung fehlgeschlagen", ex);
                throw new DirectoryAuthException(DirectoryErrorKind.Error, "AD-Anmeldung fehlgeschlagen: " + ex.Message);
            }
        }

        private static bool IsMember(LdapConnection conn, string baseDn, string sam, string groupDn, List<string> directGroups)
        {
            if (directGroups.Any(g => string.Equals(g, groupDn, StringComparison.OrdinalIgnoreCase))) return true;
            try
            {
                // Verschachtelte Gruppen über LDAP_MATCHING_RULE_IN_CHAIN
                var filter = "(&(sAMAccountName=" + DirectoryAuth.EscapeFilter(sam) + ")(memberOf:" + InChainRule + ":=" +
                             DirectoryAuth.EscapeFilter(groupDn) + "))";
                var req = new SearchRequest(baseDn, filter, SearchScope.Subtree, "sAMAccountName");
                var resp = (SearchResponse)conn.SendRequest(req, Timeout);
                return resp.Entries.Count > 0;
            }
            catch (Exception ex)
            {
                Log.Warn("Prüfung der Gruppenmitgliedschaft (" + groupDn + ") fehlgeschlagen: " + ex.Message);
                return false;
            }
        }

        private static DirectoryAuthException Map(int code, string raw)
        {
            switch (code)
            {
                case 49: // invalidCredentials (auch gesperrte/abgelaufene Konten)
                    return new DirectoryAuthException(DirectoryErrorKind.InvalidCredentials, "Benutzername oder Passwort falsch.");
                case 81: // ServerDown
                case 91: // ConnectError
                case 85: // Timeout
                case 52: // unavailable
                    return new DirectoryAuthException(DirectoryErrorKind.Unavailable, "Domänencontroller nicht erreichbar.");
                case 8: // strongerAuthRequired
                    return new DirectoryAuthException(DirectoryErrorKind.Configuration,
                        "Der Domänencontroller verlangt eine stärkere Authentifizierung – bitte LDAPS (Port 636) verwenden.");
                case 32: // noSuchObject
                    return new DirectoryAuthException(DirectoryErrorKind.Configuration, "Die Suchbasis (Base DN) existiert nicht.");
                default:
                    return new DirectoryAuthException(DirectoryErrorKind.Error, "AD-Anmeldung fehlgeschlagen (LDAP-Code " + code + "): " + raw);
            }
        }

        private static string Attr(SearchResultEntry e, string name)
        {
            if (!e.Attributes.Contains(name)) return null;
            var a = e.Attributes[name];
            return a.Count > 0 ? a[0] as string ?? Encoding.UTF8.GetString((byte[])a[0]) : null;
        }

        private static List<string> AttrAll(SearchResultEntry e, string name)
        {
            var list = new List<string>();
            if (!e.Attributes.Contains(name)) return list;
            foreach (var v in e.Attributes[name].GetValues(typeof(string))) list.Add((string)v);
            return list;
        }
    }

    /// <summary>
    /// NUR FÜR TESTS: simuliert das AD anhand einer JSON-Datei (Umgebungsvariable BENTE24_FAKE_LDAP).
    /// Format: { "unavailable": false, "users": [ { "sam": "y.hack", "password": "…", "displayName": "…",
    /// "mail": "…", "groups": ["CN=…"] } ] }
    /// </summary>
    public class FakeDirectoryAuthenticator : IDirectoryAuthenticator
    {
        private readonly string _file;

        private class FakeData
        {
            public bool Unavailable { get; set; }
            public List<FakeUser> Users { get; set; } = new List<FakeUser>();
        }

        private class FakeUser
        {
            public string Sam { get; set; }
            public string Password { get; set; }
            public string DisplayName { get; set; }
            public string Mail { get; set; }
            public List<string> Groups { get; set; } = new List<string>();
        }

        public FakeDirectoryAuthenticator(string file)
        {
            _file = file;
        }

        public DirectoryUserInfo Authenticate(DirectorySettings s, string userInput, string password)
        {
            DirectoryAuth.Validate(s);
            var data = Json.Deserialize<FakeData>(File.ReadAllText(_file, Encoding.UTF8)) ?? new FakeData();
            if (data.Unavailable) throw new DirectoryAuthException(DirectoryErrorKind.Unavailable, "Domänencontroller nicht erreichbar.");
            var sam = DirectoryAuth.ToSam(userInput);
            var u = data.Users.FirstOrDefault(x => string.Equals(x.Sam, sam, StringComparison.OrdinalIgnoreCase));
            if (u == null || u.Password != password)
                throw new DirectoryAuthException(DirectoryErrorKind.InvalidCredentials, "Benutzername oder Passwort falsch.");
            var groups = u.Groups ?? new List<string>();
            var info = new DirectoryUserInfo
            {
                SamAccountName = u.Sam,
                DisplayName = u.DisplayName,
                Email = u.Mail,
                DistinguishedName = "CN=" + u.Sam + "," + DirectoryAuth.EffectiveBaseDn(s),
                Groups = groups
            };
            if (!string.IsNullOrWhiteSpace(s.UserGroupDn))
                info.IsAllowed = groups.Any(g => string.Equals(g, s.UserGroupDn.Trim(), StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrWhiteSpace(s.AdminGroupDn))
                info.IsAdmin = groups.Any(g => string.Equals(g, s.AdminGroupDn.Trim(), StringComparison.OrdinalIgnoreCase));
            return info;
        }
    }
}
