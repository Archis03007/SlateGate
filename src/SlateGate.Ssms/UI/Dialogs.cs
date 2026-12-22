using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SlateGate.Core.Completion;
using SlateGate.Core.Formatting;
using SlateGate.Core.Settings;
using SlateGate.Core.Snippets;

namespace SlateGate.Ssms.UI
{
    internal static class Ui
    {
        public static Window Owner(Window w)
        {
            try
            {
                w.Owner = Application.Current != null ? Application.Current.MainWindow : null;
                w.WindowStartupLocation = w.Owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            }
            catch { w.WindowStartupLocation = WindowStartupLocation.CenterScreen; }
            w.ShowInTaskbar = false;
            w.FontSize = 13;
            return w;
        }

        public static TextBlock Header(string text)
        {
            return new TextBlock { Text = text, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 6) };
        }

        public static Button Button(string text, RoutedEventHandler click, bool isDefault = false, bool isCancel = false)
        {
            var b = new Button { Content = text, MinWidth = 84, Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0), IsDefault = isDefault, IsCancel = isCancel };
            if (click != null) b.Click += click;
            return b;
        }
    }

    internal sealed class OptionsWindow : Window
    {
        private readonly SlateGateSettings _s;
        private readonly List<Action> _apply = new List<Action>();
        private readonly TabControl _tabs = new TabControl { Margin = new Thickness(12, 12, 12, 0), MinHeight = 420 };
        private StackPanel _panel;

        public OptionsWindow()
        {
            _s = SlateGateSettings.Load();
            Title = "SlateGate Options";
            Width = 580;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Owner(this);

            Tab("Formatting");
            Combo("Keyword case", _s.Format.KeywordCase, v => _s.Format.KeywordCase = v);
            Combo("Function case", _s.Format.FunctionCase, v => _s.Format.FunctionCase = v);
            Combo("Data type case", _s.Format.DataTypeCase, v => _s.Format.DataTypeCase = v);
            Number("Indent size", _s.Format.IndentSize, v => _s.Format.IndentSize = Math.Max(1, Math.Min(16, v)));
            Check("Indent with tabs", _s.Format.UseTabs, v => _s.Format.UseTabs = v);
            Check("Put commas at the start of the line", _s.Format.LeadingCommas, v => _s.Format.LeadingCommas = v);
            Check("Put each SELECT column on its own line", _s.Format.SelectListOnNewLine, v => _s.Format.SelectListOnNewLine = v);
            Check("Indent JOINs under FROM", _s.Format.IndentJoins, v => _s.Format.IndentJoins = v);
            Check("Put AND / OR on new lines", _s.Format.BreakAndOr, v => _s.Format.BreakAndOr = v);

            Check("Change keyword case while typing (select -> SELECT)", _s.AutoCaseKeywords, v => _s.AutoCaseKeywords = v);

            Tab("Suggestions");
            Check("Enable SlateGate suggestions", _s.CompletionEnabled, v => _s.CompletionEnabled = v);
            Check("Show suggestions automatically while typing", _s.AutoTrigger, v => _s.AutoTrigger = v);
            Check("Insert schema name with tables (dbo.Table)", _s.QualifyObjectsWithSchema, v => _s.QualifyObjectsWithSchema = v);
            Check("Add an alias automatically when inserting a table (Customers AS c)", _s.AutoAlias, v => _s.AutoAlias = v);
            Check("Write AS before the alias", _s.AliasUseAs, v => _s.AliasUseAs = v);
            Check("Prefix columns with the table alias when several tables are used", _s.QualifyColumns, v => _s.QualifyColumns = v);
            Check("Accept the selected suggestion with Space", _s.CommitOnSpace, v => _s.CommitOnSpace = v);
            Check("Turn off the SSMS built-in suggestion list (recommended)", _s.SuppressBuiltInAutoList, v => _s.SuppressBuiltInAutoList = v);

            Tab("Smart features");
            Check("List items you pick often first", _s.LearnFromUsage, v => _s.LearnFromUsage = v);
            Check("Find names in spite of typing mistakes (custmer -> Customers)", _s.TypoTolerant, v => _s.TypoTolerant = v);
            Check("Suggest joins from existing code and matching column names", _s.SmartJoins, v => _s.SmartJoins = v);
            Check("Reload the schema automatically when an object changes", _s.AutoRefreshSchema, v => _s.AutoRefreshSchema = v);
            Check("Show function arguments while typing", _s.SignatureHelpEnabled, v => _s.SignatureHelpEnabled = v);
            Check("Show details when pointing at a name", _s.HoverInfoEnabled, v => _s.HoverInfoEnabled = v);
            Check("Underline likely mistakes (UPDATE without WHERE, unknown columns ...)", _s.LiveWarnings, v => _s.LiveWarnings = v);
            Check("Suggest values from small lookup tables (reads up to 50 rows per table)", _s.SuggestLookupValues, v => _s.SuggestLookupValues = v);
            _panel.Children.Add(new TextBlock
            {
                Text = "Lookup values are kept in memory only. Changes to joins and lookup values apply after Refresh Suggestions (Ctrl+Shift+D).",
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(20, 0, 0, 8)
            });
            var forget = Ui.Button("Forget what I use often", (s, e) => { UsageStore.Instance.Clear(); ((Button)s).Content = "Forgotten"; ((Button)s).IsEnabled = false; });
            forget.HorizontalAlignment = HorizontalAlignment.Left;
            forget.Margin = new Thickness(0, 6, 0, 0);
            _panel.Children.Add(forget);

            Tab("Other");
            Check("Enable snippets (type a shortcut, press Tab)", _s.SnippetsEnabled, v => _s.SnippetsEnabled = v);
            Check("Show aggregates for selected results grid cells", _s.GridAggregatesEnabled, v => _s.GridAggregatesEnabled = v);
            Check("Tell me when a new SlateGate version is available (asks GitHub once a day)", _s.CheckForUpdates, v => _s.CheckForUpdates = v);
            Check("Detailed logging", _s.VerboseLog, v => _s.VerboseLog = v);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(12, 12, 12, 12) };
            buttons.Children.Add(Ui.Button("Help", (s, e) => HelpWindow.Open()));
            buttons.Children.Add(Ui.Button("Open settings folder", (s, e) => { try { Process.Start(SlateGateSettings.Folder); } catch { } }));
            buttons.Children.Add(Ui.Button("OK", (s, e) => { foreach (var a in _apply) a(); _s.Save(); DialogResult = true; }, isDefault: true));
            buttons.Children.Add(Ui.Button("Cancel", null, isCancel: true));
            var root = new StackPanel();
            root.Children.Add(_tabs);
            root.Children.Add(buttons);
            Content = root;
        }

        /// <summary>Starts a new tab; the options added next go on it.</summary>
        private void Tab(string title)
        {
            _panel = new StackPanel { Margin = new Thickness(12, 10, 12, 10) };
            _tabs.Items.Add(new TabItem { Header = title, Content = _panel, Padding = new Thickness(12, 5, 12, 5) });
        }

        private void Check(string label, bool value, Action<bool> set)
        {
            var c = new CheckBox { Content = label, IsChecked = value, Margin = new Thickness(0, 3, 0, 3) };
            _panel.Children.Add(c);
            _apply.Add(() => set(c.IsChecked == true));
        }

        private void Row(string label, FrameworkElement editor)
        {
            var g = new System.Windows.Controls.Grid { Margin = new Thickness(0, 3, 0, 3) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) });
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center };
            g.Children.Add(t);
            System.Windows.Controls.Grid.SetColumn(editor, 1);
            g.Children.Add(editor);
            _panel.Children.Add(g);
        }

        private void Combo(string label, CaseStyle value, Action<CaseStyle> set)
        {
            var c = new ComboBox { ItemsSource = new[] { "UPPERCASE", "lowercase", "Leave as typed" }, SelectedIndex = (int)value };
            Row(label, c);
            _apply.Add(() => set((CaseStyle)Math.Max(0, c.SelectedIndex)));
        }

        private void Number(string label, int value, Action<int> set)
        {
            var t = new TextBox { Text = value.ToString(), Width = 60, HorizontalAlignment = HorizontalAlignment.Left };
            Row(label, t);
            _apply.Add(() => { int v; if (int.TryParse(t.Text, out v)) set(v); });
        }
    }

    /// <summary>Asks for the new name of an alias. "NewName" is set when the user confirms.</summary>
    internal sealed class RenameWindow : Window
    {
        public string NewName { get; private set; }

        public RenameWindow(string oldName, int uses, Func<string, string> check)
        {
            Title = "Rename alias";
            Width = 380;
            SizeToContent = SizeToContent.Height;
            ResizeMode = ResizeMode.NoResize;
            Ui.Owner(this);
            var panel = new StackPanel { Margin = new Thickness(16) };
            panel.Children.Add(new TextBlock { Text = "New name for '" + oldName + "' (" + uses + (uses == 1 ? " place)" : " places)"), Margin = new Thickness(0, 0, 0, 6) });
            var box = new TextBox { Text = oldName, Padding = new Thickness(3) };
            var error = new TextBlock { Foreground = Brushes.Firebrick, TextWrapping = TextWrapping.Wrap, MinHeight = 20, Margin = new Thickness(0, 4, 0, 6) };
            var ok = Ui.Button("Rename", (s, e) => { NewName = box.Text.Trim(); DialogResult = true; }, isDefault: true);
            box.TextChanged += (s, e) => { string problem = check(box.Text); error.Text = problem ?? ""; ok.IsEnabled = problem == null; };
            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            buttons.Children.Add(ok);
            buttons.Children.Add(Ui.Button("Cancel", null, isCancel: true));
            panel.Children.Add(box);
            panel.Children.Add(error);
            panel.Children.Add(buttons);
            Content = panel;
            Loaded += (s, e) => { box.Focus(); box.SelectAll(); };
        }
    }

    internal sealed class SnippetWindow : Window
    {
        private readonly List<Snippet> _items;
        private readonly ListBox _list = new ListBox { MinWidth = 220 };
        private readonly TextBox _shortcut = new TextBox();
        private readonly TextBox _description = new TextBox();
        private readonly TextBox _body = new TextBox { AcceptsReturn = true, AcceptsTab = true, FontFamily = new FontFamily("Consolas"), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, TextWrapping = TextWrapping.NoWrap };
        private Snippet _current;
        private bool _loading;

        public SnippetWindow()
        {
            _items = SnippetStore.Load().All.Select(s => new Snippet { Shortcut = s.Shortcut, Description = s.Description, Body = s.Body }).ToList();
            Title = "SlateGate Snippet Manager";
            Width = 860; Height = 560; MinWidth = 640; MinHeight = 400;
            Ui.Owner(this);

            var root = new DockPanel { Margin = new Thickness(12) };

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            buttons.Children.Add(Ui.Button("New", (s, e) => AddNew()));
            buttons.Children.Add(Ui.Button("Delete", (s, e) => DeleteCurrent()));
            buttons.Children.Add(Ui.Button("Restore defaults", (s, e) => RestoreDefaults()));
            buttons.Children.Add(Ui.Button("Save", (s, e) => Save(), isDefault: false));
            buttons.Children.Add(Ui.Button("Close", null, isCancel: true));
            DockPanel.SetDock(buttons, Dock.Bottom);
            root.Children.Add(buttons);

            var help = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap, Foreground = Brushes.DimGray, Margin = new Thickness(0, 8, 0, 0),
                Text = "Type the shortcut in a query window and press Tab. Placeholders: $CURSOR$ (where the cursor lands), $DATE$, $TIME$, $DATETIME$, $USER$, $SERVER$, $DBNAME$, $PASTE$ (clipboard), $GUID$."
            };
            DockPanel.SetDock(help, Dock.Bottom);
            root.Children.Add(help);

            DockPanel.SetDock(_list, Dock.Left);
            _list.Margin = new Thickness(0, 0, 12, 0);
            _list.SelectionChanged += (s, e) => LoadCurrent();
            root.Children.Add(_list);

            var right = new DockPanel();
            var top = new StackPanel();
            top.Children.Add(new TextBlock { Text = "Shortcut" });
            top.Children.Add(_shortcut);
            top.Children.Add(new TextBlock { Text = "Description", Margin = new Thickness(0, 8, 0, 0) });
            top.Children.Add(_description);
            top.Children.Add(new TextBlock { Text = "Code", Margin = new Thickness(0, 8, 0, 0) });
            DockPanel.SetDock(top, Dock.Top);
            right.Children.Add(top);
            right.Children.Add(_body);
            root.Children.Add(right);
            Content = root;

            _shortcut.TextChanged += (s, e) => Store();
            _description.TextChanged += (s, e) => Store();
            _body.TextChanged += (s, e) => Store();
            RefreshList(_items.FirstOrDefault());
        }

        private void RefreshList(Snippet select)
        {
            _loading = true;
            _list.ItemsSource = null;
            _list.ItemsSource = _items.OrderBy(s => s.Shortcut, StringComparer.OrdinalIgnoreCase).ToList();
            _loading = false;
            _list.SelectedItem = select;
            if (select != null) _list.ScrollIntoView(select);
        }

        private void LoadCurrent()
        {
            if (_loading) return;
            _current = _list.SelectedItem as Snippet;
            _loading = true;
            _shortcut.Text = _current != null ? _current.Shortcut : "";
            _description.Text = _current != null ? _current.Description : "";
            _body.Text = _current != null ? _current.Body.Replace("\r\n", "\n").Replace("\n", "\r\n") : "";
            _loading = false;
            _shortcut.IsEnabled = _description.IsEnabled = _body.IsEnabled = _current != null;
        }

        private void Store()
        {
            if (_loading || _current == null) return;
            _current.Shortcut = _shortcut.Text.Trim();
            _current.Description = _description.Text;
            _current.Body = _body.Text.Replace("\r\n", "\n");
        }

        private void AddNew()
        {
            var s = new Snippet { Shortcut = "new", Description = "New snippet", Body = "$CURSOR$" };
            _items.Add(s);
            RefreshList(s);
            _shortcut.Focus();
            _shortcut.SelectAll();
        }

        private void DeleteCurrent()
        {
            if (_current == null) return;
            if (MessageBox.Show(this, "Delete snippet '" + _current.Shortcut + "'?", "SlateGate", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _items.Remove(_current);
            _current = null;
            RefreshList(_items.FirstOrDefault());
        }

        private void RestoreDefaults()
        {
            if (MessageBox.Show(this, "Add the built-in snippets again? Snippets with the same shortcut are replaced; your other snippets are kept.", "SlateGate", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            foreach (var d in SnippetStore.Defaults())
            {
                _items.RemoveAll(x => string.Equals(x.Shortcut, d.Shortcut, StringComparison.OrdinalIgnoreCase));
                _items.Add(d);
            }
            RefreshList(_items.FirstOrDefault());
        }

        private void Save()
        {
            var dup = _items.GroupBy(s => s.Shortcut, StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1 || string.IsNullOrWhiteSpace(g.Key));
            if (dup != null)
            {
                MessageBox.Show(this, string.IsNullOrWhiteSpace(dup.Key) ? "A snippet has an empty shortcut." : "The shortcut '" + dup.Key + "' is used more than once.", "SlateGate", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            var store = new SnippetStore();
            store.Set(_items);
            store.Save();
            var keep = _current;
            RefreshList(keep);
            Title = "SlateGate Snippet Manager - saved " + DateTime.Now.ToString("HH:mm:ss");
        }
    }
}
