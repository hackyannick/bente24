using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    /// <summary>Bibi Endpoint Protection: BitLocker-Zustand und Compliance aller Geräte, Schlüsselsuche für den Helpdesk.</summary>
    internal class EncryptionSection : GridSection<Device>
    {
        private enum Filter
        {
            All,
            NonCompliant,
            InProgress,
            Compliant,
            Exempt
        }

        private class FilterItem
        {
            public Filter Value;
            public string Text;

            public override string ToString()
            {
                return Text;
            }
        }

        private readonly ToolStripComboBox _filter;
        private List<Device> _all = new List<Device>();

        public override string Title
        {
            get { return "Verschlüsselung (BitLocker)"; }
        }

        public EncryptionSection()
        {
            Grid.KeySelector = d => d.Id;
            Grid.AddColumn("Gerät", d => d.Hostname, 80);
            Grid.AddColumn("Status", d => d.IsOnline ? "Online" : "Offline", 45, null,
                d => d.IsOnline ? Theme.Ok : Theme.Neutral);
            Grid.AddColumn("Besitzer", d => d.OwnerUserName, 60);
            Grid.AddColumn("Compliance", EncryptionUi.Summary, 90, null, EncryptionUi.SummaryColor);
            Grid.AddColumn("Fortschritt", EncryptionUi.Progress, 45);
            Grid.AddColumn("Systemlaufwerk", EncryptionUi.OsProtection, 100);
            Grid.AddColumn("PIN", EncryptionUi.Pin, 45);
            Grid.AddColumn("Bibi PBA (Pilot)", EncryptionUi.PbaState, 90, null, EncryptionUi.PbaStateColor);
            Grid.AddColumn("TPM", d => EncryptionUi.Tpm(d.Encryption), 60);
            Grid.AddColumn("Wiederh.-Schlüssel", d => d.Encryption == null ? (object)null : EncryptionUi.RecoveryKeyCount(d), 45);
            Grid.AddColumn("Hinweis", d => d.Encryption != null
                ? (string.IsNullOrEmpty(d.Encryption.LastError) ? d.Encryption.ComplianceMessage : d.Encryption.LastError)
                : null, 140);
            Grid.AddDateColumn("Letzte Meldung", d => d.Encryption != null ? (System.DateTime?)d.Encryption.ReportedUtc : null);
            Grid.AddColumn("Ausnahme", d => d.EncryptionExempt ? "Ja" : "", 40);

            AddButton("Schlüssel suchen…", SearchAsync).ToolTipText = "Wiederherstellungsschlüssel per Schlüssel-ID suchen (Helpdesk)";
            AddSeparator();
            AddButton("Details", () => OnActivateAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddButton("Schlüssel anzeigen…", ShowKeysAsync, () => HasSingleSelection);
            var actions = AddDropDown("Aktionen", () => HasSelection);
            AddMenuItem(actions, "Schlüssel rotieren", RotateAsync, () => HasSelection);
            AddMenuItem(actions, "BitLocker für einen Neustart anhalten…", SuspendAsync, () => HasSelection);
            actions.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(actions, "Von Richtlinie ausnehmen…", () => SetExemptAsync(true),
                () => Grid.SelectedItems.Any(d => !d.EncryptionExempt));
            AddMenuItem(actions, "Ausnahme aufheben…", () => SetExemptAsync(false),
                () => Grid.SelectedItems.Any(d => d.EncryptionExempt));
            actions.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(actions, "Bibi PBA aktivieren (Pilot)…", () => SetPbaAsync(true),
                () => Grid.SelectedItems.Any(d => !d.PbaEnabled));
            AddMenuItem(actions, "Bibi PBA deaktivieren…", () => SetPbaAsync(false),
                () => Grid.SelectedItems.Any(d => d.PbaEnabled));
            AddSeparator();

            Tools.Items.Add(new ToolStripLabel("Anzeigen:"));
            _filter = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = Dpi.S(150) };
            _filter.Items.Add(new FilterItem { Value = Filter.All, Text = "Alle Geräte" });
            _filter.Items.Add(new FilterItem { Value = Filter.NonCompliant, Text = "Nicht konform" });
            _filter.Items.Add(new FilterItem { Value = Filter.InProgress, Text = "Wird verschlüsselt" });
            _filter.Items.Add(new FilterItem { Value = Filter.Compliant, Text = "Konform" });
            _filter.Items.Add(new FilterItem { Value = Filter.Exempt, Text = "Ausgenommen" });
            _filter.SelectedIndex = 0;
            _filter.SelectedIndexChanged += (s, e) => ApplyFilter();
            Tools.Items.Add(_filter);
        }

        protected override async Task LoadDataAsync()
        {
            _all = await Api.GetDevicesAsync() ?? new List<Device>();
            ApplyFilter();
        }

        private void ApplyFilter()
        {
            var item = _filter.SelectedItem as FilterItem;
            var f = item != null ? item.Value : Filter.All;
            IEnumerable<Device> items = _all;
            switch (f)
            {
                case Filter.NonCompliant:
                    items = _all.Where(EncryptionUi.IsNonCompliant);
                    break;
                case Filter.InProgress:
                    items = _all.Where(d => !d.EncryptionExempt && EncryptionUi.Compliance(d) == EncryptionCompliance.InProgress);
                    break;
                case Filter.Compliant:
                    items = _all.Where(d => !d.EncryptionExempt && EncryptionUi.Compliance(d) == EncryptionCompliance.Compliant);
                    break;
                case Filter.Exempt:
                    items = _all.Where(d => d.EncryptionExempt);
                    break;
            }
            Grid.SetItems(items);
            UpdateCommandStates();
        }

        protected override async Task OnActivateAsync(Device item)
        {
            if (item == null) return;
            using (var dlg = new DeviceDetailsForm(item.Id, DeviceDetailsForm.EncryptionTab))
                Ui.ShowModal(dlg, Owner);
            await RefreshDataAsync(false);
        }

        private Task SearchAsync()
        {
            EncryptionActions.Search(Owner);
            return AfterChangeAsync();
        }

        private async Task ShowKeysAsync()
        {
            var d = Grid.SelectedItem;
            if (d == null) return;
            if (await EncryptionActions.ShowKeysAsync(Owner, d.Id, d.Hostname))
                await AfterChangeAsync();
        }

        private async Task RotateAsync()
        {
            var devices = Grid.SelectedItems;
            if (await EncryptionActions.RotateAsync(Owner, devices))
                await AfterChangeAsync("Schlüsselrotation für " + devices.Count + " Gerät(e) angefordert");
        }

        private async Task SuspendAsync()
        {
            var devices = Grid.SelectedItems;
            if (await EncryptionActions.SuspendAsync(Owner, devices))
                await AfterChangeAsync("BitLocker-Pause für " + devices.Count + " Gerät(e) angefordert");
        }

        private async Task SetPbaAsync(bool enable)
        {
            if (await EncryptionActions.SetPbaAsync(Owner, Grid.SelectedItems, enable))
                await AfterChangeAsync(enable ? "Bibi PBA freigeschaltet" : "Bibi PBA deaktiviert");
        }

        private async Task SetExemptAsync(bool exempt)
        {
            var devices = Grid.SelectedItems;
            if (await EncryptionActions.SetExemptAsync(Owner, devices, exempt))
                await AfterChangeAsync(exempt ? "Ausnahme gesetzt" : "Ausnahme aufgehoben");
        }
    }
}
