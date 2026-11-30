using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    internal class DevicesSection : GridSection<Device>
    {
        public override string Title
        {
            get { return "Geräte"; }
        }

        public DevicesSection()
        {
            Grid.KeySelector = d => d.Id;
            Grid.AddColumn("Name", d => d.Hostname, 90);
            Grid.AddColumn("Status", d => d.IsOnline ? "Online" : "Offline", 50, null,
                d => d.IsOnline ? Theme.Ok : Theme.Neutral);
            Grid.AddColumn("Angemeldet", d => d.LoggedOnUser, 90);
            Grid.AddColumn("Besitzer", d => d.OwnerUserName, 70);
            Grid.AddColumn("Betriebssystem", d => Join(d.OsName, d.OsBuild), 120);
            Grid.AddColumn("IP-Adresse", d => d.IpAddress, 70);
            Grid.AddColumn("Modell", d => Join(d.Manufacturer, d.Model), 100);
            Grid.AddColumn("Seriennr.", d => d.SerialNumber, 70);
            Grid.AddColumn("Verschlüsselung", EncryptionUi.Summary, 80, null, EncryptionUi.SummaryColor);
            Grid.AddColumn("PBA", EncryptionUi.PbaState, 60, null, EncryptionUi.PbaStateColor);
            Grid.AddDateColumn("Zuletzt gesehen", d => d.LastSeenUtc);
            Grid.AddColumn("Agent", d => d.AgentVersion, 45);

            AddButton("Details", () => OnActivateAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddSeparator();
            AddButton("Software zuweisen…", () => AssignAsync(false), () => HasSelection);
            AddButton("Deinstallieren…", () => AssignAsync(true), () => HasSelection);
            AddButton("Admin auf Zeit…", GrantAdminAsync, () => HasSingleSelection);
            var enc = AddDropDown("Verschlüsselung", () => HasSelection);
            AddMenuItem(enc, "Wiederherstellungsschlüssel anzeigen…", ShowKeysAsync, () => HasSingleSelection);
            AddMenuItem(enc, "Schlüssel rotieren", RotateKeysAsync, () => HasSelection);
            AddMenuItem(enc, "BitLocker für einen Neustart anhalten…", SuspendAsync, () => HasSelection);
            enc.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(enc, "Von Richtlinie ausnehmen…", () => SetExemptAsync(true), () => Grid.SelectedItems.Any(d => !d.EncryptionExempt));
            AddMenuItem(enc, "Ausnahme aufheben…", () => SetExemptAsync(false), () => Grid.SelectedItems.Any(d => d.EncryptionExempt));
            enc.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(enc, "Bibi PBA aktivieren (Pilot)…", () => SetPbaAsync(true), () => Grid.SelectedItems.Any(d => !d.PbaEnabled));
            AddMenuItem(enc, "Bibi PBA deaktivieren…", () => SetPbaAsync(false), () => Grid.SelectedItems.Any(d => d.PbaEnabled));
            enc.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(enc, "Verschlüsselungsdetails…", ShowEncryptionDetailsAsync, () => HasSingleSelection);
            var more = AddDropDown("Weitere Aktionen", () => HasSelection);
            AddMenuItem(more, "PowerShell-Skript ausführen…", RunScriptAsync, () => HasSelection);
            AddMenuItem(more, "Inventar aktualisieren", RefreshInventoryAsync, () => HasSelection);
            AddMenuItem(more, "Neustart…", RebootAsync, () => HasSelection);
            more.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(more, "Besitzer / Notizen bearbeiten…", EditAsync, () => HasSingleSelection);
            AddMenuItem(more, "Betriebssystem neu installieren (PXE)…", ReinstallAsync, () => HasSingleSelection);
            more.DropDownItems.Add(new ToolStripSeparator());
            AddMenuItem(more, "Gerät löschen…", DeleteAsync, () => HasSelection);
        }

        private static string Join(string a, string b)
        {
            return string.Join(" ", new[] { a, b }.Where(x => !string.IsNullOrWhiteSpace(x)));
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems(await Api.GetDevicesAsync());
        }

        protected override async Task OnActivateAsync(Device item)
        {
            if (item == null) return;
            using (var dlg = new DeviceDetailsForm(item.Id))
                Ui.ShowModal(dlg, Owner);
            await RefreshDataAsync(false);
        }

        private async Task AssignAsync(bool uninstall)
        {
            var devices = Grid.SelectedItems;
            var packages = await Api.GetPackagesAsync();
            using (var dlg = new AssignPackagesDialog(Grid.Items.ToList(), packages,
                devices.Select(d => d.Id), null, uninstall))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync(dlg.CreatedJobs + " Auftrag/Aufträge erstellt");
            }
        }

        private async Task GrantAdminAsync()
        {
            var device = Grid.SelectedItem;
            var users = await Api.GetUsersAsync();
            using (var dlg = new TempAdminDialog(Grid.Items.ToList(), users, device != null ? device.Id : null))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Admin auf Zeit gewährt");
            }
        }

        private async Task RunScriptAsync()
        {
            var devices = Grid.SelectedItems;
            using (var dlg = new ScriptDialog(devices.Count))
            {
                if (Ui.ShowModal(dlg, Owner) != DialogResult.OK) return;
                foreach (var d in devices)
                {
                    var req = new CreateJobRequest { Type = JobType.RunScript };
                    req.Parameters["script"] = dlg.Script;
                    await Api.CreateJobAsync(d.Id, req);
                }
                await AfterChangeAsync("Skript an " + devices.Count + " Gerät(e) gesendet");
            }
        }

        private async Task RefreshInventoryAsync()
        {
            var devices = Grid.SelectedItems;
            foreach (var d in devices)
                await Api.CreateJobAsync(d.Id, new CreateJobRequest { Type = JobType.RefreshInventory });
            await AfterChangeAsync("Inventaraktualisierung für " + devices.Count + " Gerät(e) angefordert");
        }

        private async Task RebootAsync()
        {
            var devices = Grid.SelectedItems;
            using (var dlg = new RebootDialog(devices))
            {
                if (Ui.ShowModal(dlg, Owner) != DialogResult.OK) return;
                foreach (var d in devices)
                {
                    var req = new CreateJobRequest { Type = JobType.Reboot };
                    req.Parameters["delaySeconds"] = dlg.DelaySeconds.ToString();
                    req.Parameters["message"] = dlg.RebootMessage;
                    await Api.CreateJobAsync(d.Id, req);
                }
                await AfterChangeAsync("Neustart für " + devices.Count + " Gerät(e) angefordert");
            }
        }

        private async Task EditAsync()
        {
            var device = Grid.SelectedItem;
            if (device == null) return;
            var users = await Api.GetUsersAsync();
            using (var dlg = new DeviceEditDialog(device, users))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Gerät gespeichert");
            }
        }

        private async Task ReinstallAsync()
        {
            var device = Grid.SelectedItem;
            if (device == null) return;
            var deployment = new OsDeployment
            {
                MacAddress = device.MacAddresses != null ? device.MacAddresses.FirstOrDefault() : null,
                ComputerName = device.Hostname,
                OwnerUserName = device.OwnerUserName,
                DeviceId = device.Id,
                InstallAgent = true
            };
            if (await DeploymentEditDialog.ShowAsync(Owner, deployment, true))
                await AfterChangeAsync("OS-Deployment für " + device.Hostname + " angelegt");
        }

        private async Task ShowKeysAsync()
        {
            var d = Grid.SelectedItem;
            if (d == null) return;
            if (await EncryptionActions.ShowKeysAsync(Owner, d.Id, d.Hostname))
                await AfterChangeAsync();
        }

        private async Task RotateKeysAsync()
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

        private async Task SetExemptAsync(bool exempt)
        {
            if (await EncryptionActions.SetExemptAsync(Owner, Grid.SelectedItems, exempt))
                await AfterChangeAsync(exempt ? "Ausnahme gesetzt" : "Ausnahme aufgehoben");
        }

        private async Task SetPbaAsync(bool enable)
        {
            if (await EncryptionActions.SetPbaAsync(Owner, Grid.SelectedItems, enable))
                await AfterChangeAsync(enable ? "Bibi PBA freigeschaltet" : "Bibi PBA deaktiviert");
        }

        private async Task ShowEncryptionDetailsAsync()
        {
            var item = Grid.SelectedItem;
            if (item == null) return;
            using (var dlg = new DeviceDetailsForm(item.Id, DeviceDetailsForm.EncryptionTab))
                Ui.ShowModal(dlg, Owner);
            await RefreshDataAsync(false);
        }

        private async Task DeleteAsync()
        {
            var devices = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, devices.Count + " Gerät(e) löschen?\n\n" +
                                   string.Join("\n", devices.Select(d => d.Hostname)) +
                                   "\n\nDer Agent muss sich danach neu registrieren.", true))
                return;
            foreach (var d in devices) await Api.DeleteDeviceAsync(d.Id);
            await AfterChangeAsync(devices.Count + " Gerät(e) gelöscht");
        }
    }
}
