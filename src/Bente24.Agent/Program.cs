using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Principal;
using System.ServiceProcess;
using System.Threading;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Agent
{
    public class AgentService : ServiceBase
    {
        private AgentRunner _runner;

        public AgentService()
        {
            ServiceName = AgentPaths.ServiceName;
            CanStop = true;
            CanShutdown = true;
            CanPauseAndContinue = false;
            AutoLog = true;
        }

        protected override void OnStart(string[] args)
        {
            _runner = new AgentRunner();
            _runner.Start();
        }

        protected override void OnStop()
        {
            RequestAdditionalTime(30000);
            if (_runner != null) _runner.Stop();
        }

        protected override void OnShutdown()
        {
            OnStop();
        }
    }

    public static class Program
    {
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Error("Unbehandelte Ausnahme", e.ExceptionObject as Exception);

            if (args.Length == 0)
            {
                if (!Environment.UserInteractive)
                {
                    ServiceBase.Run(new AgentService());
                    return 0;
                }
                PrintHelp();
                return 0;
            }

            Log.ConsoleEnabled = true;
            var cmd = args[0].TrimStart('-', '/').ToLowerInvariant();
            try
            {
                switch (cmd)
                {
                    case "install":
                        return Install(args);
                    case "uninstall":
                        return Uninstall(args);
                    case "run":
                    case "console":
                        return RunConsole();
                    case "status":
                        return Status();
                    case "inventory":
                        RequireAdmin();
                        Console.WriteLine(Json.Serialize(SystemInfo.CollectInventory(), true));
                        return 0;
                    case "bitlocker":
                        RequireAdmin();
                        Console.WriteLine(Json.Serialize(Encryption.BitLockerManager.CollectStatusWithPba(), true));
                        return 0;
                    case "pba":
                        RequireAdmin();
                        return Pba(args);
                    case "help":
                    case "?":
                    case "h":
                        PrintHelp();
                        return 0;
                    default:
                        Console.Error.WriteLine("Unbekannter Befehl: " + args[0]);
                        PrintHelp();
                        return 2;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("FEHLER: " + ex.Message);
                Log.Error("Befehl '" + cmd + "' fehlgeschlagen", ex);
                return 1;
            }
        }

        private static int Pba(string[] args)
        {
            var sub = args.Length > 1 ? args[1].TrimStart('-', '/').ToLowerInvariant() : "status";
            if (sub == "status")
            {
                Console.WriteLine(Json.Serialize(Encryption.PbaManager.DetectForCli(), true));
                return 0;
            }
            if (sub != "remove")
            {
                Console.Error.WriteLine("Verwendung: Bente24.Agent.exe pba status | pba remove [--force]");
                return 2;
            }

            bool force = HasFlag(args, "force");
            var escrowed = Encryption.EncryptionState.Load().EscrowedKeyIds;
            var mgr = new Encryption.PbaManager(vol =>
            {
                // Ohne Server: nur fortfahren, wenn ein Wiederherstellungskennwort bereits nachweislich gesichert wurde
                var ids = vol.GetKeyProtectorIds(Encryption.KeyProtectorTypes.NumericalPassword);
                return ids.Any(i => escrowed.Contains(i, StringComparer.OrdinalIgnoreCase));
            }, null);

            var errors = new List<string>();
            List<Encryption.EncryptableVolume> volumes = null;
            try
            {
                Encryption.EncryptableVolume os = null;
                if (Encryption.BitLockerWmi.CheckAvailability() == null)
                {
                    volumes = Encryption.BitLockerWmi.GetVolumes();
                    os = volumes.FirstOrDefault(v => v.Kind == VolumeKind.OperatingSystem);
                }
                mgr.RemoveLocally(os, force, errors);
            }
            finally
            {
                if (volumes != null) foreach (var v in volumes) v.Dispose();
            }

            if (errors.Count > 0)
            {
                foreach (var e in errors) Console.Error.WriteLine("FEHLER: " + e);
                if (!force) Console.Error.WriteLine("Hinweis: Ist der Wiederherstellungsschlüssel nicht als gesichert bekannt, mit --force erzwingen " +
                                                    "(vorher den Schlüssel notieren: manage-bde -protectors -get C:).");
                return 1;
            }
            Console.WriteLine("Bibi PBA entfernt. BitLocker ist bis zum nächsten Neustart angehalten.");
            Console.WriteLine("Die PBA wird erst wieder installiert, nachdem sie in der Konsole für dieses Gerät deaktiviert und erneut aktiviert wurde.");
            return 0;
        }

        private static void PrintHelp()
        {
            Console.WriteLine(ProductInfo.Name + " – Agent " + ProductInfo.Version);
            Console.WriteLine();
            Console.WriteLine("Verwendung:");
            Console.WriteLine("  Bente24.Agent.exe install --server URL --key KEY [--deployment ID]");
            Console.WriteLine("        Installiert den Agent nach %ProgramFiles%\\Bente24\\Agent und startet den Dienst.");
            Console.WriteLine("  Bente24.Agent.exe uninstall [--purge]");
            Console.WriteLine("        Entfernt den Dienst und alle befristeten Adminrechte. --purge löscht auch Konfiguration und Logs.");
            Console.WriteLine("  Bente24.Agent.exe run        Agent im Vordergrund ausführen (Debug, Strg+C beendet)");
            Console.WriteLine("  Bente24.Agent.exe status     Konfiguration, Dienststatus und Serververbindung anzeigen");
            Console.WriteLine("  Bente24.Agent.exe inventory  Inventar als JSON ausgeben");
            Console.WriteLine("  Bente24.Agent.exe bitlocker  BitLocker-/TPM-Status als JSON ausgeben (nur lesend)");
            Console.WriteLine("  Bente24.Agent.exe pba status Zustand der Bibi PBA als JSON ausgeben (nur lesend)");
            Console.WriteLine("  Bente24.Agent.exe pba remove [--force]");
            Console.WriteLine("        Notabschaltung: Bibi PBA entfernen (Booteintrag, Dateien, TPM-Bindung) und BitLocker für einen");
            Console.WriteLine("        Neustart anhalten. --force überspringt die Prüfung der Schlüsselsicherung.");
            Console.WriteLine();
            Console.WriteLine("Daten: " + AgentPaths.DataDir);
        }

        private static string GetArg(string[] args, string name)
        {
            for (int i = 1; i < args.Length; i++)
            {
                var a = args[i];
                if (a.Equals("--" + name, StringComparison.OrdinalIgnoreCase) || a.Equals("/" + name, StringComparison.OrdinalIgnoreCase) ||
                    a.Equals("-" + name, StringComparison.OrdinalIgnoreCase))
                    return i + 1 < args.Length ? args[i + 1] : null;
                if (a.StartsWith("--" + name + "=", StringComparison.OrdinalIgnoreCase))
                    return a.Substring(name.Length + 3);
            }
            return null;
        }

        private static bool HasFlag(string[] args, string name)
        {
            return args.Skip(1).Any(a => a.Equals("--" + name, StringComparison.OrdinalIgnoreCase) || a.Equals("/" + name, StringComparison.OrdinalIgnoreCase));
        }

        private static void RequireAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
            {
                if (!new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator))
                    throw new InvalidOperationException("Dieser Befehl erfordert Administratorrechte (als Administrator ausführen).");
            }
        }

        // ------------------------------------------------------------ install / uninstall

        private static int Install(string[] args)
        {
            RequireAdmin();
            var server = GetArg(args, "server");
            var key = GetArg(args, "key");
            var deployment = GetArg(args, "deployment");
            var existing = AgentConfig.Load();

            if (string.IsNullOrWhiteSpace(server)) server = existing.ServerUrl;
            if (string.IsNullOrWhiteSpace(key)) key = existing.EnrollmentKey;
            Uri uri;
            if (string.IsNullOrWhiteSpace(server) || !Uri.TryCreate(server.Trim(), UriKind.Absolute, out uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                throw new ArgumentException("Bitte eine gültige Server-URL angeben: --server http://SERVER:8080");
            if (string.IsNullOrWhiteSpace(key) && !existing.HasCredentials)
                throw new ArgumentException("Bitte den Enrollment-Key angeben: --key KEY (siehe Managementkonsole → Einstellungen)");

            Console.WriteLine("Installiere " + ProductInfo.Name + " Agent " + ProductInfo.Version + " …");
            ServiceSetup.StopIfRunning();

            var sourceDir = AppDomain.CurrentDomain.BaseDirectory.TrimEnd('\\');
            var targetDir = AgentPaths.InstallDir.TrimEnd('\\');
            if (!string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(targetDir), StringComparison.OrdinalIgnoreCase))
            {
                Console.WriteLine("Kopiere Dateien nach " + targetDir);
                CopyDirectory(sourceDir, targetDir);
            }

            AgentPaths.EnsureDataDir();
            var serverChanged = !string.Equals((existing.ServerUrl ?? "").TrimEnd('/'), server.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            existing.ServerUrl = server.Trim().TrimEnd('/');
            if (!string.IsNullOrWhiteSpace(key)) existing.EnrollmentKey = key.Trim();
            if (!string.IsNullOrWhiteSpace(deployment))
            {
                existing.PendingDeploymentId = deployment.Trim();
                existing.ClearCredentials(); // frisch installiertes Betriebssystem → neu registrieren
            }
            else if (serverChanged)
            {
                existing.ClearCredentials();
            }
            existing.Save();

            ServiceSetup.CreateOrUpdate(Path.Combine(targetDir, AgentPaths.ExeName));
            ServiceSetup.Start();
            Console.WriteLine("Fertig. Dienst '" + AgentPaths.ServiceDisplayName + "' läuft. Log: " + AgentPaths.LogDir);
            return 0;
        }

        private static void CopyDirectory(string source, string target)
        {
            Directory.CreateDirectory(target);
            foreach (var dir in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
                Directory.CreateDirectory(Path.Combine(target, dir.Substring(source.Length + 1)));
            foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
            {
                var rel = file.Substring(source.Length + 1);
                if (rel.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.Combine(target, rel);
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        File.Copy(file, dest, true);
                        break;
                    }
                    catch (IOException) when (attempt < 10)
                    {
                        Thread.Sleep(1000); // Dienstprozess gibt Dateien evtl. noch frei
                    }
                }
            }
        }

        private static int Uninstall(string[] args)
        {
            RequireAdmin();
            Console.WriteLine("Entferne " + ProductInfo.Name + " Agent …");
            ServiceSetup.StopIfRunning();

            try
            {
                Console.WriteLine("Entferne befristete Administratorrechte …");
                new AdminGrantManager(null).RemoveAll("Agent deinstalliert");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("Warnung: " + ex.Message);
            }

            ServiceSetup.Delete();

            if (HasFlag(args, "purge"))
            {
                try
                {
                    Log.ConsoleEnabled = false;
                    Directory.Delete(AgentPaths.DataDir, true);
                    Console.WriteLine("Konfiguration und Logs gelöscht.");
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine("Datenverzeichnis konnte nicht gelöscht werden: " + ex.Message);
                }
            }
            Console.WriteLine("Dienst entfernt. Programmdateien unter " + AgentPaths.InstallDir + " können gelöscht werden.");
            return 0;
        }

        // ------------------------------------------------------------ run / status

        private static int RunConsole()
        {
            RequireAdmin();
            if (ServiceSetup.IsRunning())
                Console.WriteLine("Hinweis: Der Dienst läuft ebenfalls – zwei Agent-Instanzen können sich gegenseitig stören.");
            var runner = new AgentRunner();
            var done = new ManualResetEvent(false);
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                done.Set();
            };
            runner.Start();
            Console.WriteLine("Agent läuft. Strg+C zum Beenden.");
            done.WaitOne();
            runner.Stop();
            return 0;
        }

        private static int Status()
        {
            var cfg = AgentConfig.Load();
            Console.WriteLine(ProductInfo.Name + " Agent " + ProductInfo.Version);
            Console.WriteLine("Dienst:          " + ServiceSetup.GetStatusText());
            Console.WriteLine("Server:          " + (cfg.ServerUrl ?? "(nicht konfiguriert)"));
            Console.WriteLine("Geräte-ID:       " + (cfg.DeviceId ?? "(nicht registriert)"));
            Console.WriteLine("Token:           " + (string.IsNullOrEmpty(cfg.AgentTokenProtected) ? "(keins)" : "vorhanden (DPAPI)"));
            Console.WriteLine("Enrollment-Key:  " + (string.IsNullOrEmpty(cfg.EnrollmentKey) ? "(keiner)" : "gesetzt"));
            if (!string.IsNullOrEmpty(cfg.PendingDeploymentId)) Console.WriteLine("Deployment:      " + cfg.PendingDeploymentId);
            Console.WriteLine("Letztes Inventar: " + Format.Local(cfg.LastInventoryUtc));
            try { Console.WriteLine("Admin-Gruppe:    " + LocalAdminGroup.GroupName); } catch { }

            if (!string.IsNullOrWhiteSpace(cfg.ServerUrl))
            {
                Console.Write("Verbindungstest: ");
                try
                {
                    using (var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) })
                    {
                        var sw = Stopwatch.StartNew();
                        var resp = http.GetAsync(cfg.ServerUrl.TrimEnd('/') + "/").GetAwaiter().GetResult();
                        Console.WriteLine("HTTP " + (int)resp.StatusCode + " in " + sw.ElapsedMilliseconds + " ms");
                    }
                }
                catch (Exception ex)
                {
                    var e = ex.InnerException ?? ex;
                    Console.WriteLine("FEHLER – " + e.Message);
                    return 1;
                }
            }
            return 0;
        }
    }

    /// <summary>Dienstverwaltung über sc.exe / ServiceController.</summary>
    public static class ServiceSetup
    {
        private static ServiceController Find()
        {
            return ServiceController.GetServices().FirstOrDefault(s =>
                string.Equals(s.ServiceName, AgentPaths.ServiceName, StringComparison.OrdinalIgnoreCase));
        }

        public static bool Exists()
        {
            using (var s = Find()) return s != null;
        }

        public static bool IsRunning()
        {
            using (var s = Find()) return s != null && s.Status == ServiceControllerStatus.Running;
        }

        public static string GetStatusText()
        {
            using (var s = Find()) return s == null ? "nicht installiert" : s.Status.ToString();
        }

        public static void StopIfRunning()
        {
            using (var s = Find())
            {
                if (s == null || s.Status == ServiceControllerStatus.Stopped) return;
                Console.WriteLine("Stoppe Dienst …");
                if (s.Status != ServiceControllerStatus.StopPending) s.Stop();
                s.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            }
            Thread.Sleep(1000);
        }

        public static void Start()
        {
            using (var s = Find())
            {
                if (s == null) throw new InvalidOperationException("Dienst nicht gefunden");
                if (s.Status == ServiceControllerStatus.Running) return;
                s.Start();
                s.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(60));
            }
        }

        public static void CreateOrUpdate(string exePath)
        {
            // binPath= "\"C:\Program Files\...\Bente24.Agent.exe\"" – innere Anführungszeichen wegen Leerzeichen im Pfad
            var binPath = "\"\\\"" + exePath + "\\\"\"";
            if (Exists())
                Sc("config " + AgentPaths.ServiceName + " binPath= " + binPath + " start= auto obj= LocalSystem DisplayName= \"" + AgentPaths.ServiceDisplayName + "\"");
            else
                Sc("create " + AgentPaths.ServiceName + " binPath= " + binPath + " start= auto obj= LocalSystem DisplayName= \"" + AgentPaths.ServiceDisplayName + "\"");
            Sc("description " + AgentPaths.ServiceName + " \"Bente24 Endpoint Manager: Softwareverteilung, Inventar und Admin auf Zeit\"", false);
            Sc("failure " + AgentPaths.ServiceName + " reset= 86400 actions= restart/60000/restart/60000/restart/300000", false);
        }

        public static void Delete()
        {
            if (!Exists())
            {
                Console.WriteLine("Dienst ist nicht installiert.");
                return;
            }
            Sc("delete " + AgentPaths.ServiceName);
        }

        private static void Sc(string args, bool throwOnError = true)
        {
            var r = ProcessRunner.Run(AgentPaths.System32("sc.exe"), args, TimeSpan.FromMinutes(1), CancellationToken.None, null, ProcessRunner.OemEncoding);
            if (r.ExitCode != 0)
            {
                var msg = "sc " + args + " fehlgeschlagen (Exit " + r.ExitCode + "): " + (r.Output ?? "").Trim();
                if (throwOnError) throw new InvalidOperationException(msg);
                Console.Error.WriteLine("Warnung: " + msg);
            }
        }
    }
}
