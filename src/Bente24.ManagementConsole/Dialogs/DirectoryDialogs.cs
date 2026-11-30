using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Contracts;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>Testet die gespeicherte AD-/LDAP-Anbindung mit einem Benutzerkonto (ohne Anmeldung).</summary>
    internal class DirectoryTestDialog : DialogBase
    {
        private readonly TextBox _userName;
        private readonly TextBox _password;

        public DirectoryTestResponse Result { get; private set; }

        public DirectoryTestDialog() : base("AD-Verbindung testen", 520, 280)
        {
            _userName = new TextBox();
            Fields.AddField("Benutzername:", _userName);
            Fields.AddHint("AD-Anmeldename (z.B. „y.hack“), alternativ benutzer@domäne oder DOMÄNE\\benutzer.");
            _password = new TextBox { UseSystemPasswordChar = true };
            Fields.AddField("Passwort:", _password);
            Fields.AddHint("Das Passwort wird nur für den Test an den Server gesendet und nicht gespeichert. " +
                           "Es wird kein PBA-Kennwort aktualisiert.");
            OkButton.Text = "Testen";
            Shown += (s, e) => _userName.Focus();
        }

        protected override async Task<bool> OnOkAsync()
        {
            if (string.IsNullOrWhiteSpace(_userName.Text) || string.IsNullOrEmpty(_password.Text))
            {
                Ui.Warn(this, "Bitte Benutzername und Passwort eingeben.");
                return false;
            }
            Result = await ConsoleSession.Api.TestDirectoryAsync(new DirectoryTestRequest
            {
                UserName = _userName.Text.Trim(),
                Password = _password.Text
            });
            _password.Text = "";
            return true;
        }
    }
}
