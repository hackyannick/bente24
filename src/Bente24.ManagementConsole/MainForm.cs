using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;
using Bente24.ManagementConsole.Infrastructure;
using Bente24.ManagementConsole.Sections;
using Bente24.Shared.Util;

namespace Bente24.ManagementConsole
{
    /// <summary>Hauptfenster: Navigation links, Bereiche rechts, Statusleiste unten.</summary>
    internal class MainForm : Form
    {
        private class NavItem
        {
            public string Text;
            public bool IsHeader;
            public Func<SectionBase> Factory;
            public SectionBase Section;
            public int Badge;
            public Color BadgeColor = Theme.Warn;
        }

        private readonly List<NavItem> _nav = new List<NavItem>();
        private readonly ListBox _navList;
        private readonly Panel _content;
        private readonly ToolStripStatusLabel _lblServer;
        private readonly ToolStripStatusLabel _lblUser;
        private readonly ToolStripStatusLabel _lblRefresh;
        private readonly ToolStripStatusLabel _lblMessage;
        private readonly ToolStripProgressBar _progress;
        private readonly Timer _refreshTimer;
        private SectionBase _current;
        private NavItem _jobsNav, _grantsNav, _deploymentsNav, _dashboardNav, _encryptionNav;
        private bool _badgeLoading;
        private string _serverVersion;
        private Font _navBoldFont;

        public bool LogoutRequested { get; private set; }

        public MainForm()
        {
            Theme.ApplyForm(this);
            Text = ProductInfo.Name + " – Managementkonsole";
            StartPosition = FormStartPosition.CenterScreen;
            Size = Dpi.Size(1360, 840);
            MinimumSize = Dpi.Size(960, 600);

            // ---------------- Menü
            var menu = new MenuStrip { BackColor = Color.White, Font = Theme.Font, Padding = Dpi.Pad(4, 2, 0, 2) };
            var mFile = new ToolStripMenuItem("&Datei");
            mFile.DropDownItems.Add(new ToolStripMenuItem("Aktualisieren", null, async (s, e) =>
            {
                if (_current != null) await _current.RefreshDataAsync(true);
            }) { ShortcutKeys = Keys.F5 });
            mFile.DropDownItems.Add(new ToolStripSeparator());
            mFile.DropDownItems.Add(new ToolStripMenuItem("Eigenes Passwort ändern…", null, (s, e) => ChangeOwnPassword()));
            mFile.DropDownItems.Add(new ToolStripMenuItem("Abmelden", null, (s, e) => Logout()));
            mFile.DropDownItems.Add(new ToolStripMenuItem("Beenden", null, (s, e) => Close()) { ShortcutKeys = Keys.Alt | Keys.F4 });
            var mHelp = new ToolStripMenuItem("&Hilfe");
            mHelp.DropDownItems.Add(new ToolStripMenuItem("Webportal öffnen", null, (s, e) => OpenPortal()));
            mHelp.DropDownItems.Add(new ToolStripMenuItem("Info…", null, (s, e) => ShowInfo()));
            menu.Items.Add(mFile);
            menu.Items.Add(mHelp);
            MainMenuStrip = menu;

            // ---------------- Statusleiste
            var status = new StatusStrip { BackColor = Theme.NavBack, SizingGrip = true, Font = Theme.Font };
            _lblServer = new ToolStripStatusLabel("Server: " + ConsoleSession.Api.BaseUrl) { Margin = Dpi.Pad(4, 3, 12, 2) };
            _lblUser = new ToolStripStatusLabel("Angemeldet: " + DisplayUser()) { Margin = Dpi.Pad(0, 3, 12, 2) };
            _lblRefresh = new ToolStripStatusLabel("") { Margin = Dpi.Pad(0, 3, 12, 2) };
            _lblMessage = new ToolStripStatusLabel("") { Spring = true, TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Muted };
            _progress = new ToolStripProgressBar { Style = ProgressBarStyle.Marquee, Visible = false, Size = Dpi.Size(110, 14), MarqueeAnimationSpeed = 30 };
            status.Items.AddRange(new ToolStripItem[] { _lblServer, _lblUser, _lblRefresh, _lblMessage, _progress });

            // ---------------- Navigation
            BuildNavigation();
            _navList = new ListBox
            {
                Dock = DockStyle.Fill,
                DrawMode = DrawMode.OwnerDrawFixed,
                BorderStyle = BorderStyle.None,
                BackColor = Theme.NavBack,
                IntegralHeight = false,
                Font = new Font("Segoe UI", 10F)
            };
            _navList.ItemHeight = (int)Math.Ceiling(_navList.Font.Height * 2.1);
            _navBoldFont = new Font(_navList.Font, FontStyle.Bold);
            foreach (var n in _nav) _navList.Items.Add(n);
            _navList.DrawItem += DrawNavItem;
            _navList.SelectedIndexChanged += NavSelectionChanged;

            var navPanel = new Panel { Dock = DockStyle.Left, Width = Dpi.S(230), BackColor = Theme.NavBack, Padding = Dpi.Pad(0, 8, 0, 0) };
            navPanel.Controls.Add(_navList);
            var separator = new Panel { Dock = DockStyle.Left, Width = Dpi.S(1), BackColor = Theme.Border };

            _content = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };

            Controls.Add(_content);
            Controls.Add(separator);
            Controls.Add(navPanel);
            Controls.Add(status);
            Controls.Add(menu);

            ConsoleSession.BusyChanged += OnBusyChanged;
            ConsoleSession.SessionExpired += OnSessionExpired;

            _refreshTimer = new Timer { Interval = 15000 };
            _refreshTimer.Tick += RefreshTimerTick;

            Load += (s, e) =>
            {
                SelectNav(_dashboardNav);
                RefreshBadges();
                _refreshTimer.Start();
            };
        }

        private static string DisplayUser()
        {
            var l = ConsoleSession.Login;
            if (l == null) return "";
            return string.IsNullOrEmpty(l.DisplayName) ? l.UserName : l.DisplayName + " (" + l.UserName + ")";
        }

        private void BuildNavigation()
        {
            Header("ÜBERBLICK");
            _dashboardNav = Item("Übersicht", () => new DashboardSection());
            Header("CLIENTS");
            Item("Geräte", () => new DevicesSection());
            _jobsNav = Item("Aufträge", () => new JobsSection());
            _grantsNav = Item("Admin auf Zeit", () => new AdminGrantsSection());
            Header("SICHERHEIT");
            _encryptionNav = Item("Verschlüsselung", () => new EncryptionSection());
            Header("SOFTWARE");
            Item("Softwarepakete", () => new PackagesSection());
            Header("BETRIEBSSYSTEME");
            Item("Betriebssystem-Images", () => new OsImagesSection());
            _deploymentsNav = Item("OS-Deployments", () => new DeploymentsSection());
            _deploymentsNav.BadgeColor = Theme.Info;
            Item("PXE-Status", () => new PxeStatusSection());
            Header("SYSTEM");
            Item("Benutzer", () => new UsersSection());
            Item("Einstellungen", () => new SettingsSection());
            Item("Audit-Protokoll", () => new AuditSection());
        }

        private void Header(string text)
        {
            _nav.Add(new NavItem { Text = text, IsHeader = true });
        }

        private NavItem Item(string text, Func<SectionBase> factory)
        {
            var n = new NavItem { Text = text, Factory = factory };
            _nav.Add(n);
            return n;
        }

        // ---------------------------------------------------------------- Navigation

        private int _lastNavIndex = -1;

        private void NavSelectionChanged(object sender, EventArgs e)
        {
            int idx = _navList.SelectedIndex;
            if (idx < 0) return;
            var item = _nav[idx];
            if (item.IsHeader)
            {
                // Überschriften sind nicht auswählbar: zum nächsten Eintrag in Bewegungsrichtung springen
                int dir = idx < _lastNavIndex ? -1 : 1;
                int next = idx + dir;
                while (next >= 0 && next < _nav.Count && _nav[next].IsHeader) next += dir;
                if (next < 0 || next >= _nav.Count) next = _lastNavIndex;
                _navList.SelectedIndex = next;
                return;
            }
            _lastNavIndex = idx;
            ShowSection(item);
        }

        private void SelectNav(NavItem item)
        {
            _navList.SelectedIndex = _nav.IndexOf(item);
        }

        private async void ShowSection(NavItem item)
        {
            bool firstTime = false;
            if (item.Section == null)
            {
                item.Section = item.Factory();
                item.Section.StatusMessage += (s, msg) => SetMessage(msg);
                item.Section.DataChanged += (s, e) => RefreshBadges();
                firstTime = true;
            }
            if (_current == item.Section) return;

            _content.SuspendLayout();
            _content.Controls.Clear();
            _content.Controls.Add(item.Section);
            _content.ResumeLayout();
            _current = item.Section;
            item.Section.UpdateCommandStates();

            if (firstTime || !item.Section.LastRefresh.HasValue ||
                (DateTime.Now - item.Section.LastRefresh.Value).TotalSeconds > 10)
            {
                await item.Section.RefreshDataAsync(firstTime);
            }
            UpdateRefreshLabel();
        }

        private void DrawNavItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            var item = _nav[e.Index];
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var bounds = e.Bounds;
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected && !item.IsHeader;

            using (var back = new SolidBrush(Theme.NavBack)) g.FillRectangle(back, bounds);

            if (item.IsHeader)
            {
                var r = new Rectangle(bounds.X + Dpi.S(16), bounds.Y + bounds.Height / 3, bounds.Width - Dpi.S(20), bounds.Height);
                TextRenderer.DrawText(g, item.Text, Theme.SmallFont, r, Theme.Muted, TextFormatFlags.Left | TextFormatFlags.Top);
                return;
            }

            if (selected)
            {
                var sel = new Rectangle(bounds.X + Dpi.S(6), bounds.Y + Dpi.S(2), bounds.Width - Dpi.S(12), bounds.Height - Dpi.S(4));
                using (var path = Theme.RoundedRect(sel, Dpi.S(5)))
                using (var b = new SolidBrush(Theme.AccentLight))
                    g.FillPath(b, path);
                using (var bar = new SolidBrush(Theme.Accent))
                    g.FillRectangle(bar, bounds.X + Dpi.S(6), bounds.Y + bounds.Height / 4, Dpi.S(3), bounds.Height / 2);
            }

            var textRect = new Rectangle(bounds.X + Dpi.S(20), bounds.Y, bounds.Width - Dpi.S(70), bounds.Height);
            TextRenderer.DrawText(g, item.Text, selected ? _navBoldFont : _navList.Font, textRect,
                Color.FromArgb(32, 33, 36), TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

            if (item.Badge > 0)
            {
                var text = item.Badge > 99 ? "99+" : item.Badge.ToString();
                var size = TextRenderer.MeasureText(text, Theme.SmallFont);
                int w = Math.Max(size.Width + Dpi.S(8), size.Height + Dpi.S(4));
                var badge = new Rectangle(bounds.Right - w - Dpi.S(14), bounds.Y + (bounds.Height - size.Height - 2) / 2, w, size.Height + 2);
                using (var path = Theme.RoundedRect(badge, badge.Height / 2))
                using (var b = new SolidBrush(item.BadgeColor))
                    g.FillPath(b, path);
                TextRenderer.DrawText(g, text, Theme.SmallFont, badge, Color.White,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }

        // ---------------------------------------------------------------- Aktualisierung

        private async void RefreshTimerTick(object sender, EventArgs e)
        {
            // nicht aktualisieren, solange Dialoge / Meldungen offen sind oder das Fenster minimiert ist
            if (Ui.IsModalOpen || Application.OpenForms.Count > 1 || WindowState == FormWindowState.Minimized) return;
            RefreshBadges();
            if (_current != null && _current.AutoRefreshEnabled)
            {
                await _current.RefreshDataAsync(false);
                UpdateRefreshLabel();
            }
        }

        private async void RefreshBadges()
        {
            if (_badgeLoading || ConsoleSession.Api == null) return;
            _badgeLoading = true;
            try
            {
                var stats = await ConsoleSession.Api.GetDashboardAsync();
                _serverVersion = stats.ServerVersion;
                _jobsNav.Badge = stats.ApprovalsWaiting;
                _grantsNav.Badge = stats.TempAdminRequested;
                _deploymentsNav.Badge = stats.DeploymentsPending;
                _encryptionNav.Badge = stats.EncryptionNonCompliant;
                _dashboardNav.Badge = 0;
                if (!IsDisposed) _navList.Invalidate();
            }
            catch (Exception ex)
            {
                if (!ConsoleSession.HandleUnauthorized(ex))
                    SetMessage("Server nicht erreichbar: " + Ui.ErrorText(ex));
            }
            finally
            {
                _badgeLoading = false;
            }
        }

        private void UpdateRefreshLabel()
        {
            if (_current != null && _current.LastRefresh.HasValue)
                _lblRefresh.Text = "Aktualisiert: " + _current.LastRefresh.Value.ToString("HH:mm:ss");
        }

        private void SetMessage(string message)
        {
            if (IsDisposed) return;
            _lblMessage.Text = message;
            UpdateRefreshLabel();
        }

        private void OnBusyChanged(object sender, EventArgs e)
        {
            if (IsDisposed) return;
            if (InvokeRequired) { BeginInvoke(new Action(() => OnBusyChanged(sender, e))); return; }
            _progress.Visible = ConsoleSession.IsBusy;
        }

        private bool _expiredHandled;

        private void OnSessionExpired(object sender, EventArgs e)
        {
            if (IsDisposed || _expiredHandled) return;
            _expiredHandled = true;
            BeginInvoke(new Action(() =>
            {
                _refreshTimer.Stop();
                // offene Dialoge schließen, danach Hinweis und zurück zur Anmeldung
                foreach (var f in Application.OpenForms.Cast<Form>().Where(f => f != this).ToList())
                {
                    try { f.Close(); } catch { /* egal */ }
                }
                BeginInvoke(new Action(() =>
                {
                    Ui.Warn(this, "Die Anmeldung ist abgelaufen oder ungültig (z.B. nach einem Neustart des Servers).\n\nBitte melden Sie sich erneut an.");
                    LogoutRequested = true;
                    Close();
                }));
            }));
        }

        // ---------------------------------------------------------------- Menüaktionen

        private async void Logout()
        {
            if (!Ui.Confirm(this, "Möchten Sie sich abmelden?")) return;
            try { await ConsoleSession.Api.LogoutAsync(); } catch { /* egal */ }
            LogoutRequested = true;
            Close();
        }

        private void ChangeOwnPassword()
        {
            using (var dlg = new Dialogs.PasswordDialog("Eigenes Passwort ändern", true))
            {
                if (Ui.ShowModal(dlg, this) == DialogResult.OK)
                    Ui.Info(this, "Das Passwort wurde geändert.");
            }
        }

        private void OpenPortal()
        {
            try
            {
                System.Diagnostics.Process.Start(ConsoleSession.Api.BaseUrl + "/");
            }
            catch (Exception ex)
            {
                Ui.Error(this, ex);
            }
        }

        private void ShowInfo()
        {
            Ui.Info(this,
                ProductInfo.Name + "\n" +
                "Managementkonsole Version " + ProductInfo.Version + "\n" +
                "Server-Version: " + (_serverVersion ?? "unbekannt") + "\n\n" +
                "Server: " + ConsoleSession.Api.BaseUrl + "\n" +
                "Angemeldet als: " + DisplayUser(), "Info");
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            _refreshTimer.Stop();
            _refreshTimer.Dispose();
            ConsoleSession.BusyChanged -= OnBusyChanged;
            ConsoleSession.SessionExpired -= OnSessionExpired;
            base.OnFormClosed(e);
        }
    }
}
