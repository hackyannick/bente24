using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using Bente24.Pxe;
using Bente24.Server.Hosting;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;

namespace Bente24.Server.Services
{
    /// <summary>Startet/stoppt TFTP- und ProxyDHCP-Dienst gemäß den Einstellungen und sammelt deren Log.</summary>
    public class PxeManager : IDisposable
    {
        private const int LogCapacity = 500;
        private readonly ServerPaths _paths;
        private readonly object _sync = new object();
        private readonly LinkedList<string> _log = new LinkedList<string>();
        private TftpServer _tftp;
        private ProxyDhcpServer _proxyDhcp;

        public PxeManager(ServerPaths paths)
        {
            _paths = paths;
        }

        public void AddLog(string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " + message;
            lock (_log)
            {
                _log.AddLast(line);
                while (_log.Count > LogCapacity) _log.RemoveFirst();
            }
            Log.Info("[PXE] " + message);
        }

        public void Apply(ServerSettings s)
        {
            lock (_sync)
            {
                StopAll();
                if (!s.PxeEnabled)
                {
                    AddLog("PXE ist deaktiviert.");
                    return;
                }

                var bind = IPAddress.Any;
                IPAddress parsed;
                if (!string.IsNullOrWhiteSpace(s.PxeServerIp) && IPAddress.TryParse(s.PxeServerIp, out parsed)) bind = parsed;

                if (s.TftpEnabled)
                {
                    try
                    {
                        _tftp = new TftpServer(_paths.PxeTftpDir, bind, m => AddLog("TFTP: " + m));
                        _tftp.Start();
                        AddLog("TFTP-Server gestartet auf " + bind + ":69, Verzeichnis " + _paths.PxeTftpDir);
                    }
                    catch (Exception ex)
                    {
                        AddLog("TFTP-Server konnte nicht gestartet werden: " + ex.Message);
                        DisposeQuietly(_tftp);
                        _tftp = null;
                    }
                }

                if (s.ProxyDhcpEnabled)
                {
                    try
                    {
                        // IPAddress.Any → ProxyDhcpServer erkennt die eigene Adresse automatisch
                        var url = (s.PublicBaseUrl ?? "").TrimEnd('/') + "/pxe/boot.ipxe";
                        _proxyDhcp = new ProxyDhcpServer(bind, url, m => AddLog("ProxyDHCP: " + m));
                        _proxyDhcp.Start();
                        AddLog("ProxyDHCP gestartet auf " + bind + " (Ports 67/4011), iPXE-Skript: " + url);
                    }
                    catch (Exception ex)
                    {
                        AddLog("ProxyDHCP konnte nicht gestartet werden: " + ex.Message);
                        DisposeQuietly(_proxyDhcp);
                        _proxyDhcp = null;
                    }
                }
            }
        }

        public PxeStatus GetStatus(ServerSettings s)
        {
            var status = new PxeStatus
            {
                PxeEnabled = s.PxeEnabled,
                TftpRoot = _paths.PxeTftpDir,
                HttpRoot = _paths.PxeHttpDir
            };
            lock (_sync)
            {
                status.TftpRunning = SafeIsRunning(() => _tftp != null && _tftp.IsRunning);
                status.ProxyDhcpRunning = SafeIsRunning(() => _proxyDhcp != null && _proxyDhcp.IsRunning);
            }
            foreach (var f in PxeFiles.TftpRequired)
                status.RequiredFiles["tftp/" + f] = File.Exists(Path.Combine(_paths.PxeTftpDir, f.Replace('/', Path.DirectorySeparatorChar)));
            foreach (var f in PxeFiles.HttpRequired)
                status.RequiredFiles["http/" + f] = File.Exists(Path.Combine(_paths.PxeHttpDir, f.Replace('/', Path.DirectorySeparatorChar)));
            lock (_log) status.RecentLog = _log.Reverse().ToList();
            return status;
        }

        private static bool SafeIsRunning(Func<bool> f)
        {
            try { return f(); } catch { return false; }
        }

        private void StopAll()
        {
            if (_tftp != null)
            {
                DisposeQuietly(_tftp);
                _tftp = null;
                AddLog("TFTP-Server gestoppt.");
            }
            if (_proxyDhcp != null)
            {
                DisposeQuietly(_proxyDhcp);
                _proxyDhcp = null;
                AddLog("ProxyDHCP gestoppt.");
            }
        }

        private static void DisposeQuietly(IDisposable d)
        {
            if (d == null) return;
            try { d.Dispose(); } catch { }
        }

        public void Dispose()
        {
            lock (_sync) StopAll();
        }
    }
}
