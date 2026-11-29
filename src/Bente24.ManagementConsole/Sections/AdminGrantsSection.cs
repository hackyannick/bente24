using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    internal class AdminGrantsSection : GridSection<TempAdminGrant>
    {
        private readonly ToolStripButton _onlyOpen;

        public override string Title
        {
            get { return "Admin auf Zeit"; }
        }

        public AdminGrantsSection()
        {
            Grid.KeySelector = g => g.Id;
            Grid.AddColumn("Gerät", g => g.DeviceName, 70);
            Grid.AddColumn("Konto", g => g.Account, 100);
            Grid.AddColumn("Status", g => Texts.Of(g.Status), 55, null, g => Texts.ColorOf(g.Status));
            Grid.AddColumn("Angefragt von", g => g.RequestedBy, 60);
            Grid.AddDateColumn("Angefragt", g => g.RequestedUtc);
            Grid.AddColumn("Grund", g => g.Reason, 120);
            Grid.AddColumn("Dauer (Min.)", g => g.DurationMinutes, 45);
            Grid.AddDateColumn("Beginn", g => g.StartUtc);
            Grid.AddDateColumn("Läuft ab", g => g.ExpiresUtc);
            Grid.AddColumn("Restzeit (Min.)", Remaining, 45);
            Grid.AddColumn("Agent-Status", g => Texts.Of(g.AgentState) + (string.IsNullOrEmpty(g.AgentMessage) ? "" : " – " + g.AgentMessage),
                80, null, g => Texts.ColorOf(g.AgentState));
            Grid.AddColumn("Entschieden von", g => g.DecidedBy, 55);

            AddButton("Neu…", NewAsync);
            AddButton("Genehmigen", ApproveAsync, () => HasSelection && Grid.SelectedItems.All(g => g.Status == TempAdminStatus.Requested));
            AddButton("Ablehnen", RejectAsync, () => HasSelection && Grid.SelectedItems.All(g => g.Status == TempAdminStatus.Requested));
            AddButton("Widerrufen", RevokeAsync, () => HasSelection && Grid.SelectedItems.All(g => g.Status == TempAdminStatus.Active));
            AddSeparator();
            _onlyOpen = new ToolStripButton("Nur offene/aktive") { CheckOnClick = true, Checked = false };
            _onlyOpen.CheckedChanged += async (s, e) => await RefreshDataAsync(true);
            Tools.Items.Add(_onlyOpen);
        }

        private static object Remaining(TempAdminGrant g)
        {
            if (g.Status != TempAdminStatus.Active || !g.ExpiresUtc.HasValue) return null;
            return Math.Max(0, (int)Math.Ceiling((g.ExpiresUtc.Value - DateTime.UtcNow).TotalMinutes));
        }

        protected override async Task LoadDataAsync()
        {
            var list = await Api.GetAdminGrantsAsync();
            if (_onlyOpen.Checked)
                list = list.Where(g => g.Status == TempAdminStatus.Requested || g.Status == TempAdminStatus.Active).ToList();
            Grid.SetItems(list.OrderByDescending(g => g.RequestedUtc));
        }

        private async Task NewAsync()
        {
            var devices = await Api.GetDevicesAsync();
            var users = await Api.GetUsersAsync();
            if (devices.Count == 0)
            {
                Ui.Warn(Owner, "Es sind noch keine Geräte registriert.");
                return;
            }
            var sel = Grid.SelectedItem;
            using (var dlg = new TempAdminDialog(devices, users, sel != null ? sel.DeviceId : null))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Admin auf Zeit gewährt");
            }
        }

        private async Task ApproveAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, "Administratorrechte gewähren für:\n\n" +
                                   string.Join("\n", items.Select(g => g.Account + " auf " + g.DeviceName + " (" + g.DurationMinutes + " Min.)"))))
                return;
            foreach (var g in items) await Api.ApproveAdminGrantAsync(g.Id);
            await AfterChangeAsync(items.Count + " Anfrage(n) genehmigt");
        }

        private async Task RejectAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Anfrage(n) ablehnen?")) return;
            foreach (var g in items) await Api.RejectAdminGrantAsync(g.Id);
            await AfterChangeAsync(items.Count + " Anfrage(n) abgelehnt");
        }

        private async Task RevokeAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, "Administratorrechte jetzt entziehen?\n\n" +
                                   string.Join("\n", items.Select(g => g.Account + " auf " + g.DeviceName)), true))
                return;
            foreach (var g in items) await Api.RevokeAdminGrantAsync(g.Id);
            await AfterChangeAsync(items.Count + " Freigabe(n) widerrufen");
        }
    }
}
