using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using Bente24.Shared.Util;

namespace Bente24.Agent
{
    /// <summary>Feste Pfade des Agents.</summary>
    public static class AgentPaths
    {
        public const string ServiceName = "Bente24Agent";
        public const string ServiceDisplayName = "Bente24 Agent";
        public const string ExeName = "Bente24.Agent.exe";

        public static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Bente24", "Agent"); }
        }

        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Bente24", "Agent"); }
        }

        public static string ConfigFile { get { return Path.Combine(DataDir, "agent.json"); } }
        public static string GrantsFile { get { return Path.Combine(DataDir, "grants.json"); } }
        public static string CompletedJobsFile { get { return Path.Combine(DataDir, "completed-jobs.json"); } }
        public static string LogDir { get { return Path.Combine(DataDir, "logs"); } }
        public static string CacheDir { get { return Path.Combine(DataDir, "cache"); } }

        /// <summary>
        /// Legt das Datenverzeichnis an und beschränkt die Berechtigungen auf SYSTEM und Administratoren
        /// (Vererbung deaktiviert), da dort Token und Installationsdateien liegen.
        /// </summary>
        public static void EnsureDataDir()
        {
            var created = !Directory.Exists(DataDir);
            Directory.CreateDirectory(DataDir);
            try
            {
                var sec = new DirectorySecurity();
                sec.SetAccessRuleProtection(true, false);
                var inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                    FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    FileSystemRights.FullControl, inherit, PropagationFlags.None, AccessControlType.Allow));
                Directory.SetAccessControl(DataDir, sec);
            }
            catch (Exception ex)
            {
                if (created) Log.Warn("ACL für " + DataDir + " konnte nicht gesetzt werden: " + ex.Message);
            }
            Directory.CreateDirectory(LogDir);
            Directory.CreateDirectory(CacheDir);
        }

        /// <summary>Pfad eines Programms in System32 (berücksichtigt 32-Bit-Prozesse auf 64-Bit-Windows).</summary>
        public static string System32(string exe)
        {
            var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!Environment.Is64BitProcess && Environment.Is64BitOperatingSystem)
            {
                var sysnative = Path.Combine(win, "Sysnative", exe);
                if (File.Exists(sysnative)) return sysnative;
            }
            return Path.Combine(win, "System32", exe);
        }
    }

    /// <summary>Einfaches Datei-Log mit Tagesrotation (14 Tage Aufbewahrung).</summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private static string _currentDay;
        public static bool ConsoleEnabled { get; set; }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + ": " + ex);
        }

        private static void Write(string level, string message)
        {
            var now = DateTime.Now;
            var line = now.ToString("yyyy-MM-dd HH:mm:ss") + " [" + level + "] [" +
                       Thread.CurrentThread.ManagedThreadId.ToString("00") + "] " + message;
            lock (Sync)
            {
                if (ConsoleEnabled)
                {
                    try { Console.WriteLine(line); } catch { /* keine Konsole */ }
                }
                try
                {
                    Directory.CreateDirectory(AgentPaths.LogDir);
                    var day = now.ToString("yyyyMMdd");
                    if (_currentDay != day)
                    {
                        _currentDay = day;
                        Cleanup();
                    }
                    File.AppendAllText(Path.Combine(AgentPaths.LogDir, "agent-" + day + ".log"), line + Environment.NewLine, Encoding.UTF8);
                }
                catch
                {
                    // Logging darf den Agent nie zum Absturz bringen
                }
            }
        }

        private static void Cleanup()
        {
            try
            {
                foreach (var f in Directory.GetFiles(AgentPaths.LogDir, "agent-*.log"))
                {
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-14)) File.Delete(f);
                }
            }
            catch
            {
                // ignorieren
            }
        }
    }

    public static class AtomicFile
    {
        public static void WriteAllText(string path, string content)
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, content, new UTF8Encoding(false));
            if (File.Exists(path))
            {
                try
                {
                    File.Replace(tmp, path, null);
                    return;
                }
                catch (IOException)
                {
                    File.Delete(path);
                }
            }
            File.Move(tmp, path);
        }
    }

    /// <summary>Konfiguration des Agents (agent.json). Das Token ist per DPAPI (LocalMachine) geschützt.</summary>
    public class AgentConfig
    {
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Bente24.Agent.v1|token");

        public string ServerUrl { get; set; }
        public string EnrollmentKey { get; set; }
        public string DeviceId { get; set; }
        public string AgentTokenProtected { get; set; }
        public string PendingDeploymentId { get; set; }
        public DateTime? LastInventoryUtc { get; set; }

        public static AgentConfig Load()
        {
            try
            {
                if (File.Exists(AgentPaths.ConfigFile))
                    return Json.Deserialize<AgentConfig>(File.ReadAllText(AgentPaths.ConfigFile)) ?? new AgentConfig();
            }
            catch (Exception ex)
            {
                Log.Error("Konfiguration konnte nicht gelesen werden", ex);
            }
            return new AgentConfig();
        }

        public void Save()
        {
            AgentPaths.EnsureDataDir();
            AtomicFile.WriteAllText(AgentPaths.ConfigFile, Json.Serialize(this, true));
        }

        public bool HasCredentials
        {
            get { return !string.IsNullOrEmpty(DeviceId) && !string.IsNullOrEmpty(AgentTokenProtected); }
        }

        public string GetToken()
        {
            if (string.IsNullOrEmpty(AgentTokenProtected)) return null;
            try
            {
                var data = ProtectedData.Unprotect(Convert.FromBase64String(AgentTokenProtected), Entropy, DataProtectionScope.LocalMachine);
                return Encoding.UTF8.GetString(data);
            }
            catch (Exception ex)
            {
                Log.Warn("Agent-Token konnte nicht entschlüsselt werden: " + ex.Message);
                return null;
            }
        }

        public void SetToken(string token)
        {
            if (string.IsNullOrEmpty(token))
            {
                AgentTokenProtected = null;
                return;
            }
            var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(token), Entropy, DataProtectionScope.LocalMachine);
            AgentTokenProtected = Convert.ToBase64String(data);
        }

        public void ClearCredentials()
        {
            DeviceId = null;
            AgentTokenProtected = null;
        }
    }

    public class ProcessResult
    {
        public int ExitCode { get; set; }
        public string Output { get; set; }
        public bool TimedOut { get; set; }
        public bool Cancelled { get; set; }
        public bool Started { get; set; }
        public string StartError { get; set; }
    }

    /// <summary>Behält nur die letzten N Zeichen (thread-sicher).</summary>
    public class TailBuffer
    {
        private readonly int _max;
        private readonly StringBuilder _sb = new StringBuilder();

        public TailBuffer(int max) { _max = max; }

        public void AppendLine(string line)
        {
            lock (_sb)
            {
                _sb.AppendLine(line);
                if (_sb.Length > _max * 2) _sb.Remove(0, _sb.Length - _max);
            }
        }

        public override string ToString()
        {
            lock (_sb)
            {
                var s = _sb.ToString();
                return s.Length > _max ? s.Substring(s.Length - _max) : s;
            }
        }
    }

    /// <summary>Startet Prozesse ohne Shell, liest stdout/stderr asynchron (keine Deadlocks) und erzwingt Timeouts.</summary>
    public static class ProcessRunner
    {
        public const int MaxOutput = 64 * 1024;

        public static ProcessResult Run(string fileName, string arguments, TimeSpan timeout, CancellationToken ct,
            string workingDirectory = null, Encoding outputEncoding = null)
        {
            var result = new ProcessResult();
            var buffer = new TailBuffer(MaxOutput);
            var psi = new ProcessStartInfo(fileName, arguments ?? string.Empty)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = false,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            if (!string.IsNullOrEmpty(workingDirectory) && Directory.Exists(workingDirectory))
                psi.WorkingDirectory = workingDirectory;
            else
                psi.WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (outputEncoding != null)
            {
                psi.StandardOutputEncoding = outputEncoding;
                psi.StandardErrorEncoding = outputEncoding;
            }

            using (var outEof = new ManualResetEvent(false))
            using (var errEof = new ManualResetEvent(false))
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data == null) SafeSet(outEof); else buffer.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data == null) SafeSet(errEof); else buffer.AppendLine(e.Data); };
                try
                {
                    p.Start();
                }
                catch (Exception ex)
                {
                    result.StartError = ex.Message;
                    result.ExitCode = -1;
                    result.Output = "Prozess konnte nicht gestartet werden: " + fileName + " – " + ex.Message;
                    return result;
                }
                result.Started = true;
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();

                var deadline = DateTime.UtcNow + timeout;
                bool exited = false;
                while (true)
                {
                    if (p.WaitForExit(500)) { exited = true; break; }
                    if (ct.IsCancellationRequested) { result.Cancelled = true; break; }
                    if (DateTime.UtcNow > deadline)
                    {
                        result.TimedOut = true;
                        KillTree(p);
                        exited = p.WaitForExit(10000);
                        break;
                    }
                }

                // Nicht das parameterlose WaitForExit() verwenden: Kindprozesse, die die Pipe erben
                // (z.B. vom Installer gestartete Dienste), würden sonst ewig blockieren.
                if (outEof.WaitOne(5000)) errEof.WaitOne(2000);

                if (exited)
                {
                    try { result.ExitCode = p.ExitCode; } catch { result.ExitCode = -1; }
                }
                else
                {
                    result.ExitCode = -1;
                }
                if (result.Cancelled || result.TimedOut || !exited)
                {
                    try { p.CancelOutputRead(); } catch { }
                    try { p.CancelErrorRead(); } catch { }
                }
            }
            result.Output = buffer.ToString();
            return result;
        }

        private static void SafeSet(ManualResetEvent ev)
        {
            try { ev.Set(); } catch (ObjectDisposedException) { }
        }

        private static void KillTree(Process p)
        {
            try
            {
                var psi = new ProcessStartInfo(AgentPaths.System32("taskkill.exe"), "/PID " + p.Id + " /T /F")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var k = Process.Start(psi))
                {
                    if (k != null) k.WaitForExit(30000);
                }
            }
            catch (Exception ex)
            {
                Log.Warn("taskkill fehlgeschlagen: " + ex.Message);
            }
            try
            {
                if (!p.HasExited) p.Kill();
            }
            catch
            {
                // bereits beendet
            }
        }

        /// <summary>Quoting eines Arguments nach den Regeln von CommandLineToArgvW.</summary>
        public static string Quote(string arg)
        {
            if (arg == null) return "\"\"";
            if (arg.Length > 0 && arg.IndexOfAny(new[] { ' ', '\t', '"' }) < 0) return arg;
            var sb = new StringBuilder("\"");
            int backslashes = 0;
            foreach (var c in arg)
            {
                if (c == '\\') { backslashes++; continue; }
                if (c == '"') { sb.Append('\\', backslashes * 2 + 1); sb.Append('"'); }
                else { sb.Append('\\', backslashes); sb.Append(c); }
                backslashes = 0;
            }
            sb.Append('\\', backslashes * 2);
            sb.Append('"');
            return sb.ToString();
        }

        /// <summary>OEM-Codepage (Ausgabe von net.exe, sc.exe usw.).</summary>
        public static Encoding OemEncoding
        {
            get
            {
                try { return Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
                catch { return Encoding.Default; }
            }
        }
    }

    /// <summary>Persistente Liste bereits abgeschlossener Auftrags-IDs (verhindert Doppelausführung).</summary>
    public class CompletedJobStore
    {
        private const int MaxEntries = 500;
        private readonly object _sync = new object();
        private readonly List<string> _ids;

        public CompletedJobStore()
        {
            try
            {
                _ids = File.Exists(AgentPaths.CompletedJobsFile)
                    ? Json.Deserialize<List<string>>(File.ReadAllText(AgentPaths.CompletedJobsFile)) ?? new List<string>()
                    : new List<string>();
            }
            catch
            {
                _ids = new List<string>();
            }
        }

        public bool Contains(string id)
        {
            lock (_sync) return _ids.Contains(id);
        }

        public void Add(string id)
        {
            lock (_sync)
            {
                if (_ids.Contains(id)) return;
                _ids.Add(id);
                if (_ids.Count > MaxEntries) _ids.RemoveRange(0, _ids.Count - MaxEntries);
                try { AtomicFile.WriteAllText(AgentPaths.CompletedJobsFile, Json.Serialize(_ids.ToList())); }
                catch (Exception ex) { Log.Warn("completed-jobs.json nicht schreibbar: " + ex.Message); }
            }
        }
    }
}
