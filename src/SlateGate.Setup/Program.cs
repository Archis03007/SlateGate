using System;
using System.Linq;
using System.Windows.Forms;

namespace SlateGate.Setup
{
    internal static class Program
    {
        /// <summary>
        /// SlateGate-Setup.exe            opens the installer window
        /// SlateGate-Setup.exe /quiet     installs silently (for IT deployment); exit code 0 = success
        /// SlateGate-Setup.exe /uninstall /quiet   removes silently
        /// </summary>
        [STAThread]
        private static int Main(string[] args)
        {
            bool quiet = args.Any(a => a.Equals("/quiet", StringComparison.OrdinalIgnoreCase) || a.Equals("/q", StringComparison.OrdinalIgnoreCase));
            bool uninstall = args.Any(a => a.Equals("/uninstall", StringComparison.OrdinalIgnoreCase));
            if (quiet)
            {
                if (Installer.SsmsRunning()) return 2;
                var instances = Installer.FindSsms();
                if (instances.Count == 0) return 3;
                bool ok = true;
                foreach (var i in instances) ok &= (uninstall ? Installer.Uninstall(i) : Installer.Install(i)).Ok;
                return ok ? 0 : 1;
            }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new SetupForm());
            return 0;
        }
    }
}
