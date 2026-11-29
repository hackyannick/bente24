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
    /// <summary>Gerätedetails: Übersicht, Hardware, installierte Software, lokale Administratoren, Aufträge, Admin auf Zeit.</summary>
    internal class DeviceDetailsForm : Form
    {
        private readonly string _deviceId;
        private readonly TabControl _tabs;
        private readonly FieldTable _overview;
        private readonly ItemGrid<InstalledSoftware> _software;
        private readonly TextBox _softwareFilter;
        private readonly ListBox _admins;
        private readonly ItemGrid<Job> _jobs;
        private readonly ItemGrid<TempAdminGrant> _grants;
        private readonly Label _statusLabel;
        private readonly Button _refresh;

        public DeviceDetailsForm(string deviceId)
        {
            _deviceId = deviceId;
            Theme.ApplyForm(this);
            Text = "Gerätedetails";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(960, 680);
            MinimumSize = new Size(700, 480);

            _tabs = new TabControl { Dock = DockStyle.Fill, Padding = new Point(12, 5) };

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
            var swPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
            var swTop = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true };
            _softwareFilter = new TextBox { Width = 260 };
            _softwareFilter.TextChanged += (s, e) => _software.SetFilter(_softwareFilter.Text);
            swTop.Controls.Add(new Label { Text = "Suchen:", AutoSize = true, Margin = new Padding(0, 6, 6, 0) });
            swTop.Controls.Add(_softwareFilter);
            swPanel.Controls.Add(_software);
            swPanel.Controls.Add(swTop);
            AddTab("Installierte Software", swPanel);

            // Lokale Administratoren
            _admins = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false };
            var adminPanel = new Panel { Dock = DockStyle.Fill, Padding = new Padding(12) };
            adminPanel.Controls.Add(_admins);
            adminPanel.Controls.Add(new Label
            {
                Dock = DockStyle.Top,
                Height = 28,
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

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8), BackColor = Theme.NavBack };
            var close = new Button { Text = "Schließen", DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 28), AutoSize = true };
            _refresh = new Button { Text = "Aktualisieren", MinimumSize = new Size(100, 28), AutoSize = true };
            _statusLabel = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(3, 8, 12, 0) };
            buttons.Controls.Add(close);
            buttons.Controls.Add(_refresh);
            buttons.Controls.Add(_statusLabel);

            Controls.Add(_tabs);
            Controls.Add(buttons);
            CancelButton = close;

            _refresh.Click += async (s, e) => await LoadAsync();
            Shown += async (s, e) => await LoadAsync();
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
            var p = new Panel { Dock = DockStyle.Fill, Padding = new Padding(8) };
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
                Text = "Gerätedetails – " + d.Hostname;
                FillOverview(d);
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

        private Label Row(string caption, string value)
        {
            var l = new Label { Text = string.IsNullOrEmpty(value) ? "–" : value, AutoSize = true, MaximumSize = new Size(620, 0), Margin = new Padding(3, 7, 3, 0) };
            _overview.AddField(caption, l);
            l.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            return l;
        }

        private void DiskRow(DiskInfo disk)
        {
            var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0) };
            int usedPct = disk.SizeBytes > 0 ? (int)Math.Round(100.0 * (disk.SizeBytes - disk.FreeBytes) / disk.SizeBytes) : 0;
            usedPct = Math.Max(0, Math.Min(100, usedPct));
            var bar = new ProgressBar { Width = 220, Height = 16, Value = usedPct, Margin = new Padding(3, 6, 8, 0) };
            var text = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 6, 0, 0),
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
