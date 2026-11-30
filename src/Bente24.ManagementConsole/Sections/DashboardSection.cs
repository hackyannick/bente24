using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    /// <summary>Übersicht: Kennzahlen-Kacheln und wartende Genehmigungen.</summary>
    internal class DashboardSection : SectionBase
    {
        private class Tile : Panel
        {
            private readonly Label _value;
            private readonly Label _caption;

            public Tile(string caption, Color accent)
            {
                Size = Dpi.Size(190, 92);
                Margin = Dpi.Pad(0, 0, 12, 12);
                BackColor = Color.White;
                Padding = Dpi.Pad(14, 8, 8, 8);
                _value = new Label { Dock = DockStyle.Top, Height = Dpi.S(46), Font = Theme.TileValueFont, ForeColor = accent, Text = "–" };
                _caption = new Label { Dock = DockStyle.Fill, ForeColor = Theme.Muted, Text = caption };
                Controls.Add(_caption);
                Controls.Add(_value);
            }

            public string Value
            {
                set { _value.Text = value; }
            }

            public Color ValueColor
            {
                set { _value.ForeColor = value; }
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var pen = new Pen(Theme.Border))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }

        private readonly Tile _devices, _packages, _jobsOpen, _failed, _succeeded, _approvals, _admins, _deployments, _encrypted, _encNonCompliant;
        private readonly ItemGrid<Job> _jobGrid;
        private readonly ItemGrid<TempAdminGrant> _grantGrid;
        private readonly Label _serverInfo;

        public override string Title
        {
            get { return "Übersicht"; }
        }

        public DashboardSection()
        {
            var tiles = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = Dpi.Pad(0, 6, 0, 0), BackColor = Color.White };
            _devices = new Tile("Geräte online / gesamt", Theme.Accent);
            _packages = new Tile("Softwarepakete", Theme.Accent);
            _jobsOpen = new Tile("Aufträge ausstehend / laufend", Theme.Info);
            _succeeded = new Tile("Erfolgreich (24 h)", Theme.Ok);
            _failed = new Tile("Fehlgeschlagen (24 h)", Theme.Error);
            _approvals = new Tile("Genehmigungen wartend", Theme.Warn);
            _admins = new Tile("Admin auf Zeit aktiv / angefragt", Theme.Warn);
            _deployments = new Tile("OS-Deployments ausstehend", Theme.Info);
            _encrypted = new Tile("Verschlüsselt (konform) / Geräte", Theme.Ok);
            _encNonCompliant = new Tile("Verschlüsselung nicht konform", Theme.Neutral);
            tiles.Controls.AddRange(new Control[] { _devices, _packages, _jobsOpen, _succeeded, _failed, _approvals, _admins, _deployments, _encrypted, _encNonCompliant });

            _serverInfo = new Label { Dock = DockStyle.Top, Height = Dpi.S(24), ForeColor = Theme.Muted };

            // ---- Wartende Software-Anfragen
            _jobGrid = new ItemGrid<Job> { KeySelector = j => j.Id };
            _jobGrid.AddDateColumn("Angefragt", j => j.CreatedUtc);
            _jobGrid.AddColumn("Von", j => j.CreatedBy, 60);
            _jobGrid.AddColumn("Gerät", j => j.DeviceName, 70);
            _jobGrid.AddColumn("Aktion", j => Texts.Of(j.Type), 60);
            _jobGrid.AddColumn("Paket", j => j.PackageName, 100);
            var jobPanel = ApprovalPanel("Wartende Software-Anfragen", _jobGrid,
                () => DecideJobs(true), () => DecideJobs(false));

            // ---- Admin auf Zeit
            _grantGrid = new ItemGrid<TempAdminGrant> { KeySelector = g => g.Id };
            _grantGrid.AddDateColumn("Angefragt", g => g.RequestedUtc);
            _grantGrid.AddColumn("Von", g => g.RequestedBy, 60);
            _grantGrid.AddColumn("Gerät", g => g.DeviceName, 70);
            _grantGrid.AddColumn("Konto", g => g.Account, 90);
            _grantGrid.AddColumn("Minuten", g => g.DurationMinutes, 45);
            _grantGrid.AddColumn("Grund", g => g.Reason, 100);
            var grantPanel = ApprovalPanel("Anfragen „Admin auf Zeit“", _grantGrid,
                () => DecideGrants(true), () => DecideGrants(false));

            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = Dpi.Pad(0, 8, 0, 0) };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            split.Controls.Add(jobPanel, 0, 0);
            split.Controls.Add(grantPanel, 1, 0);

            Body.Controls.Add(split);
            Body.Controls.Add(_serverInfo);
            Body.Controls.Add(tiles);
        }

        private Control ApprovalPanel<T>(string title, ItemGrid<T> grid, Func<Task> approve, Func<Task> reject) where T : class
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = Dpi.Pad(0, 0, 8, 0) };
            var label = new Label { Text = title, Dock = DockStyle.Top, Height = Dpi.S(26), Font = Theme.BoldFont, Padding = Dpi.Pad(0, 4, 0, 0) };
            var ts = new ToolStrip();
            Theme.StyleToolStrip(ts);
            ts.Padding = Dpi.Pad(0, 2, 0, 2);
            var bApprove = new ToolStripButton("Genehmigen") { Enabled = false, ForeColor = Theme.Ok };
            var bReject = new ToolStripButton("Ablehnen") { Enabled = false, ForeColor = Theme.Error };
            bApprove.Click += async (s, e) => await RunAsync(approve);
            bReject.Click += async (s, e) => await RunAsync(reject);
            ts.Items.Add(bApprove);
            ts.Items.Add(bReject);
            grid.ItemSelectionChanged += (s, e) =>
            {
                bApprove.Enabled = bReject.Enabled = grid.SelectedItems.Count > 0;
            };
            panel.Controls.Add(Framed(grid));
            panel.Controls.Add(ts);
            panel.Controls.Add(label);
            return panel;
        }

        protected override async Task LoadDataAsync()
        {
            var statsTask = Api.GetDashboardAsync();
            var jobsTask = Api.GetJobsAsync(null, JobStatus.WaitingForApproval, 200);
            var grantsTask = Api.GetAdminGrantsAsync();
            await Task.WhenAll(statsTask, jobsTask, grantsTask);

            var s = statsTask.Result;
            _devices.Value = s.DevicesOnline + " / " + s.DeviceCount;
            _packages.Value = s.PackageCount.ToString();
            _jobsOpen.Value = s.JobsPending + " / " + s.JobsRunning;
            _succeeded.Value = s.JobsSucceeded24h.ToString();
            _failed.Value = s.JobsFailed24h.ToString();
            _approvals.Value = s.ApprovalsWaiting.ToString();
            _admins.Value = s.TempAdminActive + " / " + s.TempAdminRequested;
            _deployments.Value = s.DeploymentsPending.ToString();
            _encrypted.Value = s.DevicesEncrypted + " / " + s.DeviceCount;
            _encNonCompliant.Value = s.EncryptionNonCompliant.ToString();
            _encNonCompliant.ValueColor = s.EncryptionNonCompliant > 0 ? Theme.Warn : Theme.Ok;
            _serverInfo.Text = "Server-Version " + s.ServerVersion + " · Serverzeit " +
                               s.ServerTimeUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");

            _jobGrid.SetItems(jobsTask.Result ?? new List<Job>());
            _grantGrid.SetItems((grantsTask.Result ?? new List<TempAdminGrant>())
                .Where(g => g.Status == TempAdminStatus.Requested));
        }

        private async Task DecideJobs(bool approve)
        {
            var jobs = _jobGrid.SelectedItems;
            if (jobs.Count == 0) return;
            if (!approve && !Ui.Confirm(Owner, jobs.Count + " Anfrage(n) ablehnen?")) return;
            foreach (var j in jobs)
            {
                if (approve) await Api.ApproveJobAsync(j.Id);
                else await Api.RejectJobAsync(j.Id);
            }
            await AfterChangeAsync(jobs.Count + " Anfrage(n) " + (approve ? "genehmigt" : "abgelehnt"));
        }

        private async Task DecideGrants(bool approve)
        {
            var grants = _grantGrid.SelectedItems;
            if (grants.Count == 0) return;
            if (approve && !Ui.Confirm(Owner, "Administratorrechte gewähren für:\n\n" +
                                              string.Join("\n", grants.Select(g => g.Account + " auf " + g.DeviceName + " (" + g.DurationMinutes + " Min.)"))))
                return;
            if (!approve && !Ui.Confirm(Owner, grants.Count + " Anfrage(n) ablehnen?")) return;
            foreach (var g in grants)
            {
                if (approve) await Api.ApproveAdminGrantAsync(g.Id);
                else await Api.RejectAdminGrantAsync(g.Id);
            }
            await AfterChangeAsync(grants.Count + " Anfrage(n) " + (approve ? "genehmigt" : "abgelehnt"));
        }
    }
}
