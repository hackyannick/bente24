using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    internal class JobsSection : GridSection<Job>
    {
        private readonly ToolStripComboBox _statusFilter;

        private class StatusItem
        {
            public JobStatus? Status;

            public override string ToString()
            {
                return Status.HasValue ? Texts.Of(Status.Value) : "Alle Status";
            }
        }

        public override string Title
        {
            get { return "Aufträge"; }
        }

        public JobsSection()
        {
            Grid.KeySelector = j => j.Id;
            Grid.AddDateColumn("Erstellt", j => j.CreatedUtc);
            Grid.AddColumn("Gerät", j => j.DeviceName, 80);
            Grid.AddColumn("Typ", j => Texts.Of(j.Type), 60);
            Grid.AddColumn("Paket", j => j.PackageName, 110);
            Grid.AddColumn("Status", j => Texts.Of(j.Status), 85, null, j => Texts.ColorOf(j.Status));
            Grid.AddColumn("Exitcode", j => j.ExitCode, 45);
            Grid.AddColumn("Meldung", j => j.ResultMessage, 150);
            Grid.AddColumn("Erstellt von", j => j.CreatedBy, 60);
            Grid.AddColumn("Self-Service", j => j.IsSelfService ? "Ja" : "", 45);
            Grid.AddDateColumn("Abgeschlossen", j => j.CompletedUtc);

            AddButton("Genehmigen", () => ForEachAsync(j => Api.ApproveJobAsync(j.Id), "genehmigt"),
                () => HasSelection && Grid.SelectedItems.All(j => j.Status == JobStatus.WaitingForApproval));
            AddButton("Ablehnen", RejectAsync,
                () => HasSelection && Grid.SelectedItems.All(j => j.Status == JobStatus.WaitingForApproval));
            AddButton("Abbrechen", CancelAsync,
                () => HasSelection && Grid.SelectedItems.All(j => !j.IsFinished));
            AddButton("Wiederholen", () => ForEachAsync(j => Api.RetryJobAsync(j.Id), "erneut eingeplant"),
                () => HasSelection && Grid.SelectedItems.All(j => j.IsFinished));
            AddSeparator();
            AddButton("Log anzeigen", () => OnActivateAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddSeparator();

            Tools.Items.Add(new ToolStripLabel("Status:"));
            _statusFilter = new ToolStripComboBox { DropDownStyle = ComboBoxStyle.DropDownList, AutoSize = false, Width = Dpi.S(170) };
            _statusFilter.Items.Add(new StatusItem());
            foreach (JobStatus s in Enum.GetValues(typeof(JobStatus))) _statusFilter.Items.Add(new StatusItem { Status = s });
            _statusFilter.SelectedIndex = 0;
            _statusFilter.SelectedIndexChanged += async (s, e) => await RefreshDataAsync(true);
            Tools.Items.Add(_statusFilter);
        }

        protected override async Task LoadDataAsync()
        {
            var item = _statusFilter.SelectedItem as StatusItem;
            Grid.SetItems(await Api.GetJobsAsync(null, item != null ? item.Status : null, 1000));
        }

        protected override Task OnActivateAsync(Job item)
        {
            if (item == null) return Task.FromResult(0);
            using (var dlg = new TextViewDialog("Auftragslog – " + (item.PackageName ?? Texts.Of(item.Type)) + " auf " + item.DeviceName,
                DeviceDetailsForm.JobLogText(item)))
                Ui.ShowModal(dlg, Owner);
            return Task.FromResult(0);
        }

        private async Task ForEachAsync(Func<Job, Task<Job>> action, string verb)
        {
            var items = Grid.SelectedItems;
            foreach (var j in items) await action(j);
            await AfterChangeAsync(items.Count + " Auftrag/Aufträge " + verb);
        }

        private async Task RejectAsync()
        {
            if (!Ui.Confirm(Owner, Grid.SelectedItems.Count + " Anfrage(n) ablehnen?")) return;
            await ForEachAsync(j => Api.RejectJobAsync(j.Id), "abgelehnt");
        }

        private async Task CancelAsync()
        {
            if (!Ui.Confirm(Owner, Grid.SelectedItems.Count + " Auftrag/Aufträge abbrechen?\n\n" +
                                   "Bereits laufende Installationen auf dem Client werden dadurch nicht unterbrochen.")) return;
            await ForEachAsync(j => Api.CancelJobAsync(j.Id), "abgebrochen");
        }
    }
}
