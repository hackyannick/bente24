using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>
    /// Typisierte, schreibgeschützte Tabelle. Zeilen werden aus Objekten erzeugt (row.Tag = Objekt),
    /// Sortierung (per Spaltenkopf), Filter, Auswahl und Scrollposition bleiben beim Aktualisieren erhalten.
    /// </summary>
    internal class ItemGrid<T> : DataGridView where T : class
    {
        public const string DateFormat = "dd.MM.yyyy HH:mm";

        private class ColumnDef
        {
            public DataGridViewColumn Column;
            public Func<T, object> Getter;
            public Func<T, Color?> Color;
        }

        private readonly List<ColumnDef> _columns = new List<ColumnDef>();
        private List<T> _items = new List<T>();
        private string _filter = "";
        private bool _suppressSelection;

        /// <summary>Eindeutiger Schlüssel je Objekt – nötig, um die Auswahl beim Aktualisieren zu erhalten.</summary>
        public Func<T, string> KeySelector { get; set; }

        /// <summary>Optionale Formatierung einer ganzen Zeile.</summary>
        public Action<T, DataGridViewRow> RowStyler { get; set; }

        /// <summary>Doppelklick oder Enter auf einer Zeile.</summary>
        public event EventHandler<T> ItemActivated;

        /// <summary>Wird nach Auswahländerung (auch nach Aktualisieren) genau einmal ausgelöst.</summary>
        public event EventHandler ItemSelectionChanged;

        public ItemGrid()
        {
            Theme.StyleGrid(this);
            DoubleBuffered = true;
            StandardTab = true;
        }

        public IReadOnlyList<T> Items
        {
            get { return _items; }
        }

        public DataGridViewColumn AddColumn(string header, Func<T, object> getter, int fillWeight = 100,
            string format = null, Func<T, Color?> color = null, int minWidth = 60)
        {
            var col = new DataGridViewTextBoxColumn
            {
                HeaderText = header,
                SortMode = DataGridViewColumnSortMode.Automatic,
                FillWeight = fillWeight,
                MinimumWidth = Dpi.S(minWidth)
            };
            if (format != null) col.DefaultCellStyle.Format = format;
            Columns.Add(col);
            _columns.Add(new ColumnDef { Column = col, Getter = getter, Color = color });
            return col;
        }

        public DataGridViewColumn AddDateColumn(string header, Func<T, DateTime?> utcGetter, int fillWeight = 80)
        {
            return AddColumn(header, x =>
            {
                var v = utcGetter(x);
                return v.HasValue ? (object)v.Value.ToLocalTime() : null;
            }, fillWeight, DateFormat, null, 110);
        }

        public DataGridViewColumn AddBoolColumn(string header, Func<T, bool> getter, int fillWeight = 50)
        {
            var col = AddColumn(header, x => getter(x) ? "Ja" : "Nein", fillWeight, null, null, 50);
            return col;
        }

        public T SelectedItem
        {
            get
            {
                if (CurrentRow != null && CurrentRow.Selected) return CurrentRow.Tag as T;
                return SelectedRows.Count > 0 ? SelectedRows[0].Tag as T : null;
            }
        }

        public List<T> SelectedItems
        {
            get
            {
                return SelectedRows.Cast<DataGridViewRow>()
                    .OrderBy(r => r.Index)
                    .Select(r => r.Tag as T)
                    .Where(x => x != null)
                    .ToList();
            }
        }

        public void SetItems(IEnumerable<T> items)
        {
            _items = items != null ? items.ToList() : new List<T>();
            Rebuild();
        }

        public void SetFilter(string filter)
        {
            filter = (filter ?? "").Trim();
            if (filter == _filter) return;
            _filter = filter;
            Rebuild();
        }

        private bool Matches(T item)
        {
            if (_filter.Length == 0) return true;
            foreach (var c in _columns)
            {
                object v;
                try { v = c.Getter(item); } catch { v = null; }
                if (v == null) continue;
                string s = v is DateTime ? ((DateTime)v).ToString(DateFormat, CultureInfo.CurrentCulture) : v.ToString();
                if (s.IndexOf(_filter, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            return false;
        }

        private void Rebuild()
        {
            var selectedKeys = new HashSet<string>();
            string currentKey = null;
            if (KeySelector != null)
            {
                foreach (DataGridViewRow r in SelectedRows)
                {
                    var t = r.Tag as T;
                    if (t != null) selectedKeys.Add(KeySelector(t) ?? "");
                }
                if (CurrentRow != null && CurrentRow.Tag is T) currentKey = KeySelector((T)CurrentRow.Tag);
            }
            int firstDisplayed = FirstDisplayedScrollingRowIndex;
            var sortColumn = SortedColumn;
            var sortOrder = SortOrder;

            _suppressSelection = true;
            SuspendLayout();
            try
            {
                Rows.Clear();
                foreach (var item in _items)
                {
                    if (!Matches(item)) continue;
                    var values = new object[_columns.Count];
                    for (int i = 0; i < _columns.Count; i++)
                    {
                        try { values[i] = _columns[i].Getter(item); }
                        catch { values[i] = null; }
                    }
                    int idx = Rows.Add(values);
                    var row = Rows[idx];
                    row.Tag = item;
                    for (int i = 0; i < _columns.Count; i++)
                    {
                        if (_columns[i].Color == null) continue;
                        Color? c;
                        try { c = _columns[i].Color(item); } catch { c = null; }
                        if (c.HasValue)
                        {
                            row.Cells[i].Style.ForeColor = c.Value;
                            row.Cells[i].Style.SelectionForeColor = c.Value;
                        }
                    }
                    if (RowStyler != null) RowStyler(item, row);
                }

                if (sortColumn != null && sortOrder != SortOrder.None && Columns.Contains(sortColumn))
                {
                    try
                    {
                        Sort(sortColumn, sortOrder == SortOrder.Ascending
                            ? System.ComponentModel.ListSortDirection.Ascending
                            : System.ComponentModel.ListSortDirection.Descending);
                    }
                    catch
                    {
                        // gemischte Typen – unsortiert lassen
                    }
                }

                ClearSelection();
                if (KeySelector != null && selectedKeys.Count > 0)
                {
                    DataGridViewRow current = null;
                    foreach (DataGridViewRow r in Rows)
                    {
                        var key = KeySelector((T)r.Tag) ?? "";
                        if (key == currentKey) current = r;
                    }
                    if (current != null)
                    {
                        try { CurrentCell = current.Cells[FirstVisibleColumnIndex()]; } catch { /* egal */ }
                    }
                    ClearSelection();
                    foreach (DataGridViewRow r in Rows)
                    {
                        if (selectedKeys.Contains(KeySelector((T)r.Tag) ?? "")) r.Selected = true;
                    }
                }
                else if (Rows.Count > 0)
                {
                    // keine vorherige Auswahl: nichts auswählen, damit Aktionen bewusst gewählt werden
                    try { CurrentCell = null; } catch { /* egal */ }
                }

                if (firstDisplayed >= 0 && Rows.Count > 0)
                {
                    try { FirstDisplayedScrollingRowIndex = Math.Min(firstDisplayed, Rows.Count - 1); } catch { /* egal */ }
                }
            }
            finally
            {
                ResumeLayout();
                _suppressSelection = false;
            }
            RaiseItemSelectionChanged();
        }

        private int FirstVisibleColumnIndex()
        {
            foreach (DataGridViewColumn c in Columns)
                if (c.Visible) return c.Index;
            return 0;
        }

        private void RaiseItemSelectionChanged()
        {
            var h = ItemSelectionChanged;
            if (h != null) h(this, EventArgs.Empty);
        }

        protected override void OnSelectionChanged(EventArgs e)
        {
            base.OnSelectionChanged(e);
            if (!_suppressSelection) RaiseItemSelectionChanged();
        }

        protected override void OnCellDoubleClick(DataGridViewCellEventArgs e)
        {
            base.OnCellDoubleClick(e);
            if (e.RowIndex < 0) return;
            var item = Rows[e.RowIndex].Tag as T;
            var h = ItemActivated;
            if (item != null && h != null) h(this, item);
        }

        protected override bool ProcessDataGridViewKey(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && SelectedItem != null)
            {
                var h = ItemActivated;
                if (h != null) h(this, SelectedItem);
                return true;
            }
            return base.ProcessDataGridViewKey(e);
        }
    }
}
