using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Dialogs;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Sections
{
    internal class PackagesSection : GridSection<Package>
    {
        public override string Title
        {
            get { return "Softwarepakete"; }
        }

        public PackagesSection()
        {
            Grid.KeySelector = p => p.Id;
            Grid.AddColumn("Name", p => p.Name, 130);
            Grid.AddColumn("Version", p => p.Version, 50);
            Grid.AddColumn("Hersteller", p => p.Publisher, 80);
            Grid.AddColumn("Kategorie", p => p.Category, 70);
            Grid.AddColumn("Typ", p => Texts.Of(p.InstallerType), 60);
            Grid.AddColumn("Quelle", Source, 120);
            Grid.AddColumn("Im Katalog", p => p.InCatalog ? "Ja" : "Nein", 45, null, p => p.InCatalog ? Theme.Ok : Theme.Neutral);
            Grid.AddColumn("Genehmigung", p => p.RequiresApproval ? "Erforderlich" : "–", 55, null, p => p.RequiresApproval ? Theme.Warn : (System.Drawing.Color?)null);
            Grid.AddDateColumn("Geändert", p => p.ModifiedUtc);

            AddButton("Neu…", NewAsync);
            AddButton("Bearbeiten…", () => OnActivateAsync(Grid.SelectedItem), () => HasSingleSelection);
            AddButton("Duplizieren", DuplicateAsync, () => HasSingleSelection);
            AddButton("Löschen…", DeleteAsync, () => HasSelection);
            AddSeparator();
            AddButton("Zuweisen…", AssignAsync, () => HasSelection);
        }

        private static string Source(Package p)
        {
            if (p.HasFile) return p.FileName + " (" + Format.Bytes(p.FileSize) + ")";
            if (!string.IsNullOrEmpty(p.PackageManagerId)) return p.PackageManagerId;
            if (!string.IsNullOrEmpty(p.SourceUrl)) return p.SourceUrl;
            if (p.InstallerType == InstallerType.PowerShell && !string.IsNullOrEmpty(p.ScriptContent)) return "(Skript)";
            return "(keine Datei)";
        }

        protected override async Task LoadDataAsync()
        {
            Grid.SetItems(await Api.GetPackagesAsync());
        }

        private string[] Categories()
        {
            return Grid.Items.Select(p => p.Category).Where(c => !string.IsNullOrWhiteSpace(c))
                .Distinct().OrderBy(c => c).ToArray();
        }

        private async Task NewAsync()
        {
            using (var dlg = new PackageEditDialog(null, Categories()))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Paket „" + dlg.SavedPackage + "“ angelegt");
            }
        }

        protected override async Task OnActivateAsync(Package item)
        {
            if (item == null) return;
            var fresh = await Api.GetPackageAsync(item.Id);
            using (var dlg = new PackageEditDialog(fresh, Categories()))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync("Paket „" + dlg.SavedPackage + "“ gespeichert");
            }
        }

        private async Task DuplicateAsync()
        {
            var src = Grid.SelectedItem;
            if (src == null) return;
            var copy = Json.Clone(await Api.GetPackageAsync(src.Id));
            copy.Id = null;
            copy.Name = copy.Name + " (Kopie)";
            bool hadFile = copy.HasFile;
            copy.FileName = null;
            copy.FileSha256 = null;
            copy.FileSize = 0;
            var created = await Api.CreatePackageAsync(copy);
            await AfterChangeAsync("Paket dupliziert");
            if (hadFile)
                Ui.Info(Owner, "Die Installationsdatei wurde nicht kopiert. Bitte im neuen Paket „" + created.Name +
                               "“ erneut hochladen.");
        }

        private async Task DeleteAsync()
        {
            var items = Grid.SelectedItems;
            if (!Ui.Confirm(Owner, items.Count + " Paket(e) löschen?\n\n" + string.Join("\n", items.Select(p => p.ToString())) +
                                   "\n\nHochgeladene Dateien werden ebenfalls gelöscht.", true))
                return;
            foreach (var p in items) await Api.DeletePackageAsync(p.Id);
            await AfterChangeAsync(items.Count + " Paket(e) gelöscht");
        }

        private async Task AssignAsync()
        {
            var pkgs = Grid.SelectedItems;
            var devices = await Api.GetDevicesAsync();
            using (var dlg = new AssignPackagesDialog(devices, Grid.Items.ToList(), null, pkgs.Select(p => p.Id), false))
            {
                if (Ui.ShowModal(dlg, Owner) == DialogResult.OK)
                    await AfterChangeAsync(dlg.CreatedJobs + " Auftrag/Aufträge erstellt");
            }
        }
    }
}
