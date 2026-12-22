using System;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SlateGate.Core.Analysis;
using SlateGate.Core.Completion;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Sql;
using SlateGate.Ssms.UI;

namespace SlateGate.Ssms.Editor
{
    /// <summary>Go to definition (F12) and rename alias (F2).</summary>
    internal static class EditorCommands
    {
        public static void GoToDefinition()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = SsmsBridge.ActiveView();
            if (view == null || !SsmsBridge.IsSql(view)) { SsmsBridge.Status("SlateGate: click inside a query window first."); return; }
            string text = view.TextSnapshot.GetText();
            int caret = view.Caret.Position.BufferPosition.Position;
            var conn = SsmsBridge.GetActiveConnection(text.Substring(0, caret));
            var symbol = Symbols.Find(text, caret, SsmsBridge.Metadata(conn));
            if (symbol == null)
            {
                SsmsBridge.Status("SlateGate: no definition found here. If the schema is still loading, try again in a moment.");
                return;
            }
            if (symbol.DeclaredAt >= 0 && symbol.DeclaredAt != symbol.Start)
            {
                view.Caret.MoveTo(new SnapshotPoint(view.TextSnapshot, symbol.DeclaredAt));
                view.Caret.EnsureVisible();
                return;
            }
            var o = symbol.Object;
            if (o == null || conn == null) { SsmsBridge.Status("SlateGate: '" + symbol.Name + "' has no script to open."); return; }
            string database = o.Owner != null ? o.Owner.Database : conn.Database;
            string header = "USE " + SqlKeywords.Quote(database) + ";\r\nGO\r\n\r\n";
            if (o.Type == DbObjectType.Table || o.Type == DbObjectType.Synonym)
            {
                if (o.Type == DbObjectType.Synonym) SsmsBridge.Status("SlateGate: synonym for " + o.SynonymFor);
                else Open(conn, header + Symbols.TableScript(o));
                return;
            }
            SsmsBridge.Status("SlateGate: reading " + o.FullName + "...");
            ThreadHelper.JoinableTaskFactory.RunAsync(async () =>
            {
                try
                {
                    string definition = await Task.Run(() => MetadataLoader.Definition(conn.ForDatabase(database)(), database, o.Schema, o.Name));
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    if (definition == null) { SsmsBridge.Status("SlateGate: the script of " + o.FullName + " is encrypted or you may not read it."); return; }
                    Open(conn, header + definition.Replace("\r\n", "\n").Replace("\n", "\r\n") + "\r\n");
                    SsmsBridge.Status("SlateGate: opened " + o.FullName + ".");
                }
                catch (Exception ex)
                {
                    Log.Error("Go to definition failed", ex);
                    await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync();
                    SsmsBridge.Status("SlateGate: could not read the script. " + ex.Message);
                }
            }).FileAndForget("slategate/gotodefinition");
        }

        private static void Open(ActiveConnection conn, string script)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            bool opened = false;
            try { opened = SsmsBridge.OpenScript(conn, script); }
            catch (Exception ex) { Log.Warn("Could not open a query window", ex); }
            if (opened) return;
            try
            {
                System.Windows.Clipboard.SetText(script);
                System.Windows.MessageBox.Show("SlateGate could not open a new query window, so the script is on the clipboard. Paste it with Ctrl+V.", "SlateGate");
            }
            catch (Exception ex) { Log.Error("Could not copy the script", ex); }
        }

        public static void RenameAlias()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = SsmsBridge.ActiveView();
            if (view == null || !SsmsBridge.IsSql(view)) { SsmsBridge.Status("SlateGate: click inside a query window first."); return; }
            var snapshot = view.TextSnapshot;
            var rename = AliasRenamer.Find(snapshot.GetText(), view.Caret.Position.BufferPosition.Position);
            if (rename.Error != null) { SsmsBridge.Status("SlateGate: " + rename.Error); return; }
            var dialog = new RenameWindow(rename.OldName, rename.Spans.Count, rename.Check);
            if (dialog.ShowDialog() != true || dialog.NewName == rename.OldName) return;
            if (view.TextSnapshot != snapshot) { SsmsBridge.Status("SlateGate: the script changed, please try again."); return; }
            string name = SqlKeywords.Quote(dialog.NewName);
            using (var edit = view.TextBuffer.CreateEdit())
            {
                foreach (var s in rename.Spans) edit.Replace(new Span(s.Key, s.Value), name);
                edit.Apply();
            }
            SsmsBridge.Status("SlateGate: renamed in " + rename.Spans.Count + (rename.Spans.Count == 1 ? " place." : " places."));
        }
    }
}
