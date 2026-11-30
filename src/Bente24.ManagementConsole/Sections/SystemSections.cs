using System;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Sections
{
    // ====================================================================== PXE-Status

    internal class PxeStatusSection : SectionBase
    {
        private readonly Label _enabled, _proxyDhcp, _tftp, _tftpRoot, _httpRoot;
        private readonly ListView _files;
        private readonly TextBox _log;

        public override string Title
        {
            get { return "PXE-Status"; }
        }

        public PxeStatusSection()
        {
            var info = new FieldTable { Dock = DockStyle.Top, AutoSize = true, AutoScroll = false, Padding = Dpi.Pad(0, 4, 0, 4) };
            _enabled = Value();
            _proxyDhcp = Value();
            _tftp = Value();
            _tftpRoot = Value();
            _httpRoot = Value();
            info.AddField("PXE aktiviert:", _enabled);
            info.AddField("ProxyDHCP (UDP 67/4011):", _proxyDhcp);
            info.AddField("TFTP-Server (UDP 69):", _tftp);
            info.AddField("TFTP-Verzeichnis:", _tftpRoot);
            info.AddField("HTTP-Verzeichnis (/pxe/files):", _httpRoot);

            _files = new ListView { View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable, Dock = DockStyle.Fill, BorderStyle = BorderStyle.FixedSingle };
            _files.Columns.Add("Benötigte Datei", 260);
            _files.Columns.Add("Status", 120);

            _log = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = Theme.MonoFont,
                BackColor = Color.FromArgb(250, 250, 250)
            };

            var lower = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            lower.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Dpi.S(400)));
            lower.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            lower.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            lower.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            lower.Controls.Add(new Label { Text = "Dateien", Font = Theme.BoldFont, AutoSize = true, Margin = Dpi.Pad(3, 8, 3, 4) }, 0, 0);
            lower.Controls.Add(new Label { Text = "Letzte PXE-Ereignisse", Font = Theme.BoldFont, AutoSize = true, Margin = Dpi.Pad(3, 8, 3, 4) }, 1, 0);
            lower.Controls.Add(_files, 0, 1);
            lower.Controls.Add(_log, 1, 1);

            var hint = Theme.HintLabel("iPXE-Binärdateien (undionly.kpxe, ipxe.efi) gehören in das TFTP-Verzeichnis, wimboot und die WinPE-Dateien " +
                                       "(winpe\\BCD, winpe\\boot.sdi, winpe\\boot.wim) in das HTTP-Verzeichnis. PXE und ProxyDHCP werden unter „Einstellungen“ aktiviert.");
            hint.AutoSize = false;
            hint.MaximumSize = Dpi.Size(0, 0);
            hint.Height = Dpi.S(44);
            hint.Dock = DockStyle.Bottom;
            hint.Padding = Dpi.Pad(0, 8, 0, 0);

            Body.Controls.Add(lower);
            Body.Controls.Add(info);
            Body.Controls.Add(hint);
        }

        private static Label Value()
        {
            return new Label { AutoSize = true, Margin = Dpi.Pad(3, 7, 3, 0), Font = Theme.BoldFont };
        }

        private static void SetState(Label l, bool ok, string yes = "Ja", string no = "Nein")
        {
            l.Text = ok ? "✔ " + yes : "✘ " + no;
            l.ForeColor = ok ? Theme.Ok : Theme.Error;
        }

        protected override async Task LoadDataAsync()
        {
            var s = await Api.GetPxeStatusAsync();
            SetState(_enabled, s.PxeEnabled);
            SetState(_proxyDhcp, s.ProxyDhcpRunning, "Läuft", "Gestoppt");
            SetState(_tftp, s.TftpRunning, "Läuft", "Gestoppt");
            _tftpRoot.Text = s.TftpRoot ?? "–";
            _tftpRoot.Font = Theme.Font;
            _httpRoot.Text = s.HttpRoot ?? "–";
            _httpRoot.Font = Theme.Font;

            _files.BeginUpdate();
            _files.Items.Clear();
            if (s.RequiredFiles != null)
            {
                foreach (var kv in s.RequiredFiles.OrderBy(k => k.Key))
                {
                    var item = new ListViewItem(kv.Key);
                    item.SubItems.Add(kv.Value ? "✔ vorhanden" : "✘ fehlt");
                    item.ForeColor = kv.Value ? Theme.Ok : Theme.Error;
                    _files.Items.Add(item);
                }
            }
            _files.EndUpdate();

            var text = s.RecentLog != null && s.RecentLog.Count > 0 ? string.Join("\r\n", s.RecentLog) : "(keine Ereignisse)";
            if (_log.Text != text)
            {
                _log.Text = text;
                _log.SelectionStart = _log.TextLength;
                _log.ScrollToCaret();
            }
        }
    }

    // ====================================================================== Benutzer

    internal class UsersSection : GridSection<PortalUser>
    {
        public override string Title
        {
            get { return "Benutzer"; }
        }

        public UsersSection()
        {
            Grid.KeySelector = u => u.UserName;
            Grid.AddColumn("Benutzername", u => u.UserName, 70);
            Grid.AddColumn("Anzeigename", u => u.DisplayName, 90);
            Grid.AddColumn("Rolle", u => Texts.Of(u.Role), 60, null, u => u.Role == UserRole.Admin ? Theme.Accent : (Color?)null);
            Grid.AddColumn("Aktiv", u => u.Enabled ? "Ja" : "Nein", 35, null, u => u.Enabled ? (Color?)null : Theme.Error);
            Grid.AddColumn("E-Mail", u => u.Email, 90);
            Grid.AddColumn("Quelle", u => u.IsDirectoryUser ? "AD" : "Lokal", 35, null, u => u.IsDirectoryUser ? Theme.Accent : (Color?)null);
            Grid.AddColumn("Windows-Konto", u => u.WindowsAccount, 100);
            Grid.AddColumn("Admin auf Zeit", u => u.CanRequestTempAdmin ? "Erlaubt" : "Nein", 50);
            Grid.AddColumn("Max. Minuten", u => u.MaxTempAdminMinutes, 45);
            Grid.AddDateColumn("Letzte Anmeldung", u => u.LastLoginUtc);
            Grid.AddDateColumn("PBA-Kennwort vom", u => u.PbaCredentialUtc);

            AddButton("Neu…", () => EditAsync(null));
            AddButton("Bearbeiten…", () => EditAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddButton("Passwort zurücksetzen…", ResetPasswordAsync, () => HasSingleSelection && !Grid.SelectedItem.IsDirectoryUser);
            AddButton("Löschen…", DeleteAsync, () => HasSelection && Grid.SelectedItems.All(u => !IsSelf(u)));
        }

        private static bool IsSelf(PortalUser u)
        {
            return string.Equals(u.UserName, ConsoleSession.UserName, StringComparison.OrdinalIgnoreCase);
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems(await Api.GetUsersAsync());
        }

        protected override Task OnActivateAsync(PortalUser item)
        {
            return EditAsync(item);
        }

        private async Task EditAsync(PortalUser user)
        {
            using (var dlg = new UserEditDialog(user))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Benutzer gespeichert");
            }
        }

        private Task ResetPasswordAsync()
        {
            var u = Grid.SelectedItem;
            if (u == null) return Task.FromResult(0);
            using (var dlg = new PasswordDialog("Passwort zurücksetzen – " + u.UserName, false, u.UserName))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    Ui.Info(Owner, "Das Passwort von „" + u.UserName + "“ wurde geändert.");
            }
            return Task.FromResult(0);
        }

        private async Task DeleteAsync()
        {
            var items = Grid.SelectedItems.Where(u => !IsSelf(u)).ToList();
            if (items.Count == 0) return;
            if (!Ui.Confirm(Owner, items.Count + " Benutzer löschen?\n\n" + string.Join("\n", items.Select(u => u.ToString())), true)) return;
            foreach (var u in items) await Api.DeleteUserAsync(u.UserName);
            await AfterChangeAsync(items.Count + " Benutzer gelöscht");
        }
    }

    // ====================================================================== Einstellungen

    internal class SettingsSection : SectionBase
    {
        private readonly PropertyGrid _grid;
        private readonly TextBox _command;
        private ServerSettings _settings;
        private bool _dirty;

        public override string Title
        {
            get { return "Einstellungen"; }
        }

        public override bool AutoRefreshEnabled
        {
            get { return false; }
        }

        public SettingsSection()
        {
            var save = AddButton("Speichern", SaveAsync, () => _dirty);
            save.Font = Theme.BoldFont;
            AddButton("Verwerfen", DiscardAsync, () => _dirty);
            AddSeparator();
            AddButton("Enrollment-Key neu generieren", RegenerateKeyAsync, () => _settings != null);
            AddButton("AD-Verbindung testen…", TestDirectoryAsync, () => _settings != null);

            _grid = new PropertyGrid
            {
                Dock = DockStyle.Fill,
                PropertySort = PropertySort.Categorized,
                ToolbarVisible = false,
                HelpVisible = true,
                LineColor = Theme.NavBack,
                CategoryForeColor = Theme.Accent
            };
            _grid.PropertyValueChanged += (s, e) =>
            {
                if (e.ChangedItem != null && e.ChangedItem.PropertyDescriptor != null &&
                    e.ChangedItem.PropertyDescriptor.Name == "EncryptionEnabled" &&
                    e.ChangedItem.Value is bool && (bool)e.ChangedItem.Value && !ConfirmEnableEncryption())
                {
                    if (_settings != null && _settings.Encryption != null) _settings.Encryption.Enabled = false;
                    _grid.Refresh();
                    return;
                }
                _dirty = true;
                UpdateCommandStates();
                UpdateCommand();
            };

            var group = new GroupBox { Text = "Agent-Installation", Dock = DockStyle.Bottom, Height = Dpi.S(108), Padding = Dpi.Pad(10, 6, 10, 8) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _command = new TextBox { ReadOnly = true, Font = Theme.MonoFont, Dock = DockStyle.Fill, BackColor = Color.FromArgb(248, 249, 250) };
            var copy = new Button { Text = "Kopieren", AutoSize = true };
            copy.Click += (s, e) =>
            {
                if (_command.TextLength > 0)
                {
                    Clipboard.SetText(_command.Text);
                    RaiseStatus("Befehl in die Zwischenablage kopiert");
                }
            };
            var hint = Theme.HintLabel("Auf dem Client in einer Eingabeaufforderung als Administrator ausführen. Der Agent kopiert sich nach " +
                                       "%ProgramFiles%\\Bente24\\Agent, installiert den Dienst und registriert sich am Server.");
            hint.MaximumSize = Dpi.Size(900, 0);
            layout.Controls.Add(_command, 0, 0);
            layout.Controls.Add(copy, 1, 0);
            layout.Controls.Add(hint, 0, 1);
            layout.SetColumnSpan(hint, 2);
            group.Controls.Add(layout);

            Body.Controls.Add(_grid);
            Body.Controls.Add(new Panel { Dock = DockStyle.Bottom, Height = Dpi.S(8) });
            Body.Controls.Add(group);
        }

        protected override async Task LoadDataAsync()
        {
            if (_dirty) return; // ungespeicherte Änderungen nicht überschreiben
            _settings = await Api.GetSettingsAsync();
            _grid.SelectedObject = new SettingsModel(_settings);
            _dirty = false;
            UpdateCommand();
        }

        private bool ConfirmEnableEncryption()
        {
            return Ui.Confirm(Owner,
                "BitLocker-Verschlüsselung erzwingen?\n\n" +
                "• Alle nicht ausgenommenen Geräte werden vom Agent mit BitLocker verschlüsselt.\n" +
                "• Die Wiederherstellungsschlüssel werden verschlüsselt auf dem Bente24-Server gespeichert – " +
                "die Verschlüsselung startet erst, nachdem der Schlüssel dort gesichert ist.\n" +
                "• Mit „Pre-Boot-PIN erforderlich“ legen die Benutzer ihre PIN im Webportal fest; bis dahin gilt TPM-Schutz.\n\n" +
                "WICHTIG: Sichern Sie das Datenverzeichnis des Servers (%ProgramData%\\Bente24\\Server) regelmäßig! " +
                "Geht der Server verloren, sind die Wiederherstellungsschlüssel verloren.\n\n" +
                "Die Änderung wird erst mit „Speichern“ wirksam.", true);
        }

        private void UpdateCommand()
        {
            if (_settings == null) return;
            _command.Text = "Bente24.Agent.exe install --server \"" + _settings.PublicBaseUrl + "\" --key \"" + _settings.EnrollmentKey + "\"";
        }

        private async Task SaveAsync()
        {
            if (_settings == null) return;
            if (string.IsNullOrWhiteSpace(_settings.PublicBaseUrl) ||
                !Uri.IsWellFormedUriString(_settings.PublicBaseUrl, UriKind.Absolute))
            {
                Ui.Warn(Owner, "Bitte eine gültige öffentliche Server-URL angeben (z.B. http://192.168.178.10:8080).");
                return;
            }
            _settings = await Api.UpdateSettingsAsync(_settings);
            _dirty = false;
            _grid.SelectedObject = new SettingsModel(_settings);
            UpdateCommand();
            RaiseStatus("Einstellungen gespeichert");
        }

        private async Task DiscardAsync()
        {
            _dirty = false;
            await RefreshDataAsync(true);
        }

        private async Task TestDirectoryAsync()
        {
            if (_settings == null) return;
            if (_dirty)
            {
                if (!Ui.Confirm(Owner, "Ungespeicherte Änderungen zuerst speichern?\n\n" +
                                       "Der Test verwendet die auf dem Server gespeicherten AD-Einstellungen."))
                    return;
                await SaveAsync();
                if (_dirty) return; // Speichern fehlgeschlagen/abgebrochen
            }
            var dir = _settings.Directory;
            if (dir == null || !dir.Enabled || string.IsNullOrWhiteSpace(dir.Server))
            {
                if (!Ui.Confirm(Owner, "Die AD-Anmeldung ist nicht aktiviert oder es ist kein Server eingetragen.\n\nTrotzdem testen?"))
                    return;
            }
            using (var dlg = new DirectoryTestDialog())
            {
                if (Ui.ShowModal(dlg, Owner) != DialogResult.OK || dlg.Result == null) return;
                var r = dlg.Result;
                var sb = new StringBuilder();
                sb.AppendLine(r.Success ? "Erfolg: Anmeldung am AD war erfolgreich." : "Fehler: Anmeldung am AD fehlgeschlagen.");
                if (!string.IsNullOrEmpty(r.Message)) sb.AppendLine(r.Message);
                if (r.Success)
                {
                    sb.AppendLine();
                    sb.AppendLine("Anzeigename:   " + (r.DisplayName ?? "–"));
                    sb.AppendLine("Windows-Konto: " + (r.WindowsAccount ?? "–"));
                    sb.AppendLine("Rolle:         " + (r.IsAdmin ? "Admin (Mitglied der Admin-Gruppe)" : "Benutzer"));
                    sb.AppendLine();
                    sb.AppendLine("Gruppen:");
                    if (r.Groups == null || r.Groups.Count == 0) sb.AppendLine("  (keine ermittelt)");
                    else foreach (var g in r.Groups) sb.AppendLine("  " + g);
                }
                using (var view = new TextViewDialog("AD-Verbindungstest", sb.ToString()))
                    Ui.ShowModal(view, Owner);
            }
        }

        private async Task RegenerateKeyAsync()
        {
            if (!Ui.Confirm(Owner, "Neuen Enrollment-Key erzeugen und speichern?\n\n" +
                                   "Bereits registrierte Agents sind nicht betroffen, neue Installationen benötigen jedoch den neuen Schlüssel " +
                                   "(auch die SetupComplete-Skripte für PXE-Deployments).", true))
                return;
            _settings.EnrollmentKey = Hashing.NewToken(18);
            _dirty = true;
            await SaveAsync();
        }

        /// <summary>PropertyGrid-Wrapper mit deutschen Beschriftungen.</summary>
        private class SettingsModel
        {
            private readonly ServerSettings _s;

            public SettingsModel(ServerSettings s)
            {
                _s = s;
                // ältere Server liefern evtl. keine Verschlüsselungsrichtlinie
                if (_s.Encryption == null) _s.Encryption = new EncryptionPolicy();
                if (_s.Directory == null) _s.Directory = new DirectorySettings();
            }

            private DirectorySettings Dir
            {
                get
                {
                    if (_s.Directory == null) _s.Directory = new DirectorySettings();
                    return _s.Directory;
                }
            }

            private EncryptionPolicy Enc
            {
                get
                {
                    if (_s.Encryption == null) _s.Encryption = new EncryptionPolicy();
                    return _s.Encryption;
                }
            }

            private const string CatGeneral = "1. Allgemein";
            private const string CatSelfService = "2. Self-Service";
            private const string CatPxe = "3. PXE / Netzwerkboot";
            private const string CatDeploy = "4. OS-Deployment";
            private const string CatEncryption = "5. Festplattenverschlüsselung (BitLocker)";
            private const string CatPba = "6. Bibi PBA (Pilot)";
            private const string CatDirectory = "7. Active Directory (LDAP)";

            [Category(CatGeneral), DisplayName("Öffentliche Server-URL"), Description("URL, unter der Agents und iPXE den Server erreichen, z.B. http://192.168.178.10:8080 (kein localhost!).")]
            public string PublicBaseUrl { get { return _s.PublicBaseUrl; } set { _s.PublicBaseUrl = value; } }

            [Category(CatGeneral), DisplayName("Enrollment-Key"), Description("Schlüssel, mit dem sich neue Agents registrieren dürfen.")]
            public string EnrollmentKey { get { return _s.EnrollmentKey; } set { _s.EnrollmentKey = value; } }

            [Category(CatGeneral), DisplayName("Agent-Abfrageintervall (Sekunden)"), Description("Wie oft sich Agents beim Server melden (Heartbeat).")]
            public int AgentPollIntervalSeconds { get { return _s.AgentPollIntervalSeconds; } set { _s.AgentPollIntervalSeconds = Math.Max(10, value); } }

            [Category(CatGeneral), DisplayName("Inventar-Intervall (Stunden)"), Description("Wie oft Agents automatisch ein neues Inventar senden.")]
            public int InventoryIntervalHours { get { return _s.InventoryIntervalHours; } set { _s.InventoryIntervalHours = Math.Max(1, value); } }

            [Category(CatSelfService), DisplayName("Portal-Titel"), Description("Titel des Self-Service-Webportals.")]
            public string PortalTitle { get { return _s.PortalTitle; } set { _s.PortalTitle = value; } }

            [Category(CatSelfService), DisplayName("Katalog-Anfragen automatisch genehmigen"), Description("Ja = Self-Service-Installationen starten sofort (außer bei Paketen mit „Genehmigung erforderlich“).")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool AutoApproveCatalogRequests { get { return _s.AutoApproveCatalogRequests; } set { _s.AutoApproveCatalogRequests = value; } }

            [Category(CatSelfService), DisplayName("Admin auf Zeit automatisch genehmigen"), Description("Ja = Anfragen für befristete Administratorrechte werden ohne Prüfung aktiv.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool AutoApproveTempAdmin { get { return _s.AutoApproveTempAdmin; } set { _s.AutoApproveTempAdmin = value; } }

            [Category(CatSelfService), DisplayName("Admin auf Zeit: Standarddauer (Minuten)"), Description("Vorbelegung im Webportal.")]
            public int TempAdminDefaultMinutes { get { return _s.TempAdminDefaultMinutes; } set { _s.TempAdminDefaultMinutes = Math.Max(5, value); } }

            [Category(CatSelfService), DisplayName("Admin auf Zeit: Maximaldauer (Minuten)"), Description("Obergrenze für Anfragen aus dem Webportal (zusätzlich zum Benutzerlimit).")]
            public int TempAdminMaxMinutes { get { return _s.TempAdminMaxMinutes; } set { _s.TempAdminMaxMinutes = Math.Max(5, value); } }

            [Category(CatPxe), DisplayName("PXE aktiviert"), Description("Aktiviert die PXE-Dienste (TFTP/ProxyDHCP) und die iPXE-Skripte.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool PxeEnabled { get { return _s.PxeEnabled; } set { _s.PxeEnabled = value; } }

            [Category(CatPxe), DisplayName("TFTP-Server aktiv"), Description("Liefert die iPXE-Bootdateien (undionly.kpxe, ipxe.efi) per TFTP aus.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool TftpEnabled { get { return _s.TftpEnabled; } set { _s.TftpEnabled = value; } }

            [Category(CatPxe), DisplayName("ProxyDHCP aktiv"), Description("Für Router wie die FRITZ!Box, bei denen keine DHCP-Optionen 66/67 gesetzt werden können. Nicht zusammen mit eigenen PXE-Optionen am DHCP-Server verwenden.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool ProxyDhcpEnabled { get { return _s.ProxyDhcpEnabled; } set { _s.ProxyDhcpEnabled = value; } }

            [Category(CatPxe), DisplayName("PXE-Server-IP"), Description("IP-Adresse dieses Servers im Client-Netz (Bindung für TFTP/ProxyDHCP).")]
            public string PxeServerIp { get { return _s.PxeServerIp; } set { _s.PxeServerIp = value; } }

            [Category(CatPxe), DisplayName("Unbekannte Clients"), Description("Was Clients ohne geplantes Deployment beim PXE-Boot sehen.")]
            [TypeConverter(typeof(LabeledEnumConverter<PxeUnknownClientAction>))]
            public PxeUnknownClientAction PxeUnknownClientAction { get { return _s.PxeUnknownClientAction; } set { _s.PxeUnknownClientAction = value; } }

            [Category(CatDeploy), DisplayName("Deployment-Freigabe (UNC)"), Description("z.B. \\\\SERVER\\Bente24Deploy – enthält die Ordner images\\ und agent\\.")]
            public string DeployShareUnc { get { return _s.DeployShareUnc; } set { _s.DeployShareUnc = value; } }

            [Category(CatDeploy), DisplayName("Freigabe: Benutzer"), Description("Konto mit Lesezugriff auf die Freigabe, z.B. SERVER\\deploy.")]
            public string DeployShareUser { get { return _s.DeployShareUser; } set { _s.DeployShareUser = value; } }

            [Category(CatDeploy), DisplayName("Freigabe: Passwort"), Description("Wird im Klartext an WinPE übertragen – eigenes Konto nur mit Leserechten verwenden!")]
            [PasswordPropertyText(true)]
            public string DeploySharePassword { get { return _s.DeploySharePassword; } set { _s.DeploySharePassword = value; } }

            [Category(CatDeploy), DisplayName("Standard-Gebietsschema"), Description("z.B. de-DE")]
            public string DefaultLocale { get { return _s.DefaultLocale; } set { _s.DefaultLocale = value; } }

            [Category(CatDeploy), DisplayName("Standard-Zeitzone"), Description("Windows-Zeitzonen-ID, z.B. W. Europe Standard Time")]
            public string DefaultTimeZone { get { return _s.DefaultTimeZone; } set { _s.DefaultTimeZone = value; } }

            [Category(CatDeploy), DisplayName("Standard: lokaler Admin"), Description("Name des lokalen Administratorkontos, das bei der Installation angelegt wird.")]
            public string DefaultLocalAdminUser { get { return _s.DefaultLocalAdminUser; } set { _s.DefaultLocalAdminUser = value; } }

            [Category(CatDeploy), DisplayName("Standard: Admin-Passwort"), Description("Passwort des lokalen Administratorkontos (steht im Klartext in der unattend.xml).")]
            [PasswordPropertyText(true)]
            public string DefaultLocalAdminPassword { get { return _s.DefaultLocalAdminPassword; } set { _s.DefaultLocalAdminPassword = value; } }

            [Category(CatDeploy), DisplayName("Organisation"), Description("Registrierte Organisation in Windows.")]
            public string DefaultOrganization { get { return _s.DefaultOrganization; } set { _s.DefaultOrganization = value; } }

            [Category(CatEncryption), DisplayName("BitLocker erzwingen"), Description("Ja = der Agent verschlüsselt alle nicht ausgenommenen Geräte mit BitLocker. Wiederherstellungsschlüssel werden vorher auf dem Server gesichert.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionEnabled { get { return Enc.Enabled; } set { Enc.Enabled = value; } }

            [Category(CatEncryption), DisplayName("Verschlüsselungsmethode"), Description("XTS-AES 256 empfohlen. Bereits verschlüsselte Laufwerke werden nicht umgeschlüsselt.")]
            [TypeConverter(typeof(LabeledEnumConverter<BitLockerEncryptionMethod>))]
            public BitLockerEncryptionMethod EncryptionMethod { get { return Enc.Method; } set { Enc.Method = value; } }

            [Category(CatEncryption), DisplayName("Nur belegten Speicher verschlüsseln"), Description("Deutlich schneller; für neue/neu installierte Geräte unbedenklich. Nein = gesamter Datenträger (auch früher gelöschte Daten).")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionUsedSpaceOnly { get { return Enc.UsedSpaceOnly; } set { Enc.UsedSpaceOnly = value; } }

            [Category(CatEncryption), DisplayName("Pre-Boot-PIN erforderlich (TPM + PIN)"), Description("Pre-Boot-Authentifizierung: Vor dem Windows-Start muss eine PIN eingegeben werden. Benutzer legen die PIN im Webportal fest; bis dahin schützt nur das TPM.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionRequirePin { get { return Enc.RequirePin; } set { Enc.RequirePin = value; } }

            [Category(CatEncryption), DisplayName("Erweiterte PIN erlauben"), Description("Ja = PIN darf Buchstaben und Sonderzeichen enthalten (Achtung: Vor dem Start gilt das US-Tastaturlayout).")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionAllowEnhancedPin { get { return Enc.AllowEnhancedPin; } set { Enc.AllowEnhancedPin = value; } }

            [Category(CatEncryption), DisplayName("PIN-Mindestlänge"), Description("Mindestanzahl Zeichen der Pre-Boot-PIN (4–20).")]
            public int EncryptionMinPinLength { get { return Enc.MinPinLength; } set { Enc.MinPinLength = Math.Max(4, Math.Min(20, value)); } }

            [Category(CatEncryption), DisplayName("Feste Datenlaufwerke verschlüsseln"), Description("Weitere interne Laufwerke ebenfalls verschlüsseln; sie werden beim Windows-Start automatisch entsperrt.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionFixedDataDrives { get { return Enc.EncryptFixedDataDrives; } set { Enc.EncryptFixedDataDrives = value; } }

            [Category(CatEncryption), DisplayName("Schlüssel nach Abruf rotieren"), Description("Ja = ein angezeigter oder im Portal abgerufener Wiederherstellungsschlüssel wird danach automatisch durch einen neuen ersetzt.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool EncryptionRotateAfterUse { get { return Enc.RotateRecoveryKeyAfterUse; } set { Enc.RotateRecoveryKeyAfterUse = value; } }

            [Category(CatPba), DisplayName("PBA: Iterationen"), Description("PBKDF2-Iterationen für die PBA-Kennwort-Verifier (Standard 60000). Höher = langsamer zu knacken, aber längere Prüfzeit vor dem Start. Gilt für neu erzeugte Verifier (nächster Portal-Login).")]
            public int PbaIterations { get { return Enc.PbaIterations; } set { Enc.PbaIterations = Math.Max(10000, Math.Min(1000000, value)); } }

            [Category(CatPba), DisplayName("PBA: Admins als Notfallzugang"), Description("Ja = Administratoren mit PBA-Kennwort können sich an jeder PBA anmelden (Notfall-/Helpdesk-Zugang).")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool PbaIncludeAdmins { get { return Enc.PbaIncludeAdmins; } set { Enc.PbaIncludeAdmins = value; } }

            [Category(CatPba), DisplayName("PBA: Organisation"), Description("Name, der auf dem PBA-Anmeldebildschirm angezeigt wird.")]
            public string PbaOrganization { get { return Enc.PbaOrganization; } set { Enc.PbaOrganization = value; } }

            [Category(CatPba), DisplayName("PBA: Hinweistext"), Description("Hinweis auf dem PBA-Anmeldebildschirm, z.B. „Bitte mit Ihrem Windows-Benutzernamen und Passwort anmelden.“")]
            public string PbaMessage { get { return Enc.PbaMessage; } set { Enc.PbaMessage = value; } }

            [Category(CatPba), DisplayName("PBA: Fehlversuche bis Sperre"), Description("Anzahl falscher Anmeldungen, nach der die PBA eine Wartezeit erzwingt (1–20).")]
            public int PbaMaxFailedAttempts { get { return Enc.PbaMaxFailedAttempts; } set { Enc.PbaMaxFailedAttempts = Math.Max(1, Math.Min(20, value)); } }

            [Category(CatDirectory), DisplayName("Aktiviert"), Description("Ja = Anmeldung an Portal und Konsole mit AD-Konten (LDAP-Bind). Beim Portal-Login wird zugleich das PBA-Kennwort aktualisiert.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool DirectoryEnabled { get { return Dir.Enabled; } set { Dir.Enabled = value; } }

            [Category(CatDirectory), DisplayName("Server"), Description("Hostname oder IP eines Domänencontrollers, z.B. dc01.ad.example.local.")]
            public string DirectoryServer { get { return Dir.Server; } set { Dir.Server = value; } }

            [Category(CatDirectory), DisplayName("Port"), Description("389 für LDAP, 636 für LDAPS.")]
            public int DirectoryPort { get { return Dir.Port; } set { Dir.Port = Math.Max(1, Math.Min(65535, value)); } }

            [Category(CatDirectory), DisplayName("LDAPS (SSL/TLS)"), Description("Ja = verschlüsselte Verbindung (Port 636, Zertifikat des DC muss vertrauenswürdig sein). Empfohlen, da sonst Passwörter im Klartext übertragen werden können.")]
            [TypeConverter(typeof(JaNeinConverter))]
            public bool DirectoryUseSsl { get { return Dir.UseSsl; } set { Dir.UseSsl = value; } }

            [Category(CatDirectory), DisplayName("Domäne (DNS)"), Description("DNS-Name der Domäne bzw. UPN-Suffix, z.B. ad.example.local – Anmeldung als benutzer@domäne.")]
            public string DirectoryDomainDns { get { return Dir.DomainDns; } set { Dir.DomainDns = value; } }

            [Category(CatDirectory), DisplayName("Domäne (NetBIOS)"), Description("NetBIOS-Name der Domäne, z.B. AD – ergibt das Windows-Konto AD\\benutzer für „Admin auf Zeit“.")]
            public string DirectoryDomainNetbios { get { return Dir.DomainNetbios; } set { Dir.DomainNetbios = value; } }

            [Category(CatDirectory), DisplayName("Such-Basis-DN"), Description("z.B. DC=ad,DC=example,DC=local – leer = aus der DNS-Domäne ableiten.")]
            public string DirectoryBaseDn { get { return Dir.BaseDn; } set { Dir.BaseDn = value; } }

            [Category(CatDirectory), DisplayName("Benutzergruppe (DN)"), Description("Optional: nur Mitglieder dieser Gruppe dürfen sich anmelden, z.B. CN=Bente24-Benutzer,OU=Gruppen,DC=ad,DC=example,DC=local.")]
            public string DirectoryUserGroupDn { get { return Dir.UserGroupDn; } set { Dir.UserGroupDn = value; } }

            [Category(CatDirectory), DisplayName("Admin-Gruppe (DN)"), Description("Optional: Mitglieder dieser Gruppe erhalten die Rolle Admin (Konsole, Genehmigungen).")]
            public string DirectoryAdminGroupDn { get { return Dir.AdminGroupDn; } set { Dir.AdminGroupDn = value; } }

            [Category(CatGeneral), DisplayName("Zuletzt geändert"), ReadOnly(true)]
            public string Modified { get { return Format.Local(_s.ModifiedUtc); } }
        }
    }

    // ====================================================================== Audit

    internal class AuditSection : GridSection<AuditEntry>
    {
        public override string Title
        {
            get { return "Audit-Protokoll"; }
        }

        public AuditSection()
        {
            Grid.KeySelector = a => a.TimestampUtc.Ticks + "|" + a.Action + "|" + a.Target;
            Grid.MultiSelect = false;
            Grid.AddDateColumn("Zeit", a => a.TimestampUtc, 50);
            Grid.AddColumn("Benutzer", a => a.User, 40);
            Grid.AddColumn("Aktion", a => a.Action, 60);
            Grid.AddColumn("Ziel", a => a.Target, 70);
            Grid.AddColumn("Details", a => a.Details, 200);
            AddButton("Details anzeigen", () => OnActivateAsync(Grid.SelectedItem), () => HasSingleSelection);
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems((await Api.GetAuditAsync(2000)).OrderByDescending(a => a.TimestampUtc));
        }

        protected override Task OnActivateAsync(AuditEntry item)
        {
            if (item == null) return Task.FromResult(0);
            var sb = new StringBuilder();
            sb.AppendLine("Zeit:     " + Format.Local(item.TimestampUtc));
            sb.AppendLine("Benutzer: " + item.User);
            sb.AppendLine("Aktion:   " + item.Action);
            sb.AppendLine("Ziel:     " + item.Target);
            sb.AppendLine();
            sb.AppendLine(item.Details);
            using (var dlg = new TextViewDialog("Audit-Eintrag", sb.ToString()))
                Ui.ShowModal(dlg, Owner);
            return Task.FromResult(0);
        }
    }
}
