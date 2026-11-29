using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Agent
{
    /// <summary>Zugriff auf die lokale Administratoren-Gruppe (SID S-1-5-32-544, sprachunabhängig).</summary>
    public static class LocalAdminGroup
    {
        private const int ErrorMemberNotInAlias = 1377;
        private const int ErrorMemberInAlias = 1378;
        private static readonly Regex ValidAccount = new Regex(@"^[^""\r\n\t/:*?<>|]{1,256}$");
        private static string _groupName;

        [DllImport("netapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int NetLocalGroupGetMembers(string serverName, string localGroupName, int level,
            out IntPtr bufPtr, int prefMaxLen, out int entriesRead, out int totalEntries, IntPtr resumeHandle);

        [DllImport("netapi32.dll")]
        private static extern int NetApiBufferFree(IntPtr buffer);

        /// <summary>Lokalisierter Gruppenname, z.B. "Administratoren" (de) oder "Administrators" (en).</summary>
        public static string GroupName
        {
            get
            {
                if (_groupName == null)
                {
                    var account = new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Translate(typeof(NTAccount)).Value;
                    var idx = account.IndexOf('\\');
                    _groupName = idx >= 0 ? account.Substring(idx + 1) : account;
                }
                return _groupName;
            }
        }

        public static bool IsValidAccount(string account)
        {
            return !string.IsNullOrWhiteSpace(account) && ValidAccount.IsMatch(account.Trim());
        }

        /// <summary>SIDs aller Mitglieder (Level 0 – ohne Namensauflösung, funktioniert auch mit Azure-AD-SIDs).</summary>
        public static List<SecurityIdentifier> GetMemberSids()
        {
            var result = new List<SecurityIdentifier>();
            IntPtr buffer;
            int read, total;
            var rc = NetLocalGroupGetMembers(null, GroupName, 0, out buffer, -1, out read, out total, IntPtr.Zero);
            try
            {
                if (rc != 0) throw new Win32Exception(rc);
                for (int i = 0; i < read; i++)
                {
                    var psid = Marshal.ReadIntPtr(buffer, i * IntPtr.Size);
                    if (psid != IntPtr.Zero) result.Add(new SecurityIdentifier(psid));
                }
            }
            finally
            {
                if (buffer != IntPtr.Zero) NetApiBufferFree(buffer);
            }
            return result;
        }

        public static List<string> GetMemberNames()
        {
            return GetMemberSids().Select(sid =>
            {
                try { return sid.Translate(typeof(NTAccount)).Value; }
                catch { return sid.Value; }
            }).ToList();
        }

        public static SecurityIdentifier TryResolveSid(string account)
        {
            try
            {
                return (SecurityIdentifier)new NTAccount(account.Trim()).Translate(typeof(SecurityIdentifier));
            }
            catch
            {
                // AzureAD-Konten lassen sich nur auflösen, wenn der Benutzer sich schon einmal angemeldet hat
                var lookup = account.Trim();
                if (lookup.StartsWith("AzureAD\\", StringComparison.OrdinalIgnoreCase))
                {
                    try
                    {
                        return (SecurityIdentifier)new NTAccount(lookup.Substring(8)).Translate(typeof(SecurityIdentifier));
                    }
                    catch
                    {
                        // ignorieren
                    }
                }
                return null;
            }
        }

        /// <summary>true/false wenn eindeutig feststellbar, null wenn nicht (Konto nicht auflösbar).</summary>
        public static bool? IsMember(string account)
        {
            var sid = TryResolveSid(account);
            if (sid != null) return GetMemberSids().Contains(sid);

            // Fallback: Namensvergleich
            var names = GetMemberNames();
            var acc = account.Trim();
            var shortName = acc.Contains("\\") ? acc.Substring(acc.LastIndexOf('\\') + 1) : acc;
            if (names.Any(n => string.Equals(n, acc, StringComparison.OrdinalIgnoreCase))) return true;
            if (names.Any(n => n.EndsWith("\\" + shortName, StringComparison.OrdinalIgnoreCase))) return true;
            return null;
        }

        public enum ChangeResult { Ok, AlreadyMember, NotMember, Error }

        public static ChangeResult Add(string account, out string message)
        {
            return RunNet(account, "/add", out message);
        }

        public static ChangeResult Remove(string account, out string message)
        {
            return RunNet(account, "/delete", out message);
        }

        private static ChangeResult RunNet(string account, string op, out string message)
        {
            if (!IsValidAccount(account))
            {
                message = "Ungültiger Kontoname: " + account;
                return ChangeResult.Error;
            }
            var args = "localgroup " + ProcessRunner.Quote(GroupName) + " " + ProcessRunner.Quote(account.Trim()) + " " + op;
            var r = ProcessRunner.Run(AgentPaths.System32("net.exe"), args, TimeSpan.FromMinutes(2), CancellationToken.None,
                null, ProcessRunner.OemEncoding);
            var output = (r.Output ?? string.Empty).Trim();
            if (r.ExitCode == 0)
            {
                message = "net " + args + " erfolgreich";
                return ChangeResult.Ok;
            }
            // "Systemfehler 1378 aufgetreten." – Fehlernummer ist sprachunabhängig
            if (Regex.IsMatch(output, @"\b" + ErrorMemberInAlias + @"\b"))
            {
                message = "Konto ist bereits Mitglied";
                return ChangeResult.AlreadyMember;
            }
            if (Regex.IsMatch(output, @"\b" + ErrorMemberNotInAlias + @"\b"))
            {
                message = "Konto ist kein Mitglied";
                return ChangeResult.NotMember;
            }
            message = "net " + args + " fehlgeschlagen (Exit " + r.ExitCode + "): " + output;
            return ChangeResult.Error;
        }
    }

    /// <summary>Lokaler Zustand einer "Admin auf Zeit"-Freigabe.</summary>
    public class LocalGrant
    {
        public string GrantId { get; set; }
        public string Account { get; set; }
        /// <summary>Ablauf in Server-Zeit (UTC).</summary>
        public DateTime ExpiresUtc { get; set; }
        /// <summary>Konto war bereits vor der Freigabe Mitglied → wird beim Ablauf NICHT entfernt.</summary>
        public bool WasMemberBefore { get; set; }
        public bool Applied { get; set; }
        public DateTime? AppliedUtc { get; set; }
        public int FailCount { get; set; }
        public string LastError { get; set; }
    }

    /// <summary>
    /// Setzt den vom Server gemeldeten Soll-Zustand für "Admin auf Zeit" um und erzwingt den Ablauf
    /// lokal (auch ohne Serververbindung). Es werden ausschließlich Konten entfernt, die der Agent selbst hinzugefügt hat.
    /// </summary>
    public class AdminGrantManager
    {
        private const int MaxApplyAttempts = 3;
        private readonly object _sync = new object();
        private readonly Action<string, AgentGrantStatusRequest> _report;
        private List<LocalGrant> _grants;
        private TimeSpan _serverOffset = TimeSpan.Zero;

        /// <param name="report">Callback für Statusmeldungen an den Server (wird in die Outbox gestellt).</param>
        public AdminGrantManager(Action<string, AgentGrantStatusRequest> report)
        {
            _report = report ?? ((id, r) => { });
            _grants = Load();
        }

        private DateTime ServerNow
        {
            get { return DateTime.UtcNow + _serverOffset; }
        }

        public int ActiveCount
        {
            get { lock (_sync) return _grants.Count(g => g.Applied); }
        }

        private static List<LocalGrant> Load()
        {
            try
            {
                if (File.Exists(AgentPaths.GrantsFile))
                    return Json.Deserialize<List<LocalGrant>>(File.ReadAllText(AgentPaths.GrantsFile)) ?? new List<LocalGrant>();
            }
            catch (Exception ex)
            {
                Log.Error("grants.json konnte nicht gelesen werden", ex);
            }
            return new List<LocalGrant>();
        }

        private void Save()
        {
            try
            {
                AtomicFile.WriteAllText(AgentPaths.GrantsFile, Json.Serialize(_grants, true));
            }
            catch (Exception ex)
            {
                Log.Error("grants.json konnte nicht geschrieben werden", ex);
            }
        }

        /// <summary>Abgleich mit dem Soll-Zustand aus dem Heartbeat.</summary>
        public void Reconcile(List<AgentAdminGrant> desired, DateTime serverTimeUtc)
        {
            lock (_sync)
            {
                if (serverTimeUtc > DateTime.MinValue.AddYears(1))
                    _serverOffset = serverTimeUtc - DateTime.UtcNow;
                var now = ServerNow;
                var active = (desired ?? new List<AgentAdminGrant>())
                    .Where(d => d != null && !string.IsNullOrEmpty(d.GrantId) && d.ExpiresUtc > now)
                    .ToList();

                foreach (var d in active)
                {
                    var g = _grants.FirstOrDefault(x => x.GrantId == d.GrantId);
                    if (g == null)
                    {
                        g = new LocalGrant { GrantId = d.GrantId, Account = (d.Account ?? string.Empty).Trim(), ExpiresUtc = d.ExpiresUtc };
                        _grants.Add(g);
                        Apply(g);
                        Save();
                    }
                    else
                    {
                        if (g.ExpiresUtc != d.ExpiresUtc)
                        {
                            g.ExpiresUtc = d.ExpiresUtc;
                            Log.Info("Admin auf Zeit " + g.GrantId + ": Ablauf geändert auf " + d.ExpiresUtc.ToLocalTime());
                            Save();
                        }
                        if (!g.Applied && g.FailCount < MaxApplyAttempts)
                        {
                            Apply(g);
                            Save();
                        }
                    }
                }

                var activeIds = new HashSet<string>(active.Select(a => a.GrantId));
                foreach (var g in _grants.ToList())
                {
                    if (!activeIds.Contains(g.GrantId) || g.ExpiresUtc <= now)
                        RemoveGrant(g, g.ExpiresUtc <= now ? "abgelaufen" : "vom Server beendet");
                }
            }
        }

        /// <summary>Lokale Ablaufkontrolle (Timer, unabhängig vom Server).</summary>
        public void EnforceExpiry()
        {
            lock (_sync)
            {
                var now = ServerNow;
                foreach (var g in _grants.Where(x => x.ExpiresUtc <= now).ToList())
                    RemoveGrant(g, "abgelaufen (lokale Kontrolle)");
            }
        }

        /// <summary>Entfernt alle angewendeten Freigaben (Deinstallation des Agents).</summary>
        public void RemoveAll(string reason)
        {
            lock (_sync)
            {
                foreach (var g in _grants.ToList()) RemoveGrant(g, reason);
            }
        }

        private void Apply(LocalGrant g)
        {
            try
            {
                if (!LocalAdminGroup.IsValidAccount(g.Account))
                {
                    Fail(g, "Ungültiges Windows-Konto: '" + g.Account + "'", permanent: true);
                    return;
                }

                // Hat bereits eine andere aktive Freigabe dieses Konto hinzugefügt, deren Herkunft übernehmen
                var sibling = _grants.FirstOrDefault(x => x != g && x.Applied &&
                    string.Equals(x.Account, g.Account, StringComparison.OrdinalIgnoreCase));
                if (sibling != null)
                {
                    g.WasMemberBefore = sibling.WasMemberBefore;
                    MarkApplied(g, "bereits über Freigabe " + sibling.GrantId + " berechtigt");
                    return;
                }

                bool? member = null;
                try { member = LocalAdminGroup.IsMember(g.Account); }
                catch (Exception ex) { Log.Warn("Mitgliedschaft nicht prüfbar: " + ex.Message); }

                if (member == true)
                {
                    g.WasMemberBefore = true;
                    MarkApplied(g, "Konto war bereits lokaler Administrator – wird beim Ablauf nicht entfernt");
                    return;
                }

                string msg;
                var rc = LocalAdminGroup.Add(g.Account, out msg);
                if (rc == LocalAdminGroup.ChangeResult.Ok)
                {
                    g.WasMemberBefore = false;
                    MarkApplied(g, "Zur Gruppe '" + LocalAdminGroup.GroupName + "' hinzugefügt");
                    Notify("Sie haben bis " + g.ExpiresUtc.Add(-_serverOffset).ToLocalTime().ToString("HH:mm") +
                           " Uhr lokale Administratorrechte. Bei UAC-Abfragen können Sie sich mit Ihrem eigenen Konto anmelden. " +
                           "Für volle Rechte im Explorer bitte ab- und wieder anmelden.");
                }
                else if (rc == LocalAdminGroup.ChangeResult.AlreadyMember)
                {
                    g.WasMemberBefore = true;
                    MarkApplied(g, "Konto war bereits lokaler Administrator – wird beim Ablauf nicht entfernt");
                }
                else
                {
                    Fail(g, msg, permanent: false);
                }
            }
            catch (Exception ex)
            {
                Fail(g, "Fehler beim Hinzufügen: " + ex.Message, permanent: false);
            }
        }

        private void MarkApplied(LocalGrant g, string message)
        {
            g.Applied = true;
            g.AppliedUtc = DateTime.UtcNow;
            g.LastError = null;
            Log.Info("Admin auf Zeit " + g.GrantId + " für " + g.Account + " aktiv bis " + g.ExpiresUtc.ToLocalTime() + ": " + message);
            _report(g.GrantId, new AgentGrantStatusRequest { State = AgentGrantState.Applied, Message = message });
        }

        private void Fail(LocalGrant g, string message, bool permanent)
        {
            g.Applied = false;
            g.FailCount = permanent ? MaxApplyAttempts : g.FailCount + 1;
            g.LastError = message;
            Log.Error("Admin auf Zeit " + g.GrantId + " für " + g.Account + " fehlgeschlagen: " + message);
            _report(g.GrantId, new AgentGrantStatusRequest { State = AgentGrantState.Failed, Message = message });
        }

        private void RemoveGrant(LocalGrant g, string reason)
        {
            if (!g.Applied)
            {
                _grants.Remove(g);
                Save();
                return;
            }

            var othersActive = _grants.Any(x => x != g && x.Applied && x.ExpiresUtc > ServerNow &&
                string.Equals(x.Account, g.Account, StringComparison.OrdinalIgnoreCase));

            string message;
            if (g.WasMemberBefore)
            {
                message = "Freigabe beendet (" + reason + "); Konto war vorher bereits Administrator und bleibt Mitglied";
            }
            else if (othersActive)
            {
                // Andere Freigabe übernimmt die Verantwortung für das spätere Entfernen
                foreach (var o in _grants.Where(x => x != g && x.Applied &&
                             string.Equals(x.Account, g.Account, StringComparison.OrdinalIgnoreCase)))
                    o.WasMemberBefore = false;
                message = "Freigabe beendet (" + reason + "); eine weitere aktive Freigabe für dasselbe Konto besteht";
            }
            else
            {
                string netMsg;
                var rc = LocalAdminGroup.Remove(g.Account, out netMsg);
                if (rc == LocalAdminGroup.ChangeResult.Error)
                {
                    g.LastError = netMsg;
                    Log.Error("Admin auf Zeit " + g.GrantId + ": Entfernen von " + g.Account + " fehlgeschlagen: " + netMsg);
                    _report(g.GrantId, new AgentGrantStatusRequest { State = AgentGrantState.Failed, Message = "Entfernen fehlgeschlagen: " + netMsg });
                    Save();
                    return; // erneuter Versuch beim nächsten Durchlauf
                }
                message = "Aus Gruppe '" + LocalAdminGroup.GroupName + "' entfernt (" + reason + ")";
                Notify("Ihre befristeten lokalen Administratorrechte sind beendet.");
            }

            _grants.Remove(g);
            Save();
            Log.Info("Admin auf Zeit " + g.GrantId + " für " + g.Account + ": " + message);
            _report(g.GrantId, new AgentGrantStatusRequest { State = AgentGrantState.Removed, Message = message });
        }

        /// <summary>Hinweis an angemeldete Benutzer (msg.exe; auf Home-Editionen nicht vorhanden).</summary>
        private static void Notify(string text)
        {
            try
            {
                var msg = AgentPaths.System32("msg.exe");
                if (!File.Exists(msg)) return;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        ProcessRunner.Run(msg, "* /TIME:60 " + ProcessRunner.Quote(text.Replace("\"", "'")),
                            TimeSpan.FromSeconds(30), CancellationToken.None);
                    }
                    catch
                    {
                        // best effort
                    }
                });
            }
            catch
            {
                // best effort
            }
        }
    }
}
