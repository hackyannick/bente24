using System;
using System.IO;
using System.Threading;

namespace Bente24.Agent.Encryption
{
    /// <summary>Hinweis an alle angemeldeten Benutzer über msg.exe (auf Home-Editionen nicht vorhanden; best effort).</summary>
    public static class UserNotifier
    {
        public static void Notify(string text)
        {
            try
            {
                var msg = AgentPaths.System32("msg.exe");
                if (!File.Exists(msg)) return;
                ThreadPool.QueueUserWorkItem(_ =>
                {
                    try
                    {
                        ProcessRunner.Run(msg, "* /TIME:120 " + ProcessRunner.Quote(text.Replace("\"", "'")),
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
