using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>Betriebssystem-Image (install.wim auf der Deployment-Freigabe) anlegen/bearbeiten.</summary>
    internal class OsImageEditDialog : DialogBase
    {
        private readonly OsImage _original;
        private readonly TextBox _name, _description, _wimPath, _productKey;
        private readonly NumericUpDown _index;
        private readonly CheckBox _showInMenu;

        public OsImageEditDialog(OsImage image) : base(image == null ? "Neues Betriebssystem-Image" : "Image bearbeiten – " + image.Name, 580, 420)
        {
            _original = image;
            var i = image ?? new OsImage { ImageIndex = 1, ShowInPxeMenu = true };

            _name = new TextBox { Text = i.Name };
            Fields.AddField("Name: *", _name);
            Fields.AddHint("z.B. „Windows 11 Pro 24H2“");
            _description = new TextBox { Text = i.Description };
            Fields.AddField("Beschreibung:", _description);
            _wimPath = new TextBox { Text = i.WimPath };
            Fields.AddField("WIM-Pfad: *", _wimPath);
            Fields.AddHint("Relativ zur Deployment-Freigabe (Einstellungen), z.B. images\\win11-24h2\\install.wim. " +
                           "Bei Medien mit install.esd vorher mit „dism /Export-Image“ in eine WIM umwandeln.");
            _index = new NumericUpDown { Minimum = 1, Maximum = 99, Value = Math.Max(1, Math.Min(99, i.ImageIndex)), Width = Dpi.S(70) };
            Fields.AddField("Image-Index:", _index).Control.Anchor = AnchorStyles.Left;
            Fields.AddHint("Index der Edition in der WIM. Anzeigen mit: dism /Get-WimInfo /WimFile:install.wim " +
                           "(bei Consumer-Medien ist „Pro“ meist Index 5 oder 6).");
            _productKey = new TextBox { Text = i.ProductKey };
            Fields.AddField("Produktschlüssel:", _productKey);
            Fields.AddHint("Optional, z.B. generischer Installationsschlüssel. Leer = keiner (Aktivierung über digitale Lizenz).");
            _showInMenu = new CheckBox { Text = "Im iPXE-Menü für unbekannte Clients anzeigen", Checked = i.ShowInPxeMenu };
            Fields.AddCheck(_showInMenu);
        }

        protected override async Task<bool> OnOkAsync()
        {
            if (_name.Text.Trim().Length == 0 || _wimPath.Text.Trim().Length == 0)
            {
                Ui.Warn(this, "Bitte Name und WIM-Pfad angeben.");
                return false;
            }
            var img = _original != null ? Json.Clone(_original) : new OsImage();
            img.Name = _name.Text.Trim();
            img.Description = _description.Text.Trim();
            img.WimPath = _wimPath.Text.Trim().TrimStart('\\', '/');
            img.ImageIndex = (int)_index.Value;
            img.ProductKey = _productKey.Text.Trim();
            img.ShowInPxeMenu = _showInMenu.Checked;
            var api = ConsoleSession.Api;
            if (string.IsNullOrEmpty(img.Id)) await api.CreateOsImageAsync(img);
            else await api.UpdateOsImageAsync(img);
            return true;
        }
    }

    /// <summary>OS-Deployment (Neuinstallation per PXE) anlegen/bearbeiten.</summary>
    internal class DeploymentEditDialog : DialogBase
    {
        private static readonly Regex ComputerNameRegex = new Regex("^[A-Za-z0-9-]{1,15}$");

        private class TzItem
        {
            public string Id;
            public string Display;

            public override string ToString()
            {
                return Display;
            }
        }

        private readonly OsDeployment _original;
        private readonly string _deviceId;
        private readonly TextBox _mac, _computerName, _adminUser, _adminPassword;
        private readonly ComboBox _image, _owner, _locale, _timeZone;
        private readonly CheckBox _installAgent;
        private readonly CheckedListBox _packages;
        private readonly List<Package> _packageList;

        /// <summary>Lädt Images, Benutzer, Pakete und Einstellungen und öffnet den Dialog. true = gespeichert.</summary>
        public static async Task<bool> ShowAsync(IWin32Window owner, OsDeployment deployment, bool isNew)
        {
            var api = ConsoleSession.Api;
            var imagesTask = api.GetOsImagesAsync();
            var usersTask = api.GetUsersAsync();
            var packagesTask = api.GetPackagesAsync();
            var settingsTask = api.GetSettingsAsync();
            await Task.WhenAll(imagesTask, usersTask, packagesTask, settingsTask);
            if (imagesTask.Result.Count == 0)
            {
                Ui.Warn(owner, "Es ist noch kein Betriebssystem-Image angelegt. Bitte zuerst unter „Betriebssystem-Images“ ein Image hinzufügen.");
                return false;
            }
            using (var dlg = new DeploymentEditDialog(deployment, isNew, imagesTask.Result, usersTask.Result, packagesTask.Result, settingsTask.Result))
            {
                return Ui.ShowModal(dlg, owner) == DialogResult.OK;
            }
        }

        private DeploymentEditDialog(OsDeployment deployment, bool isNew, List<OsImage> images, List<PortalUser> users,
            List<Package> packages, ServerSettings settings)
            : base(isNew ? "Neues OS-Deployment" : "OS-Deployment bearbeiten", 640, 680)
        {
            _original = isNew ? null : deployment;
            var d = deployment ?? new OsDeployment { InstallAgent = true };
            _deviceId = d.DeviceId;

            var warning = new Label
            {
                Text = "⚠  Achtung: Die Festplatte des Zielrechners wird beim nächsten PXE-Boot vollständig gelöscht!",
                AutoSize = false,
                Height = Dpi.S(42),
                Dock = DockStyle.None,
                Font = Theme.BoldFont,
                ForeColor = Color.White,
                BackColor = Theme.Error,
                TextAlign = ContentAlignment.MiddleLeft,
                Padding = Dpi.Pad(10, 0, 10, 0),
                Margin = Dpi.Pad(3, 3, 3, 10)
            };
            Fields.AddFull(warning);

            _mac = new TextBox { Text = d.MacAddress };
            Fields.AddField("MAC-Adresse: *", _mac);
            Fields.AddHint("MAC der Netzwerkkarte, über die der Rechner per PXE bootet (z.B. AA:BB:CC:DD:EE:FF).");
            _computerName = new TextBox { Text = d.ComputerName, MaxLength = 15, CharacterCasing = CharacterCasing.Upper };
            Fields.AddField("Computername: *", _computerName);

            _image = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList };
            foreach (var img in images.OrderBy(i => i.Name))
            {
                int idx = _image.Items.Add(img);
                if (img.Id == d.OsImageId) _image.SelectedIndex = idx;
            }
            if (_image.SelectedIndex < 0 && _image.Items.Count > 0) _image.SelectedIndex = 0;
            Fields.AddField("Image: *", _image);

            _owner = UserCombo.Create(users, d.OwnerUserName);
            Fields.AddField("Besitzer:", _owner);

            Fields.AddSection("Regionale Einstellungen");
            _locale = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown };
            _locale.Items.AddRange(new object[] { "de-DE", "de-AT", "de-CH", "en-US", "en-GB", "fr-FR", "it-IT", "es-ES", "nl-NL", "pl-PL" });
            _locale.Text = !string.IsNullOrEmpty(d.Locale) ? d.Locale : (settings.DefaultLocale ?? "de-DE");
            Fields.AddField("Gebietsschema:", _locale);

            _timeZone = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, DropDownWidth = Dpi.S(420) };
            string tz = !string.IsNullOrEmpty(d.TimeZone) ? d.TimeZone : (settings.DefaultTimeZone ?? "W. Europe Standard Time");
            try
            {
                foreach (var z in TimeZoneInfo.GetSystemTimeZones())
                {
                    int idx = _timeZone.Items.Add(new TzItem { Id = z.Id, Display = z.DisplayName + "  [" + z.Id + "]" });
                    if (z.Id == tz) _timeZone.SelectedIndex = idx;
                }
            }
            catch
            {
                // Zeitzonenliste nicht verfügbar
            }
            if (_timeZone.SelectedIndex < 0)
                _timeZone.SelectedIndex = _timeZone.Items.Add(new TzItem { Id = tz, Display = tz });
            Fields.AddField("Zeitzone:", _timeZone);

            Fields.AddSection("Lokales Administratorkonto");
            _adminUser = new TextBox { Text = d.LocalAdminUser };
            Fields.AddField("Benutzername:", _adminUser);
            _adminPassword = new TextBox { Text = d.LocalAdminPassword, UseSystemPasswordChar = true };
            Fields.AddField("Passwort:", _adminPassword);
            Fields.AddHint("Leer = Standard aus den Server-Einstellungen (" + (settings.DefaultLocalAdminUser ?? "Admin") + "). " +
                           "Das Passwort steht im Klartext in der unattend.xml.");

            Fields.AddSection("Nach der Installation");
            _installAgent = new CheckBox { Text = "Bente24-Agent installieren (erforderlich für Softwarepakete)", Checked = d.InstallAgent };
            Fields.AddCheck(_installAgent);
            _packageList = packages.OrderBy(p => p.Name).ToList();
            _packages = new CheckedListBox { CheckOnClick = true, Height = Dpi.S(130), IntegralHeight = false };
            var selected = new HashSet<string>(d.PackageIds ?? new List<string>());
            foreach (var p in _packageList) _packages.Items.Add(p.ToString(), selected.Contains(p.Id));
            Fields.AddField("Pakete installieren:", _packages);
            _installAgent.CheckedChanged += (s, e) => _packages.Enabled = _installAgent.Checked;
            _packages.Enabled = _installAgent.Checked;

            if (_original != null && _original.Status != DeploymentStatus.Pending)
                Fields.AddFull(Theme.HintLabel("Status: " + Texts.Of(_original.Status) +
                                               ". Über „Zurücksetzen“ in der Liste kann das Deployment erneut ausgeführt werden."));

            OkButton.Text = "Speichern";
        }

        protected override async Task<bool> OnOkAsync()
        {
            var mac = MacAddress.Normalize(_mac.Text);
            if (mac == null)
            {
                Ui.Warn(this, "Bitte eine gültige MAC-Adresse angeben (z.B. AA:BB:CC:DD:EE:FF).");
                return false;
            }
            var name = _computerName.Text.Trim();
            if (!ComputerNameRegex.IsMatch(name) || name.All(char.IsDigit))
            {
                Ui.Warn(this, "Der Computername muss 1–15 Zeichen lang sein, darf nur A–Z, 0–9 und „-“ enthalten und nicht nur aus Ziffern bestehen.");
                return false;
            }
            var image = _image.SelectedItem as OsImage;
            if (image == null)
            {
                Ui.Warn(this, "Bitte ein Image auswählen.");
                return false;
            }

            if (!Ui.Confirm(this, "Beim nächsten PXE-Boot des Rechners mit der MAC-Adresse " + mac + " wird die Festplatte vollständig GELÖSCHT " +
                                  "und „" + image.Name + "“ als „" + name.ToUpperInvariant() + "“ installiert.\n\nFortfahren?", true))
                return false;

            var d = _original != null ? Json.Clone(_original) : new OsDeployment { DeviceId = _deviceId };
            d.MacAddress = mac;
            d.ComputerName = name.ToUpperInvariant();
            d.OsImageId = image.Id;
            d.OsImageName = image.Name;
            d.OwnerUserName = UserCombo.Get(_owner);
            d.Locale = _locale.Text.Trim();
            var tz = _timeZone.SelectedItem as TzItem;
            d.TimeZone = tz != null ? tz.Id : null;
            d.LocalAdminUser = _adminUser.Text.Trim();
            d.LocalAdminPassword = _adminPassword.Text;
            d.InstallAgent = _installAgent.Checked;
            d.PackageIds = new List<string>();
            if (_installAgent.Checked)
            {
                for (int i = 0; i < _packages.Items.Count; i++)
                    if (_packages.GetItemChecked(i)) d.PackageIds.Add(_packageList[i].Id);
            }

            var api = ConsoleSession.Api;
            if (string.IsNullOrEmpty(d.Id)) await api.CreateDeploymentAsync(d);
            else await api.UpdateDeploymentAsync(d);
            return true;
        }
    }
}
