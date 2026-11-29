using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Bente24.ManagementConsole.Infrastructure
{
    /// <summary>
    /// DPI-Skalierung für die im Code erstellte Oberfläche.
    /// Die Anwendung ist "System DPI aware" (Manifest): Schriften in Punkt skalieren automatisch,
    /// alle festen Pixelwerte (Größen, Abstände, Spaltenbreiten) laufen über <see cref="S(int)"/>.
    /// Die WinForms-Autoskalierung ist bewusst abgeschaltet (AutoScaleMode.None), damit nichts doppelt skaliert wird.
    /// </summary>
    internal static class Dpi
    {
        private static float _factor;

        public static float Factor
        {
            get
            {
                if (_factor <= 0) Initialize();
                return _factor;
            }
        }

        [DllImport("user32.dll")]
        private static extern bool SetProcessDPIAware();

        /// <summary>Muss vor dem Erstellen des ersten Fensters aufgerufen werden.</summary>
        public static void Initialize()
        {
            try
            {
                // Zusätzlich zum Manifest – stellt sicher, dass Windows nicht bitmap-skaliert.
                if (Environment.OSVersion.Platform == PlatformID.Win32NT) SetProcessDPIAware();
            }
            catch
            {
                // ältere Systeme / Mono
            }

            try
            {
                using (var g = Graphics.FromHwnd(IntPtr.Zero))
                    _factor = Math.Max(1f, g.DpiX / 96f);
            }
            catch
            {
                _factor = 1f;
            }
        }

        public static int S(int px)
        {
            return (int)Math.Round(px * Factor);
        }

        public static float S(float px)
        {
            return px * Factor;
        }

        public static Size Size(int width, int height)
        {
            return new Size(S(width), S(height));
        }

        public static Point Pt(int x, int y)
        {
            return new Point(S(x), S(y));
        }

        public static Padding Pad(int all)
        {
            return new Padding(S(all));
        }

        public static Padding Pad(int left, int top, int right, int bottom)
        {
            return new Padding(S(left), S(top), S(right), S(bottom));
        }

        /// <summary>Begrenzt Größe/Mindestgröße eines Fensters auf den Arbeitsbereich des Bildschirms.</summary>
        public static void FitToScreen(Form form)
        {
            var area = Screen.FromPoint(Cursor.Position).WorkingArea;
            if (form.MinimumSize.Width > area.Width || form.MinimumSize.Height > area.Height)
                form.MinimumSize = new Size(Math.Min(form.MinimumSize.Width, area.Width), Math.Min(form.MinimumSize.Height, area.Height));
            if (form.Width > area.Width || form.Height > area.Height)
            {
                form.Size = new Size(Math.Min(form.Width, area.Width), Math.Min(form.Height, area.Height));
                if (form.StartPosition == FormStartPosition.CenterScreen || form.StartPosition == FormStartPosition.CenterParent)
                    form.Location = new Point(area.Left + (area.Width - form.Width) / 2, area.Top + (area.Height - form.Height) / 2);
            }
        }
    }
}
