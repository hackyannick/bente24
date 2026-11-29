using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Bente24.Shared.Api;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.Agent
{
    public class JobResult
    {
        public JobStatus Status { get; set; }
        public int? ExitCode { get; set; }
        public string Message { get; set; }
        public string Log { get; set; }

        public static JobResult Fail(string message, string log = null, int? exitCode = null)
        {
            return new JobResult { Status = JobStatus.Failed, Message = message, Log = log, ExitCode = exitCode };
        }

        public static JobResult Ok(string message, string log = null, int? exitCode = null)
        {
            return new JobResult { Status = JobStatus.Succeeded, Message = message, Log = log, ExitCode = exitCode };
        }
    }

    /// <summary>Führt einzelne Aufträge aus (Installation, Deinstallation, Skripte, Neustart).</summary>
    public class JobExecutor
    {
        private static readonly int WingetNoApplicableUpdate = unchecked((int)0x8A15002B);
        private static readonly int WingetAlreadyInstalled = unchecked((int)0x8A150061);

        private readonly Func<AgentApiClient> _client;

        public JobExecutor(Func<AgentApiClient> client)
        {
            _client = client;
        }

        public JobResult Execute(AgentJob job, CancellationToken ct)
        {
            try
            {
                switch (job.Type)
                {
                    case JobType.InstallPackage:
                        return Install(job, ct);
                    case JobType.UninstallPackage:
                        return Uninstall(job, ct);
                    case JobType.RunScript:
                        return RunScript(job, ct);
                    case JobType.RefreshInventory:
                        // wird vom AgentRunner ausgeführt
                        return JobResult.Ok("Inventar wird übertragen");
                    default:
                        return JobResult.Fail("Unbekannter Auftragstyp: " + job.Type);
                }
            }
            catch (OperationCanceledException)
            {
                return JobResult.Fail("Agent wurde während der Ausführung beendet");
            }
            catch (Exception ex)
            {
                Log.Error("Auftrag " + job.JobId + " fehlgeschlagen", ex);
                return JobResult.Fail("Unerwarteter Fehler: " + ex.Message, ex.ToString());
            }
        }

        // ------------------------------------------------------------ Installation

        private JobResult Install(AgentJob job, CancellationToken ct)
        {
            var p = job.Package;
            if (p == null) return JobResult.Fail("Auftrag enthält keine Paketdefinition");
            var log = new StringBuilder();
            log.AppendLine("Paket: " + p + " (" + p.InstallerType + ")");

            string detail;
            if (Detection.HasRule(p) && Detection.IsDetected(p, out detail))
            {
                log.AppendLine(detail);
                return JobResult.Ok("Bereits installiert", log.ToString(), 0);
            }

            var workDir = Path.Combine(AgentPaths.CacheDir, SafeName(p.Id ?? job.JobId));
            try
            {
                ProcessResult r;
                var timeout = TimeSpan.FromMinutes(Math.Max(1, p.TimeoutMinutes));
                switch (p.InstallerType)
                {
                    case InstallerType.Msi:
                    {
                        var file = Acquire(job, workDir, ".msi", log, ct);
                        var msiLog = Path.Combine(workDir, "msi-install.log");
                        var args = "/i " + ProcessRunner.Quote(file) + " /qn /norestart /l*v " + ProcessRunner.Quote(msiLog) + Append(p.InstallArguments);
                        r = RunLogged(AgentPaths.System32("msiexec.exe"), args, timeout, ct, workDir, null, log);
                        AppendFileTail(msiLog, 200, log);
                        break;
                    }
                    case InstallerType.Exe:
                    {
                        var file = Acquire(job, workDir, ".exe", log, ct);
                        if (file.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                            r = RunLogged(AgentPaths.System32("msiexec.exe"), "/i " + ProcessRunner.Quote(file) + Append(p.InstallArguments), timeout, ct, workDir, null, log);
                        else
                            r = RunLogged(file, p.InstallArguments, timeout, ct, workDir, null, log);
                        break;
                    }
                    case InstallerType.Winget:
                    {
                        if (string.IsNullOrWhiteSpace(p.PackageManagerId)) return JobResult.Fail("Keine winget-Paket-ID angegeben", log.ToString());
                        var winget = FindWinget();
                        var args = "install --id " + ProcessRunner.Quote(p.PackageManagerId.Trim()) +
                                   " --exact --silent --accept-package-agreements --accept-source-agreements --scope machine --disable-interactivity" +
                                   Append(p.InstallArguments);
                        r = RunLogged(winget, args, timeout, ct, WorkDirOf(winget), Encoding.UTF8, log);
                        break;
                    }
                    case InstallerType.Chocolatey:
                    {
                        if (string.IsNullOrWhiteSpace(p.PackageManagerId)) return JobResult.Fail("Keine Chocolatey-Paket-ID angegeben", log.ToString());
                        var choco = FindChoco();
                        if (choco == null) return JobResult.Fail("Chocolatey ist auf diesem Gerät nicht installiert", log.ToString());
                        var args = "install " + ProcessRunner.Quote(p.PackageManagerId.Trim()) + " -y --no-progress" + Append(p.InstallArguments);
                        r = RunLogged(choco, args, timeout, ct, null, null, log);
                        break;
                    }
                    case InstallerType.PowerShell:
                    {
                        string script;
                        if (p.HasFile || !string.IsNullOrWhiteSpace(p.SourceUrl))
                            script = Acquire(job, workDir, ".ps1", log, ct);
                        else if (!string.IsNullOrWhiteSpace(p.ScriptContent))
                            script = WriteScript(workDir, p.ScriptContent);
                        else
                            return JobResult.Fail("PowerShell-Paket ohne Skript", log.ToString());
                        r = RunPowerShell(script, p.InstallArguments, timeout, ct, workDir, log);
                        break;
                    }
                    default:
                        return JobResult.Fail("Nicht unterstützter Installer-Typ: " + p.InstallerType, log.ToString());
                }

                var result = Evaluate(p, r, log, ct, uninstall: false);
                return result;
            }
            finally
            {
                CleanDir(workDir);
            }
        }

        // ------------------------------------------------------------ Deinstallation

        private JobResult Uninstall(AgentJob job, CancellationToken ct)
        {
            var p = job.Package;
            if (p == null) return JobResult.Fail("Auftrag enthält keine Paketdefinition");
            var log = new StringBuilder();
            log.AppendLine("Deinstallation: " + p + " (" + p.InstallerType + ")");

            string detail;
            if (Detection.HasRule(p) && !Detection.IsDetected(p, out detail))
            {
                log.AppendLine(detail);
                return JobResult.Ok("Nicht installiert – nichts zu tun", log.ToString(), 0);
            }

            var timeout = TimeSpan.FromMinutes(Math.Max(1, p.TimeoutMinutes));
            ProcessResult r;
            string code;

            if (!string.IsNullOrWhiteSpace(p.UninstallCommand))
            {
                r = RunCmd(p.UninstallCommand, timeout, ct, log);
            }
            else if (p.DetectionType == DetectionType.MsiProductCode && (code = Detection.NormalizeProductCode(p.DetectionValue)) != null)
            {
                r = RunLogged(AgentPaths.System32("msiexec.exe"), "/x " + code + " /qn /norestart", timeout, ct, null, null, log);
            }
            else if (p.InstallerType == InstallerType.Winget && !string.IsNullOrWhiteSpace(p.PackageManagerId))
            {
                var winget = FindWinget();
                r = RunLogged(winget, "uninstall --id " + ProcessRunner.Quote(p.PackageManagerId.Trim()) + " --exact --silent --disable-interactivity",
                    timeout, ct, WorkDirOf(winget), Encoding.UTF8, log);
            }
            else if (p.InstallerType == InstallerType.Chocolatey && !string.IsNullOrWhiteSpace(p.PackageManagerId))
            {
                var choco = FindChoco();
                if (choco == null) return JobResult.Fail("Chocolatey ist auf diesem Gerät nicht installiert", log.ToString());
                r = RunLogged(choco, "uninstall " + ProcessRunner.Quote(p.PackageManagerId.Trim()) + " -y", timeout, ct, null, null, log);
            }
            else if (p.DetectionType == DetectionType.DisplayName && !string.IsNullOrWhiteSpace(p.DetectionValue))
            {
                var entry = Detection.FindByDisplayName(p.DetectionValue);
                if (entry == null) return JobResult.Ok("Nicht installiert – nichts zu tun", log.ToString(), 0);
                var msiCode = Detection.ExtractGuid(entry.UninstallString);
                if (!string.IsNullOrEmpty(entry.QuietUninstallString))
                {
                    r = RunCmd(entry.QuietUninstallString, timeout, ct, log);
                }
                else if (entry.UninstallString != null && entry.UninstallString.IndexOf("msiexec", StringComparison.OrdinalIgnoreCase) >= 0 && msiCode != null)
                {
                    r = RunLogged(AgentPaths.System32("msiexec.exe"), "/x " + msiCode + " /qn /norestart", timeout, ct, null, null, log);
                }
                else if (!string.IsNullOrEmpty(entry.UninstallString))
                {
                    log.AppendLine("Warnung: Kein QuietUninstallString vorhanden – UninstallString wird unverändert ausgeführt (evtl. nicht unbeaufsichtigt).");
                    r = RunCmd(entry.UninstallString, timeout, ct, log);
                }
                else
                {
                    return JobResult.Fail("Keine Deinstallationsmethode", log.ToString());
                }
            }
            else
            {
                return JobResult.Fail("Keine Deinstallationsmethode", log.ToString());
            }

            return Evaluate(p, r, log, ct, uninstall: true);
        }

        // ------------------------------------------------------------ Skripte

        private JobResult RunScript(AgentJob job, CancellationToken ct)
        {
            string script;
            if (job.Parameters == null || !job.Parameters.TryGetValue("script", out script) || string.IsNullOrWhiteSpace(script))
                return JobResult.Fail("Parameter 'script' fehlt");
            var log = new StringBuilder();
            var dir = Path.Combine(AgentPaths.CacheDir, "script-" + SafeName(job.JobId));
            try
            {
                var file = WriteScript(dir, script);
                int minutes;
                string t;
                if (!(job.Parameters.TryGetValue("timeoutMinutes", out t) && int.TryParse(t, out minutes))) minutes = 30;
                var r = RunPowerShell(file, null, TimeSpan.FromMinutes(Math.Max(1, minutes)), ct, dir, log);
                if (r.Cancelled) return JobResult.Fail("Agent wurde während der Ausführung beendet", log.ToString());
                if (r.TimedOut) return JobResult.Fail("Zeitüberschreitung", log.ToString(), r.ExitCode);
                return r.ExitCode == 0
                    ? JobResult.Ok("Skript erfolgreich ausgeführt", log.ToString(), 0)
                    : JobResult.Fail("Skript beendet mit Exit-Code " + r.ExitCode, log.ToString(), r.ExitCode);
            }
            finally
            {
                CleanDir(dir);
            }
        }

        /// <summary>Startet den Neustart (nachdem der Erfolg gemeldet wurde).</summary>
        public static void StartReboot(AgentJob job)
        {
            string delay = null, message = null;
            if (job.Parameters != null)
            {
                job.Parameters.TryGetValue("delaySeconds", out delay);
                job.Parameters.TryGetValue("message", out message);
            }
            int seconds;
            if (!int.TryParse(delay, out seconds) || seconds < 0) seconds = 300;
            if (seconds > 315360000) seconds = 315360000;
            if (string.IsNullOrWhiteSpace(message))
                message = "Ihr Computer wird von der IT-Verwaltung (Bente24) neu gestartet. Bitte speichern Sie Ihre Arbeit.";
            message = message.Replace("\"", "'");
            if (message.Length > 500) message = message.Substring(0, 500);
            var r = ProcessRunner.Run(AgentPaths.System32("shutdown.exe"), "/r /t " + seconds + " /c " + ProcessRunner.Quote(message) + " /d p:4:1",
                TimeSpan.FromMinutes(1), CancellationToken.None, null, ProcessRunner.OemEncoding);
            Log.Info("Neustart in " + seconds + " s angefordert (Exit " + r.ExitCode + ") " + r.Output);
        }

        // ------------------------------------------------------------ Auswertung

        private JobResult Evaluate(Package p, ProcessResult r, StringBuilder log, CancellationToken ct, bool uninstall)
        {
            var output = log.ToString();
            if (r.Cancelled) return JobResult.Fail("Agent wurde während der Ausführung beendet", output);
            if (!r.Started) return JobResult.Fail(r.Output, output, -1);
            if (r.TimedOut) return JobResult.Fail("Zeitüberschreitung nach " + p.TimeoutMinutes + " Minuten – Prozess beendet", output, r.ExitCode);

            var codes = (p.SuccessExitCodes != null && p.SuccessExitCodes.Count > 0) ? new List<int>(p.SuccessExitCodes) : new List<int> { 0, 3010, 1641 };
            if (p.InstallerType == InstallerType.Winget)
            {
                codes.Add(WingetNoApplicableUpdate);
                codes.Add(WingetAlreadyInstalled);
            }
            if (!codes.Contains(r.ExitCode))
                return JobResult.Fail((uninstall ? "Deinstallation" : "Installation") + " fehlgeschlagen (Exit-Code " + r.ExitCode + DescribeExit(r.ExitCode) + ")", output, r.ExitCode);

            var msg = uninstall ? "Erfolgreich deinstalliert" : "Erfolgreich installiert";
            if (r.ExitCode == 3010 || r.ExitCode == 1641) msg += " – Neustart erforderlich";

            if (Detection.HasRule(p))
            {
                string detail = null;
                bool detected = false;
                for (int i = 0; i < 4; i++)
                {
                    detected = Detection.IsDetected(p, out detail);
                    if (detected != uninstall) break;
                    if (ct.WaitHandle.WaitOne(TimeSpan.FromSeconds(5))) break;
                }
                log.AppendLine("Erkennung: " + detail);
                output = log.ToString();
                if (!uninstall && !detected)
                    return JobResult.Fail("Installation gemeldet, aber Erkennungsregel nicht erfüllt", output, r.ExitCode);
                if (uninstall && detected)
                    return JobResult.Fail("Deinstallation gemeldet, aber Software wird weiterhin erkannt", output, r.ExitCode);
            }
            return JobResult.Ok(msg, output, r.ExitCode);
        }

        private static string DescribeExit(int code)
        {
            switch (code)
            {
                case 1602: return ", vom Benutzer abgebrochen";
                case 1603: return ", schwerwiegender Fehler bei der Installation";
                case 1618: return ", eine andere Installation läuft bereits";
                case 1619: return ", Installationspaket nicht lesbar";
                case 1638: return ", eine andere Version ist bereits installiert";
                case 1605: return ", Produkt ist nicht installiert";
                default:
                    if (code < 0) return ", 0x" + code.ToString("X8");
                    return string.Empty;
            }
        }

        // ------------------------------------------------------------ Prozess-Helfer

        private static ProcessResult RunLogged(string file, string args, TimeSpan timeout, CancellationToken ct, string workDir,
            Encoding enc, StringBuilder log)
        {
            log.AppendLine("> " + file + " " + args);
            Log.Info("Starte: " + file + " " + args);
            var r = ProcessRunner.Run(file, args, timeout, ct, workDir, enc);
            if (!string.IsNullOrWhiteSpace(r.Output)) log.AppendLine(CleanProgress(r.Output));
            log.AppendLine("Exit-Code: " + r.ExitCode + (r.TimedOut ? " (Timeout)" : "") + (r.Cancelled ? " (abgebrochen)" : ""));
            Log.Info("Beendet mit Exit-Code " + r.ExitCode);
            return r;
        }

        private static ProcessResult RunCmd(string commandLine, TimeSpan timeout, CancellationToken ct, StringBuilder log)
        {
            // /s: äußere Anführungszeichen werden entfernt, der Befehl bleibt unverändert
            return RunLogged(AgentPaths.System32("cmd.exe"), "/d /s /c \"" + commandLine + "\"", timeout, ct, null, null, log);
        }

        private static ProcessResult RunPowerShell(string scriptFile, string extraArgs, TimeSpan timeout, CancellationToken ct, string workDir, StringBuilder log)
        {
            var ps = AgentPaths.System32(Path.Combine("WindowsPowerShell", "v1.0", "powershell.exe"));
            var args = "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File " + ProcessRunner.Quote(scriptFile) + Append(extraArgs);
            return RunLogged(ps, args, timeout, ct, workDir, null, log);
        }

        private static string WriteScript(string dir, string content)
        {
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "script.ps1");
            // UTF-8 mit BOM, damit Windows PowerShell 5.1 Umlaute korrekt liest
            File.WriteAllText(file, content, new UTF8Encoding(true));
            return file;
        }

        private static string Append(string args)
        {
            return string.IsNullOrWhiteSpace(args) ? string.Empty : " " + args.Trim();
        }

        private static string CleanProgress(string output)
        {
            // winget/choco Fortschrittsbalken und Spinner entfernen
            var lines = output.Split(new[] { "\r\n", "\n" }, StringSplitOptions.None)
                .Select(l => l.Contains("\r") ? l.Substring(l.LastIndexOf('\r') + 1) : l)
                .Where(l => !Regex.IsMatch(l, @"^\s*[-\\|/]\s*$") && !Regex.IsMatch(l, @"[█▒]{3,}"));
            return string.Join(Environment.NewLine, lines);
        }

        private static void AppendFileTail(string path, int lines, StringBuilder log)
        {
            try
            {
                if (!File.Exists(path)) return;
                string[] all;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var sr = new StreamReader(fs, Encoding.Default, true))
                {
                    all = sr.ReadToEnd().Split(new[] { "\r\n", "\n" }, StringSplitOptions.None);
                }
                log.AppendLine("----- MSI-Log (letzte " + lines + " Zeilen) -----");
                foreach (var l in all.Skip(Math.Max(0, all.Length - lines))) log.AppendLine(l);
            }
            catch (Exception ex)
            {
                log.AppendLine("MSI-Log nicht lesbar: " + ex.Message);
            }
        }

        // ------------------------------------------------------------ Download

        /// <summary>Lädt die Paketdatei (Server-Repository oder SourceUrl) in workDir und prüft den SHA256-Hash.</summary>
        private string Acquire(AgentJob job, string workDir, string defaultExt, StringBuilder log, CancellationToken ct)
        {
            var p = job.Package;
            CleanDir(workDir);
            Directory.CreateDirectory(workDir);
            string target;
            if (p.HasFile)
            {
                if (string.IsNullOrEmpty(job.DownloadPath)) throw new InvalidOperationException("Server hat keinen Download-Pfad geliefert");
                target = Path.Combine(workDir, SafeFileName(p.FileName, "setup" + defaultExt));
                log.AppendLine("Download vom Server: " + p.FileName + " (" + Format.Bytes(p.FileSize) + ")");
                _client().DownloadToFileAsync(job.DownloadPath, target, ct).GetAwaiter().GetResult();
            }
            else if (!string.IsNullOrWhiteSpace(p.SourceUrl))
            {
                Uri uri;
                if (!Uri.TryCreate(p.SourceUrl.Trim(), UriKind.Absolute, out uri) || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                    throw new InvalidOperationException("Ungültige Download-URL: " + p.SourceUrl);
                var name = Path.GetFileName(Uri.UnescapeDataString(uri.AbsolutePath));
                if (string.IsNullOrWhiteSpace(name) || name.IndexOf('.') < 0) name = "setup" + defaultExt;
                target = Path.Combine(workDir, SafeFileName(name, "setup" + defaultExt));
                log.AppendLine("Download von " + uri);
                using (var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan })
                using (var resp = http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct).GetAwaiter().GetResult())
                {
                    resp.EnsureSuccessStatusCode();
                    using (var src = resp.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
                    using (var dst = File.Create(target))
                    {
                        src.CopyToAsync(dst, 81920, ct).GetAwaiter().GetResult();
                    }
                }
            }
            else
            {
                throw new InvalidOperationException("Paket hat weder eine hochgeladene Datei noch eine Download-URL");
            }

            if (!string.IsNullOrWhiteSpace(p.FileSha256))
            {
                var actual = Hashing.Sha256File(target);
                if (!string.Equals(actual, p.FileSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("SHA256-Prüfsumme stimmt nicht überein (erwartet " + p.FileSha256 + ", erhalten " + actual + ")");
                log.AppendLine("SHA256 geprüft: " + actual);
            }
            return target;
        }

        private static string SafeFileName(string name, string fallback)
        {
            name = Path.GetFileName(name ?? string.Empty);
            foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
            return string.IsNullOrWhiteSpace(name) ? fallback : name;
        }

        private static string SafeName(string id)
        {
            return Regex.Replace(id ?? "x", @"[^A-Za-z0-9_\-]", "_");
        }

        private static void CleanDir(string dir)
        {
            try
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
            }
            catch (Exception ex)
            {
                Log.Warn("Cache-Verzeichnis konnte nicht gelöscht werden: " + dir + " – " + ex.Message);
            }
        }

        // ------------------------------------------------------------ Paketmanager

        /// <summary>
        /// winget.exe für den SYSTEM-Kontext: liegt nicht im PATH von SYSTEM, sondern im WindowsApps-Ordner
        /// des App Installer-Pakets. Neueste Version wird verwendet.
        /// </summary>
        public static string FindWinget()
        {
            try
            {
                var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "WindowsApps");
                if (Directory.Exists(root))
                {
                    var arch = Environment.Is64BitOperatingSystem ? "x64" : "x86";
                    var best = Directory.GetDirectories(root, "Microsoft.DesktopAppInstaller_*_" + arch + "__8wekyb3d8bbwe")
                        .Select(d => new { Dir = d, Version = ParseVersion(Path.GetFileName(d)) })
                        .Where(x => File.Exists(Path.Combine(x.Dir, "winget.exe")))
                        .OrderByDescending(x => x.Version)
                        .FirstOrDefault();
                    if (best != null) return Path.Combine(best.Dir, "winget.exe");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("WindowsApps nicht durchsuchbar: " + ex.Message);
            }
            var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
            return File.Exists(local) ? local : "winget.exe";
        }

        private static Version ParseVersion(string dirName)
        {
            var parts = dirName.Split('_');
            Version v;
            return parts.Length > 1 && Version.TryParse(parts[1], out v) ? v : new Version(0, 0);
        }

        private static string WorkDirOf(string exe)
        {
            try
            {
                var dir = Path.GetDirectoryName(exe);
                return string.IsNullOrEmpty(dir) ? null : dir;
            }
            catch
            {
                return null;
            }
        }

        public static string FindChoco()
        {
            var candidates = new List<string>();
            var env = Environment.GetEnvironmentVariable("ChocolateyInstall", EnvironmentVariableTarget.Machine)
                      ?? Environment.GetEnvironmentVariable("ChocolateyInstall");
            if (!string.IsNullOrEmpty(env)) candidates.Add(Path.Combine(env, "bin", "choco.exe"));
            candidates.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "chocolatey", "bin", "choco.exe"));
            return candidates.FirstOrDefault(File.Exists);
        }
    }
}
