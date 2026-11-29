using System;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>Benutzer für Webportal/Konsole anlegen oder bearbeiten.</summary>
    internal class UserEditDialog : DialogBase
    {
        private static readonly Regex UserNameRegex = new Regex(@"^[A-Za-z0-9._@-]{2,64}$");

        private readonly PortalUser _original;
        private readonly TextBox _userName, _displayName, _email, _windowsAccount, _password, _password2;
        private readonly ComboBox _role;
        private readonly CheckBox _enabled, _canTempAdmin;
        private readonly NumericUpDown _maxMinutes;

        public UserEditDialog(PortalUser user) : base(user == null ? "Neuer Benutzer" : "Benutzer bearbeiten – " + user.UserName, 560, user == null ? 520 : 440)
        {
            _original = user;
            var u = user ?? new PortalUser { Enabled = true, CanRequestTempAdmin = true, MaxTempAdminMinutes = 60, Role = UserRole.User };

            _userName = new TextBox { Text = u.UserName, ReadOnly = user != null };
            Fields.AddField("Benutzername: *", _userName);
            _displayName = new TextBox { Text = u.DisplayName };
            Fields.AddField("Anzeigename:", _displayName);
            _email = new TextBox { Text = u.Email };
            Fields.AddField("E-Mail:", _email);
            _role = EnumCombo.Create(u.Role);
            Fields.AddField("Rolle:", _role);
            Fields.AddHint("Administratoren dürfen die Managementkonsole verwenden und im Portal Anfragen genehmigen.");
            _enabled = new CheckBox { Text = "Konto aktiv", Checked = u.Enabled };
            Fields.AddCheck(_enabled);

            if (user == null)
            {
                Fields.AddSection("Passwort");
                _password = new TextBox { UseSystemPasswordChar = true };
                _password2 = new TextBox { UseSystemPasswordChar = true };
                Fields.AddField("Passwort: *", _password);
                Fields.AddField("Wiederholen: *", _password2);
                Fields.AddHint("Mindestens 8 Zeichen.");
            }

            Fields.AddSection("Admin auf Zeit");
            _windowsAccount = new TextBox { Text = u.WindowsAccount };
            Fields.AddField("Windows-Konto:", _windowsAccount);
            Fields.AddHint("Konto, das auf den Geräten des Benutzers befristet Administrator wird, z.B. LAPTOP01\\yannick, " +
                           "DOMAIN\\user oder AzureAD\\yannick@outlook.de. Für Microsoft-Konten: MicrosoftAccount\\name@outlook.de.");
            _canTempAdmin = new CheckBox { Text = "Darf „Admin auf Zeit“ im Webportal anfordern", Checked = u.CanRequestTempAdmin };
            Fields.AddCheck(_canTempAdmin);
            _maxMinutes = new NumericUpDown { Minimum = 5, Maximum = 10080, Increment = 15, Value = Math.Max(5, Math.Min(10080, u.MaxTempAdminMinutes)), Width = Dpi.S(90) };
            Fields.AddField("Maximale Dauer (Min.):", _maxMinutes).Control.Anchor = AnchorStyles.Left;
        }

        protected override async Task<bool> OnOkAsync()
        {
            var name = _userName.Text.Trim();
            if (_original == null && !UserNameRegex.IsMatch(name))
            {
                Ui.Warn(this, "Der Benutzername muss 2–64 Zeichen lang sein (Buchstaben, Ziffern, . _ @ -).");
                return false;
            }
            if (_original == null)
            {
                if (_password.Text.Length < 8)
                {
                    Ui.Warn(this, "Das Passwort muss mindestens 8 Zeichen lang sein.");
                    return false;
                }
                if (_password.Text != _password2.Text)
                {
                    Ui.Warn(this, "Die Passwörter stimmen nicht überein.");
                    return false;
                }
            }

            var role = EnumCombo.Get<UserRole>(_role);
            if (_original != null && string.Equals(_original.UserName, ConsoleSession.UserName, StringComparison.OrdinalIgnoreCase) &&
                (role != UserRole.Admin || !_enabled.Checked))
            {
                Ui.Warn(this, "Sie können sich nicht selbst die Administratorrolle entziehen oder Ihr eigenes Konto deaktivieren.");
                return false;
            }

            var u = _original != null ? Json.Clone(_original) : new PortalUser();
            u.UserName = name;
            u.DisplayName = _displayName.Text.Trim();
            u.Email = _email.Text.Trim();
            u.Role = role;
            u.Enabled = _enabled.Checked;
            u.WindowsAccount = _windowsAccount.Text.Trim();
            u.CanRequestTempAdmin = _canTempAdmin.Checked;
            u.MaxTempAdminMinutes = (int)_maxMinutes.Value;
            u.PasswordHash = null;

            var api = ConsoleSession.Api;
            if (_original == null) await api.CreateUserAsync(u, _password.Text);
            else await api.UpdateUserAsync(u);
            return true;
        }
    }
}
