using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Contracts;
using Bente24.Shared.Models;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole.Dialogs
{
    // =====================================================================
    // Bibi Endpoint Protection – Festplattenverschlüsselung (BitLocker)
    // =====================================================================

    /// <summary>Anzeige-Hilfen für den Verschlüsselungszustand eines Geräts (null-sicher).</summary>
    internal static class EncryptionUi
    {
        public static VolumeEncryptionInfo OsVolume(Device d)
        {
            if (d == null || d.Encryption == null || d.Encryption.Volumes == null) return null;
            return d.Encryption.Volumes.FirstOrDefault(v => v != null && v.Kind == VolumeKind.OperatingSystem);
        }

        public static bool HasPin(VolumeEncryptionInfo v)
        {
            return v != null && v.KeyProtectors != null &&
                   v.KeyProtectors.Any(p => string.Equals(p, "TpmPin", StringComparison.OrdinalIgnoreCase) ||
                                            string.Equals(p, "TpmPinStartupKey", StringComparison.OrdinalIgnoreCase));
        }

        public static EncryptionCompliance Compliance(Device d)
        {
            if (d == null || d.Encryption == null) return EncryptionCompliance.Unknown;
            return d.Encryption.Compliance;
        }

        /// <summary>Kurztext für Tabellen, z.B. "Wird verschlüsselt (42 %)" oder "Ausgenommen".</summary>
        public static string Summary(Device d)
        {
            if (d == null) return "";
            if (d.EncryptionExempt) return "Ausgenommen";
            if (d.Encryption == null) return "Keine Daten";
            var c = d.Encryption.Compliance;
            var text = Texts.Of(c);
            if (c == EncryptionCompliance.InProgress)
            {
                var os = OsVolume(d);
                if (os != null) text += " (" + os.EncryptionPercentage + " %)";
            }
            return text;
        }

        public static Color? SummaryColor(Device d)
        {
            if (d == null || d.EncryptionExempt || d.Encryption == null) return Theme.Neutral;
            return Texts.ColorOf(d.Encryption.Compliance);
        }

        public static string Progress(Device d)
        {
            var os = OsVolume(d);
            if (os == null) return "";
            switch (os.ConversionStatus)
            {
                case VolumeConversionStatus.FullyEncrypted: return "100 %";
                case VolumeConversionStatus.FullyDecrypted: return "0 %";
                default: return os.EncryptionPercentage + " %";
            }
        }

        public static string OsProtection(Device d)
        {
            var os = OsVolume(d);
            if (os == null) return "";
            return Texts.Of(os.ConversionStatus) + (os.ProtectionOn ? ", Schutz an" : ", Schutz aus");
        }

        public static string Pin(Device d)
        {
            var os = OsVolume(d);
            if (os == null) return "";
            var text = HasPin(os) ? "Ja" : "Nein";
            if (d.Encryption != null && d.Encryption.PinChangePending) text += " (Änderung ausstehend)";
            return text;
        }

        public static string Tpm(DeviceEncryptionStatus s)
        {
            if (s == null) return "";
            if (!s.TpmPresent) return "Nicht vorhanden";
            var text = s.TpmReady ? "Bereit" : "Nicht bereit";
            if (!string.IsNullOrEmpty(s.TpmVersion)) text += " (" + s.TpmVersion + ")";
            return text;
        }

        public static int RecoveryKeyCount(Device d)
        {
            if (d == null || d.Encryption == null || d.Encryption.Volumes == null) return 0;
            return d.Encryption.Volumes.Where(v => v != null && v.RecoveryProtectorIds != null)
                .Sum(v => v.RecoveryProtectorIds.Count);
        }

        // ---------------- Bibi PBA (Pilot) ----------------

        public static PbaStatus PbaOf(Device d)
        {
            return d == null || d.Encryption == null ? null : d.Encryption.Pba;
        }

        /// <summary>Kurztext zum PBA-Zustand: "Aktiv", "Aktivierung beim nächsten Neustart", "Nicht aktiv: …", "Nicht unterstützt: …" oder "–".</summary>
        public static string PbaState(Device d)
        {
            if (d == null || !d.PbaEnabled) return "–";
            var p = PbaOf(d);
            if (p == null) return "Freigeschaltet – noch keine Meldung";
            if (p.IsActive && !p.AwaitingReboot) return "Aktiv";
            if (p.AwaitingReboot) return "Aktivierung beim nächsten Neustart";
            if (!p.Supported)
                return "Nicht unterstützt" + (string.IsNullOrEmpty(p.UnsupportedReason) ? "" : ": " + p.UnsupportedReason);
            var reason = !string.IsNullOrEmpty(p.LastError) ? p.LastError : PbaMissingStep(p);
            return "Nicht aktiv" + (string.IsNullOrEmpty(reason) ? "" : ": " + reason);
        }

        private static string PbaMissingStep(PbaStatus p)
        {
            if (!p.Installed) return "nicht installiert";
            if (!p.BootEntryFirst) return "Booteintrag nicht an erster Stelle";
            if (!p.ProtectorBound) return "TPM-Schutz nicht an PBA gebunden";
            return null;
        }

        public static Color? PbaStateColor(Device d)
        {
            if (d == null || !d.PbaEnabled) return Theme.Neutral;
            var p = PbaOf(d);
            if (p == null) return Theme.Neutral;
            if (p.IsActive && !p.AwaitingReboot) return Theme.Ok;
            if (p.AwaitingReboot) return Theme.Info;
            if (!p.Supported) return Theme.Error;
            return Theme.Warn;
        }

        public static bool IsNonCompliant(Device d)
        {
            if (d == null || d.EncryptionExempt || d.Encryption == null) return false;
            var c = d.Encryption.Compliance;
            return c != EncryptionCompliance.Compliant && c != EncryptionCompliance.NotApplicable &&
                   c != EncryptionCompliance.InProgress && c != EncryptionCompliance.Unknown;
        }

        /// <summary>Normalisiert eine eingegebene Schlüssel-ID: Klammern/Leerzeichen weg, Großbuchstaben.</summary>
        public static string NormalizeKeyId(string input)
        {
            if (input == null) return "";
            var sb = new StringBuilder();
            foreach (var ch in input.Trim())
            {
                if (ch == '{' || ch == '}' || char.IsWhiteSpace(ch)) continue;
                sb.Append(char.ToUpperInvariant(ch));
            }
            return sb.ToString();
        }

        public static int HexDigits(string keyId)
        {
            return (keyId ?? "").Count(Uri.IsHexDigit);
        }
    }

    /// <summary>Gemeinsame Verschlüsselungs-Aktionen für Geräte-, Verschlüsselungsbereich und Gerätedetails.</summary>
    internal static class EncryptionActions
    {
        private static async Task<bool> RotatesAfterUseAsync()
        {
            try
            {
                var s = await ConsoleSession.Api.GetSettingsAsync();
                return s == null || s.Encryption == null || s.Encryption.RotateRecoveryKeyAfterUse;
            }
            catch
            {
                return true;
            }
        }

        /// <summary>Zeigt die Wiederherstellungsschlüssel eines Geräts (nach Bestätigung, wird protokolliert).</summary>
        public static async Task<bool> ShowKeysAsync(IWin32Window owner, string deviceId, string deviceName)
        {
            if (string.IsNullOrEmpty(deviceId)) return false;
            bool rotate = await RotatesAfterUseAsync();
            if (!Ui.Confirm(owner,
                    "Wiederherstellungsschlüssel für „" + deviceName + "“ anzeigen?\n\n" +
                    "Der Abruf wird mit Ihrem Benutzernamen im Audit-Protokoll festgehalten." +
                    (rotate
                        ? "\n\nGemäß Richtlinie wird ein angezeigter Schlüssel anschließend automatisch durch einen neuen ersetzt, " +
                          "sobald das Gerät online ist. Der angezeigte Schlüssel funktioniert bis dahin weiterhin."
                        : ""),
                    true))
                return false;

            var keys = await ConsoleSession.Api.GetRecoveryKeysAsync(deviceId, true) ?? new List<RecoveryKeyInfo>();
            if (keys.Count == 0)
            {
                Ui.Info(owner, "Für dieses Gerät sind auf dem Server keine Wiederherstellungsschlüssel gesichert.");
                return true;
            }
            var active = keys.Where(k => k.IsActive).ToList();
            var shown = active.Count > 0 ? active : keys;
            using (var dlg = new RecoveryKeyViewDialog("Wiederherstellungsschlüssel – " + deviceName, shown,
                active.Count == 0 ? "Hinweis: Es ist kein aktiver Schlüssel gesichert – angezeigt werden ersetzte (ältere) Schlüssel." : null))
                Ui.ShowModal(dlg, owner);
            return true;
        }

        public static async Task<bool> RotateAsync(IWin32Window owner, IList<Device> devices)
        {
            if (devices == null || devices.Count == 0) return false;
            if (!Ui.Confirm(owner,
                    "Wiederherstellungsschlüssel für " + Names(devices) + " ersetzen?\n\n" +
                    "Der Agent erzeugt beim nächsten Kontakt einen neuen Schlüssel, sichert ihn auf dem Server " +
                    "und löscht erst danach den alten Schlüssel auf dem Gerät."))
                return false;
            foreach (var d in devices) await ConsoleSession.Api.RotateRecoveryKeyAsync(d.Id);
            return true;
        }

        public static async Task<bool> SuspendAsync(IWin32Window owner, IList<Device> devices)
        {
            if (devices == null || devices.Count == 0) return false;
            if (!Ui.Confirm(owner,
                    "BitLocker auf dem Systemlaufwerk von " + Names(devices) + " für EINEN Neustart anhalten?\n\n" +
                    "Verwenden Sie dies vor BIOS-/UEFI-Firmware-Updates, Änderungen an Secure Boot oder am Startvorgang – " +
                    "sonst verlangt das Gerät danach den Wiederherstellungsschlüssel.\n\n" +
                    "Bis zum nächsten Neustart ist der Schutz aus (der Schlüssel liegt unverschlüsselt auf dem Datenträger). " +
                    "Nach dem Neustart aktiviert Windows den Schutz automatisch wieder.", true))
                return false;
            foreach (var d in devices) await ConsoleSession.Api.SuspendEncryptionAsync(d.Id);
            return true;
        }

        /// <summary>Setzt oder entfernt die Ausnahme; Besitzer und Notizen bleiben erhalten.</summary>
        public static async Task<bool> SetExemptAsync(IWin32Window owner, IList<Device> devices, bool exempt)
        {
            var targets = (devices ?? new List<Device>()).Where(d => d.EncryptionExempt != exempt).ToList();
            if (targets.Count == 0) return false;
            var msg = exempt
                ? Names(targets) + " von der Verschlüsselungsrichtlinie ausnehmen?\n\n" +
                  "Ausgenommene Geräte werden nicht (weiter) verschlüsselt. Bereits verschlüsselte Laufwerke bleiben verschlüsselt – " +
                  "es wird nichts entschlüsselt."
                : "Ausnahme für " + Names(targets) + " aufheben?\n\nDie Geräte werden danach gemäß Richtlinie verschlüsselt.";
            if (!Ui.Confirm(owner, msg, exempt)) return false;
            foreach (var d in targets)
            {
                // aktuellen Stand holen, damit Besitzer/Notizen sicher erhalten bleiben
                var current = await ConsoleSession.Api.GetDeviceAsync(d.Id) ?? d;
                await ConsoleSession.Api.UpdateDeviceAsync(d.Id, new DeviceUpdateRequest
                {
                    OwnerUserName = current.OwnerUserName,
                    Notes = current.Notes,
                    EncryptionExempt = exempt
                });
            }
            return true;
        }

        /// <summary>Schaltet die Bibi PBA (Pilot) für Geräte ein oder aus; Besitzer, Notizen und Ausnahme bleiben erhalten.</summary>
        public static async Task<bool> SetPbaAsync(IWin32Window owner, IList<Device> devices, bool enable)
        {
            var targets = (devices ?? new List<Device>()).Where(d => d.PbaEnabled != enable).ToList();
            if (targets.Count == 0) return false;
            string msg;
            if (enable)
            {
                msg = "Bibi PBA (Pilot) für " + Names(targets) + " aktivieren?\n\n" +
                      "Voraussetzungen:\n" +
                      "  • UEFI-Firmware, Secure Boot AUS (die PBA ist nicht von Microsoft signiert)\n" +
                      "  • BitLocker auf dem Systemlaufwerk aktiv, Wiederherstellungsschlüssel gesichert\n" +
                      "  • Der Besitzer des Geräts muss sich mindestens einmal im Self-Service-Portal angemeldet haben " +
                      "(dabei wird sein PBA-Kennwort hinterlegt)\n\n" +
                      "Was passiert:\n" +
                      "  • Der Agent installiert die PBA auf der EFI-Systempartition und setzt sie an die erste Stelle der Bootreihenfolge.\n" +
                      "  • BitLocker wird einmalig für einen Neustart angehalten; danach ist der TPM-Schutz an die PBA gebunden.\n" +
                      "  • Ab dann meldet sich der Benutzer vor dem Windows-Start mit seinem Windows-Benutzernamen und Passwort an. " +
                      "Die BitLocker-PIN entfällt.\n\n" +
                      "Risiko: Bei Problemen (z.B. Secure Boot wieder eingeschaltet, geänderte Bootreihenfolge) erscheint der " +
                      "BitLocker-Wiederherstellungsbildschirm. Der Schlüssel ist im Portal bzw. hier in der Konsole abrufbar.\n\n" +
                      "Nur auf Testgeräten verwenden.";
            }
            else
            {
                msg = "Bibi PBA für " + Names(targets) + " deaktivieren?\n\n" +
                      "Der Agent entfernt die PBA und den Booteintrag und bindet den TPM-Schutz wieder an das Standardprofil. " +
                      "BitLocker wird dafür einmalig für einen Neustart angehalten.\n\n" +
                      "Ist laut Richtlinie eine PIN erforderlich, muss der Benutzer anschließend im Portal wieder eine BitLocker-PIN festlegen.";
            }
            if (!Ui.Confirm(owner, msg, true)) return false;
            foreach (var d in targets)
            {
                var current = await ConsoleSession.Api.GetDeviceAsync(d.Id) ?? d;
                await ConsoleSession.Api.UpdateDeviceAsync(d.Id, new DeviceUpdateRequest
                {
                    OwnerUserName = current.OwnerUserName,
                    Notes = current.Notes,
                    PbaEnabled = enable
                });
            }
            return true;
        }

        /// <summary>Helpdesk: Schlüssel per Key-ID suchen und anzeigen.</summary>
        public static void Search(IWin32Window owner)
        {
            using (var dlg = new RecoveryKeySearchDialog())
            {
                if (Ui.ShowModal(dlg, owner) != DialogResult.OK) return;
                var found = dlg.Result ?? new List<RecoveryKeyInfo>();
                if (found.Count == 0)
                {
                    Ui.Info(owner, "Kein gesicherter Wiederherstellungsschlüssel mit dieser Schlüssel-ID gefunden.\n\n" +
                                   "Bitte die ID vom BitLocker-Wiederherstellungsbildschirm prüfen (mindestens die ersten 8 Zeichen).");
                    return;
                }
                using (var view = new RecoveryKeyViewDialog("Gefundene Wiederherstellungsschlüssel", found,
                    found.Count > 1 ? "Mehrere Treffer – bitte Gerät und Laufwerk mit dem Anrufer abgleichen." : null))
                    Ui.ShowModal(view, owner);
            }
        }

        private static string Names(IList<Device> devices)
        {
            if (devices.Count == 1) return "„" + devices[0].Hostname + "“";
            return devices.Count + " Geräte (" + string.Join(", ", devices.Take(5).Select(d => d.Hostname)) +
                   (devices.Count > 5 ? ", …" : "") + ")";
        }
    }

    /// <summary>Zeigt Wiederherstellungskennwörter groß und vorlesbar mit Kopieren-Schaltflächen.</summary>
    internal class RecoveryKeyViewDialog : Form
    {
        public RecoveryKeyViewDialog(string title, IList<RecoveryKeyInfo> keys, string note)
        {
            Theme.ApplyForm(this);
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            MinimizeBox = false;
            Size = Dpi.Size(880, 540);
            MinimumSize = Dpi.Size(640, 360);

            var list = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = Dpi.Pad(12, 4, 12, 8), BackColor = Color.White };

            var text = (note != null ? note + "\n" : "") +
                       "Schlüssel nur an berechtigte Personen weitergeben. Die Schlüssel-ID (erste 8 Zeichen) muss mit der Anzeige auf dem Gerät übereinstimmen.";
            var header = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = Theme.Font.Height * (note != null ? 3 : 2) + Dpi.S(14),
                Padding = Dpi.Pad(12, 8, 12, 0),
                ForeColor = Theme.Warn,
                BackColor = Color.White,
                Text = text
            };

            // Dock=Top: zuletzt hinzugefügte Blöcke liegen oben → in umgekehrter Reihenfolge hinzufügen
            var ordered = (keys ?? new List<RecoveryKeyInfo>())
                .OrderByDescending(k => k.IsActive).ThenByDescending(k => k.CreatedUtc).ToList();
            for (int i = ordered.Count - 1; i >= 0; i--)
            {
                list.Controls.Add(new Panel { Dock = DockStyle.Top, Height = Dpi.S(10), BackColor = Color.White });
                list.Controls.Add(KeyBlock(ordered[i]));
            }

            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, AutoSize = true, Padding = Dpi.Pad(8), BackColor = Theme.NavBack };
            var close = new Button { Text = "Schließen", DialogResult = DialogResult.Cancel, MinimumSize = Dpi.Size(90, 28), AutoSize = true };
            buttons.Controls.Add(close);

            Controls.Add(list);
            Controls.Add(header);
            Controls.Add(buttons);
            CancelButton = close;
        }

        private static Control KeyBlock(RecoveryKeyInfo k)
        {
            var block = new Panel
            {
                Dock = DockStyle.Top,
                Padding = Dpi.Pad(12, 8, 12, 8),
                BackColor = k.IsActive ? Color.FromArgb(246, 250, 255) : Color.FromArgb(248, 249, 250)
            };
            int height = block.Padding.Vertical;

            var title = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = false,
                Height = Theme.BoldFont.Height + Dpi.S(6),
                Font = Theme.BoldFont,
                ForeColor = k.IsActive ? Color.Black : Theme.Neutral,
                Text = (string.IsNullOrEmpty(k.DeviceName) ? "" : k.DeviceName + " – ") +
                       "Laufwerk " + (string.IsNullOrEmpty(k.MountPoint) ? "?" : k.MountPoint) +
                       (k.IsActive ? "  (aktiv)" : "  (ersetzt am " + Format.Local(k.RetiredUtc) + ")")
            };

            var idBox = ReadOnlyBox("Schlüssel-ID:  " + (k.KeyId ?? ""), Theme.MonoFont);
            var hasPassword = !string.IsNullOrEmpty(k.RecoveryPassword);
            var pwBox = ReadOnlyBox(hasPassword ? k.RecoveryPassword : "(Kennwort nicht übermittelt)", hasPassword ? Theme.KeyFont : Theme.Font);
            pwBox.ForeColor = k.IsActive ? Color.Black : Theme.Neutral;

            var info = "Gesichert am " + Format.Local(k.CreatedUtc);
            if (k.LastViewedUtc.HasValue) info += " · zuletzt angezeigt " + Format.Local(k.LastViewedUtc) + " von " + k.LastViewedBy;
            var footer = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Dpi.S(34), FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = block.BackColor };
            if (hasPassword)
            {
                var copy = new Button { Text = "Kennwort kopieren", AutoSize = true, MinimumSize = Dpi.Size(0, 26), Margin = Dpi.Pad(0, 4, 10, 0) };
                copy.Click += (s, e) => Clipboard.SetText(k.RecoveryPassword);
                footer.Controls.Add(copy);
            }
            footer.Controls.Add(new Label { Text = info, AutoSize = true, ForeColor = Theme.Muted, Margin = Dpi.Pad(0, 9, 0, 0) });

            // von unten nach oben hinzufügen (Dock=Top)
            block.Controls.Add(footer);
            block.Controls.Add(pwBox);
            block.Controls.Add(idBox);
            block.Controls.Add(title);
            height += title.Height + idBox.Height + pwBox.Height + footer.Height;
            block.Height = height;
            return block;
        }

        private static TextBox ReadOnlyBox(string text, Font font)
        {
            var box = new TextBox
            {
                Text = text,
                ReadOnly = true,
                BorderStyle = BorderStyle.None,
                Font = font,
                Dock = DockStyle.Top,
                BackColor = Color.White,
                TabStop = true
            };
            // einzeilige TextBox: Höhe aus der Schrift + etwas Luft
            box.Multiline = true;
            box.WordWrap = false;
            box.Height = font.Height + Dpi.S(8);
            return box;
        }
    }

    /// <summary>Helpdesk-Suche: Schlüssel-ID (vom blauen BitLocker-Bildschirm) + Grund.</summary>
    internal class RecoveryKeySearchDialog : DialogBase
    {
        private readonly TextBox _keyId;
        private readonly TextBox _reason;

        public List<RecoveryKeyInfo> Result { get; private set; }

        public RecoveryKeySearchDialog() : base("Wiederherstellungsschlüssel suchen", 560, 320)
        {
            _keyId = new TextBox { Font = Theme.MonoFont, CharacterCasing = CharacterCasing.Upper };
            Fields.AddField("Schlüssel-ID:", _keyId);
            Fields.AddHint("Mindestens die ersten 8 Zeichen der Schlüssel-ID, die der blaue BitLocker-Wiederherstellungsbildschirm " +
                           "auf dem Gerät anzeigt (z.B. „1A2B3C4D“).");
            _reason = MultiLine(70);
            Fields.AddField("Grund:", _reason);
            Fields.AddHint("Pflichtfeld – wird zusammen mit Ihrem Benutzernamen im Audit-Protokoll gespeichert " +
                           "(z.B. „Anruf Max Muster, PIN vergessen“).");
            OkButton.Text = "Suchen";
            Shown += (s, e) => _keyId.Focus();
        }

        protected override async Task<bool> OnOkAsync()
        {
            var keyId = EncryptionUi.NormalizeKeyId(_keyId.Text);
            if (EncryptionUi.HexDigits(keyId) < 8 || keyId.Any(c => !Uri.IsHexDigit(c) && c != '-'))
            {
                Ui.Warn(this, "Bitte eine gültige Schlüssel-ID mit mindestens 8 Hex-Zeichen (0–9, A–F) eingeben.");
                _keyId.Focus();
                return false;
            }
            if (string.IsNullOrWhiteSpace(_reason.Text))
            {
                Ui.Warn(this, "Bitte einen Grund für den Abruf angeben.");
                _reason.Focus();
                return false;
            }
            Result = await ConsoleSession.Api.SearchRecoveryKeysAsync(keyId, _reason.Text.Trim()) ?? new List<RecoveryKeyInfo>();
            return true;
        }
    }
}
