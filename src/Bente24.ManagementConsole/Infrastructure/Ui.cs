using System;
using System.Net;
using System.Net.Http;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.Shared.Api;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>Hilfsfunktionen für Meldungen und modale Dialoge (zählt offene Dialoge für die Auto-Aktualisierung).</summary>
    internal static class Ui
    {
        private static int _modalDepth;

        /// <summary>True, solange ein über Ui geöffneter Dialog oder eine Meldung angezeigt wird.</summary>
        public static bool IsModalOpen
        {
            get { return _modalDepth > 0; }
        }

        public static DialogResult ShowModal(Form dialog, IWin32Window owner)
        {
            _modalDepth++;
            try
            {
                return dialog.ShowDialog(owner);
            }
            finally
            {
                _modalDepth--;
            }
        }

        public static DialogResult ShowModal(CommonDialog dialog, IWin32Window owner)
        {
            _modalDepth++;
            try
            {
                return dialog.ShowDialog(owner);
            }
            finally
            {
                _modalDepth--;
            }
        }

        private static DialogResult Box(IWin32Window owner, string text, string caption, MessageBoxButtons buttons, MessageBoxIcon icon,
            MessageBoxDefaultButton def = MessageBoxDefaultButton.Button1)
        {
            _modalDepth++;
            try
            {
                return owner != null
                    ? MessageBox.Show(owner, text, caption, buttons, icon, def)
                    : MessageBox.Show(text, caption, buttons, icon, def);
            }
            finally
            {
                _modalDepth--;
            }
        }

        public static void Error(IWin32Window owner, Exception ex)
        {
            if (ConsoleSession.HandleUnauthorized(ex)) return;
            Box(owner, ErrorText(ex), "Fehler", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void Error(IWin32Window owner, string message)
        {
            Box(owner, message, "Fehler", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        public static void Warn(IWin32Window owner, string message)
        {
            Box(owner, message, "Hinweis", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public static void Info(IWin32Window owner, string message, string caption = "Information")
        {
            Box(owner, message, caption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        public static bool Confirm(IWin32Window owner, string message, bool dangerous = false)
        {
            return Box(owner, message, dangerous ? "Achtung" : "Bestätigen", MessageBoxButtons.YesNo,
                dangerous ? MessageBoxIcon.Warning : MessageBoxIcon.Question,
                dangerous ? MessageBoxDefaultButton.Button2 : MessageBoxDefaultButton.Button1) == DialogResult.Yes;
        }

        /// <summary>Wandelt Ausnahmen in verständliche deutsche Meldungen um.</summary>
        public static string ErrorText(Exception ex)
        {
            var agg = ex as AggregateException;
            if (agg != null && agg.InnerExceptions.Count == 1) ex = agg.InnerExceptions[0];

            var api = ex as ApiException;
            if (api != null)
            {
                if (api.StatusCode == HttpStatusCode.Unauthorized)
                    return "Die Sitzung ist abgelaufen oder ungültig. Bitte melden Sie sich erneut an.\n\n(" + api.Message + ")";
                if (api.StatusCode == HttpStatusCode.Forbidden)
                    return "Keine Berechtigung für diese Aktion.\n\n(" + api.Message + ")";
                return api.Message;
            }
            if (ex is TaskCanceledException)
                return "Zeitüberschreitung bei der Verbindung zum Server.";
            if (ex is HttpRequestException)
            {
                var inner = ex;
                while (inner.InnerException != null) inner = inner.InnerException;
                return "Verbindung zum Server fehlgeschlagen: " + inner.Message;
            }
            return ex.Message;
        }
    }
}
