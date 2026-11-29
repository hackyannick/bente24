using System;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>Zeile einer FieldTable (Beschriftung + Eingabefeld), kann gemeinsam ein-/ausgeblendet werden.</summary>
    internal class FieldRow
    {
        public Label Label { get; private set; }
        public Control Control { get; private set; }

        public FieldRow(Label label, Control control)
        {
            Label = label;
            Control = control;
        }

        public bool Visible
        {
            set
            {
                if (Label != null) Label.Visible = value;
                Control.Visible = value;
            }
        }
    }

    /// <summary>Zweispaltiges Formularlayout: links Beschriftungen, rechts Eingabefelder.</summary>
    internal class FieldTable : TableLayoutPanel
    {
        public FieldTable()
        {
            ColumnCount = 2;
            RowCount = 0;
            ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            Dock = DockStyle.Fill;
            AutoScroll = true;
            Padding = new Padding(10, 10, 14, 6);
        }

        private int NewRow()
        {
            int r = RowCount;
            RowCount = r + 1;
            RowStyles.Add(new RowStyle(SizeType.AutoSize));
            return r;
        }

        public FieldRow AddField(string label, Control control, int height = 0)
        {
            int r = NewRow();
            var l = new Label
            {
                Text = label,
                AutoSize = true,
                Anchor = AnchorStyles.Left | AnchorStyles.Top,
                Margin = new Padding(3, 7, 12, 3)
            };
            control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            if (height > 0) control.Height = height;
            control.Margin = new Padding(3, 3, 3, 3);
            Controls.Add(l, 0, r);
            Controls.Add(control, 1, r);
            return new FieldRow(l, control);
        }

        /// <summary>Feld über beide Spalten (z.B. Checkbox, Warnhinweis).</summary>
        public FieldRow AddFull(Control control)
        {
            int r = NewRow();
            if (control.Dock == DockStyle.None)
                control.Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top;
            Controls.Add(control, 0, r);
            SetColumnSpan(control, 2);
            return new FieldRow(null, control);
        }

        /// <summary>Checkbox in der rechten Spalte.</summary>
        public FieldRow AddCheck(CheckBox box)
        {
            int r = NewRow();
            box.AutoSize = true;
            box.Margin = new Padding(3, 4, 3, 4);
            Controls.Add(box, 1, r);
            return new FieldRow(null, box);
        }

        /// <summary>Grauer Hilfetext unter dem vorherigen Feld.</summary>
        public Label AddHint(string text)
        {
            int r = NewRow();
            var l = Theme.HintLabel(text);
            Controls.Add(l, 1, r);
            return l;
        }

        public Label AddSection(string title)
        {
            int r = NewRow();
            var l = new Label
            {
                Text = title,
                AutoSize = true,
                Font = Theme.BoldFont,
                ForeColor = Theme.Accent,
                Margin = new Padding(3, 12, 3, 4)
            };
            Controls.Add(l, 0, r);
            SetColumnSpan(l, 2);
            return l;
        }
    }

    /// <summary>Basisklasse für Eingabedialoge mit OK/Abbrechen. OK ruft <see cref="OnOkAsync"/> auf.</summary>
    internal class DialogBase : Form
    {
        protected readonly FieldTable Fields;
        protected readonly Button OkButton;
        protected readonly Button CancelBtn;
        protected readonly FlowLayoutPanel ButtonPanel;

        public DialogBase(string title, int width, int height)
        {
            Theme.ApplyForm(this);
            Text = title;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
            ShowInTaskbar = false;
            FormBorderStyle = FormBorderStyle.Sizable;
            ClientSize = new Size(width, height);
            MinimumSize = new Size(Math.Min(width, 400), Math.Min(height, 250));

            ButtonPanel = new FlowLayoutPanel
            {
                Dock = DockStyle.Bottom,
                FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true,
                Padding = new Padding(8),
                BackColor = Theme.NavBack
            };
            CancelBtn = new Button { Text = "Abbrechen", DialogResult = DialogResult.Cancel, MinimumSize = new Size(90, 28), AutoSize = true };
            OkButton = new Button { Text = "OK", MinimumSize = new Size(90, 28), AutoSize = true };
            ButtonPanel.Controls.Add(CancelBtn);
            ButtonPanel.Controls.Add(OkButton);

            Fields = new FieldTable();
            Controls.Add(Fields);
            Controls.Add(ButtonPanel);

            CancelButton = CancelBtn;
            AcceptButton = OkButton;
            OkButton.Click += OkClicked;
        }

        private async void OkClicked(object sender, EventArgs e)
        {
            OkButton.Enabled = false;
            CancelBtn.Enabled = false;
            UseWaitCursor = true;
            try
            {
                if (await OnOkAsync())
                {
                    DialogResult = DialogResult.OK;
                    Close();
                }
            }
            catch (Exception ex)
            {
                UseWaitCursor = false;
                Ui.Error(this, ex);
            }
            finally
            {
                if (!IsDisposed)
                {
                    UseWaitCursor = false;
                    OkButton.Enabled = true;
                    CancelBtn.Enabled = true;
                }
            }
        }

        /// <summary>Prüfen und speichern. true = Dialog schließen.</summary>
        protected virtual Task<bool> OnOkAsync()
        {
            return Task.FromResult(true);
        }

        protected static TextBox MultiLine(int height, bool mono = false)
        {
            return new TextBox
            {
                Multiline = true,
                AcceptsReturn = true,
                AcceptsTab = mono,
                ScrollBars = ScrollBars.Vertical,
                Height = height,
                WordWrap = !mono,
                Font = mono ? Theme.MonoFont : Theme.Font
            };
        }
    }
}
