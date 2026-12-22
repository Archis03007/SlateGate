using System;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Settings;
using SlateGate.Core.Updates;
using Task = System.Threading.Tasks.Task;

namespace SlateGate.Ssms.UI
{
    /// <summary>Tells the user about a new SlateGate release: a bar at the top of SSMS and an entry in the SlateGate menu.</summary>
    internal sealed class UpdateNotifier : IVsInfoBarUIEvents
    {
        private readonly AsyncPackage _package;
        private readonly UpdateChecker _checker = new UpdateChecker(typeof(UpdateNotifier).Assembly.GetName().Version);
        private IVsInfoBarUIElement _bar;
        private uint _cookie;
        private bool _checking;

        public UpdateNotifier(AsyncPackage package) { _package = package; }

        // ------------------------------------------------------------ in the background

        /// <summary>Runs until SSMS closes. Waits first, so it never slows down the start.</summary>
        public async Task RunAsync(CancellationToken stop)
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(20), stop).ConfigureAwait(false);
                while (true)
                {
                    bool retry = false;
                    if (SlateGateSettings.Current.CheckForUpdates)
                    {
                        if (_checker.IsDue) await Task.Run(() => _checker.Check(), stop).ConfigureAwait(false);
                        if (_checker.ShouldShowBar)
                        {
                            await _package.JoinableTaskFactory.SwitchToMainThreadAsync(stop);
                            // The main window may not be ready yet.
                            retry = !ShowBar();
                        }
                    }
                    await Task.Delay(TimeSpan.FromMinutes(retry ? 1 : 30), stop).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { Log.Error("Update notifications stopped", ex); }
        }

        private bool ShowBar()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var version = _checker.Offered;
            if (version == null) return true;
            object host;
            var shell = ServiceProvider.GlobalProvider.GetService(typeof(SVsShell)) as IVsShell;
            var factory = ServiceProvider.GlobalProvider.GetService(typeof(SVsInfoBarUIFactory)) as IVsInfoBarUIFactory;
            if (shell == null || factory == null || ErrorHandler.Failed(shell.GetProperty((int)__VSSPROPID7.VSSPROPID_MainWindowInfoBarHost, out host)) || !(host is IVsInfoBarHost)) return false;

            CloseBar();
            var model = new InfoBarModel(
                "SlateGate " + version.ToString(3) + " is available (you have " + _checker.Current.ToString(3) + ").",
                new[] { new InfoBarHyperlink("What's new and download", "open"), new InfoBarHyperlink("Skip this version", "skip") },
                Microsoft.VisualStudio.Imaging.KnownMonikers.StatusInformation, true);
            _bar = factory.CreateInfoBar(model);
            _bar.Advise(this, out _cookie);
            ((IVsInfoBarHost)host).AddInfoBar(_bar);
            _checker.BarShown();
            return true;
        }

        private void CloseBar()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            if (_bar != null) _bar.Close();
        }

        public void OnClosed(IVsInfoBarUIElement element)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            element.Unadvise(_cookie);
            if (ReferenceEquals(element, _bar)) _bar = null;
        }

        public void OnActionItemClicked(IVsInfoBarUIElement element, IVsInfoBarActionItem action)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                if ((action.ActionContext as string) == "skip") { var v = _checker.Available; if (v != null) _checker.Skip(v); }
                else OpenPage();
                element.Close();
            }
            catch (Exception ex) { Log.Error("Update bar action failed", ex); }
        }

        // ------------------------------------------------------------ menu

        /// <summary>Text of the menu entry, or null to hide it.</summary>
        public string MenuText
        {
            get { var v = SlateGateSettings.Current.CheckForUpdates ? _checker.Offered : null; return v == null ? null : "Update available: " + v.ToString(3); }
        }

        public void OpenPage()
        {
            var v = _checker.Available;
            if (v != null) Process.Start(UpdateChecker.PageFor(v));
        }

        /// <summary>The user asked, so this always answers, also for a skipped version or with the daily check turned off.</summary>
        public void CheckNow()
        {
            if (_checking) return;
            _checking = true;
            SsmsBridge.Status("SlateGate: checking for updates...");
            _package.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    bool ok = await Task.Run(() => _checker.Check());
                    await _package.JoinableTaskFactory.SwitchToMainThreadAsync();
                    SsmsBridge.Status("");
                    var v = _checker.Available;
                    if (!ok) MessageBox.Show("SlateGate could not get the latest version from GitHub. Check your internet connection and try again.", "SlateGate");
                    else if (v == null) MessageBox.Show("You have the latest version of SlateGate (" + _checker.Current.ToString(3) + ").", "SlateGate");
                    else if (MessageBox.Show("SlateGate " + v.ToString(3) + " is available. You have " + _checker.Current.ToString(3) + ".\r\n\r\nOpen the download page? To install, close SSMS and run SlateGate-Setup.exe.", "SlateGate", MessageBoxButton.YesNo) == MessageBoxResult.Yes) OpenPage();
                }
                catch (Exception ex) { Log.Error("Check for updates failed", ex); }
                finally { _checking = false; }
            });
        }
    }
}
