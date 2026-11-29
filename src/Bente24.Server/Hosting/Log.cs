using System;
using System.IO;

namespace Bente24.Server.Hosting
{
    /// <summary>Einfaches Logging nach Konsole und data\logs\server-yyyyMMdd.log.</summary>
    public static class Log
    {
        private static readonly object Sync = new object();
        private static string _dir;

        public static void Init(string logDirectory)
        {
            _dir = logDirectory;
            try { Directory.CreateDirectory(_dir); } catch { _dir = null; }
        }

        public static void Info(string message) { Write("INFO ", message); }
        public static void Warn(string message) { Write("WARN ", message); }

        public static void Error(string message, Exception ex = null)
        {
            Write("ERROR", ex == null ? message : message + ": " + ex);
        }

        private static void Write(string level, string message)
        {
            var line = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " " + level + " " + message;
            lock (Sync)
            {
                try { Console.WriteLine(line); } catch { }
                if (_dir == null) return;
                try
                {
                    File.AppendAllText(Path.Combine(_dir, "server-" + DateTime.Now.ToString("yyyyMMdd") + ".log"),
                        line + Environment.NewLine);
                }
                catch
                {
                    // Logging darf niemals den Server stören
                }
            }
        }
    }
}
