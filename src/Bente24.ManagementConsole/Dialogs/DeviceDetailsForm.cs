using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>Gerätedetails: Übersicht, Hardware, installierte Software, lokale Administratoren, Aufträge, Admin auf Zeit, Verschlüsselung.</summary>
    internal class DeviceDetailsForm : Form
    {
        /// <summary>Titel der Registerkarte „Verschlüsselung“ (zum direkten Öffnen).</summary>
        public const string EncryptionTab = "Verschlüsselung";

        private readonly string _deviceId;
        private readonly string _initialTab;
        private Device _device;
        private readonly FieldTable _encInfo;
        private readonly FieldTable _pbaInfo;
        private readonly ItemGrid<VolumeEncryptionInfo> _volumes;
        private readonly ItemGrid<RecoveryKeyInfo> _keys;
        private readonly Label _keysHint;
        private readonly TabControl _tabs;
        private readonly FieldTable _overview;
        private readonly ItemGrid<InstalledSoftware> _software;
        private readonly TextBox _softwareFilter;
        private readonly ListBox _admins;
        private readonly ItemGrid<Job> _jobs;
        private readonly ItemGrid<TempAdminGrant> _grants;
        private readonly Label _statusLabel;
        private readonly Button _refresh;

        public DeviceDetailsForm(string deviceId) : this(deviceId, null)
        {
        }

        public DeviceDetailsForm(string deviceId, string initialTab)
        {
            _deviceId = deviceId;
            _initialTab = initialTab;
            Theme.ApplyForm(this);
            Text = "Gerätedetails";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = Dpi.Size(960, 680);
            MinimumSize = Dpi.Size(700, 480);

            _tabs = new TabControl { Dock = DockStyle.Fill, Padding = Dpi.Pt(12, 5) };

            // Übersicht
            _overview = new FieldTable();
            AddTab("Übersicht", _overview);

            // Software
            _software = new ItemGrid<InstalledSoftware> { KeySelector = s => s.Name + "|" + s.Version };
            _software.AddColumn("Name", s => s.Name, 160);
            _software.AddColumn("Version", s => s.Version, 60);
            _software.AddColumn("Hersteller", s => s.Publisher, 100);
            _software.AddColumn("Installiert am", s => FormatInstallDate(s.InstallDate), 50);
            _software.AddColumn("ProductCode", s => s.ProductCode, 110);
            var swPanel = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(8) };
            var swTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            _softwareFilter = new TextBox { Width = Dpi.S(260) };
            _softwareFilter.TextChanged += (s, e) => _software.SetFilter(_softwareFilter.Text);
            swTop.Controls.Add(new Label { Text = "Suchen:", AutoSize = true, Margin = Dpi.Pad(0, 6, 6, 0) });
            swTop.Controls.Add(_softwareFilter);
            swPanel.Controls.Add(_software);
            swPanel.Controls.Add(swTop);
            AddTab("Installierte Software", swPanel);

            // Lokale Administratoren
            _admins = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false };
            var adminPanel = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(12) };
            adminPanel.Controls.Add(_admins);
            adminPanel.Controls.Add(new Label
            {
                Dock = DockStyle.Top,
                Height = Dpi.S(28),
                ForeColor = Theme.Muted,
                Text = "Mitglieder der lokalen Gruppe „Administratoren“ (Stand des letzten Inventars)."
            });
            AddTab("Lokale Administratoren", adminPanel);

            // Aufträge
            _jobs = new ItemGrid<Job> { KeySelector = j => j.Id };
            _jobs.AddDateColumn("Erstellt", j => j.CreatedUtc);
            _jobs.AddColumn("Typ", j => Texts.Of(j.Type), 50);
            _jobs.AddColumn("Paket", j => j.PackageName, 100);
            _jobs.AddColumn("Status", j => Texts.Of(j.Status), 70, null, j => Texts.ColorOf(j.Status));
            _jobs.AddColumn("Exitcode", j => j.ExitCode, 40);
            _jobs.AddColumn("Meldung", j => j.ResultMessage, 140);
            _jobs.AddColumn("Von", j => j.CreatedBy, 50);
            _jobs.AddDateColumn("Abgeschlossen", j => j.CompletedUtc);
            _jobs.ItemActivated += (s, j) =>
            {
                using (var dlg = new TextViewDialog("Auftragslog – " + (j.PackageName ?? Texts.Of(j.Type)), JobLogText(j)))
                    Ui.ShowModal(dlg, this);
            };
            AddTab("Aufträge", Padded(_jobs));

            // Admin auf Zeit
            _grants = new ItemGrid<TempAdminGrant> { KeySelector = g => g.Id };
            _grants.AddDateColumn("Angefragt", g => g.RequestedUtc);
            _grants.AddColumn("Konto", g => g.Account, 100);
            _grants.AddColumn("Status", g => Texts.Of(g.Status), 50, null, g => Texts.ColorOf(g.Status));
            _grants.AddColumn("Minuten", g => g.DurationMinutes, 40);
            _grants.AddColumn("Grund", g => g.Reason, 120);
            _grants.AddDateColumn("Beginn", g => g.StartUtc);
            _grants.AddDateColumn("Läuft ab", g => g.ExpiresUtc);
            _grants.AddColumn("Agent", g => Texts.Of(g.AgentState), 50, null, g => Texts.ColorOf(g.AgentState));
            AddTab("Admin auf Zeit", Padded(_grants));

            // Verschlüsselung (Bibi Endpoint Protection)
            _encInfo = new FieldTable { Dock = DockStyle.Fill, AutoSize = true, AutoScroll = false, Padding = Dpi.Pad(4, 4, 4, 4) };
            _pbaInfo = new FieldTable { Dock = DockStyle.Fill, AutoSize = true, AutoScroll = false, Padding = Dpi.Pad(4, 4, 4, 4) };
            var encTop = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = Dpi.Pad(0)
            };
            encTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55F));
            encTop.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45F));
            encTop.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            encTop.Controls.Add(_encInfo, 0, 0);
            encTop.Controls.Add(_pbaInfo, 1, 0);

            _volumes = new ItemGrid<VolumeEncryptionInfo> { KeySelector = v => (v.VolumeId ?? "") + "|" + v.MountPoint, MultiSelect = false };
            _volumes.AddColumn("Laufwerk", v => v.MountPoint, 35);
            _volumes.AddColumn("Typ", v => Texts.Of(v.Kind), 60);
            _volumes.AddColumn("Status", v => Texts.Of(v.ConversionStatus), 80, null, v =>
                v.ConversionStatus == VolumeConversionStatus.FullyEncrypted ? Theme.Ok
                : v.ConversionStatus == VolumeConversionStatus.FullyDecrypted ? Theme.Error : (System.Drawing.Color?)Theme.Info);
            _volumes.AddColumn("%", v => v.EncryptionPercentage, 25);
            _volumes.AddColumn("Methode", v => Texts.Method(v.EncryptionMethod), 50);
            _volumes.AddColumn("Schutz", v => v.ProtectionOn ? "An" : "Aus", 30, null, v => v.ProtectionOn ? Theme.Ok : Theme.Warn);
            _volumes.AddColumn("Schlüsselschutz", v => Texts.Protectors(v.KeyProtectors), 150);
            _volumes.AddColumn("Auto-Entsperrung", v => v.Kind == VolumeKind.OperatingSystem ? "" : (v.AutoUnlock ? "Ja" : "Nein"), 45);
            _volumes.AddColumn("Größe", v => v.SizeBytes > 0 ? Format.Bytes(v.SizeBytes) : "", 40);

            _keys = new ItemGrid<RecoveryKeyInfo> { KeySelector = k => k.Id ?? k.KeyId };
            _keys.AddColumn("Laufwerk", k => k.MountPoint, 35);
            _keys.AddColumn("Schlüssel-ID", k => k.KeyId, 150);
            _keys.AddDateColumn("Gesichert", k => k.CreatedUtc);
            _keys.AddColumn("Zustand", k => k.IsActive ? "Aktiv" : "Ersetzt am " + Format.Local(k.RetiredUtc), 70, null,
                k => k.IsActive ? Theme.Ok : Theme.Neutral);
            _keys.AddColumn("Zuletzt angezeigt", k => k.LastViewedUtc.HasValue
                ? Format.Local(k.LastViewedUtc) + " von " + k.LastViewedBy : "", 90);
            _keysHint = new Label { Dock = DockStyle.Top, AutoSize = false, Height = Dpi.S(22), ForeColor = Theme.Muted, Visible = false };

            var encGrids = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4 };
            encGrids.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            encGrids.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            encGrids.RowStyles.Add(new RowStyle(SizeType.Percent, 45F));
            encGrids.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            encGrids.RowStyles.Add(new RowStyle(SizeType.Percent, 55F));
            encGrids.Controls.Add(SectionLabel("Laufwerke"), 0, 0);
            encGrids.Controls.Add(Framed(_volumes), 0, 1);
            var keysHeader = new Panel { Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Dpi.Pad(0) };
            keysHeader.Controls.Add(_keysHint);
            keysHeader.Controls.Add(SectionLabel("Gesicherte Wiederherstellungsschlüssel"));
            encGrids.Controls.Add(keysHeader, 0, 2);
            encGrids.Controls.Add(Framed(_keys), 0, 3);

            var encButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = Dpi.Pad(0, 6, 0, 0) };
            var showKeys = new Button { Text = "Schlüssel anzeigen…", AutoSize = true, MinimumSize = Dpi.Size(0, 28) };
            var rotate = new Button { Text = "Schlüssel rotieren", AutoSize = true, MinimumSize = Dpi.Size(0, 28) };
            var suspend = new Button { Text = "Für einen Neustart anhalten…", AutoSize = true, MinimumSize = Dpi.Size(0, 28) };
            showKeys.Click += async (s, e) => await EncryptionActionAsync(() =>
                EncryptionActions.ShowKeysAsync(this, _deviceId, _device != null ? _device.Hostname : _deviceId));
            rotate.Click += async (s, e) => await EncryptionActionAsync(() => EncryptionActions.RotateAsync(this, CurrentDeviceList()));
            suspend.Click += async (s, e) => await EncryptionActionAsync(() => EncryptionActions.SuspendAsync(this, CurrentDeviceList()));
            encButtons.Controls.Add(showKeys);
            encButtons.Controls.Add(rotate);
            encButtons.Controls.Add(suspend);

            var encPanel = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(8) };
            encPanel.Controls.Add(encGrids);
            encPanel.Controls.Add(encButtons);
            encPanel.Controls.Add(encTop);
            AddTab(EncryptionTab, encPanel);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = Dpi.Pad(8), BackColor = Theme.NavBack };
            var close = new Button { Text = "Schließen", DialogResult = DialogResult.Cancel, MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            _refresh = new Button { Text = "Aktualisieren", MinimumSize = Dpi.Size(100, 28), AutoSize = true };
            _statusLabel = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = Dpi.Pad(3, 8, 12, 0) };
            buttons.Controls.Add(close);
            buttons.Controls.Add(_refresh);
            buttons.Controls.Add(_statusLabel);

            Controls.Add(_tabs);
            Controls.Add(buttons);
            CancelButton = close;

            _refresh.Click += async (s, e) => await LoadAsync();
            Shown += async (s, e) =>
            {
                if (!string.IsNullOrEmpty(_initialTab))
                {
                    foreach (TabPage p in _tabs.TabPages)
                        if (p.Text == _initialTab) { _tabs.SelectedTab = p; break; }
                }
                await LoadAsync();
            };
        }

        private static Label SectionLabel(string text)
        {
            return new Label
            {
                Text = text,
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = Theme.BoldFont.Height + Dpi.S(10),
                Font = Theme.BoldFont,
                ForeColor = Theme.Accent,
                Padding = Dpi.Pad(0, 4, 0, 0)
            };
        }

        private static Control Framed(Control inner)
        {
            var p = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(1), BackColor = Theme.Border, Margin = Dpi.Pad(0, 0, 0, 4) };
            inner.Dock = DockStyle.Fill;
            p.Controls.Add(inner);
            return p;
        }

        private List<Device> CurrentDeviceList()
        {
            return new List<Device> { _device ?? new Device { Id = _deviceId, Hostname = _deviceId } };
        }

        private async Task EncryptionActionAsync(Func<Task<bool>> action)
        {
            try
            {
                if (await action()) await LoadAsync();
            }
            catch (Exception ex)
            {
                Ui.Error(this, ex);
            }
        }

        private void AddTab(string title, Control content)
        {
            var page = new TabPage(title) { BackColor = Color.White };
            content.Dock = DockStyle.Fill;
            page.Controls.Add(content);
            _tabs.TabPages.Add(page);
        }

        private static Control Padded(Control c)
        {
            var p = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(8) };
            c.Dock = DockStyle.Fill;
            p.Controls.Add(c);
            return p;
        }

        internal static string JobLogText(Job j)
        {
            return "Auftrag:   " + j.Id + "\r\n" +
                   "Gerät:     " + j.DeviceName + "\r\n" +
                   "Typ:       " + Texts.Of(j.Type) + (string.IsNullOrEmpty(j.PackageName) ? "" : " – " + j.PackageName) + "\r\n" +
                   "Status:    " + Texts.Of(j.Status) + (j.ExitCode.HasValue ? " (Exitcode " + j.ExitCode + ")" : "") + "\r\n" +
                   "Erstellt:  " + Format.Local(j.CreatedUtc) + " von " + j.CreatedBy + (j.IsSelfService ? " (Self-Service)" : "") + "\r\n" +
                   (string.IsNullOrEmpty(j.ApprovedBy) ? "" : "Genehmigt: " + j.ApprovedBy + "\r\n") +
                   "Gestartet: " + Format.Local(j.StartedUtc) + "\r\n" +
                   "Beendet:   " + Format.Local(j.CompletedUtc) + "\r\n" +
                   "Meldung:   " + j.ResultMessage + "\r\n" +
                   "\r\n---------------- Log ----------------\r\n" +
                   (string.IsNullOrEmpty(j.Log) ? "(kein Log vorhanden)" : j.Log);
        }

        private static string FormatInstallDate(string yyyymmdd)
        {
            DateTime d;
            if (!string.IsNullOrEmpty(yyyymmdd) && yyyymmdd.Length == 8 &&
                DateTime.TryParseExact(yyyymmdd, "yyyyMMdd", null, System.Globalization.DateTimeStyles.None, out d))
                return d.ToString("dd.MM.yyyy");
            return yyyymmdd;
        }

        private async Task LoadAsync()
        {
            _refresh.Enabled = false;
            _statusLabel.Text = "Lade…";
            UseWaitCursor = true;
            try
            {
                var api = ConsoleSession.Api;
                var deviceTask = api.GetDeviceAsync(_deviceId);
                var jobsTask = api.GetJobsAsync(_deviceId, null, 500);
                var grantsTask = api.GetAdminGrantsAsync();
                await Task.WhenAll(deviceTask, jobsTask, grantsTask);

                var d = deviceTask.Result;
                _device = d;
                Text = "Gerätedetails – " + d.Hostname;
                FillOverview(d);
                FillEncryption(d);
                await LoadKeysAsync();
                var inv = d.Inventory;
                _software.SetItems(inv != null && inv.Software != null ? inv.Software : new List<InstalledSoftware>());
                _admins.Items.Clear();
                if (inv != null && inv.LocalAdministrators != null)
                    foreach (var a in inv.LocalAdministrators) _admins.Items.Add(a);
                if (_admins.Items.Count == 0) _admins.Items.Add("(keine Inventardaten)");
                _jobs.SetItems(jobsTask.Result);
                _grants.SetItems((grantsTask.Result ?? new List<TempAdminGrant>()).Where(g => g.DeviceId == _deviceId));
                _statusLabel.Text = "Stand: " + DateTime.Now.ToString("HH:mm:ss");
            }
            catch (Exception ex)
            {
                _statusLabel.Text = "";
                Ui.Error(this, ex);
            }
            finally
            {
                if (!IsDisposed)
                {
                    UseWaitCursor = false;
                    _refresh.Enabled = true;
                }
            }
        }

        private void FillOverview(Device d)
        {
            _overview.SuspendLayout();
            var old = _overview.Controls.Cast<Control>().ToList();
            _overview.Controls.Clear();
            foreach (var c in old) c.Dispose();
            _overview.RowStyles.Clear();
            _overview.RowCount = 0;

            _overview.AddSection("Allgemein");
            Row("Name:", d.Hostname);
            var status = Row("Status:", d.IsOnline ? "Online" : "Offline");
            status.ForeColor = d.IsOnline ? Theme.Ok : Theme.Neutral;
            Row("Zuletzt gesehen:", Format.Local(d.LastSeenUtc));
            Row("Registriert:", Format.Local(d.RegisteredUtc));
            Row("Angemeldeter Benutzer:", d.LoggedOnUser);
            Row("Besitzer:", d.OwnerUserName);
            Row("IP-Adresse:", d.IpAddress);
            Row("MAC-Adressen:", d.MacAddresses != null ? string.Join(", ", d.MacAddresses) : "");
            Row("Agent-Version:", d.AgentVersion);
            Row("Geräte-ID:", d.Id);
            if (!string.IsNullOrEmpty(d.Notes)) Row("Notizen:", d.Notes);

            _overview.AddSection("Betriebssystem");
            Row("Name:", d.OsName);
            Row("Version / Build:", d.OsVersion + (string.IsNullOrEmpty(d.OsBuild) ? "" : " (Build " + d.OsBuild + ")"));

            _overview.AddSection("Hardware");
            Row("Hersteller / Modell:", (d.Manufacturer + " " + d.Model).Trim());
            Row("Seriennummer:", d.SerialNumber);
            Row("SMBIOS-UUID:", d.SmbiosUuid);

            var inv = d.Inventory;
            if (inv != null)
            {
                Row("Prozessor:", inv.CpuName + (inv.CpuCores > 0 ? " (" + inv.CpuCores + " Kerne)" : ""));
                Row("Arbeitsspeicher:", inv.TotalMemoryBytes > 0 ? Format.Bytes(inv.TotalMemoryBytes) : "");
                Row("BIOS-Version:", inv.BiosVersion);
                Row("Domäne / Arbeitsgruppe:", inv.Domain);
                Row("Letzter Start:", Format.Local(inv.LastBootUtc));
                Row("Inventar vom:", Format.Local(d.InventoryUtc));

                if (inv.Disks != null && inv.Disks.Count > 0)
                {
                    _overview.AddSection("Laufwerke");
                    foreach (var disk in inv.Disks) DiskRow(disk);
                }
                if (inv.NetworkAdapters != null && inv.NetworkAdapters.Count > 0)
                {
                    _overview.AddSection("Netzwerkadapter");
                    foreach (var n in inv.NetworkAdapters)
                        Row(n.MacAddress + ":", n.Description + (n.IpAddresses != null && n.IpAddresses.Count > 0
                            ? "  –  " + string.Join(", ", n.IpAddresses) : ""));
                }
            }
            else
            {
                _overview.AddFull(Theme.HintLabel("Noch kein Inventar vorhanden. Über „Inventar aktualisieren“ kann eines angefordert werden."));
            }
            _overview.ResumeLayout();
        }

        private async Task LoadKeysAsync()
        {
            try
            {
                var keys = await ConsoleSession.Api.GetRecoveryKeysAsync(_deviceId, false) ?? new List<RecoveryKeyInfo>();
                _keys.SetItems(keys.OrderByDescending(k => k.IsActive).ThenByDescending(k => k.CreatedUtc));
                _keysHint.Visible = keys.Count == 0;
                _keysHint.Text = "Für dieses Gerät sind noch keine Wiederherstellungsschlüssel auf dem Server gesichert.";
            }
            catch (Exception ex)
            {
                if (ConsoleSession.HandleUnauthorized(ex)) return;
                _keys.SetItems(new List<RecoveryKeyInfo>());
                _keysHint.Visible = true;
                _keysHint.Text = "Schlüssel konnten nicht geladen werden: " + Ui.ErrorText(ex);
            }
        }

        private static void ClearTable(FieldTable table)
        {
            var old = table.Controls.Cast<Control>().ToList();
            table.Controls.Clear();
            foreach (var c in old) c.Dispose();
            table.RowStyles.Clear();
            table.RowCount = 0;
        }

        /// <summary>Bibi PBA (Pilot): Freischaltung und vom Agent gemeldeter Zustand.</summary>
        private void FillPba(Device d)
        {
            _pbaInfo.SuspendLayout();
            ClearTable(_pbaInfo);
            _pbaInfo.AddSection("Bibi PBA (Pilot)");
            var state = PbaRow("Zustand:", EncryptionUi.PbaState(d));
            var color = EncryptionUi.PbaStateColor(d);
            if (color.HasValue) state.ForeColor = color.Value;
            state.Font = Theme.BoldFont;
            PbaRow("Freigeschaltet:", d.PbaEnabled ? "Ja" : "Nein");
            var p = EncryptionUi.PbaOf(d);
            if (p == null)
            {
                _pbaInfo.AddHint(d.PbaEnabled
                    ? "Der Agent hat noch keinen PBA-Zustand gemeldet."
                    : "Die PBA ist für dieses Gerät nicht freigeschaltet (Aktion „Bibi PBA aktivieren (Pilot)…“).");
                _pbaInfo.ResumeLayout();
                return;
            }
            PbaRow("Unterstützt:", p.Supported ? "Ja" : "Nein" + (string.IsNullOrEmpty(p.UnsupportedReason) ? "" : " – " + p.UnsupportedReason));
            PbaRow("UEFI:", p.FirmwareUefi ? "Ja" : "Nein (Legacy-BIOS)");
            var sb = PbaRow("Secure Boot:", p.SecureBootEnabled ? "An (muss für die PBA aus sein)" : "Aus");
            if (p.SecureBootEnabled && d.PbaEnabled) sb.ForeColor = Theme.Warn;
            PbaRow("Installiert:", p.Installed ? "Ja" : "Nein");
            PbaRow("Booteintrag zuerst:", p.BootEntryFirst ? "Ja" : "Nein" + (string.IsNullOrEmpty(p.BootEntryId) ? "" : " (" + p.BootEntryId + ")"));
            PbaRow("TPM-Bindung:", p.ProtectorBound ? "Ja (PCR 0, 2, 4, 8, 11)" : "Nein");
            PbaRow("Benutzerdatei:", string.IsNullOrEmpty(p.ConfigVersion) ? "–" : "Version " + p.ConfigVersion);
            PbaRow("Benutzer:", p.UserCount.ToString());
            if (p.AwaitingReboot) PbaRow("Neustart:", "Ausstehend – BitLocker ist für den Übergang angehalten");
            if (!string.IsNullOrEmpty(p.LastError))
            {
                var err = PbaRow("Letzter Fehler:", p.LastError);
                err.ForeColor = Theme.Error;
            }
            _pbaInfo.ResumeLayout();
        }

        private Label PbaRow(string caption, string value)
        {
            var l = new Label { Text = string.IsNullOrEmpty(value) ? "–" : value, AutoSize = true, MaximumSize = Dpi.Size(360, 0), Margin = Dpi.Pad(3, 5, 3, 0) };
            _pbaInfo.AddField(caption, l);
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            return l;
        }

        private void FillEncryption(Device d)
        {
            FillPba(d);
            _encInfo.SuspendLayout();
            ClearTable(_encInfo);

            var s = d.Encryption;
            if (s == null)
            {
                _encInfo.AddFull(Theme.HintLabel(d.EncryptionExempt
                    ? "Das Gerät ist von der Verschlüsselungsrichtlinie ausgenommen. Der Agent hat noch keinen BitLocker-Zustand gemeldet."
                    : "Der Agent hat noch keinen BitLocker-Zustand gemeldet (ältere Agent-Version oder Gerät offline)."));
                _volumes.SetItems(new List<VolumeEncryptionInfo>());
                _encInfo.ResumeLayout();
                return;
            }

            var compliance = EncRow("Compliance:", EncryptionUi.Summary(d));
            var color = EncryptionUi.SummaryColor(d);
            if (color.HasValue) compliance.ForeColor = color.Value;
            compliance.Font = Theme.BoldFont;
            if (!string.IsNullOrEmpty(s.ComplianceMessage)) EncRow("Hinweis:", s.ComplianceMessage);
            EncRow("BitLocker verfügbar:", s.BitLockerAvailable ? "Ja" : "Nein" +
                (string.IsNullOrEmpty(s.UnavailableReason) ? "" : " – " + s.UnavailableReason));
            EncRow("TPM:", EncryptionUi.Tpm(s));
            var os = EncryptionUi.OsVolume(d);
            EncRow("Pre-Boot-PIN:", os == null ? "–"
                : EncryptionUi.HasPin(os) ? "Aktiv (TPM + PIN)"
                : d.PbaEnabled ? "Entfällt (Bibi PBA)" : "Nicht gesetzt");
            if (s.PinChangePending) EncRow("PIN-Änderung:", "Ausstehend – wird beim nächsten Kontakt des Agents übernommen");
            EncRow("Ausnahme:", d.EncryptionExempt ? "Ja – Gerät ist von der Richtlinie ausgenommen" : "Nein");
            EncRow("Letzte Meldung:", Format.Local(s.ReportedUtc));
            if (!string.IsNullOrEmpty(s.LastError))
            {
                var err = EncRow("Letzter Fehler:", s.LastError);
                err.ForeColor = Theme.Error;
            }
            _volumes.SetItems(s.Volumes ?? new List<VolumeEncryptionInfo>());
            _encInfo.ResumeLayout();
        }

        private Label EncRow(string caption, string value)
        {
            var l = new Label { Text = string.IsNullOrEmpty(value) ? "–" : value, AutoSize = true, MaximumSize = Dpi.Size(420, 0), Margin = Dpi.Pad(3, 5, 3, 0) };
            _encInfo.AddField(caption, l);
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            return l;
        }

        private Label Row(string caption, string value)
        {
            var l = new Label { Text = string.IsNullOrEmpty(value) ? "–" : value, AutoSize = true, MaximumSize = Dpi.Size(620, 0), Margin = Dpi.Pad(3, 7, 3, 0) };
            _overview.AddField(caption, l);
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            return l;
        }

        private void DiskRow(DiskInfo disk)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Dpi.Pad(0) };
            int usedPct = disk.SizeBytes > 0 ? (int)Math.Round(100.0 * (disk.SizeBytes - disk.FreeBytes) / disk.SizeBytes) : 0;
            usedPct = Math.Max(0, Math.Min(100, usedPct));
            var bar = new ProgressBar { Width = Dpi.S(220), Height = Dpi.S(16), Value = usedPct, Margin = Dpi.Pad(3, 6, 8, 0) };
            var text = new Label
            {
                AutoSize = true,
                Margin = Dpi.Pad(0, 6, 0, 0),
                Text = Format.Bytes(disk.FreeBytes) + " frei von " + Format.Bytes(disk.SizeBytes) +
                       " (" + (100 - usedPct) + " % frei" + (string.IsNullOrEmpty(disk.FileSystem) ? "" : ", " + disk.FileSystem) + ")",
                ForeColor = usedPct >= 90 ? Theme.Error : Color.Black
            };
            panel.Controls.Add(bar);
            panel.Controls.Add(text);
            _overview.AddField((disk.Drive ?? "").TrimEnd(':', '\\') + ":", panel);
            panel.Anchor = AnchorStyles.Left | AnchorStyles.Top;
        }
    }
}
