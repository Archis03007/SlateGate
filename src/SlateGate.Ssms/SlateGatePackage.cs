using System;
using System.ComponentModel.Design;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SlateGate.Core.Completion;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Formatting;
using SlateGate.Core.Settings;
using SlateGate.Ssms.Editor;
using SlateGate.Ssms.Grid;
using SlateGate.Ssms.UI;
using Task = System.Threading.Tasks.Task;

namespace SlateGate.Ssms
{
    [PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
    [InstalledProductRegistration("SlateGate", "T-SQL IntelliSense, snippets, formatting, live warnings and grid tools for SSMS. By Archis03007.", "1.5.0")]
    [ProvideMenuResource("Menus.ctmenu", 1)]
    [ProvideAutoLoad(Microsoft.VisualStudio.VSConstants.UICONTEXT.NoSolution_string, PackageAutoLoadFlags.BackgroundLoad)]
    [ProvideAutoLoad(Microsoft.VisualStudio.VSConstants.UICONTEXT.ShellInitialized_string, PackageAutoLoadFlags.BackgroundLoad)]
    [Guid(PackageGuidString)]
    public sealed class SlateGatePackage : AsyncPackage
    {
        public const string PackageGuidString = "7d3a5c1e-9b42-4f6a-8e15-2c6b0a94d7f1";
        public static readonly Guid CommandSet = new Guid("3f8e2b7a-5c19-4d83-a6f4-91e0b7c2d5a8");

        private const int CmdFormat = 0x0100, CmdRefresh = 0x0101, CmdSnippets = 0x0102, CmdOptions = 0x0103, CmdOpenLog = 0x0104, CmdAbout = 0x0105, CmdExpandStar = 0x0106, CmdResultsGrid = 0x0107,
            CmdGoToDefinition = 0x0108, CmdRenameAlias = 0x0109, CmdHelp = 0x010A, CmdCheckUpdates = 0x010B, CmdUpdateAvailable = 0x010C, CmdMultiCursor = 0x0110;

        private GridMonitor _gridMonitor;
        private UpdateNotifier _updates;

        protected override async Task InitializeAsync(CancellationToken cancellationToken, IProgress<ServiceProgressData> progress)
        {
            try
            {
                SgServices.EnsureLoaded();
                Log.Prune(14);
                Log.Info("SlateGate " + typeof(SlateGatePackage).Assembly.GetName().Version + " starting");
                await JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);

                var mcs = await GetServiceAsync(typeof(IMenuCommandService)) as OleMenuCommandService;
                if (mcs != null)
                {
                    Add(mcs, CmdFormat, FormatSql);
                    Add(mcs, CmdExpandStar, ExpandStar);
                    Add(mcs, CmdRefresh, RefreshSuggestions);
                    Add(mcs, CmdSnippets, () => new SnippetWindow().ShowDialog());
                    Add(mcs, CmdOptions, () => new OptionsWindow().ShowDialog());
                    Add(mcs, CmdOpenLog, () => { System.IO.Directory.CreateDirectory(Log.Directory); Process.Start(Log.Directory); });
                    Add(mcs, CmdAbout, About);
                    Add(mcs, CmdResultsGrid, OpenResultsGrid);
                    Add(mcs, CmdGoToDefinition, EditorCommands.GoToDefinition);
                    Add(mcs, CmdRenameAlias, EditorCommands.RenameAlias);
                    Add(mcs, CmdHelp, HelpWindow.Open);
                    _updates = new UpdateNotifier(this);
                    Add(mcs, CmdCheckUpdates, _updates.CheckNow);
                    var available = Add(mcs, CmdUpdateAvailable, _updates.OpenPage);
                    available.Visible = false;
                    available.BeforeQueryStatus += (s, e) =>
                    {
                        string text = _updates.MenuText;
                        available.Visible = text != null;
                        if (text != null) available.Text = text;
                    };
                    // Same order as in the .vsct file.
                    var cursors = new Action<IWpfTextView>[]
                    {
                        MultiCursorCommands.AddNext, MultiCursorCommands.SkipNext, MultiCursorCommands.RemoveLast, MultiCursorCommands.AddAll, MultiCursorCommands.ListItems,
                        MultiCursorCommands.Above, MultiCursorCommands.Below, MultiCursorCommands.LineEnds, MultiCursorCommands.Numbers
                    };
                    for (int i = 0; i < cursors.Length; i++)
                    {
                        var command = cursors[i];
                        Add(mcs, CmdMultiCursor + i, () => MultiCursorCommands.Run(command));
                    }
                }
                GridMonitor.GridSeen += HookGridMenu;
                _gridMonitor = new GridMonitor();
                _gridMonitor.Start();
                if (_updates != null) _ = JoinableTaskFactory.RunAsync(() => _updates.RunAsync(DisposalToken));
                Log.Info("SlateGate ready");
            }
            catch (Exception ex)
            {
                Log.Error("SlateGate failed to initialize", ex);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) UsageStore.Instance.Flush();
            base.Dispose(disposing);
        }

        private static OleMenuCommand Add(OleMenuCommandService mcs, int id, Action action)
        {
            var command = new OleMenuCommand((s, e) =>
            {
                try { action(); }
                catch (Exception ex)
                {
                    Log.Error("Command 0x" + id.ToString("x") + " failed", ex);
                    System.Windows.MessageBox.Show("SlateGate hit an error: " + ex.Message + "\r\n\r\nDetails are in the log (SlateGate > Open Log Folder).", "SlateGate");
                }
            }, new CommandID(CommandSet, id));
            mcs.AddCommand(command);
            return command;
        }

        private static void FormatSql()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = SsmsBridge.ActiveView();
            if (view == null) { SsmsBridge.Status("SlateGate: click inside a query window first."); return; }

            var snapshot = view.TextSnapshot;
            bool whole = view.Selection.IsEmpty;
            var span = whole ? new SnapshotSpan(snapshot, 0, snapshot.Length) : new SnapshotSpan(view.Selection.Start.Position, view.Selection.End.Position);
            string text = span.GetText();
            if (string.IsNullOrWhiteSpace(text)) return;

            // A selection keeps the indentation of its first line.
            string indent = "";
            if (!whole)
            {
                var line = snapshot.GetLineFromPosition(span.Start.Position);
                string lt = line.GetText();
                int ws = 0;
                while (ws < lt.Length && (lt[ws] == ' ' || lt[ws] == '\t')) ws++;
                indent = lt.Substring(0, ws);
            }

            var result = SqlFormatter.Format(text, SlateGateSettings.Current.Format);
            if (result.Error != null)
            {
                Log.Warn("Format refused: " + result.Error);
                SsmsBridge.Status("SlateGate: " + result.Error);
                return;
            }
            string formatted = result.Text;
            if (indent.Length > 0)
            {
                string nl = formatted.Contains("\r\n") ? "\r\n" : "\n";
                formatted = formatted.Replace(nl, nl + indent);
                if (span.Start.Position == snapshot.GetLineFromPosition(span.Start.Position).Start.Position) formatted = indent + formatted.TrimStart(' ', '\t');
            }
            if (formatted == text) { SsmsBridge.Status("SlateGate: already formatted."); return; }

            int caretLine = view.Caret.Position.BufferPosition.GetContainingLine().LineNumber;
            using (var edit = view.TextBuffer.CreateEdit())
            {
                edit.Replace(span, formatted);
                edit.Apply();
            }
            if (whole)
            {
                var ns = view.TextSnapshot;
                var l = ns.GetLineFromLineNumber(Math.Min(caretLine, ns.LineCount - 1));
                view.Caret.MoveTo(l.Start);
                view.Caret.EnsureVisible();
            }
            SsmsBridge.Status("SlateGate: formatted.");
        }

        private static void ExpandStar()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = SsmsBridge.ActiveView();
            if (view == null) return;
            var snapshot = view.TextSnapshot;
            int caret = view.Caret.Position.BufferPosition.Position;
            string text = snapshot.GetText();
            var conn = SsmsBridge.GetActiveConnection(text.Substring(0, caret));
            if (conn == null) { SsmsBridge.Status("SlateGate: this query window is not connected."); return; }
            var md = SsmsBridge.Metadata(conn);
            var exp = CompletionEngine.ExpandStar(text, caret, md);
            if (exp.Error != null) { SsmsBridge.Status("SlateGate: " + exp.Error); return; }
            view.TextBuffer.Replace(new Span(exp.Start, exp.Length), exp.Text);
        }

        private static void RefreshSuggestions()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            MetadataCache.Instance.Clear();
            SlateGateSettings.Load();
            Core.Snippets.SnippetStore.Load();
            var view = SsmsBridge.ActiveView();
            string msg = "SlateGate: suggestions cache cleared.";
            if (view != null)
            {
                var conn = SsmsBridge.GetActiveConnection(view.TextSnapshot.GetText(0, view.Caret.Position.BufferPosition.Position));
                if (conn != null)
                {
                    SsmsBridge.Metadata(conn);
                    msg = "SlateGate: reloading schema for " + conn.Server + " / " + conn.Database + "...";
                }
            }
            SsmsBridge.Status(msg);
        }

        private static void OpenResultsGrid()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var grid = GridMonitor.LastGrid;
            if (grid == null)
            {
                System.Windows.MessageBox.Show("Run a query, click a cell in the results grid, then open SlateGate Grid again (Ctrl+Shift+G).", "SlateGate Grid");
                return;
            }
            ResultsWindow.ShowFor(grid);
        }

        /// <summary>Adds "Open in SlateGate Grid" to the right-click menu of an SSMS results grid, where SSMS uses a WinForms menu.</summary>
        private static void HookGridMenu(System.Windows.Forms.Control grid)
        {
            // Ctrl+Shift+G straight on the grid, in case the shell's key binding does not reach it.
            grid.KeyDown += (s, e) =>
            {
                if (e.KeyCode == System.Windows.Forms.Keys.G && e.Control && e.Shift && !e.Alt)
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    try { ResultsWindow.ShowFor(grid); }
                    catch (Exception ex) { Log.Error("SlateGate Grid failed", ex); System.Windows.MessageBox.Show("SlateGate Grid hit an error: " + ex.Message, "SlateGate"); }
                }
            };
            var strip = grid.ContextMenuStrip;
            if (strip == null) return;   // SSMS 22 uses a shell menu instead; SlateGate adds its entry there through the .vsct
            foreach (System.Windows.Forms.ToolStripItem i in strip.Items) if ((i.Tag as string) == "SlateGate") return;
            var item = new System.Windows.Forms.ToolStripMenuItem("Open in SlateGate Grid") { Tag = "SlateGate", ShortcutKeyDisplayString = "Ctrl+Shift+G" };
            item.Click += (s, e) =>
            {
                try { ResultsWindow.ShowFor(grid); }
                catch (Exception ex) { Log.Error("SlateGate Grid failed", ex); System.Windows.MessageBox.Show("SlateGate Grid hit an error: " + ex.Message, "SlateGate"); }
            };
            strip.Items.Add(new System.Windows.Forms.ToolStripSeparator { Tag = "SlateGate" });
            strip.Items.Add(item);
        }

        private static void About()
        {
            string err = MetadataCache.Instance.LastError;
            System.Windows.MessageBox.Show(
                "SlateGate " + typeof(SlateGatePackage).Assembly.GetName().Version.ToString(3) + "\r\n\r\n" +
                "Smart T-SQL tools for SQL Server Management Studio.\r\n" +
                "For all features and shortcuts press Ctrl+B, Ctrl+H (SlateGate > Help & Shortcuts).\r\n\r\n" +
                "Settings: " + SlateGateSettings.Folder + "\r\n" +
                "Log: " + Log.Directory +
                (string.IsNullOrEmpty(err) ? "" : "\r\n\r\nLast schema load error: " + err),
                "About SlateGate");
        }
    }
}
