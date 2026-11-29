using System;
using System.IO;
using Bente24.Shared.Api;
using Bente24.Shared.Contracts;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>Aktuelle Anmeldung der Konsole (API-Client + Sitzung) und globaler Aktivitätszähler.</summary>
    internal static class ConsoleSession
    {
        private static int _busy;

        public static ManagementApiClient Api { get; private set; }
        public static LoginResponse Login { get; private set; }

        public static string UserName
        {
            get { return Login != null ? Login.UserName : null; }
        }

        public static event EventHandler BusyChanged;

        /// <summary>Server meldet 401 (z.B. Token abgelaufen oder Server neu gestartet) – Neuanmeldung nötig.</summary>
        public static event EventHandler SessionExpired;

        private static bool _expiredRaised;

        /// <summary>Prüft, ob die Ausnahme eine abgelaufene Anmeldung bedeutet, und löst ggf. <see cref="SessionExpired"/> aus.</summary>
        public static bool HandleUnauthorized(Exception ex)
        {
            var agg = ex as AggregateException;
            if (agg != null && agg.InnerExceptions.Count == 1) ex = agg.InnerExceptions[0];
            var api = ex as ApiException;
            if (api == null || api.StatusCode != System.Net.HttpStatusCode.Unauthorized || Login == null) return false;
            if (!_expiredRaised)
            {
                _expiredRaised = true;
                var h = SessionExpired;
                if (h != null) h(null, EventArgs.Empty);
            }
            return true;
        }

        public static bool IsBusy
        {
            get { return _busy > 0; }
        }

        public static void Start(ManagementApiClient api, LoginResponse login)
        {
            Api = api;
            Login = login;
            _expiredRaised = false;
        }

        public static void Reset()
        {
            if (Api != null)
            {
                try { Api.Dispose(); } catch { /* egal */ }
            }
            Api = null;
            Login = null;
            _busy = 0;
        }

        public static void BeginBusy()
        {
            _busy++;
            var h = BusyChanged;
            if (h != null) h(null, EventArgs.Empty);
        }

        public static void EndBusy()
        {
            if (_busy > 0) _busy--;
            var h = BusyChanged;
            if (h != null) h(null, EventArgs.Empty);
        }
    }

    /// <summary>Lokale Einstellungen der Konsole (%AppData%\Bente24\console.json). Enthält nie Passwörter.</summary>
    internal class ConsoleConfig
    {
        public string ServerUrl { get; set; }
        public string UserName { get; set; }
        public bool RememberServer { get; set; } = true;

        private static string FilePath
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    "Bente24", "console.json");
            }
        }

        public static ConsoleConfig Load()
        {
            try
            {
                if (File.Exists(FilePath))
                    return Json.Deserialize<ConsoleConfig>(File.ReadAllText(FilePath)) ?? new ConsoleConfig();
            }
            catch
            {
                // beschädigte Datei ignorieren
            }
            return new ConsoleConfig();
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                File.WriteAllText(FilePath, Json.Serialize(this, true));
            }
            catch
            {
                // nicht kritisch
            }
        }
    }
}
