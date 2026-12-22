using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace SlateGate.Setup
{
    internal sealed class SetupForm : Form
    {
        private static readonly Color Slate = Color.FromArgb(32, 35, 40);
        private static readonly Color SlateLight = Color.FromArgb(52, 57, 65);
        private static readonly Color Torii = Color.FromArgb(232, 56, 31);
        private static readonly Color Wood = Color.FromArgb(196, 120, 64);

        private readonly Image _logo;
        private readonly Label _target = new Label();
        private readonly Label _status = new Label();
        private readonly ProgressBar _progress = new ProgressBar();
        private readonly Button _install = new Button();
        private readonly Button _uninstall = new Button();
        private readonly Button _close = new Button();
        private List<SsmsInstance> _instances = new List<SsmsInstance>();

        public SetupForm()
        {
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("logo.png"))
                _logo = Image.FromStream(s);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            Text = "SlateGate Setup";
            Font = new Font("Segoe UI", 9.5f);
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScaleDimensions = new SizeF(96f, 96f);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            ClientSize = new Size(600, 470);
            BackColor = Color.White;

            var banner = new BannerPanel(_logo) { Dock = DockStyle.Top, Height = 132 };
            Controls.Add(banner);

            var features = new Label
            {
                Location = new Point(28, 150), Size = new Size(548, 128),
                Text = "SlateGate adds these to SQL Server Management Studio:\r\n\r\n" +
                       "   \u2022  Smart IntelliSense: joins, procedure parameters, GROUP BY and INSERT fill-ins\r\n" +
                       "   \u2022  Hover details, go to definition (F12) and rename alias (F2)\r\n" +
                       "   \u2022  Live warnings, such as UPDATE or DELETE without WHERE\r\n" +
                       "   \u2022  One-click formatting (Ctrl+K, Ctrl+Y) and snippets (type ssf, press Tab)\r\n" +
                       "   \u2022  Totals, sorting and filtering for query results"
            };
            Controls.Add(features);

            _target.Location = new Point(28, 286);
            _target.Size = new Size(548, 60);
            _target.ForeColor = Color.FromArgb(60, 60, 60);
            Controls.Add(_target);

            _progress.Location = new Point(28, 352);
            _progress.Size = new Size(548, 8);
            _progress.Style = ProgressBarStyle.Marquee;
            _progress.MarqueeAnimationSpeed = 25;
            _progress.Visible = false;
            Controls.Add(_progress);

            _status.Location = new Point(28, 366);
            _status.Size = new Size(548, 44);
            Controls.Add(_status);

            var line = new Panel { Location = new Point(0, 414), Size = new Size(600, 1), BackColor = Color.FromArgb(225, 225, 225) };
            Controls.Add(line);

            Style(_install, "Install", new Point(312, 426), true);
            Style(_uninstall, "Uninstall", new Point(28, 426), false);
            Style(_close, "Close", new Point(456, 426), false);
            _install.Click += async (s, e) => await RunAsync(true);
            _uninstall.Click += async (s, e) => await RunAsync(false);
            _close.Click += (s, e) => Close();
            AcceptButton = _install;
            CancelButton = _close;

            Shown += (s, e) => Detect();
        }

        private void Style(Button b, string text, Point at, bool primary)
        {
            b.Text = text;
            b.Location = at;
            b.Size = new Size(primary ? 136 : 120, 32);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = primary ? Torii : Color.FromArgb(190, 190, 190);
            b.BackColor = primary ? Torii : Color.White;
            b.ForeColor = primary ? Color.White : Color.FromArgb(40, 40, 40);
            b.Font = new Font("Segoe UI", 9.5f, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            Controls.Add(b);
        }

        private void Detect()
        {
            _instances = Installer.FindSsms();
            if (_instances.Count == 0)
            {
                _target.Text = "SQL Server Management Studio 21 or 22 was not found on this PC.";
                _install.Enabled = _uninstall.Enabled = false;
                SetStatus("Install SSMS 21 or newer first, then run this setup again.", true);
                return;
            }
            _target.Text = "Found on this PC:\r\n" + string.Join("\r\n", _instances.Select(i =>
                "   " + i.Name + "  \u2014  " + (i.InstalledVersion == null ? "SlateGate not installed" : "SlateGate " + i.InstalledVersion + " installed")));
            bool any = _instances.Any(i => i.InstalledVersion != null);
            bool same = _instances.All(i => i.InstalledVersion == Installer.Version);
            _install.Text = !any ? "Install" : same ? "Reinstall" : "Update";
            _uninstall.Enabled = any;
            SetStatus(Installer.SsmsRunning() ? "Please close SQL Server Management Studio before installing." : "Ready. No administrator rights are needed.", Installer.SsmsRunning());
        }

        private void SetStatus(string text, bool warning)
        {
            _status.Text = text;
            _status.ForeColor = warning ? Color.FromArgb(176, 40, 20) : Color.FromArgb(40, 110, 50);
        }

        private async Task RunAsync(bool install)
        {
            while (Installer.SsmsRunning())
            {
                var r = MessageBox.Show(this, "SQL Server Management Studio is running.\r\n\r\nSave your work, close SSMS, then click Retry.", "SlateGate Setup", MessageBoxButtons.RetryCancel, MessageBoxIcon.Information);
                if (r != DialogResult.Retry) return;
            }
            _install.Enabled = _uninstall.Enabled = _close.Enabled = false;
            _progress.Visible = true;
            SetStatus(install ? "Installing... this can take up to a minute." : "Removing...", false);
            var results = await Task.Run(() => _instances.Select(i => install ? Installer.Install(i) : Installer.Uninstall(i)).ToList());
            _progress.Visible = false;
            _close.Enabled = true;
            Detect();
            bool ok = results.All(r => r.Ok);
            string done = ok
                ? (install ? "SlateGate " + Installer.Version + " is installed. Start SSMS, then press Ctrl+B, Ctrl+H for all features and shortcuts (menu: Extensions > SlateGate)." : "SlateGate was removed. Your settings and snippets were kept.")
                : string.Join("\r\n", results.Where(r => !r.Ok).Select(r => r.Message));
            SetStatus(done, !ok);
            if (ok && install) _close.Focus();
        }

        private sealed class BannerPanel : Panel
        {
            private readonly Image _logo;

            public BannerPanel(Image logo)
            {
                _logo = logo;
                DoubleBuffered = true;
                ResizeRedraw = true;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                var r = ClientRectangle;
                using (var bg = new LinearGradientBrush(r, SlateLight, Slate, LinearGradientMode.ForwardDiagonal))
                    g.FillRectangle(bg, r);
                // faint chalk strokes, echoing the slate in the logo
                using (var chalk = new Pen(Color.FromArgb(18, 255, 255, 255), 2f))
                {
                    for (int i = 0; i < 7; i++)
                    {
                        int x = r.Width - 300 + i * 46;
                        g.DrawLine(chalk, x, r.Height - 8, x + 90, 10);
                    }
                }
                int pad = (int)(14 * DeviceDpi / 96f);
                int size = r.Height - pad * 2;
                g.DrawImage(_logo, new Rectangle(pad + 6, pad, size, size));
                float x0 = pad + 6 + size + 18 * DeviceDpi / 96f;
                using (var title = new Font("Segoe UI Semibold", 26f))
                using (var sub = new Font("Segoe UI", 10.5f))
                using (var small = new Font("Segoe UI", 9f))
                using (var white = new SolidBrush(Color.White))
                using (var grey = new SolidBrush(Color.FromArgb(200, 205, 212)))
                using (var wood = new SolidBrush(Wood))
                {
                    float y = r.Height / 2f - 46 * DeviceDpi / 96f;
                    g.DrawString("SlateGate", title, white, x0, y);
                    y += title.GetHeight(g) - 2;
                    g.DrawString("T-SQL power tools for SQL Server Management Studio", sub, grey, x0 + 3, y);
                    y += sub.GetHeight(g) + 2;
                    g.DrawString("by Archis03007   \u00b7   version " + Installer.Version, small, wood, x0 + 3, y);
                }
                using (var accent = new SolidBrush(Torii))
                    g.FillRectangle(accent, 0, r.Height - 4, r.Width, 4);
            }
        }
    }
}
