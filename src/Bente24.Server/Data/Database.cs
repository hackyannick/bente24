using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Bente24.Server.Hosting;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Server.Data
{
    /// <summary>
    /// Thread-sicherer JSON-Datenspeicher. Alle Collections liegen im Speicher und werden pro Collection
    /// atomar nach data\db\{name}.json geschrieben. Zugriff immer innerhalb von lock (db.Sync).
    /// </summary>
    public class Database
    {
        public const int AuditCap = 5000;

        public readonly object Sync = new object();
        private readonly string _dir;

        public List<Device> Devices = new List<Device>();
        public List<Package> Packages = new List<Package>();
        public List<Job> Jobs = new List<Job>();
        public List<TempAdminGrant> AdminGrants = new List<TempAdminGrant>();
        public List<PortalUser> Users = new List<PortalUser>();
        public List<OsImage> OsImages = new List<OsImage>();
        public List<OsDeployment> Deployments = new List<OsDeployment>();
        public ServerSettings Settings = new ServerSettings();
        /// <summary>DeviceId → SHA256-Hash des Agent-Tokens.</summary>
        public Dictionary<string, string> AgentCredentials = new Dictionary<string, string>();
        public List<AuditEntry> Audit = new List<AuditEntry>();
        /// <summary>Geräte, von denen ein frisches Inventar angefordert wurde.</summary>
        public HashSet<string> InventoryRequested = new HashSet<string>();
        /// <summary>BitLocker-Wiederherstellungsschlüssel (Kennwörter geschützt, siehe SecretProtector).</summary>
        public List<RecoveryKeyRecord> RecoveryKeys = new List<RecoveryKeyRecord>();
        /// <summary>DeviceId → offene Verschlüsselungsbefehle (PIN, Rotation, Anhalten).</summary>
        public Dictionary<string, EncryptionCommandState> EncryptionCommands = new Dictionary<string, EncryptionCommandState>();
        /// <summary>Benutzername (klein) → PBA-Kennwort-Verifier (PBKDF2, beim Login erzeugt).</summary>
        public Dictionary<string, AgentPbaUser> PbaCredentials = new Dictionary<string, AgentPbaUser>(StringComparer.OrdinalIgnoreCase);

        public static class Names
        {
            public const string Devices = "devices";
            public const string Packages = "packages";
            public const string Jobs = "jobs";
            public const string AdminGrants = "admingrants";
            public const string Users = "users";
            public const string OsImages = "osimages";
            public const string Deployments = "deployments";
            public const string Settings = "settings";
            public const string AgentCredentials = "agentcredentials";
            public const string Audit = "audit";
            public const string Flags = "flags";
            public const string RecoveryKeys = "recoverykeys";
            public const string EncryptionCommands = "encryptioncommands";
            public const string PbaCredentials = "pbacredentials";
        }

        public Database(string dbDirectory)
        {
            _dir = dbDirectory;
            Directory.CreateDirectory(_dir);
        }

        public void Load()
        {
            lock (Sync)
            {
                Devices = Read(Names.Devices, Devices);
                Packages = Read(Names.Packages, Packages);
                Jobs = Read(Names.Jobs, Jobs);
                AdminGrants = Read(Names.AdminGrants, AdminGrants);
                Users = Read(Names.Users, Users);
                OsImages = Read(Names.OsImages, OsImages);
                Deployments = Read(Names.Deployments, Deployments);
                Settings = Read(Names.Settings, Settings);
                AgentCredentials = Read(Names.AgentCredentials, AgentCredentials);
                Audit = Read(Names.Audit, Audit);
                InventoryRequested = new HashSet<string>(Read(Names.Flags, new List<string>()));
                RecoveryKeys = Read(Names.RecoveryKeys, RecoveryKeys);
                EncryptionCommands = Read(Names.EncryptionCommands, EncryptionCommands);
                PbaCredentials = new Dictionary<string, AgentPbaUser>(Read(Names.PbaCredentials, PbaCredentials), StringComparer.OrdinalIgnoreCase);
            }
        }

        private T Read<T>(string name, T fallback) where T : class
        {
            var path = PathOf(name);
            if (!File.Exists(path)) return fallback;
            try
            {
                return Json.Deserialize<T>(File.ReadAllText(path, Encoding.UTF8)) ?? fallback;
            }
            catch (Exception ex)
            {
                var backup = path + ".corrupt-" + DateTime.Now.ToString("yyyyMMddHHmmss");
                Log.Error("Datei " + path + " konnte nicht gelesen werden, Sicherung: " + backup, ex);
                try { File.Copy(path, backup, true); } catch { }
                return fallback;
            }
        }

        /// <summary>Speichert die angegebenen Collections. Muss innerhalb von lock (Sync) aufgerufen werden.</summary>
        public void Save(params string[] names)
        {
            foreach (var name in names.Distinct())
            {
                object data;
                switch (name)
                {
                    case Names.Devices: data = Devices; break;
                    case Names.Packages: data = Packages; break;
                    case Names.Jobs: data = Jobs; break;
                    case Names.AdminGrants: data = AdminGrants; break;
                    case Names.Users: data = Users; break;
                    case Names.OsImages: data = OsImages; break;
                    case Names.Deployments: data = Deployments; break;
                    case Names.Settings: data = Settings; break;
                    case Names.AgentCredentials: data = AgentCredentials; break;
                    case Names.Audit: data = Audit; break;
                    case Names.Flags: data = InventoryRequested.ToList(); break;
                    case Names.RecoveryKeys: data = RecoveryKeys; break;
                    case Names.EncryptionCommands: data = EncryptionCommands; break;
                    case Names.PbaCredentials: data = PbaCredentials; break;
                    default: throw new ArgumentException("Unbekannte Collection " + name);
                }
                WriteAtomic(PathOf(name), Json.Serialize(data, true));
            }
        }

        public void SaveAll()
        {
            lock (Sync)
            {
                Save(Names.Devices, Names.Packages, Names.Jobs, Names.AdminGrants, Names.Users, Names.OsImages,
                    Names.Deployments, Names.Settings, Names.AgentCredentials, Names.Audit, Names.Flags,
                    Names.RecoveryKeys, Names.EncryptionCommands, Names.PbaCredentials);
            }
        }

        public void AddAudit(string user, string action, string target, string details = null)
        {
            Audit.Add(new AuditEntry
            {
                TimestampUtc = DateTime.UtcNow,
                User = user,
                Action = action,
                Target = target,
                Details = details
            });
            if (Audit.Count > AuditCap) Audit.RemoveRange(0, Audit.Count - AuditCap);
            Save(Names.Audit);
        }

        private string PathOf(string name)
        {
            return Path.Combine(_dir, name + ".json");
        }

        private static void WriteAtomic(string path, string content)
        {
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, null);
                    return;
                }
                catch (Exception)
                {
                    // Fallback (z.B. Dateisysteme ohne Replace-Unterstützung)
                }
                File.Delete(path);
            }
            File.Move(tmp, path);
        }

        // ---------------- Lookups ----------------

        public Device FindDevice(string id)
        {
            return Devices.FirstOrDefault(d => d.Id == id);
        }

        public Package FindPackage(string id)
        {
            return Packages.FirstOrDefault(p => p.Id == id);
        }

        public PortalUser FindUser(string userName)
        {
            return Users.FirstOrDefault(u => string.Equals(u.UserName, userName, StringComparison.OrdinalIgnoreCase));
        }

        public OsImage FindOsImage(string id)
        {
            return OsImages.FirstOrDefault(i => i.Id == id);
        }
    }
}
