using System;
using System.Drawing;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Api;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole
{
    /// <summary>Anmeldung an den Bente24-Server. Nur Administratoren dürfen die Konsole verwenden.</summary>
    internal class LoginForm : Form
    {
        private readonly TextBox _url;
        private readonly TextBox _user;
        private readonly TextBox _password;
        private readonly CheckBox _remember;
        private readonly Button _login;
        private readonly Label _status;
        private readonly ConsoleConfig _config;

        public LoginForm()
        {
            Theme.ApplyForm(this);
            _config = ConsoleConfig.Load();

            Text = "Anmelden – " + ProductInfo.Name;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(440, 330);

            var banner = new Panel { Dock = DockStyle.Top, Height = 78, BackColor = Theme.Accent };
            var logo = new PictureBox
            {
                Image = Theme.AppIcon.ToBitmap(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(40, 40),
                Location = new Point(18, 19),
                BackColor = Color.Transparent
            };
            var title = new Label
            {
                Text = ProductInfo.Name,
                ForeColor = Color.White,
                Font = new Font("Segoe UI Semilight", 15F),
                AutoSize = true,
                Location = new Point(68, 14),
                BackColor = Color.Transparent
            };
            var subtitle = new Label
            {
                Text = "Managementkonsole " + ProductInfo.Version,
                ForeColor = Color.FromArgb(220, 235, 250),
                AutoSize = true,
                Location = new Point(70, 46),
                BackColor = Color.Transparent
            };
            banner.Controls.Add(logo);
            banner.Controls.Add(title);
            banner.Controls.Add(subtitle);

            var table = new FieldTable { Padding = new Padding(18, 16, 22, 6), AutoScroll = false };
            _url = new TextBox { Text = string.IsNullOrEmpty(_config.ServerUrl) ? "http://localhost:8080" : _config.ServerUrl };
            _user = new TextBox { Text = string.IsNullOrEmpty(_config.UserName) ? "admin" : _config.UserName };
            _password = new TextBox { UseSystemPasswordChar = true };
            _remember = new CheckBox { Text = "Server-URL und Benutzer merken", Checked = _config.RememberServer };
            table.AddField("Server-URL:", _url);
            table.AddField("Benutzer:", _user);
            table.AddField("Passwort:", _password);
            table.AddCheck(_remember);
            _status = new Label { AutoSize = true, ForeColor = Theme.Error, MaximumSize = new Size(380, 0) };
            table.AddFull(_status);

            var buttons = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(10),
                BackColor = Theme.NavBack
            };
            var cancel = new Button { Text = "Beenden", DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 28), AutoSize = true };
            _login = new Button { Text = "Anmelden", MinimumSize = new Size(100, 28), AutoSize = true };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(_login);

            Controls.Add(table);
            Controls.Add(buttons);
            Controls.Add(banner);

            AcceptButton = _login;
            CancelButton = cancel;
            _login.Click += LoginClicked;
            Shown += (s, e) =>
            {
                if (_user.Text.Length > 0) _password.Focus(); else _user.Focus();
            };
        }

        private async void LoginClicked(object sender, EventArgs e)
        {
            var url = _url.Text.Trim();
            if (url.Length == 0 || _user.Text.Trim().Length == 0)
            {
                _status.Text = "Bitte Server-URL und Benutzer angeben.";
                return;
            }
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            {
                url = "http://" + url;
                _url.Text = url;
            }

            SetBusy(true);
            ManagementApiClient api = null;
            try
            {
                api = new ManagementApiClient(url);
                var login = await api.LoginAsync(_user.Text.Trim(), _password.Text);
                if (login.Role != UserRole.Admin)
                {
                    try { await api.LogoutAsync(); } catch { /* egal */ }
                    api.Dispose();
                    _status.Text = "Nur Administratoren dürfen die Managementkonsole verwenden.";
                    return;
                }

                _config.RememberServer = _remember.Checked;
                _config.ServerUrl = _remember.Checked ? url : null;
                _config.UserName = _remember.Checked ? login.UserName : null;
                _config.Save();

                ConsoleSession.Start(api, login);
                api = null; // gehört jetzt der Sitzung
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (UriFormatException)
            {
                _status.Text = "Ungültige Server-URL.";
            }
            catch (Exception ex)
            {
                _status.Text = Ui.ErrorText(ex);
            }
            finally
            {
                if (api != null) api.Dispose();
                if (!IsDisposed) SetBusy(false);
            }
        }

        private void SetBusy(bool busy)
        {
            _login.Enabled = !busy;
            _url.Enabled = _user.Enabled = _password.Enabled = !busy;
            UseWaitCursor = busy;
            if (busy) _status.Text = "";
            if (!busy && _password.Enabled) _password.SelectAll();
        }
    }
}
