using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;

namespace Bente24.ManagementConsole.Sections
{
    internal class OsImagesSection : GridSection<OsImage>
    {
        public override string Title
        {
            get { return "Betriebssystem-Images"; }
        }

        public OsImagesSection()
        {
            Grid.KeySelector = i => i.Id;
            Grid.AddColumn("Name", i => i.Name, 110);
            Grid.AddColumn("Beschreibung", i => i.Description, 140);
            Grid.AddColumn("WIM-Pfad", i => i.WimPath, 140);
            Grid.AddColumn("Index", i => i.ImageIndex, 35);
            Grid.AddColumn("Produktschlüssel", i => string.IsNullOrEmpty(i.ProductKey) ? "" : "•••••-" + Last5(i.ProductKey), 60);
            Grid.AddColumn("PXE-Menü", i => i.ShowInPxeMenu ? "Ja" : "Nein", 40);
            Grid.AddDateColumn("Angelegt", i => i.CreatedUtc);

            AddButton("Neu…", () => EditAsync(null));
            AddButton("Bearbeiten…", () => EditAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddButton("Löschen…", DeleteAsync, () => HasSelection);
        }

        private static string Last5(string key)
        {
            return key.Length <= 5 ? key : key.Substring(key.Length - 5);
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems(await Api.GetOsImagesAsync());
        }

        protected override Task OnActivateAsync(OsImage item)
        {
            return EditAsync(item);
        }

        private async Task EditAsync(OsImage image)
        {
            using (var dlg = new OsImageEditDialog(image))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Image gespeichert");
            }
        }

        private async Task DeleteAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Image(s) löschen?\n\n" + string.Join("\n", items.Select(i => i.Name)) +
                                   "\n\nDie WIM-Dateien auf der Freigabe bleiben erhalten.", true))
                return;
            foreach (var i in items) await Api.DeleteOsImageAsync(i.Id);
            await AfterChangeAsync(items.Count + " Image(s) gelöscht");
        }
    }

    internal class DeploymentsSection : GridSection<OsDeployment>
    {
        public override string Title
        {
            get { return "OS-Deployments"; }
        }

        public DeploymentsSection()
        {
            Grid.KeySelector = d => d.Id;
            Grid.AddColumn("MAC-Adresse", d => d.MacAddress, 80);
            Grid.AddColumn("Computername", d => d.ComputerName, 70);
            Grid.AddColumn("Image", d => d.OsImageName, 100);
            Grid.AddColumn("Besitzer", d => d.OwnerUserName, 55);
            Grid.AddColumn("Status", d => Texts.Of(d.Status), 75, null, d => Texts.ColorOf(d.Status));
            Grid.AddColumn("Pakete", d => d.PackageIds != null ? d.PackageIds.Count : 0, 35);
            Grid.AddDateColumn("Erstellt", d => d.CreatedUtc);
            Grid.AddDateColumn("Gestartet", d => d.StartedUtc);
            Grid.AddDateColumn("Abgeschlossen", d => d.CompletedUtc);
            Grid.AddColumn("Meldung", d => d.StatusMessage, 120);

            AddButton("Neu…", () => EditAsync(null));
            AddButton("Bearbeiten…", () => EditAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddButton("Zurücksetzen", ResetAsync, () => HasSelection);
            AddButton("Abbrechen", CancelAsync,
                () => HasSelection && Grid.SelectedItems.All(d => d.Status == DeploymentStatus.Pending || d.Status == DeploymentStatus.Started));
            AddButton("Löschen…", DeleteAsync, () => HasSelection);
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems(await Api.GetDeploymentsAsync());
        }

        protected override Task OnActivateAsync(OsDeployment item)
        {
            return EditAsync(item);
        }

        private async Task EditAsync(OsDeployment d)
        {
            if (await DeploymentEditDialog.ShowAsync(Owner, d, d == null))
                await AfterChangeAsync("Deployment gespeichert");
        }

        private async Task ResetAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Deployment(s) auf „Wartet auf PXE-Boot“ zurücksetzen?\n\n" +
                                   "Beim nächsten PXE-Boot wird die Festplatte des Rechners gelöscht und Windows neu installiert.", true))
                return;
            foreach (var d in items) await Api.ResetDeploymentAsync(d.Id);
            await AfterChangeAsync(items.Count + " Deployment(s) zurückgesetzt");
        }

        private async Task CancelAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Deployment(s) abbrechen?")) return;
            foreach (var d in items) await Api.CancelDeploymentAsync(d.Id);
            await AfterChangeAsync(items.Count + " Deployment(s) abgebrochen");
        }

        private async Task DeleteAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Deployment(s) löschen?")) return;
            foreach (var d in items) await Api.DeleteDeploymentAsync(d.Id);
            await AfterChangeAsync(items.Count + " Deployment(s) gelöscht");
        }
    }
}
