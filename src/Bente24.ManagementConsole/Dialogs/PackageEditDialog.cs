using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Dialogs
{
    /// <summary>Softwarepaket anlegen/bearbeiten inkl. Datei-Upload.</summary>
    internal class PackageEditDialog : Form
    {
        private readonly Package _original;
        private string _selectedFile;

        // Allgemein
        private readonly TextBox _name, _version, _publisher, _description, _iconUrl;
        private readonly ComboBox _category;
        private readonly PictureBox _iconPreview;

        // Installation
        private readonly ComboBox _type;
        private readonly Label _typeHint;
        private readonly TextBox _fileInfo, _sourceUrl, _pmId, _installArgs, _uninstall, _script, _exitCodes;
        private readonly NumericUpDown _timeout;
        private readonly FieldRow _rowFile, _rowSourceUrl, _rowPmId, _rowArgs, _rowScript;
        private readonly Label _argsHint;

        // Erkennung
        private readonly ComboBox _detType;
        private readonly TextBox _detValue;
        private readonly Label _detHint;

        // Self-Service
        private readonly CheckBox _inCatalog, _requiresApproval;

        private readonly Button _ok, _cancel;
        private readonly ProgressBar _progress;
        private readonly Label _progressLabel;

        public Package SavedPackage { get; private set; }

        public PackageEditDialog(Package package, string[] categories)
        {
            _original = package;
            var p = package ?? new Package { InstallerType = InstallerType.Msi, InCatalog = true };

            Theme.ApplyForm(this);
            Text = package == null ? "Neues Softwarepaket" : "Softwarepaket bearbeiten – " + package;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = Dpi.Size(760, 620);
            MinimumSize = Dpi.Size(620, 500);

            var tabs = new TabControl { Dock = DockStyle.Fill, Padding = Dpi.Pt(12, 5) };

            // ------------------------------------------------ Allgemein
            var general = new FieldTable();
            _name = new TextBox { Text = p.Name };
            _version = new TextBox { Text = p.Version };
            _publisher = new TextBox { Text = p.Publisher };
            _category = new ComboBox { DropDownStyle = ComboBoxStyle.DropDown, Text = p.Category };
            _category.Items.AddRange(categories.Cast<object>().ToArray());
            _category.Text = p.Category ?? "";
            _description = DialogBaseHelpers.MultiLine(100);
            _description.Text = p.Description;
            general.AddField("Name: *", _name);
            general.AddField("Version:", _version);
            general.AddField("Hersteller:", _publisher);
            general.AddField("Kategorie:", _category);
            general.AddField("Beschreibung:", _description);

            _iconUrl = new TextBox { Text = p.IconUrl };
            general.AddField("Icon-URL:", _iconUrl);
            var iconRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
            _iconPreview = new PictureBox { Size = Dpi.Size(64, 64), SizeMode = PictureBoxSizeMode.Zoom, BorderStyle = BorderStyle.FixedSingle, BackColor = Color.White };
            var pickIcon = new Button { Text = "Icon wählen…", AutoSize = true, Margin = Dpi.Pad(10, 18, 3, 3) };
            var clearIcon = new Button { Text = "Entfernen", AutoSize = true, Margin = Dpi.Pad(3, 18, 3, 3) };
            pickIcon.Click += (s, e) => PickIcon();
            clearIcon.Click += (s, e) => { _iconUrl.Text = ""; };
            iconRow.Controls.Add(_iconPreview);
            iconRow.Controls.Add(pickIcon);
            iconRow.Controls.Add(clearIcon);
            general.AddField("Vorschau:", iconRow).Control.Anchor = AnchorStyles.Left | AnchorStyles.Top;
            general.AddHint("PNG/ICO/JPG wird auf 64×64 Pixel verkleinert und direkt im Paket gespeichert (data:-URI).");
            _iconUrl.TextChanged += (s, e) => UpdateIconPreview();
            AddTab(tabs, "Allgemein", general);

            // ------------------------------------------------ Installation
            var inst = new FieldTable();
            _type = EnumCombo.Create(p.InstallerType);
            inst.AddField("Installationstyp:", _type);
            _typeHint = inst.AddHint("");

            var filePanel = new TableLayoutPanel { ColumnCount = 2, RowCount = 1, AutoSize = false, Height = Dpi.S(62), Margin = Dpi.Pad(0) };
            filePanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filePanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _fileInfo = new TextBox { ReadOnly = true, Multiline = true, Height = Dpi.S(54), BackColor = Color.FromArgb(248, 249, 250), Dock = DockStyle.Fill };
            var browse = new Button { Text = "Datei wählen…", AutoSize = true, Anchor = AnchorStyles.Top };
            browse.Click += (s, e) => BrowseFile();
            filePanel.Controls.Add(_fileInfo, 0, 0);
            filePanel.Controls.Add(browse, 1, 0);
            _rowFile = inst.AddField("Installationsdatei:", filePanel);

            _sourceUrl = new TextBox { Text = p.SourceUrl };
            _rowSourceUrl = inst.AddField("Alternativ Download-URL:", _sourceUrl);
            _pmId = new TextBox { Text = p.PackageManagerId };
            _rowPmId = inst.AddField("Paket-ID:", _pmId);
            _installArgs = new TextBox { Text = p.InstallArguments };
            _rowArgs = inst.AddField("Installationsparameter:", _installArgs);
            _argsHint = inst.AddHint("");
            _script = DialogBaseHelpers.MultiLine(150, true);
            _script.Text = p.ScriptContent;
            _rowScript = inst.AddField("Skript:", _script);
            _uninstall = new TextBox { Text = p.UninstallCommand };
            inst.AddField("Deinstallationsbefehl:", _uninstall);
            inst.AddHint("Leer = automatisch (MSI-ProductCode der Erkennungsregel, winget/choco uninstall oder UninstallString aus der Registry).");
            _exitCodes = new TextBox { Text = string.Join(", ", p.SuccessExitCodes ?? new List<int> { 0, 3010, 1641 }) };
            inst.AddField("Erfolgs-Exitcodes:", _exitCodes);
            _timeout = new NumericUpDown { Minimum = 1, Maximum = 1440, Value = Math.Max(1, Math.Min(1440, p.TimeoutMinutes)), Width = Dpi.S(80) };
            inst.AddField("Timeout (Minuten):", _timeout).Control.Anchor = AnchorStyles.Left;
            AddTab(tabs, "Installation", inst);

            // ------------------------------------------------ Erkennung
            var det = new FieldTable();
            det.AddFull(Theme.HintLabel("Die Erkennungsregel prüft vor der Installation, ob die Software bereits vorhanden ist, " +
                                        "und nach der Installation, ob sie erfolgreich war."));
            _detType = EnumCombo.Create(p.DetectionType);
            det.AddField("Erkennung:", _detType);
            _detValue = new TextBox { Text = p.DetectionValue };
            det.AddField("Wert:", _detValue);
            _detHint = det.AddHint("");
            AddTab(tabs, "Erkennung", det);

            // ------------------------------------------------ Self-Service
            var ss = new FieldTable();
            _inCatalog = new CheckBox { Text = "Im Self-Service-Webportal anzeigen", Checked = p.InCatalog };
            _requiresApproval = new CheckBox { Text = "Anfragen benötigen eine Genehmigung durch einen Administrator", Checked = p.RequiresApproval };
            ss.AddCheck(_inCatalog);
            ss.AddCheck(_requiresApproval);
            ss.AddHint("Ist in den Einstellungen „Katalog-Anfragen automatisch genehmigen“ deaktiviert, " +
                       "benötigen alle Self-Service-Anfragen eine Genehmigung.");
            AddTab(tabs, "Self-Service", ss);

            // ------------------------------------------------ Buttons
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = Dpi.Pad(8), BackColor = Theme.NavBack };
            _cancel = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            _ok = new Button { Text = "Speichern", MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            _progress = new ProgressBar { Width = Dpi.S(200), Visible = false, Margin = Dpi.Pad(3, 8, 8, 0) };
            _progressLabel = new Label { AutoSize = true, Margin = Dpi.Pad(3, 8, 3, 0), ForeColor = Theme.Muted };
            buttons.Controls.Add(_cancel);
            buttons.Controls.Add(_ok);
            buttons.Controls.Add(_progress);
            buttons.Controls.Add(_progressLabel);

            Controls.Add(tabs);
            Controls.Add(buttons);
            CancelButton = _cancel;

            _type.SelectedIndexChanged += (s, e) => UpdateTypeFields();
            _detType.SelectedIndexChanged += (s, e) => UpdateDetectionHint();
            _ok.Click += OkClicked;

            UpdateFileInfo();
            UpdateTypeFields();
            UpdateDetectionHint();
            UpdateIconPreview();
        }

        private static void AddTab(TabControl tabs, string title, Control content)
        {
            var page = new TabPage(title) { BackColor = Color.White };
            content.Dock = DockStyle.Fill;
            page.Controls.Add(content);
            tabs.TabPages.Add(page);
        }

        private InstallerType SelectedType
        {
            get { return EnumCombo.Get<InstallerType>(_type); }
        }

        // ---------------------------------------------------------------- Anzeige

        private void UpdateTypeFields()
        {
            var t = SelectedType;
            bool fileType = t == InstallerType.Msi || t == InstallerType.Exe || t == InstallerType.PowerShell;
            _rowFile.Visible = fileType;
            _rowSourceUrl.Visible = fileType;
            _rowPmId.Visible = t == InstallerType.Winget || t == InstallerType.Chocolatey;
            _rowScript.Visible = t == InstallerType.PowerShell;
            _rowArgs.Visible = t != InstallerType.PowerShell;
            _argsHint.Visible = t != InstallerType.PowerShell;

            switch (t)
            {
                case InstallerType.Msi:
                    _typeHint.Text = "Installation mit: msiexec /i \"datei.msi\" /qn /norestart [Parameter]. Datei hochladen oder Download-URL angeben.";
                    _argsHint.Text = "Werden an „/qn /norestart“ angehängt, z.B. ALLUSERS=1 INSTALLDIR=\"C:\\Tools\"";
                    break;
                case InstallerType.Exe:
                    _typeHint.Text = "Setup-Programm, das mit den angegebenen Silent-Parametern ausgeführt wird.";
                    _argsHint.Text = "Komplette Silent-Parameter, z.B. /S, /silent /norestart, /quiet oder /VERYSILENT /SUPPRESSMSGBOXES";
                    break;
                case InstallerType.Winget:
                    _typeHint.Text = "Installation über winget (keine Datei nötig). Paket-ID z.B. „Mozilla.Firefox“ oder „7zip.7zip“ (winget search …).";
                    _argsHint.Text = "Zusätzliche winget-Parameter, z.B. --override \"/S\" oder --version 1.2.3";
                    break;
                case InstallerType.Chocolatey:
                    _typeHint.Text = "Installation über Chocolatey (muss auf dem Client installiert sein). Paket-ID z.B. „googlechrome“.";
                    _argsHint.Text = "Zusätzliche choco-Parameter, z.B. --version=1.2.3 --params \"/NoDesktopIcon\"";
                    break;
                case InstallerType.PowerShell:
                    _typeHint.Text = "PowerShell-Skript, das als SYSTEM ausgeführt wird: entweder .ps1 hochladen oder Skript unten eingeben.";
                    break;
            }
            _pmId.Parent.PerformLayout();
        }

        private void UpdateDetectionHint()
        {
            switch (EnumCombo.Get<DetectionType>(_detType))
            {
                case DetectionType.None:
                    _detHint.Text = "Keine Prüfung: Erfolg wird nur über den Exitcode bestimmt.";
                    break;
                case DetectionType.MsiProductCode:
                    _detHint.Text = "MSI ProductCode, z.B. {23170F69-40C1-2702-2301-000001000000}. Wird bei MSI-Dateien automatisch ausgelesen.";
                    break;
                case DetectionType.RegistryKey:
                    _detHint.Text = "Registry-Pfad, optional mit Wertname: HKLM\\SOFTWARE\\Vendor\\App oder HKLM\\SOFTWARE\\Vendor\\App|Version";
                    break;
                case DetectionType.File:
                    _detHint.Text = "Dateipfad, Umgebungsvariablen erlaubt: %ProgramFiles%\\Mozilla Firefox\\firefox.exe";
                    break;
                case DetectionType.DisplayName:
                    _detHint.Text = "Teil des Anzeigenamens in „Programme und Features“ (Uninstall-Zweig der Registry), z.B. „Notepad++“.";
                    break;
            }
        }

        private void UpdateFileInfo()
        {
            if (_selectedFile != null)
            {
                long size = 0;
                try { size = new FileInfo(_selectedFile).Length; } catch { /* egal */ }
                _fileInfo.Text = "Neu: " + Path.GetFileName(_selectedFile) + " (" + Format.Bytes(size) + ")\r\n" +
                                 "Wird beim Speichern hochgeladen.";
            }
            else if (_original != null && _original.HasFile)
            {
                _fileInfo.Text = _original.FileName + " (" + Format.Bytes(_original.FileSize) + ")\r\nSHA256: " + _original.FileSha256;
            }
            else
            {
                _fileInfo.Text = "(keine Datei hochgeladen)";
            }
        }

        private void UpdateIconPreview()
        {
            var url = _iconUrl.Text.Trim();
            var old = _iconPreview.Image;
            _iconPreview.Image = null;
            if (old != null) old.Dispose();
            if (url.Length == 0) return;
            try
            {
                if (url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = url.IndexOf(',');
                    if (comma > 0)
                    {
                        var bytes = Convert.FromBase64String(url.Substring(comma + 1));
                        using (var ms = new MemoryStream(bytes))
                        using (var img = Image.FromStream(ms))
                            _iconPreview.Image = new Bitmap(img);
                    }
                }
                else if (url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    _iconPreview.LoadAsync(url);
                }
            }
            catch
            {
                // ungültiges Bild – keine Vorschau
            }
        }

        // ---------------------------------------------------------------- Datei / Icon

        private void BrowseFile()
        {
            using (var ofd = new OpenFileDialog())
            {
                var t = SelectedType;
                ofd.Title = "Installationsdatei wählen";
                ofd.Filter = t == InstallerType.Msi ? "Windows Installer (*.msi)|*.msi|Alle Dateien|*.*"
                    : t == InstallerType.PowerShell ? "PowerShell-Skript (*.ps1)|*.ps1|Alle Dateien|*.*"
                    : "Programme (*.exe;*.msi)|*.exe;*.msi|Alle Dateien|*.*";
                if (Ui.ShowModal(ofd, this) != DialogResult.OK) return;
                _selectedFile = ofd.FileName;
            }

            var ext = Path.GetExtension(_selectedFile).ToLowerInvariant();
            if (ext == ".msi")
            {
                if (SelectedType != InstallerType.Msi) EnumCombo.Select(_type, InstallerType.Msi);
                PrefillFromMsi(_selectedFile);
            }
            else if (ext == ".exe")
            {
                if (SelectedType == InstallerType.Msi) EnumCombo.Select(_type, InstallerType.Exe);
                PrefillFromExe(_selectedFile);
            }
            else if (ext == ".ps1")
            {
                EnumCombo.Select(_type, InstallerType.PowerShell);
                if (_name.Text.Trim().Length == 0) _name.Text = Path.GetFileNameWithoutExtension(_selectedFile);
            }
            UpdateFileInfo();
        }

        private void SetIfEmpty(TextBox box, string value)
        {
            if (box.Text.Trim().Length == 0 && !string.IsNullOrWhiteSpace(value)) box.Text = value.Trim();
        }

        private void PrefillFromExe(string path)
        {
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(path);
                SetIfEmpty(_name, fvi.ProductName);
                SetIfEmpty(_version, !string.IsNullOrWhiteSpace(fvi.ProductVersion) ? fvi.ProductVersion : fvi.FileVersion);
                SetIfEmpty(_publisher, fvi.CompanyName);
                SetIfEmpty(_description, fvi.FileDescription);
            }
            catch
            {
                // ignorieren
            }
            if (_name.Text.Trim().Length == 0) _name.Text = Path.GetFileNameWithoutExtension(path);
        }

        /// <summary>Liest Eigenschaften über die COM-Schnittstelle „WindowsInstaller.Installer“.</summary>
        private void PrefillFromMsi(string path)
        {
            object installer = null, db = null;
            try
            {
                var t = Type.GetTypeFromProgID("WindowsInstaller.Installer");
                if (t == null) return;
                installer = Activator.CreateInstance(t);
                db = t.InvokeMember("OpenDatabase", BindingFlags.InvokeMethod, null, installer, new object[] { path, 0 });
                var name = MsiProperty(db, "ProductName");
                var version = MsiProperty(db, "ProductVersion");
                var manufacturer = MsiProperty(db, "Manufacturer");
                var productCode = MsiProperty(db, "ProductCode");
                SetIfEmpty(_name, name);
                SetIfEmpty(_version, version);
                SetIfEmpty(_publisher, manufacturer);
                if (!string.IsNullOrEmpty(productCode) &&
                    (EnumCombo.Get<DetectionType>(_detType) == DetectionType.None || _detValue.Text.Trim().Length == 0 ||
                     EnumCombo.Get<DetectionType>(_detType) == DetectionType.MsiProductCode))
                {
                    EnumCombo.Select(_detType, DetectionType.MsiProductCode);
                    _detValue.Text = productCode;
                }
            }
            catch
            {
                // COM nicht verfügbar oder Datei unlesbar – Felder manuell ausfüllen
            }
            finally
            {
                if (db != null && Marshal.IsComObject(db)) Marshal.ReleaseComObject(db);
                if (installer != null && Marshal.IsComObject(installer)) Marshal.ReleaseComObject(installer);
            }
            if (_name.Text.Trim().Length == 0) _name.Text = Path.GetFileNameWithoutExtension(path);
        }

        private static string MsiProperty(object db, string property)
        {
            object view = null, record = null;
            try
            {
                view = db.GetType().InvokeMember("OpenView", BindingFlags.InvokeMethod, null, db,
                    new object[] { "SELECT `Value` FROM `Property` WHERE `Property`='" + property + "'" });
                view.GetType().InvokeMember("Execute", BindingFlags.InvokeMethod, null, view, null);
                record = view.GetType().InvokeMember("Fetch", BindingFlags.InvokeMethod, null, view, null);
                if (record == null) return null;
                return record.GetType().InvokeMember("StringData", BindingFlags.GetProperty, null, record, new object[] { 1 }) as string;
            }
            catch
            {
                return null;
            }
            finally
            {
                if (view != null)
                {
                    try { view.GetType().InvokeMember("Close", BindingFlags.InvokeMethod, null, view, null); } catch { /* egal */ }
                    if (Marshal.IsComObject(view)) Marshal.ReleaseComObject(view);
                }
                if (record != null && Marshal.IsComObject(record)) Marshal.ReleaseComObject(record);
            }
        }

        private void PickIcon()
        {
            using (var ofd = new OpenFileDialog { Title = "Icon wählen", Filter = "Bilder (*.png;*.ico;*.jpg;*.jpeg;*.gif;*.bmp)|*.png;*.ico;*.jpg;*.jpeg;*.gif;*.bmp" })
            {
                if (Ui.ShowModal(ofd, this) != DialogResult.OK) return;
                try
                {
                    Image src;
                    if (ofd.FileName.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using (var ico = new Icon(ofd.FileName, 64, 64)) src = ico.ToBitmap();
                    }
                    else
                    {
                        using (var fs = File.OpenRead(ofd.FileName))
                        using (var tmp = Image.FromStream(fs))
                            src = new Bitmap(tmp);
                    }
                    using (src)
                    using (var bmp = new Bitmap(64, 64, PixelFormat.Format32bppArgb))
                    {
                        using (var g = Graphics.FromImage(bmp))
                        {
                            g.Clear(Color.Transparent);
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
                            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                            float scale = Math.Min(64f / src.Width, 64f / src.Height);
                            int w = Math.Max(1, (int)(src.Width * scale));
                            int h = Math.Max(1, (int)(src.Height * scale));
                            g.DrawImage(src, (64 - w) / 2, (64 - h) / 2, w, h);
                        }
                        using (var ms = new MemoryStream())
                        {
                            bmp.Save(ms, ImageFormat.Png);
                            _iconUrl.Text = "data:image/png;base64," + Convert.ToBase64String(ms.ToArray());
                        }
                    }
                }
                catch (Exception ex)
                {
                    Ui.Error(this, "Das Bild konnte nicht geladen werden: " + ex.Message);
                }
            }
        }

        // ---------------------------------------------------------------- Speichern

        private bool TryBuild(out Package p)
        {
            p = _original != null ? Json.Clone(_original) : new Package();
            var t = SelectedType;

            if (_name.Text.Trim().Length == 0)
            {
                Ui.Warn(this, "Bitte einen Namen angeben.");
                return false;
            }

            var codes = new List<int>();
            foreach (var part in _exitCodes.Text.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int c;
                if (!int.TryParse(part.Trim(), out c))
                {
                    Ui.Warn(this, "Ungültiger Exitcode: " + part);
                    return false;
                }
                codes.Add(c);
            }
            if (codes.Count == 0) codes.Add(0);

            bool hasFile = _selectedFile != null || (_original != null && _original.HasFile);
            switch (t)
            {
                case InstallerType.Msi:
                case InstallerType.Exe:
                    if (!hasFile && _sourceUrl.Text.Trim().Length == 0)
                    {
                        Ui.Warn(this, "Bitte eine Installationsdatei wählen oder eine Download-URL angeben.");
                        return false;
                    }
                    break;
                case InstallerType.Winget:
                case InstallerType.Chocolatey:
                    if (_pmId.Text.Trim().Length == 0)
                    {
                        Ui.Warn(this, "Bitte die Paket-ID angeben.");
                        return false;
                    }
                    break;
                case InstallerType.PowerShell:
                    if (!hasFile && _script.Text.Trim().Length == 0 && _sourceUrl.Text.Trim().Length == 0)
                    {
                        Ui.Warn(this, "Bitte ein Skript eingeben oder eine .ps1-Datei wählen.");
                        return false;
                    }
                    break;
            }

            var det = EnumCombo.Get<DetectionType>(_detType);
            if (det != DetectionType.None && _detValue.Text.Trim().Length == 0)
            {
                Ui.Warn(this, "Bitte einen Wert für die Erkennungsregel angeben oder „Keine Erkennung“ wählen.");
                return false;
            }

            p.Name = _name.Text.Trim();
            p.Version = _version.Text.Trim();
            p.Publisher = _publisher.Text.Trim();
            p.Category = _category.Text.Trim();
            p.Description = _description.Text.Trim();
            p.IconUrl = _iconUrl.Text.Trim();
            p.InstallerType = t;
            p.SourceUrl = _sourceUrl.Text.Trim();
            p.PackageManagerId = _pmId.Text.Trim();
            p.InstallArguments = _installArgs.Text.Trim();
            p.UninstallCommand = _uninstall.Text.Trim();
            p.ScriptContent = t == InstallerType.PowerShell ? _script.Text : p.ScriptContent;
            p.SuccessExitCodes = codes;
            p.TimeoutMinutes = (int)_timeout.Value;
            p.DetectionType = det;
            p.DetectionValue = _detValue.Text.Trim();
            p.InCatalog = _inCatalog.Checked;
            p.RequiresApproval = _requiresApproval.Checked;
            return true;
        }

        private async void OkClicked(object sender, EventArgs e)
        {
            Package p;
            if (!TryBuild(out p)) return;

            _ok.Enabled = false;
            UseWaitCursor = true;
            try
            {
                var api = ConsoleSession.Api;
                var saved = string.IsNullOrEmpty(p.Id) ? await api.CreatePackageAsync(p) : await api.UpdatePackageAsync(p);
                SavedPackage = saved;

                if (_selectedFile != null)
                {
                    _cancel.Enabled = false;
                    _progress.Visible = true;
                    _progress.Value = 0;
                    _progressLabel.Text = "Lade hoch…";
                    var progress = new Progress<int>(pct =>
                    {
                        if (IsDisposed) return;
                        _progress.Value = Math.Max(0, Math.Min(100, pct));
                        _progressLabel.Text = "Lade hoch… " + pct + " %";
                    });
                    try
                    {
                        SavedPackage = await api.UploadPackageFileAsync(saved.Id, _selectedFile, progress);
                    }
                    catch (Exception ex)
                    {
                        // Paket ist gespeichert, nur der Upload schlug fehl
                        Ui.Error(this, "Das Paket wurde gespeichert, aber der Upload der Datei ist fehlgeschlagen:\n\n" + Ui.ErrorText(ex) +
                                       "\n\nSie können die Datei später über „Bearbeiten“ erneut hochladen.");
                    }
                }

                DialogResult = DialogResult.OK;
                Close();
            }
            catch (Exception ex)
            {
                Ui.Error(this, ex);
            }
            finally
            {
                if (!IsDisposed)
                {
                    UseWaitCursor = false;
                    _ok.Enabled = true;
                    _cancel.Enabled = true;
                    _progress.Visible = false;
                    _progressLabel.Text = "";
                }
            }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // während des Uploads nicht schließen
            if (!_cancel.Enabled && DialogResult != DialogResult.OK) e.Cancel = true;
            base.OnFormClosing(e);
        }
    }

    internal static class DialogBaseHelpers
    {
        public static TextBox MultiLine(int height, bool mono = false)
        {
            return new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                AcceptsTab = mono,
                ScrollBars = ScrollBars.Vertical,
                Height = Dpi.S(height),
                WordWrap = !mono,
                Font = mono ? Theme.MonoFont : Theme.Font
            };
        }
    }
}
