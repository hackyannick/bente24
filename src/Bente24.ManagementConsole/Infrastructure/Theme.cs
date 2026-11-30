using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>Schriften, Farben und das programmatisch erzeugte Anwendungssymbol.</summary>
    internal static class Theme
    {
        public static readonly Font Font = new Font("Segoe UI", 9F);
        public static readonly Font BoldFont = new Font("Segoe UI", 9F, FontStyle.Bold);
        public static readonly Font HeaderFont = new Font("Segoe UI Semilight", 15F);
        public static readonly Font TileValueFont = new Font("Segoe UI Semilight", 22F);
        public static readonly Font SmallFont = new Font("Segoe UI", 8F);
        public static readonly Font MonoFont = new Font("Consolas", 9.5F);
        /// <summary>Große Schrift für Wiederherstellungskennwörter (gut vorlesbar).</summary>
        public static readonly Font KeyFont = new Font("Consolas", 14F, FontStyle.Bold);

        public static readonly Color Accent = Color.FromArgb(0, 103, 192);
        public static readonly Color AccentLight = Color.FromArgb(204, 228, 247);
        public static readonly Color NavBack = Color.FromArgb(243, 245, 248);
        public static readonly Color Border = Color.FromArgb(222, 226, 230);
        public static readonly Color Muted = Color.FromArgb(110, 117, 125);

        public static readonly Color Ok = Color.FromArgb(16, 124, 16);
        public static readonly Color Warn = Color.FromArgb(202, 106, 0);
        public static readonly Color Error = Color.FromArgb(196, 43, 28);
        public static readonly Color Info = Color.FromArgb(0, 103, 192);
        public static readonly Color Neutral = Color.FromArgb(120, 120, 120);

        private static Icon _appIcon;

        public static Icon AppIcon
        {
            get
            {
                if (_appIcon == null) _appIcon = CreateIcon(32);
                return _appIcon;
            }
        }

        /// <summary>Einheitliche Basis-Einstellungen für alle Formulare.</summary>
        public static void ApplyForm(Form form)
        {
            form.Font = Font;
            // Keine WinForms-Autoskalierung: Schriften (Punkt) skalieren über System-DPI,
            // Pixelwerte über Dpi.S(...). Sonst wird unter .NET 4.8 teils doppelt, teils gar nicht skaliert.
            form.AutoScaleMode = AutoScaleMode.None;
            form.Load += (s, e) => Dpi.FitToScreen(form);
            form.Icon = AppIcon;
            form.BackColor = Color.White;
        }

        public static void StyleToolStrip(ToolStrip ts)
        {
            ts.GripStyle = ToolStripGripStyle.Hidden;
            ts.RenderMode = ToolStripRenderMode.System;
            ts.BackColor = Color.White;
            ts.Padding = Dpi.Pad(6, 3, 6, 3);
            ts.Font = Font;
            ts.Renderer = new FlatRenderer();
        }

        public static void StyleGrid(DataGridView g)
        {
            g.ReadOnly = true;
            g.AllowUserToAddRows = false;
            g.AllowUserToDeleteRows = false;
            g.AllowUserToResizeRows = false;
            g.AllowUserToOrderColumns = true;
            g.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            g.MultiSelect = true;
            g.RowHeadersVisible = false;
            g.BackgroundColor = Color.White;
            g.BorderStyle = BorderStyle.None;
            g.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            g.GridColor = Color.FromArgb(235, 237, 240);
            g.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            g.EnableHeadersVisualStyles = false;
            g.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            g.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            g.ColumnHeadersHeight = Dpi.S(30);
            g.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(245, 246, 248);
            g.ColumnHeadersDefaultCellStyle.ForeColor = Color.FromArgb(60, 64, 67);
            g.ColumnHeadersDefaultCellStyle.SelectionBackColor = Color.FromArgb(245, 246, 248);
            g.ColumnHeadersDefaultCellStyle.Font = BoldFont;
            g.ColumnHeadersDefaultCellStyle.Padding = Dpi.Pad(4, 0, 4, 0);
            g.DefaultCellStyle.Font = Font;
            g.DefaultCellStyle.Padding = Dpi.Pad(4, 0, 4, 0);
            g.DefaultCellStyle.SelectionBackColor = AccentLight;
            g.DefaultCellStyle.SelectionForeColor = Color.Black;
            g.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(249, 250, 251);
            g.RowTemplate.Height = Dpi.S(26);
            g.Dock = DockStyle.Fill;
        }

        public static Label HintLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                ForeColor = Muted,
                Font = SmallFont,
                MaximumSize = Dpi.Size(520, 0),
                Margin = Dpi.Pad(3, 0, 3, 8)
            };
        }

        private static Icon CreateIcon(int size)
        {
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                    g.Clear(Color.Transparent);
                    var rect = new Rectangle(1, 1, size - 3, size - 3);
                    using (var path = RoundedRect(rect, size / 5))
                    using (var brush = new LinearGradientBrush(rect, Color.FromArgb(0, 120, 215), Color.FromArgb(0, 78, 152), 45f))
                    {
                        g.FillPath(brush, path);
                    }
                    using (var f = new Font("Segoe UI", size * 0.5f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    {
                        g.DrawString("B", f, Brushes.White, new RectangleF(0, 0, size, size), sf);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        public static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            var path = new GraphicsPath();
            int d = Math.Max(1, radius * 2);
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>Flacher ToolStrip-Renderer ohne Verlauf und ohne Unterkante.</summary>
        private class FlatRenderer : ToolStripSystemRenderer
        {
            protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
            {
                // keine Rahmenlinie
            }
        }
    }
}
