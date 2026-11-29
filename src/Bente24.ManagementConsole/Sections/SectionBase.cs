using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.Shared.Api;

namespace Bente24.ManagementConsole.Sections
{
    /// <summary>
    /// Basis aller Bereiche der Hauptansicht: Überschrift, ToolStrip mit Aktionen (+ Suchfeld) und Inhaltsbereich.
    /// </summary>
    internal abstract class SectionBase : UserControl
    {
        private readonly List<KeyValuePair<ToolStripItem, Func<bool>>> _conditional = new List<KeyValuePair<ToolStripItem, Func<bool>>>();
        private bool _loading;

        protected readonly ToolStrip Tools;
        protected readonly Panel Body;
        protected ToolStripTextBox FilterBox;
        private readonly Label _header;

        /// <summary>Statusmeldung für die Statusleiste.</summary>
        public event EventHandler<string> StatusMessage;

        /// <summary>Wird ausgelöst, wenn Daten verändert wurden (z.B. für Badge-Aktualisierung).</summary>
        public event EventHandler DataChanged;

        public DateTime? LastRefresh { get; private set; }

        public abstract string Title { get; }

        /// <summary>false = Bereich wird nicht automatisch aktualisiert (z.B. Einstellungen mit ungespeicherten Änderungen).</summary>
        public virtual bool AutoRefreshEnabled
        {
            get { return true; }
        }

        protected ManagementApiClient Api
        {
            get { return ConsoleSession.Api; }
        }

        protected SectionBase()
        {
            AutoScaleMode = AutoScaleMode.None;
            Dock = DockStyle.Fill;
            Font = Theme.Font;
            BackColor = Color.White;

            Body = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(12, 4, 12, 12), BackColor = Color.White };

            Tools = new ToolStrip();
            Theme.StyleToolStrip(Tools);

            _header = new Label
            {
                Dock = DockStyle.Top,
                Font = Theme.HeaderFont,
                ForeColor = Color.FromArgb(32, 33, 36),
                Height = Theme.HeaderFont.Height + Dpi.S(18),
                Padding = Dpi.Pad(12, 10, 0, 0),
                AutoSize = false
            };

            Controls.Add(Body);
            Controls.Add(Tools);
            Controls.Add(_header);

            AddButton("Aktualisieren", () => RefreshDataAsync(true));
            AddSeparator();
        }

        protected override void OnCreateControl()
        {
            base.OnCreateControl();
            _header.Text = Title;
        }

        // ---------------------------------------------------------------- Toolbar

        protected ToolStripButton AddButton(string text, Func<Task> action, Func<bool> enabledWhen = null)
        {
            var b = new ToolStripButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, Margin = Dpi.Pad(0, 1, 4, 2) };
            b.Click += async (s, e) => await RunAsync(action);
            Tools.Items.Add(b);
            if (enabledWhen != null) _conditional.Add(new KeyValuePair<ToolStripItem, Func<bool>>(b, enabledWhen));
            return b;
        }

        protected ToolStripDropDownButton AddDropDown(string text, Func<bool> enabledWhen = null)
        {
            var b = new ToolStripDropDownButton(text) { DisplayStyle = ToolStripItemDisplayStyle.Text, Margin = Dpi.Pad(0, 1, 4, 2) };
            Tools.Items.Add(b);
            if (enabledWhen != null) _conditional.Add(new KeyValuePair<ToolStripItem, Func<bool>>(b, enabledWhen));
            return b;
        }

        protected ToolStripMenuItem AddMenuItem(ToolStripDropDownButton parent, string text, Func<Task> action, Func<bool> enabledWhen = null)
        {
            var mi = new ToolStripMenuItem(text);
            mi.Click += async (s, e) => await RunAsync(action);
            parent.DropDownItems.Add(mi);
            if (enabledWhen != null) _conditional.Add(new KeyValuePair<ToolStripItem, Func<bool>>(mi, enabledWhen));
            return mi;
        }

        protected void AddSeparator()
        {
            Tools.Items.Add(new ToolStripSeparator());
        }

        /// <summary>Suchfeld rechts im ToolStrip.</summary>
        protected void AddFilterBox(Action<string> onChanged)
        {
            FilterBox = new ToolStripTextBox { Alignment = ToolStripItemAlignment.Right, AutoSize = false, Size = Dpi.Size(200, 23), BorderStyle = BorderStyle.FixedSingle };
            FilterBox.ToolTipText = "Filtern (alle Spalten)";
            var timer = new Timer { Interval = 250 };
            timer.Tick += (s, e) => { timer.Stop(); onChanged(FilterBox.Text); };
            FilterBox.TextChanged += (s, e) => { timer.Stop(); timer.Start(); };
            Tools.Items.Add(FilterBox);
            Tools.Items.Add(new ToolStripLabel("Suchen:") { Alignment = ToolStripItemAlignment.Right });
        }

        public void UpdateCommandStates()
        {
            foreach (var kv in _conditional)
            {
                bool enabled;
                try { enabled = kv.Value(); } catch { enabled = false; }
                kv.Key.Enabled = enabled;
            }
        }

        // ---------------------------------------------------------------- Laden / Aktionen

        /// <summary>Lädt die Daten des Bereichs vom Server.</summary>
        protected abstract Task LoadDataAsync();

        public async Task RefreshDataAsync(bool userInitiated)
        {
            if (_loading || Api == null) return;
            _loading = true;
            ConsoleSession.BeginBusy();
            try
            {
                await LoadDataAsync();
                LastRefresh = DateTime.Now;
                RaiseStatus(Title + " aktualisiert");
            }
            catch (Exception ex)
            {
                if (ConsoleSession.HandleUnauthorized(ex)) return;
                if (userInitiated) Ui.Error(FindForm(), ex);
                else RaiseStatus("Fehler beim Aktualisieren: " + Ui.ErrorText(ex));
            }
            finally
            {
                _loading = false;
                ConsoleSession.EndBusy();
                if (!IsDisposed) UpdateCommandStates();
            }
        }

        /// <summary>Führt eine Aktion aus (ToolStrip gesperrt, Fehler als Meldung).</summary>
        protected async Task RunAsync(Func<Task> action)
        {
            Tools.Enabled = false;
            ConsoleSession.BeginBusy();
            try
            {
                await action();
            }
            catch (Exception ex)
            {
                Ui.Error(FindForm(), ex);
            }
            finally
            {
                ConsoleSession.EndBusy();
                if (!IsDisposed)
                {
                    Tools.Enabled = true;
                    UpdateCommandStates();
                }
            }
        }

        /// <summary>Nach einer Änderung: neu laden und Badge-Aktualisierung anstoßen.</summary>
        protected async Task AfterChangeAsync(string status = null)
        {
            await RefreshDataAsync(false);
            if (status != null) RaiseStatus(status);
            var h = DataChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected void RaiseStatus(string text)
        {
            var h = StatusMessage;
            if (h != null) h(this, text);
        }

        protected IWin32Window Owner
        {
            get { return FindForm(); }
        }

        /// <summary>Panel mit Rahmen um eine Tabelle.</summary>
        protected static Panel Framed(Control inner)
        {
            var p = new Panel { Dock = DockStyle.Fill, Padding = Dpi.Pad(1), BackColor = Theme.Border };
            inner.Dock = DockStyle.Fill;
            p.Controls.Add(inner);
            return p;
        }
    }

    /// <summary>Bereich, der im Wesentlichen aus einer Tabelle besteht.</summary>
    internal abstract class GridSection<T> : SectionBase where T : class
    {
        protected readonly ItemGrid<T> Grid;

        protected GridSection()
        {
            Grid = new ItemGrid<T>();
            Body.Controls.Add(Framed(Grid));
            Grid.ItemSelectionChanged += (s, e) => UpdateCommandStates();
            Grid.ItemActivated += async (s, item) => await RunAsync(() => OnActivateAsync(item));
            AddFilterBox(Grid.SetFilter);
        }

        protected virtual Task OnActivateAsync(T item)
        {
            return Task.FromResult(0);
        }

        protected bool HasSelection
        {
            get { return Grid.SelectedItems.Count > 0; }
        }

        protected bool HasSingleSelection
        {
            get { return Grid.SelectedItems.Count == 1; }
        }
    }
}
