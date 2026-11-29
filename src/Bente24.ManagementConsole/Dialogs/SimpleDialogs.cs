using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>PowerShell-Skript an ein oder mehrere Geräte senden.</summary>
    internal class ScriptDialog : DialogBase
    {
        private readonly TextBox _script;

        public string Script
        {
            get { return _script.Text; }
        }

        public ScriptDialog(int deviceCount) : base("PowerShell-Skript ausführen", 680, 460)
        {
            Fields.AddFull(Theme.HintLabel("Das Skript wird vom Agent als SYSTEM mit „powershell.exe -ExecutionPolicy Bypass“ auf " +
                                           deviceCount + " Gerät(en) ausgeführt. Die Ausgabe erscheint im Auftragslog."));
            _script = MultiLine(320, true);
            _script.Text = "# Beispiel\r\nGet-Service | Where-Object Status -eq 'Running' | Select-Object -First 10\r\n";
            Fields.AddFull(_script);
            OkButton.Text = "Ausführen";
        }

        protected override Task<bool> OnOkAsync()
        {
            if (string.IsNullOrWhiteSpace(_script.Text))
            {
                Ui.Warn(this, "Bitte ein Skript eingeben.");
                return Task.FromResult(false);
            }
            return Task.FromResult(Ui.Confirm(this, "Skript jetzt ausführen?"));
        }
    }

    /// <summary>Neustart mit Verzögerung und Hinweistext.</summary>
    internal class RebootDialog : DialogBase
    {
        private readonly NumericUpDown _delay;
        private readonly TextBox _message;

        public int DelaySeconds
        {
            get { return (int)_delay.Value * 60; }
        }

        public string RebootMessage
        {
            get { return _message.Text; }
        }

        public RebootDialog(IList<Device> devices) : base("Neustart", 480, 270)
        {
            Fields.AddFull(new Label
            {
                Text = "Neustart von: " + string.Join(", ", devices.Select(d => d.Hostname)),
                AutoSize = true,
                MaximumSize = Dpi.Size(440, 0),
                Margin = Dpi.Pad(3, 3, 3, 10)
            });
            _delay = new NumericUpDown { Minimum = 0, Maximum = 1440, Value = 5, Width = Dpi.S(80), Anchor = AnchorStyles.Left };
            Fields.AddField("Verzögerung (Minuten):", _delay).Control.Anchor = AnchorStyles.Left;
            _message = new TextBox { Text = "Der Administrator hat einen Neustart veranlasst. Bitte speichern Sie Ihre Arbeit." };
            Fields.AddField("Meldung an Benutzer:", _message);
            OkButton.Text = "Neustart anfordern";
        }

        protected override Task<bool> OnOkAsync()
        {
            return Task.FromResult(Ui.Confirm(this, "Neustart wirklich anfordern?", true));
        }
    }

    /// <summary>Besitzer und Notizen eines Geräts bearbeiten.</summary>
    internal class DeviceEditDialog : DialogBase
    {
        private readonly Device _device;
        private readonly ComboBox _owner;
        private readonly TextBox _notes;

        public DeviceEditDialog(Device device, IList<PortalUser> users) : base("Gerät bearbeiten – " + device.Hostname, 480, 300)
        {
            _device = device;
            _owner = UserCombo.Create(users, device.OwnerUserName);
            Fields.AddField("Besitzer:", _owner);
            Fields.AddHint("Der Besitzer darf im Webportal Software für dieses Gerät anfordern und „Admin auf Zeit“ beantragen.");
            _notes = MultiLine(110);
            _notes.Text = device.Notes;
            Fields.AddField("Notizen:", _notes);
        }

        protected override async Task<bool> OnOkAsync()
        {
            await ConsoleSession.Api.UpdateDeviceAsync(_device.Id, new DeviceUpdateRequest
            {
                OwnerUserName = UserCombo.Get(_owner),
                Notes = _notes.Text
            });
            return true;
        }
    }

    /// <summary>ComboBox mit Portal-Benutzern und „(kein)“.</summary>
    internal static class UserCombo
    {
        private class Item
        {
            public PortalUser User;

            public override string ToString()
            {
                return User == null ? "(kein Besitzer)" : User.ToString();
            }
        }

        public static ComboBox Create(IEnumerable<PortalUser> users, string selected)
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            cb.Items.Add(new Item());
            foreach (var u in (users ?? Enumerable.Empty<PortalUser>()).OrderBy(u => u.UserName))
            {
                int i = cb.Items.Add(new Item { User = u });
                if (string.Equals(u.UserName, selected, StringComparison.OrdinalIgnoreCase)) cb.SelectedIndex = i;
            }
            if (cb.SelectedIndex < 0) cb.SelectedIndex = 0;
            return cb;
        }

        public static string Get(ComboBox cb)
        {
            var item = cb.SelectedItem as Item;
            return item != null && item.User != null ? item.User.UserName : null;
        }

        public static PortalUser GetUser(ComboBox cb)
        {
            var item = cb.SelectedItem as Item;
            return item != null ? item.User : null;
        }
    }

    /// <summary>Passwort ändern (eigenes) oder zurücksetzen (anderer Benutzer).</summary>
    internal class PasswordDialog : DialogBase
    {
        private readonly bool _own;
        private readonly string _userName;
        private readonly TextBox _old;
        private readonly TextBox _new1;
        private readonly TextBox _new2;

        public PasswordDialog(string title, bool own, string userName = null) : base(title, 440, own ? 230 : 190)
        {
            _own = own;
            _userName = userName;
            if (own)
            {
                _old = new TextBox { UseSystemPasswordChar = true };
                Fields.AddField("Aktuelles Passwort:", _old);
            }
            _new1 = new TextBox { UseSystemPasswordChar = true };
            _new2 = new TextBox { UseSystemPasswordChar = true };
            Fields.AddField("Neues Passwort:", _new1);
            Fields.AddField("Wiederholen:", _new2);
            Fields.AddHint("Mindestens 8 Zeichen.");
            AcceptButton = OkButton;
        }

        protected override async Task<bool> OnOkAsync()
        {
            if (_new1.Text.Length < 8)
            {
                Ui.Warn(this, "Das Passwort muss mindestens 8 Zeichen lang sein.");
                return false;
            }
            if (_new1.Text != _new2.Text)
            {
                Ui.Warn(this, "Die Passwörter stimmen nicht überein.");
                return false;
            }
            if (_own)
            {
                try
                {
                    await ConsoleSession.Api.ChangePasswordAsync(_old.Text, _new1.Text);
                }
                catch (Bente24.Shared.Api.ApiException ex)
                {
                    if (ex.StatusCode == System.Net.HttpStatusCode.Unauthorized || ex.StatusCode == System.Net.HttpStatusCode.BadRequest ||
                        ex.StatusCode == System.Net.HttpStatusCode.Forbidden)
                    {
                        Ui.Warn(this, "Das Passwort konnte nicht geändert werden: " + ex.Message);
                        return false;
                    }
                    throw;
                }
            }
            else
            {
                await ConsoleSession.Api.SetUserPasswordAsync(_userName, _new1.Text);
            }
            return true;
        }
    }

    /// <summary>Schreibgeschützte Textanzeige (z.B. Auftragslog).</summary>
    internal class TextViewDialog : Form
    {
        public TextViewDialog(string title, string text)
        {
            Theme.ApplyForm(this);
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = Dpi.Size(860, 600);
            var box = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = Theme.MonoFont,
                BackColor = Color.White,
                Text = (text ?? "").Replace("\r\n", "\n").Replace("\n", "\r\n")
            };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = Dpi.Pad(8), BackColor = Theme.NavBack };
            var close = new Button { Text = "Schließen", DialogResult = DialogResult.Cancel, MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            var copy = new Button { Text = "Kopieren", MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            copy.Click += (s, e) =>
            {
                if (box.TextLength > 0) Clipboard.SetText(box.Text);
            };
            buttons.Controls.Add(close);
            buttons.Controls.Add(copy);
            Controls.Add(box);
            Controls.Add(buttons);
            CancelButton = close;
            Shown += (s, e) => { box.SelectionStart = box.TextLength; box.ScrollToCaret(); };
        }
    }

    /// <summary>„Admin auf Zeit“ direkt gewähren (sofort aktiv).</summary>
    internal class TempAdminDialog : DialogBase
    {
        private readonly List<Device> _devices;
        private readonly List<PortalUser> _users;
        private readonly ComboBox _device;
        private readonly TextBox _account;
        private readonly NumericUpDown _minutes;
        private readonly TextBox _reason;
        private bool _accountTouched;

        public TempAdminDialog(List<Device> devices, List<PortalUser> users, string selectedDeviceId)
            : base("Admin auf Zeit gewähren", 520, 330)
        {
            _devices = devices.OrderBy(d => d.Hostname).ToList();
            _users = users ?? new List<PortalUser>();

            _device = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DisplayMember = "Hostname" };
            foreach (var d in _devices)
            {
                int i = _device.Items.Add(d);
                if (d.Id == selectedDeviceId) _device.SelectedIndex = i;
            }
            Fields.AddField("Gerät:", _device);

            _account = new TextBox();
            _account.TextChanged += (s, e) => { if (_account.Focused) _accountTouched = true; };
            Fields.AddField("Windows-Konto:", _account);
            Fields.AddHint("z.B. LAPTOP01\\yannick, DOMAIN\\user oder AzureAD\\user@contoso.com. " +
                           "Vorbelegt mit dem Windows-Konto des Gerätebesitzers bzw. dem angemeldeten Benutzer.");

            _minutes = new NumericUpDown { Minimum = 5, Maximum = 10080, Value = 60, Increment = 15, Width = Dpi.S(90) };
            Fields.AddField("Dauer (Minuten):", _minutes).Control.Anchor = AnchorStyles.Left;

            _reason = new TextBox();
            Fields.AddField("Grund:", _reason);

            _device.SelectedIndexChanged += (s, e) => PrefillAccount();
            if (_device.SelectedIndex < 0 && _device.Items.Count > 0) _device.SelectedIndex = 0;
            PrefillAccount();
            OkButton.Text = "Gewähren";
        }

        private void PrefillAccount()
        {
            if (_accountTouched) return;
            var d = _device.SelectedItem as Device;
            if (d == null) return;
            string account = null;
            if (!string.IsNullOrEmpty(d.OwnerUserName))
            {
                var owner = _users.FirstOrDefault(u => string.Equals(u.UserName, d.OwnerUserName, StringComparison.OrdinalIgnoreCase));
                if (owner != null) account = owner.WindowsAccount;
            }
            if (string.IsNullOrEmpty(account)) account = d.LoggedOnUser;
            _account.Text = account ?? "";
        }

        protected override async Task<bool> OnOkAsync()
        {
            var d = _device.SelectedItem as Device;
            if (d == null)
            {
                Ui.Warn(this, "Bitte ein Gerät auswählen.");
                return false;
            }
            if (string.IsNullOrWhiteSpace(_account.Text))
            {
                Ui.Warn(this, "Bitte das Windows-Konto angeben.");
                return false;
            }
            await ConsoleSession.Api.CreateAdminGrantAsync(new TempAdminRequest
            {
                DeviceId = d.Id,
                Account = _account.Text.Trim(),
                DurationMinutes = (int)_minutes.Value,
                Reason = _reason.Text.Trim()
            });
            return true;
        }
    }
}
