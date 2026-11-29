using System;
using System.Diagnostics;
using System.IO;
using System.ServiceProcess;
using System.Threading;
using Bente24.Server.Api;
using Bente24.Server.Hosting;
using Bente24.Shared.Util;

namespace Bente24.Server
{
    public static class Program
    {
        public const string ServiceName = "Bente24Server";

        public static int Main(string[] args)
        {
            string mode = null;
            string dataDir = null;
            int? port = null;

            for (int i = 0; i < args.Length; i++)
            {
                var a = args[i];
                switch (a.ToLowerInvariant())
                {
                    case "--data":
                    case "-d":
                        if (i + 1 < args.Length) dataDir = args[++i];
                        break;
                    case "--port":
                    case "-p":
                        int p;
                        if (i + 1 < args.Length && int.TryParse(args[++i], out p)) port = p;
                        break;
                    case "console":
                    case "install":
                    case "uninstall":
                    case "service":
                        mode = a.ToLowerInvariant();
                        break;
                    case "-h":
                    case "--help":
                    case "help":
                    case "/?":
                        PrintHelp();
                        return 0;
                    default:
                        Console.Error.WriteLine("Unbekannter Parameter: " + a);
                        PrintHelp();
                        return 2;
                }
            }

            if (mode == null)
                mode = !Platform.IsWindows || Environment.UserInteractive ? "console" : "service";

            var paths = new ServerPaths(dataDir ?? ServerPaths.DefaultDataDir());

            switch (mode)
            {
                case "install":
                    return Install(paths, port);
                case "uninstall":
                    return Uninstall();
                case "service":
                    ServiceBase.Run(new ServerService(paths, port));
                    return 0;
                default:
                    return RunConsole(paths, port);
            }
        }

        private static void PrintHelp()
        {
            Console.WriteLine(ProductInfo.Name + " – Server " + ProductInfo.Version);
            Console.WriteLine();
            Console.WriteLine("Verwendung: Bente24.Server.exe [console|install|uninstall] [--data <Verzeichnis>] [--port <Port>]");
            Console.WriteLine();
            Console.WriteLine("  console     Server im Vordergrund starten (Standard bei interaktivem Aufruf)");
            Console.WriteLine("  install     Als Windows-Dienst \"" + ServiceName + "\" installieren, Firewall-Regeln anlegen und starten");
            Console.WriteLine("  uninstall   Windows-Dienst stoppen und entfernen");
            Console.WriteLine("  --data      Datenverzeichnis (Standard: " + ServerPaths.DefaultDataDir() + ")");
            Console.WriteLine("  --port      HTTP-Port (Standard: 8080, überschreibt server.config.json)");
        }

        internal static ServerApp CreateApp(ServerPaths paths, int? port)
        {
            paths.EnsureCreated();
            Log.Init(paths.LogsDir);
            var config = BootstrapConfig.LoadOrCreate(paths.DataDir, port);
            return new ServerApp(paths, config);
        }

        private static int RunConsole(ServerPaths paths, int? port)
        {
            if (Platform.IsWindows)
            {
                try { Console.OutputEncoding = new System.Text.UTF8Encoding(false); } catch { }
            }
            ServerApp app;
            try
            {
                app = CreateApp(paths, port);
                app.Start();
            }
            catch (Exception ex)
            {
                Log.Error("Start fehlgeschlagen", ex);
                return 1;
            }

            var exit = new ManualResetEvent(false);
            Console.CancelKeyPress += (s, e) =>
            {
                e.Cancel = true;
                exit.Set();
            };
            AppDomain.CurrentDomain.ProcessExit += (s, e) => exit.Set();
            Log.Info("Läuft im Konsolenmodus – Strg+C zum Beenden.");
            exit.WaitOne();
            app.Stop();
            return 0;
        }

        // ------------------------------------------------------------------
        // Dienst-Installation (nur Windows)
        // ------------------------------------------------------------------

        private static int Install(ServerPaths paths, int? port)
        {
            if (!Platform.IsWindows)
            {
                Console.Error.WriteLine("Die Dienstinstallation ist nur unter Windows möglich.");
                return 1;
            }
            paths.EnsureCreated();
            var config = BootstrapConfig.LoadOrCreate(paths.DataDir, port);
            var exe = Process.GetCurrentProcess().MainModule.FileName;
            var binPath = "\"" + exe + "\" service --data \"" + paths.DataDir + "\"";

            Console.WriteLine("Installiere Dienst " + ServiceName + " …");
            int rc = Run("sc.exe", "create " + ServiceName + " binPath= \"" + binPath.Replace("\"", "\\\"") + "\" start= auto DisplayName= \"Bente24 Server\"");
            if (rc != 0)
            {
                Console.Error.WriteLine("sc.exe create ist fehlgeschlagen (Code " + rc + "). Als Administrator ausführen?");
                return rc;
            }
            Run("sc.exe", "description " + ServiceName + " \"Bente24 Endpoint Manager – Server (REST-API, Self-Service-Portal, PXE)\"");
            Run("sc.exe", "failure " + ServiceName + " reset= 86400 actions= restart/5000/restart/10000/restart/60000");

            Console.WriteLine("Lege Firewall-Regeln an …");
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 Server HTTP\"");
            Run("netsh", "advfirewall firewall add rule name=\"Bente24 Server HTTP\" dir=in action=allow protocol=TCP localport=" + config.HttpPort);
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 PXE (DHCP/TFTP)\"");
            Run("netsh", "advfirewall firewall add rule name=\"Bente24 PXE (DHCP/TFTP)\" dir=in action=allow protocol=UDP localport=67,69,4011");
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 PXE TFTP-Daten\"");
            Run("netsh", "advfirewall firewall add rule name=\"Bente24 PXE TFTP-Daten\" dir=in action=allow protocol=UDP program=\"" + exe + "\"");

            Run("sc.exe", "start " + ServiceName);
            Console.WriteLine();
            Console.WriteLine("Fertig. Datenverzeichnis: " + paths.DataDir);
            Console.WriteLine("Das Passwort des ersten Administrators steht nach dem ersten Start in:");
            Console.WriteLine("  " + Path.Combine(paths.DataDir, "initial-admin-password.txt"));
            Console.WriteLine("Hinweis: Für den Konsolenmodus ohne Administratorrechte wird eine URL-Reservierung benötigt:");
            Console.WriteLine("  netsh http add urlacl url=http://+:" + config.HttpPort + "/ user=Jeder");
            return 0;
        }

        private static int Uninstall()
        {
            if (!Platform.IsWindows)
            {
                Console.Error.WriteLine("Nur unter Windows möglich.");
                return 1;
            }
            Run("sc.exe", "stop " + ServiceName);
            Thread.Sleep(2000);
            int rc = Run("sc.exe", "delete " + ServiceName);
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 Server HTTP\"");
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 PXE (DHCP/TFTP)\"");
            Run("netsh", "advfirewall firewall delete rule name=\"Bente24 PXE TFTP-Daten\"");
            Console.WriteLine(rc == 0 ? "Dienst entfernt. Das Datenverzeichnis bleibt erhalten." : "sc.exe delete fehlgeschlagen (Code " + rc + ").");
            return rc;
        }

        private static int Run(string file, string arguments)
        {
            try
            {
                var psi = new ProcessStartInfo(file, arguments)
                {
                    UseShellExecute = false,
                    CreateNoWindow = true
                };
                using (var p = Process.Start(psi))
                {
                    p.WaitForExit();
                    return p.ExitCode;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(file + " " + arguments + ": " + ex.Message);
                return -1;
            }
        }
    }

    public class ServerService : ServiceBase
    {
        private readonly ServerPaths _paths;
        private readonly int? _port;
        private ServerApp _app;

        public ServerService(ServerPaths paths, int? port)
        {
            _paths = paths;
            _port = port;
            ServiceName = Program.ServiceName;
            CanStop = true;
            CanShutdown = true;
        }

        protected override void OnStart(string[] args)
        {
            _app = Program.CreateApp(_paths, _port);
            _app.Start();
        }

        protected override void OnStop()
        {
            if (_app != null) _app.Stop();
            _app = null;
        }

        protected override void OnShutdown()
        {
            OnStop();
        }
    }
}
