using System;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;

namespace Bente24.ManagementConsole
{
    internal static class Program
    {
        [STAThread]
        private static void Main()
        {
            Dpi.Initialize();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += (s, e) => Ui.Error(null, e.Exception);
            AppDomain.CurrentDomain.UnhandledException += (s, e) =>
            {
                var ex = e.ExceptionObject as Exception;
                MessageBox.Show(ex != null ? ex.ToString() : "Unbekannter Fehler", "Schwerer Fehler",
                    MessageBoxButtons.OK, MessageBoxIcon.Error);
            };
            TaskScheduler.UnobservedTaskException += (s, e) => e.SetObserved();

            while (true)
            {
                using (var login = new LoginForm())
                {
                    if (login.ShowDialog() != DialogResult.OK) return;
                }

                bool logout;
                using (var main = new MainForm())
                {
                    Application.Run(main);
                    logout = main.LogoutRequested;
                }

                ConsoleSession.Reset();
                if (!logout) return;
            }
        }
    }
}
