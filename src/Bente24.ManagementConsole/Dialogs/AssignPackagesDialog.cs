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
    /// <summary>Software (de-)installieren: Geräte × Pakete auswählen, je Kombination wird ein Auftrag erstellt.</summary>
    internal class AssignPackagesDialog : Form
    {
        /// <summary>Filterbare CheckedListBox, die angehakte Einträge auch beim Filtern behält.</summary>
        private class FilterChecklist<T> : Panel where T : class
        {
            private readonly List<T> _all;
            private readonly Func<T, string> _text;
            private readonly HashSet<T> _checked = new HashSet<T>();
            private readonly CheckedListBox _list;
            private readonly TextBox _filter;
            private readonly Label _count;
            private bool _filling;

            private class Entry
            {
                public T Item;
                public string Text;

                public override string ToString()
                {
                    return Text;
                }
            }

            public event EventHandler CheckedChanged;

            public FilterChecklist(string title, IEnumerable<T> items, Func<T, string> text, IEnumerable<T> preChecked)
            {
                _all = items.ToList();
                _text = text;
                foreach (var c in preChecked) _checked.Add(c);
                Dock = DockStyle.Fill;
                Padding = new Padding(4);

                var header = new Label { Text = title, Dock = DockStyle.Top, Height = 22, Font = Theme.BoldFont };
                _filter = new TextBox { Dock = DockStyle.Top };
                _list = new CheckedListBox { Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false, BorderStyle = BorderStyle.FixedSingle };
                var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, Padding = new Padding(0, 4, 0, 0) };
                var all = new LinkLabel { Text = "Alle", AutoSize = true, Margin = new Padding(0, 3, 10, 0) };
                var none = new LinkLabel { Text = "Keine", AutoSize = true, Margin = new Padding(0, 3, 10, 0) };
                _count = new Label { AutoSize = true, ForeColor = Theme.Muted, Margin = new Padding(0, 3, 0, 0) };
                all.LinkClicked += (s, e) => SetAllVisible(true);
                none.LinkClicked += (s, e) => SetAllVisible(false);
                bottom.Controls.AddRange(new Control[] { all, none, _count });

                Controls.Add(_list);
                Controls.Add(new Panel { Dock = DockStyle.Top, Height = 4 });
                Controls.Add(_filter);
                Controls.Add(header);
                Controls.Add(bottom);

                _filter.TextChanged += (s, e) => Fill();
                _list.ItemCheck += (s, e) =>
                {
                    if (_filling) return;
                    var entry = (Entry)_list.Items[e.Index];
                    if (e.NewValue == CheckState.Checked) _checked.Add(entry.Item); else _checked.Remove(entry.Item);
                    BeginInvoke(new Action(UpdateCount));
                };
                Fill();
            }

            public List<T> CheckedItems
            {
                get { return _all.Where(_checked.Contains).ToList(); }
            }

            private void Fill()
            {
                _filling = true;
                _list.BeginUpdate();
                try
                {
                    _list.Items.Clear();
                    var f = _filter.Text.Trim();
                    foreach (var item in _all)
                    {
                        var t = _text(item) ?? "";
                        if (f.Length > 0 && t.IndexOf(f, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        _list.Items.Add(new Entry { Item = item, Text = t }, _checked.Contains(item));
                    }
                }
                finally
                {
                    _list.EndUpdate();
                    _filling = false;
                }
                UpdateCount();
            }

            private void SetAllVisible(bool check)
            {
                foreach (Entry e in _list.Items)
                {
                    if (check) _checked.Add(e.Item); else _checked.Remove(e.Item);
                }
                Fill();
            }

            private void UpdateCount()
            {
                _count.Text = _checked.Count + " ausgewählt";
                var h = CheckedChanged;
                if (h != null) h(this, EventArgs.Empty);
            }
        }

        private readonly FilterChecklist<Device> _devices;
        private readonly FilterChecklist<Package> _packages;
        private readonly RadioButton _install;
        private readonly RadioButton _uninstall;
        private readonly Button _ok;
        private readonly Label _summary;
        private readonly ProgressBar _progress;

        public int CreatedJobs { get; private set; }

        public AssignPackagesDialog(List<Device> devices, List<Package> packages, IEnumerable<string> preDeviceIds,
            IEnumerable<string> prePackageIds, bool uninstall)
        {
            Theme.ApplyForm(this);
            Text = "Software zuweisen";
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = new Size(880, 600);
            MinimumSize = new Size(640, 420);

            var devIds = new HashSet<string>(preDeviceIds ?? Enumerable.Empty<string>());
            var pkgIds = new HashSet<string>(prePackageIds ?? Enumerable.Empty<string>());
            var sortedDevices = devices.OrderBy(d => d.Hostname).ToList();
            var sortedPackages = packages.OrderBy(p => p.Name).ThenBy(p => p.Version).ToList();

            _devices = new FilterChecklist<Device>("Geräte", sortedDevices,
                d => d.Hostname + (string.IsNullOrEmpty(d.OwnerUserName) ? "" : "  (" + d.OwnerUserName + ")") + (d.IsOnline ? "" : "  – offline"),
                sortedDevices.Where(d => devIds.Contains(d.Id)));
            _packages = new FilterChecklist<Package>("Softwarepakete", sortedPackages,
                p => p + "  [" + Texts.Of(p.InstallerType) + "]",
                sortedPackages.Where(p => pkgIds.Contains(p.Id)));

            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(8) };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            split.Controls.Add(_devices, 0, 0);
            split.Controls.Add(_packages, 1, 0);

            var modePanel = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(12, 10, 0, 0) };
            _install = new RadioButton { Text = "Installieren", AutoSize = true, Checked = !uninstall, Margin = new Padding(0, 0, 20, 0) };
            _uninstall = new RadioButton { Text = "Deinstallieren", AutoSize = true, Checked = uninstall };
            modePanel.Controls.Add(_install);
            modePanel.Controls.Add(_uninstall);

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = new Padding(8), BackColor = Theme.NavBack };
            var cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 28), AutoSize = true };
            _ok = new Button { Text = "Aufträge erstellen", MinimumSize = new Size(120, 28), AutoSize = true };
            _summary = new Label { AutoSize = true, Margin = new Padding(3, 8, 16, 0), ForeColor = Theme.Muted };
            _progress = new ProgressBar { Width = 160, Visible = false, Margin = new Padding(3, 8, 8, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(_ok);
            buttons.Controls.Add(_summary);
            buttons.Controls.Add(_progress);

            Controls.Add(split);
            Controls.Add(modePanel);
            Controls.Add(buttons);
            CancelButton = cancel;

            _devices.CheckedChanged += (s, e) => UpdateSummary();
            _packages.CheckedChanged += (s, e) => UpdateSummary();
            _install.CheckedChanged += (s, e) => UpdateSummary();
            _ok.Click += OkClicked;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int n = _devices.CheckedItems.Count * _packages.CheckedItems.Count;
            _summary.Text = n + " Auftrag/Aufträge (" + (_install.Checked ? "Installation" : "Deinstallation") + ")";
            _ok.Enabled = n > 0;
            Text = _install.Checked ? "Software zuweisen" : "Software deinstallieren";
        }

        private async void OkClicked(object sender, EventArgs e)
        {
            var devices = _devices.CheckedItems;
            var packages = _packages.CheckedItems;
            int total = devices.Count * packages.Count;
            if (total == 0) return;
            if (!_install.Checked && !Ui.Confirm(this, "Software auf " + devices.Count + " Gerät(en) deinstallieren?", true)) return;

            _ok.Enabled = false;
            _progress.Visible = true;
            _progress.Maximum = total;
            _progress.Value = 0;
            var type = _install.Checked ? JobType.InstallPackage : JobType.UninstallPackage;
            try
            {
                foreach (var d in devices)
                {
                    foreach (var p in packages)
                    {
                        await ConsoleSession.Api.CreateJobAsync(d.Id, new CreateJobRequest { Type = type, PackageId = p.Id });
                        CreatedJobs++;
                        _progress.Value = CreatedJobs;
                    }
                }
                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                Ui.Error(this, ex);
                if (CreatedJobs > 0)
                {
                    // teilweise erfolgreich – Dialog trotzdem als OK schließen, damit die Liste aktualisiert wird
                    Ui.Info(this, CreatedJobs + " von " + total + " Aufträgen wurden erstellt.");
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    _ok.Enabled = true;
                    _progress.Visible = false;
                }
            }
        }
    }
}
