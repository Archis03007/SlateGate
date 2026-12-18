using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Grid;
using WGrid = System.Windows.Controls.Grid;
using SortKey = SlateGate.Core.Grid.SortKey;

namespace SlateGate.Ssms.UI
{
    /// <summary>One displayed row: an index into the table, with an indexer for column bindings ("[3]").</summary>
    public sealed class ResultRow
    {
        private readonly string[] _cells;
        public readonly int Index;
        public ResultRow(string[] cells, int index) { _cells = cells; Index = index; }
        public string this[int i] { get { return _cells[i] ?? "NULL"; } }
        public string Raw(int i) { return _cells[i]; }
    }

    /// <summary>
    /// SlateGate Grid: a copy of one SSMS result set with sorting, filter dropdowns on every column header,
    /// quick search, selection totals and copy helpers. Works on the rows already returned; never re-runs the query.
    /// Runs on its own UI thread so SSMS does not intercept its keyboard input.
    /// </summary>
    internal sealed class ResultsWindow : Window
    {
        private readonly ResultTable _table;
        private readonly ResourceDictionary _palette = new ResourceDictionary();
        private readonly ResourceDictionary _styles = SgTheme.Styles();
        private readonly bool? _forceDark;
        private bool _dark;

        private readonly DataGrid _grid = new DataGrid();
        private readonly TextBox _search = new TextBox();
        private readonly TextBlock _searchHint = new TextBlock();
        private readonly Button _searchClear = new Button();
        private readonly TextBlock _rowsText = new TextBlock();
        private readonly TextBlock _stateText = new TextBlock();
        private readonly TextBlock _totals = new TextBlock();
        private readonly Button _clearFilters = new Button();
        private readonly Button _clearSort = new Button();
        private readonly List<TextBlock> _sortMarks = new List<TextBlock>();
        private readonly List<Button> _filterButtons = new List<Button>();
        private List<ResultRow> _rows = new List<ResultRow>();
        private Popup _popup;

        public ResultsWindow(ResultTable table, string title, bool? forceDark = null)
        {
            _table = table;
            _forceDark = forceDark;
            Title = string.IsNullOrEmpty(title) ? "SlateGate Grid" : title;
            Width = Math.Min(1300, SystemParameters.WorkArea.Width * 0.8);
            Height = Math.Min(780, SystemParameters.WorkArea.Height * 0.75);
            MinWidth = 520;
            MinHeight = 300;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 12.5;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
            try
            {
                string icon = Path.Combine(Path.GetDirectoryName(typeof(ResultsWindow).Assembly.Location) ?? "", "icon.png");
                if (File.Exists(icon)) Icon = BitmapFrame.Create(new Uri(icon));
            }
            catch { }

            Resources.MergedDictionaries.Add(_styles);
            Resources.MergedDictionaries.Add(_palette);
            _dark = _forceDark ?? SgTheme.SystemIsDark();
            SgTheme.ApplyPalette(_palette, _dark);
            SetResourceReference(BackgroundProperty, "SgBg");
            SetResourceReference(ForegroundProperty, "SgText");

            var root = new DockPanel();
            root.Children.Add(BuildToolbar());
            root.Children.Add(BuildStatusBar());
            BuildGrid();
            root.Children.Add(_grid);
            Content = root;

            PreviewKeyDown += OnKey;
            SourceInitialized += (s, e) => SgTheme.TitleBar(this, _dark);
            Loaded += (s, e) => { Refresh(); _grid.Focus(); };
            if (_forceDark == null)
            {
                SystemEvents.UserPreferenceChanged += OnSystemTheme;
                Closed += (s, e) => SystemEvents.UserPreferenceChanged -= OnSystemTheme;
            }
        }

        /// <summary>Reads the SSMS grid (on the SSMS UI thread), then opens the window on a thread of its own.</summary>
        public static void ShowFor(System.Windows.Forms.Control ssmsGrid)
        {
            ResultTable table;
            var old = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try { table = Grid.GridReader.Read(ssmsGrid); }
            finally { Mouse.OverrideCursor = old; }
            Log.Info("SlateGate Grid opened: " + table.Rows.Count + " rows x " + table.Columns.Count + " columns" + (table.Truncated ? " (truncated)" : ""));

            var thread = new Thread(() =>
            {
                try
                {
                    Dispatcher.CurrentDispatcher.UnhandledException += (s, e) =>
                    {
                        Log.Error("SlateGate Grid error", e.Exception);
                        e.Handled = true;
                    };
                    var w = new ResultsWindow(table, "SlateGate Grid \u2014 " + table.Rows.Count.ToString("N0") + " rows");
                    w.Closed += (s, e) => Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    w.Show();
                    w.Activate();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    Log.Error("SlateGate Grid thread failed", ex);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Name = "SlateGate Grid";
            thread.Start();
        }

        private void OnSystemTheme(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Color && e.Category != UserPreferenceCategory.VisualStyle) return;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                bool dark = SgTheme.SystemIsDark();
                if (dark == _dark) return;
                _dark = dark;
                SgTheme.ApplyPalette(_palette, dark);
                SgTheme.TitleBar(this, dark);
            }));
        }

        // ---------------------------------------------------------------- layout

        private static TextBlock Glyph(string glyph, double size = 12)
        {
            return new TextBlock { Text = glyph, FontFamily = new FontFamily(SgTheme.IconFont), FontSize = size, VerticalAlignment = VerticalAlignment.Center };
        }

        private static object IconLabel(string glyph, string text)
        {
            var p = new StackPanel { Orientation = Orientation.Horizontal };
            var i = Glyph(glyph, 12);
            i.Margin = new Thickness(0, 1, 7, 0);
            p.Children.Add(i);
            p.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            return p;
        }

        private UIElement BuildToolbar()
        {
            var outer = new Border { BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(14, 10, 14, 10) };
            outer.SetResourceReference(Border.BackgroundProperty, "SgSurface");
            outer.SetResourceReference(Border.BorderBrushProperty, "SgBorder");
            DockPanel.SetDock(outer, Dock.Top);

            var bar = new DockPanel { LastChildFill = true };
            outer.Child = bar;

            var buttons = new StackPanel { Orientation = Orientation.Horizontal };
            DockPanel.SetDock(buttons, Dock.Right);
            _clearFilters.Content = IconLabel("\uE894", "Clear filters");
            _clearFilters.Click += (s, e) => { _table.Filters.Clear(); _search.Text = ""; _table.Search = null; Refresh(); };
            _clearFilters.Margin = new Thickness(8, 0, 0, 0);
            _clearSort.Content = IconLabel("\uE8CB", "Clear sort");
            _clearSort.Click += (s, e) => { _table.Sort.Clear(); Refresh(); };
            _clearSort.Margin = new Thickness(8, 0, 0, 0);
            var export = new Button { Content = IconLabel("\uE896", "Export CSV"), Margin = new Thickness(8, 0, 0, 0) };
            export.Click += (s, e) => ExportCsv();
            buttons.Children.Add(_clearFilters);
            buttons.Children.Add(_clearSort);
            buttons.Children.Add(export);
            bar.Children.Add(buttons);

            // Search box with icon, placeholder and clear button
            var searchHost = new WGrid { Width = 340, HorizontalAlignment = HorizontalAlignment.Left };
            _search.Padding = new Thickness(30, 6, 28, 6);
            _search.ToolTip = "Show rows where any column contains this text (Ctrl+F)";
            searchHost.Children.Add(_search);
            var glass = Glyph("\uE721", 12);
            glass.Margin = new Thickness(11, 0, 0, 0);
            glass.HorizontalAlignment = HorizontalAlignment.Left;
            glass.IsHitTestVisible = false;
            glass.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            searchHost.Children.Add(glass);
            _searchHint.Text = "Search all columns";
            _searchHint.Margin = new Thickness(31, 0, 0, 0);
            _searchHint.VerticalAlignment = VerticalAlignment.Center;
            _searchHint.IsHitTestVisible = false;
            _searchHint.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            searchHost.Children.Add(_searchHint);
            _searchClear.Content = "\uE711";
            _searchClear.SetResourceReference(StyleProperty, "SgIconButton");
            _searchClear.HorizontalAlignment = HorizontalAlignment.Right;
            _searchClear.VerticalAlignment = VerticalAlignment.Center;
            _searchClear.Margin = new Thickness(0, 0, 5, 0);
            _searchClear.FontSize = 10;
            _searchClear.ToolTip = "Clear search (Esc)";
            _searchClear.Visibility = Visibility.Collapsed;
            _searchClear.Click += (s, e) => { _search.Clear(); _search.Focus(); };
            searchHost.Children.Add(_searchClear);

            var debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(220) };
            debounce.Tick += (s, e) => { debounce.Stop(); _table.Search = _search.Text; Refresh(); };
            _search.TextChanged += (s, e) =>
            {
                bool empty = _search.Text.Length == 0;
                _searchHint.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
                _searchClear.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
                debounce.Stop();
                debounce.Start();
            };
            bar.Children.Add(searchHost);
            return outer;
        }

        private UIElement BuildStatusBar()
        {
            var outer = new Border { BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 7, 14, 7) };
            outer.SetResourceReference(Border.BackgroundProperty, "SgSurface");
            outer.SetResourceReference(Border.BorderBrushProperty, "SgBorder");
            DockPanel.SetDock(outer, Dock.Bottom);

            var bar = new DockPanel();
            outer.Child = bar;
            _totals.HorizontalAlignment = HorizontalAlignment.Right;
            _totals.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            DockPanel.SetDock(_totals, Dock.Right);
            bar.Children.Add(_totals);
            var left = new StackPanel { Orientation = Orientation.Horizontal };
            _rowsText.FontWeight = FontWeights.SemiBold;
            left.Children.Add(_rowsText);
            _stateText.Margin = new Thickness(14, 0, 0, 0);
            _stateText.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            left.Children.Add(_stateText);
            bar.Children.Add(left);
            return outer;
        }

        private void BuildGrid()
        {
            _grid.AutoGenerateColumns = false;
            _grid.IsReadOnly = true;
            _grid.CanUserAddRows = false;
            _grid.CanUserDeleteRows = false;
            _grid.CanUserResizeRows = false;
            _grid.CanUserReorderColumns = true;
            _grid.CanUserSortColumns = true;
            _grid.SelectionUnit = DataGridSelectionUnit.CellOrRowHeader;
            _grid.SelectionMode = DataGridSelectionMode.Extended;
            _grid.ClipboardCopyMode = DataGridClipboardCopyMode.ExcludeHeader;
            _grid.HeadersVisibility = DataGridHeadersVisibility.All;
            _grid.GridLinesVisibility = DataGridGridLinesVisibility.All;
            _grid.RowHeaderWidth = Math.Max(44, 16 + 7 * _table.Rows.Count.ToString(CultureInfo.InvariantCulture).Length);
            _grid.MinRowHeight = 26;
            _grid.EnableRowVirtualization = true;
            _grid.EnableColumnVirtualization = true;
            VirtualizingPanel.SetVirtualizationMode(_grid, VirtualizationMode.Recycling);
            _grid.LoadingRow += (s, e) => e.Row.Header = (e.Row.GetIndex() + 1).ToString(CultureInfo.CurrentCulture);
            _grid.Sorting += OnSorting;
            _grid.SelectedCellsChanged += (s, e) => UpdateTotals();
            _grid.ContextMenu = BuildContextMenu();

            foreach (var c in _table.Columns)
            {
                var style = new Style(typeof(TextBlock));
                style.Setters.Add(new Setter(TextBlock.PaddingProperty, new Thickness(10, 3, 10, 3)));
                style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis));
                style.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
                if (c.Kind == ColumnKind.Number) style.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
                var trigger = new Trigger { Property = TextBlock.TextProperty, Value = "NULL" };
                trigger.Setters.Add(new Setter(TextBlock.ForegroundProperty, new DynamicResourceExtension("SgNull")));
                trigger.Setters.Add(new Setter(TextBlock.FontStyleProperty, FontStyles.Italic));
                style.Triggers.Add(trigger);

                _grid.Columns.Add(new DataGridTextColumn
                {
                    Binding = new Binding("[" + c.Index + "]") { Mode = BindingMode.OneWay },
                    Header = BuildHeader(c),
                    SortMemberPath = c.Index.ToString(CultureInfo.InvariantCulture),
                    ElementStyle = style,
                    MinWidth = 70,
                    MaxWidth = 640
                });
            }
        }

        private UIElement BuildHeader(ResultColumn c)
        {
            var g = new WGrid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var stack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            stack.Children.Add(new TextBlock { Text = c.Name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            var type = new TextBlock { Text = c.SqlType ?? (c.Kind == ColumnKind.Number ? "number" : c.Kind == ColumnKind.Date ? "date" : "text"), FontSize = 11, Margin = new Thickness(0, 1, 0, 0) };
            type.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            stack.Children.Add(type);
            g.Children.Add(stack);
            g.ToolTip = c.Name + (c.SqlType != null ? "\n" + c.SqlType + (c.Nullable == true ? ", null" : c.Nullable == false ? ", not null" : "") : "") +
                        "\nClick to sort, Shift+click to add a sort column";

            var mark = Glyph("", 11);
            mark.Margin = new Thickness(6, 0, 0, 0);
            mark.SetResourceReference(TextBlock.ForegroundProperty, "SgAccent");
            WGrid.SetColumn(mark, 1);
            g.Children.Add(mark);
            _sortMarks.Add(mark);

            var btn = new Button { Content = "\uE71C", Margin = new Thickness(6, 0, 0, 0), ToolTip = "Filter " + c.Name, Padding = new Thickness(5) };
            btn.SetResourceReference(StyleProperty, "SgIconButton");
            int index = c.Index;
            btn.Click += (s, e) => { e.Handled = true; OpenFilter(btn, index); };
            WGrid.SetColumn(btn, 2);
            g.Children.Add(btn);
            _filterButtons.Add(btn);
            return g;
        }

        // ---------------------------------------------------------------- data

        internal void Refresh()
        {
            var old = Mouse.OverrideCursor;
            Mouse.OverrideCursor = Cursors.Wait;
            try
            {
                var order = _table.Apply();
                _rows = order.Select(i => new ResultRow(_table.Rows[i], i)).ToList();
                _grid.ItemsSource = _rows;
            }
            finally { Mouse.OverrideCursor = old; }

            for (int i = 0; i < _table.Columns.Count; i++)
            {
                var key = _table.Sort.FirstOrDefault(k => k.Column == i);
                int pos = key == null ? -1 : _table.Sort.IndexOf(key);
                _sortMarks[i].Text = key == null ? "" : (key.Descending ? "\uE74B" : "\uE74A");
                _sortMarks[i].ToolTip = key == null ? null : (key.Descending ? "Descending" : "Ascending") + (_table.Sort.Count > 1 ? " (sort " + (pos + 1) + ")" : "");
                ColumnFilter f;
                bool on = _table.Filters.TryGetValue(i, out f) && f.IsActive;
                var btn = _filterButtons[i];
                btn.SetResourceReference(ForegroundProperty, on ? "SgAccent" : "SgSubText");
                if (on) btn.SetResourceReference(BackgroundProperty, "SgAccentSoft");
                else btn.Background = Brushes.Transparent;
            }

            int filters = _table.Filters.Count(f => f.Value.IsActive) + (string.IsNullOrWhiteSpace(_table.Search) ? 0 : 1);
            _rowsText.Text = _rows.Count == _table.Rows.Count
                ? _table.Rows.Count.ToString("N0") + " rows"
                : _rows.Count.ToString("N0") + " of " + _table.Rows.Count.ToString("N0") + " rows";
            var state = new List<string>();
            if (filters > 0) state.Add(filters + " filter" + (filters == 1 ? "" : "s"));
            if (_table.Sort.Count > 0) state.Add("sorted by " + string.Join(", ", _table.Sort.Select(k => _table.Columns[k.Column].Name + (k.Descending ? " desc" : ""))));
            if (_table.Truncated) state.Add("first " + Grid.GridReader.MaxRows.ToString("N0") + " rows loaded");
            _stateText.Text = string.Join("  \u00b7  ", state);
            _clearFilters.IsEnabled = filters > 0;
            _clearSort.IsEnabled = _table.Sort.Count > 0;
            UpdateTotals();
        }

        private void OnSorting(object sender, DataGridSortingEventArgs e)
        {
            e.Handled = true;
            int col = int.Parse(e.Column.SortMemberPath, CultureInfo.InvariantCulture);
            bool add = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
            var existing = _table.Sort.FirstOrDefault(k => k.Column == col);
            if (!add)
            {
                bool desc = existing != null && !existing.Descending && _table.Sort.Count == 1;
                bool clear = existing != null && existing.Descending && _table.Sort.Count == 1;
                _table.Sort.Clear();
                if (!clear) _table.Sort.Add(new SortKey { Column = col, Descending = desc });
            }
            else if (existing == null) _table.Sort.Add(new SortKey { Column = col });
            else if (!existing.Descending) existing.Descending = true;
            else _table.Sort.Remove(existing);
            Refresh();
        }

        private void UpdateTotals()
        {
            var cells = _grid.SelectedCells;
            if (cells.Count <= 1) { _totals.Text = ""; return; }
            var agg = new Aggregator();
            int n = 0;
            foreach (var cell in cells)
            {
                var row = cell.Item as ResultRow;
                if (row == null || cell.Column == null) continue;
                agg.Add(row.Raw(int.Parse(cell.Column.SortMemberPath, CultureInfo.InvariantCulture)));
                if (++n > 2000000) break;
            }
            _totals.Text = agg.Summary().Replace("   ", "   \u00b7   ");
        }

        // ---------------------------------------------------------------- filter popup

        private Border Card(double width)
        {
            var card = new Border { CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Padding = new Thickness(14), Width = width, Margin = new Thickness(6, 4, 14, 14) };
            card.Resources.MergedDictionaries.Add(_styles);
            card.Resources.MergedDictionaries.Add(_palette);
            card.SetResourceReference(Border.BackgroundProperty, "SgPanel");
            card.SetResourceReference(Border.BorderBrushProperty, "SgBorder");
            card.SetResourceReference(TextElement.ForegroundProperty, "SgText");
            TextElement.SetFontFamily(card, FontFamily);
            TextElement.SetFontSize(card, FontSize);
            card.Effect = new DropShadowEffect { BlurRadius = 18, ShadowDepth = 4, Opacity = _dark ? 0.5 : 0.18, Direction = 270 };
            return card;
        }

        private static TextBlock Label(string text)
        {
            var t = new TextBlock { Text = text, FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 5) };
            t.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            return t;
        }

        internal Popup OpenFilter(FrameworkElement anchor, int col)
        {
            var column = _table.Columns[col];
            ColumnFilter current;
            _table.Filters.TryGetValue(col, out current);
            var values = _table.DistinctValues(col, 5000);

            if (_popup != null) _popup.IsOpen = false;
            var popup = new Popup { PlacementTarget = anchor, Placement = PlacementMode.Bottom, MaxHeight = SystemParameters.WorkArea.Height, StaysOpen = false, AllowsTransparency = true, PopupAnimation = PopupAnimation.Fade };
            _popup = popup;
            var card = Card(320);
            var panel = new StackPanel();
            card.Child = panel;
            popup.Child = card;

            var head = new DockPanel();
            var sub = new TextBlock { Text = column.SqlType ?? column.Kind.ToString().ToLowerInvariant(), FontSize = 11, Margin = new Thickness(8, 2, 0, 0), VerticalAlignment = VerticalAlignment.Center };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            DockPanel.SetDock(sub, Dock.Right);
            head.Children.Add(sub);
            head.Children.Add(new TextBlock { Text = column.Name, FontWeight = FontWeights.SemiBold, FontSize = 13.5, TextTrimming = TextTrimming.CharacterEllipsis });
            panel.Children.Add(head);

            // Sort
            panel.Children.Add(Label("SORT"));
            var sortRow = new UniformGrid { Columns = 2 };
            var asc = new Button { Content = IconLabel("\uE74A", "Ascending"), Margin = new Thickness(0, 0, 4, 0) };
            var desc = new Button { Content = IconLabel("\uE74B", "Descending"), Margin = new Thickness(4, 0, 0, 0) };
            asc.Click += (s, e) => { _table.Sort.Clear(); _table.Sort.Add(new SortKey { Column = col }); popup.IsOpen = false; Refresh(); };
            desc.Click += (s, e) => { _table.Sort.Clear(); _table.Sort.Add(new SortKey { Column = col, Descending = true }); popup.IsOpen = false; Refresh(); };
            sortRow.Children.Add(asc);
            sortRow.Children.Add(desc);
            panel.Children.Add(sortRow);

            // Values
            panel.Children.Add(Label("VALUES"));
            var findHost = new WGrid { Margin = new Thickness(0, 0, 0, 8) };
            var find = new TextBox { ToolTip = "Search values" };
            findHost.Children.Add(find);
            var findHint = new TextBlock { Text = "Search values", Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            findHint.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            findHost.Children.Add(findHint);
            panel.Children.Add(findHost);

            var all = new CheckBox { Content = "Select all", Margin = new Thickness(10, 6, 0, 6), FontWeight = FontWeights.SemiBold };
            var list = new StackPanel();
            var listBorder = new Border { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(0, 2, 0, 2) };
            listBorder.SetResourceReference(Border.BorderBrushProperty, "SgBorder");
            listBorder.SetResourceReference(Border.BackgroundProperty, "SgInputBg");
            var listStack = new StackPanel();
            listStack.Children.Add(all);
            var sep = new Border { Height = 1, Margin = new Thickness(8, 0, 8, 2) };
            sep.SetResourceReference(Border.BackgroundProperty, "SgBorder");
            listStack.Children.Add(sep);
            // Keep the whole card on small screens (1366x768): the value list gives up height first.
            double listMax = Math.Max(96, Math.Min(240, SystemParameters.WorkArea.Height - 600));
            listStack.Children.Add(new ScrollViewer { Content = list, MaxHeight = listMax, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            listBorder.Child = listStack;
            panel.Children.Add(listBorder);

            var boxes = new List<KeyValuePair<CheckBox, string>>();
            foreach (var v in values)
            {
                string shown = v.Key == ColumnFilter.NullKey ? "(NULL)" : v.Key.Length == 0 ? "(Blank)" : v.Key.Length > 80 ? v.Key.Substring(0, 80) + "\u2026" : v.Key;
                var line = new DockPanel();
                var count = new TextBlock { Text = v.Value.ToString("N0"), FontSize = 11, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 12, 0) };
                count.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
                DockPanel.SetDock(count, Dock.Right);
                line.Children.Add(count);
                var text = new TextBlock { Text = shown, TextTrimming = TextTrimming.CharacterEllipsis };
                if (v.Key == ColumnFilter.NullKey || v.Key.Length == 0) { text.FontStyle = FontStyles.Italic; text.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText"); }
                line.Children.Add(text);
                var cb = new CheckBox
                {
                    Content = line, Margin = new Thickness(10, 4, 0, 4), HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    IsChecked = current == null || current.Values == null || current.Values.Contains(v.Key)
                };
                boxes.Add(new KeyValuePair<CheckBox, string>(cb, v.Key));
                list.Children.Add(cb);
            }
            if (values.Count >= 5000) panel.Children.Add(new TextBlock { Text = "Showing the first 5,000 values.", FontSize = 11, Margin = new Thickness(0, 4, 0, 0) });

            bool syncing = false;
            Action syncAll = () =>
            {
                syncing = true;
                var visible = boxes.Where(b => b.Key.Visibility == Visibility.Visible).ToList();
                all.IsChecked = visible.Count > 0 && visible.All(b => b.Key.IsChecked == true) ? true : visible.All(b => b.Key.IsChecked != true) ? (bool?)false : null;
                syncing = false;
            };
            foreach (var b in boxes) { b.Key.Checked += (s, e) => { if (!syncing) syncAll(); }; b.Key.Unchecked += (s, e) => { if (!syncing) syncAll(); }; }
            all.Click += (s, e) =>
            {
                bool on = all.IsChecked != false;
                all.IsChecked = on;
                syncing = true;
                foreach (var b in boxes) if (b.Key.Visibility == Visibility.Visible) b.Key.IsChecked = on;
                syncing = false;
            };
            find.TextChanged += (s, e) =>
            {
                string q = find.Text.Trim();
                findHint.Visibility = find.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                foreach (var b in boxes)
                    b.Key.Visibility = q.Length == 0 || (b.Value != ColumnFilter.NullKey && b.Value.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ? Visibility.Visible : Visibility.Collapsed;
                syncAll();
            };
            syncAll();

            // Condition
            panel.Children.Add(Label("CONDITION"));
            var opNames = new[] { "(none)", "contains", "does not contain", "equals", "does not equal", "starts with", "ends with",
                                  "greater than", "greater than or equal", "less than", "less than or equal", "is NULL", "is not NULL" };
            var opValues = new FilterOp?[] { null, FilterOp.Contains, FilterOp.NotContains, FilterOp.Equals, FilterOp.NotEquals, FilterOp.StartsWith, FilterOp.EndsWith,
                                             FilterOp.Greater, FilterOp.GreaterOrEqual, FilterOp.Less, FilterOp.LessOrEqual, FilterOp.IsNull, FilterOp.IsNotNull };
            var opBox = new ComboBox { ItemsSource = opNames, Height = 32, Margin = new Thickness(0, 0, 0, 8) };
            int sel = current != null && current.Op.HasValue ? Array.IndexOf(opValues, current.Op) : 0;
            opBox.SelectedIndex = Math.Max(0, sel);
            var operand = new TextBox { Text = current != null ? current.Operand ?? "" : "" };
            operand.TextChanged += (s, e) => { if (opBox.SelectedIndex == 0 && operand.Text.Length > 0) opBox.SelectedIndex = column.Kind == ColumnKind.Text ? 1 : 3; };
            opBox.SelectionChanged += (s, e) => operand.IsEnabled = opBox.SelectedIndex != 11 && opBox.SelectedIndex != 12;
            panel.Children.Add(opBox);
            panel.Children.Add(operand);

            // Buttons
            var buttons = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
            var clear = new Button { Content = "Clear", Padding = new Thickness(14, 6, 14, 6) };
            DockPanel.SetDock(clear, Dock.Left);
            buttons.Children.Add(clear);
            var right = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var cancel = new Button { Content = "Cancel", Padding = new Thickness(14, 6, 14, 6) };
            var ok = new Button { Content = "Apply", Padding = new Thickness(18, 6, 18, 6), Margin = new Thickness(8, 0, 0, 0) };
            ok.SetResourceReference(StyleProperty, "SgPrimary");
            right.Children.Add(cancel);
            right.Children.Add(ok);
            buttons.Children.Add(right);
            panel.Children.Add(buttons);

            Action apply = () =>
            {
                var f = new ColumnFilter();
                if (boxes.Any(b => b.Key.IsChecked != true))
                    f.Values = new HashSet<string>(boxes.Where(b => b.Key.IsChecked == true).Select(b => b.Value));
                var op = opValues[Math.Max(0, opBox.SelectedIndex)];
                if (op.HasValue) { f.Op = op; f.Operand = operand.Text; }
                if (f.IsActive) _table.Filters[col] = f; else _table.Filters.Remove(col);
                popup.IsOpen = false;
                Refresh();
            };
            clear.Click += (s, e) => { _table.Filters.Remove(col); popup.IsOpen = false; Refresh(); };
            cancel.Click += (s, e) => popup.IsOpen = false;
            ok.Click += (s, e) => apply();
            popup.PreviewKeyDown += (s, e) =>
            {
                if (e.Key == Key.Escape) { popup.IsOpen = false; e.Handled = true; }
                else if (e.Key == Key.Enter && !opBox.IsDropDownOpen) { apply(); e.Handled = true; }
            };
            popup.IsOpen = true;
            find.Focus();
            return popup;
        }

        // ---------------------------------------------------------------- context menu and copy

        private ContextMenu BuildContextMenu()
        {
            var menu = new ContextMenu();
            menu.Resources.MergedDictionaries.Add(_styles);
            menu.Resources.MergedDictionaries.Add(_palette);
            menu.Items.Add(MenuItem("Copy", "Ctrl+C", () => Copy(false)));
            menu.Items.Add(MenuItem("Copy with headers", "Ctrl+Shift+C", () => Copy(true)));
            menu.Items.Add(MenuItem("Copy as IN (...) list", null, CopyInList));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Filter by this value", null, () => FilterByCurrent(false)));
            menu.Items.Add(MenuItem("Exclude this value", null, () => FilterByCurrent(true)));
            menu.Items.Add(MenuItem("Clear filter on this column", null, () => { int c = CurrentColumn(); if (c >= 0) { _table.Filters.Remove(c); Refresh(); } }));
            menu.Items.Add(new Separator());
            menu.Items.Add(MenuItem("Clear all filters", null, () => { _table.Filters.Clear(); _search.Text = ""; _table.Search = null; Refresh(); }));
            return menu;
        }

        private static MenuItem MenuItem(string header, string gesture, Action action)
        {
            var mi = new MenuItem { Header = header, InputGestureText = gesture ?? "" };
            mi.Click += (s, e) => { try { action(); } catch (Exception ex) { Log.Warn("SlateGate Grid action failed", ex); } };
            return mi;
        }

        private void OnKey(object sender, KeyEventArgs e)
        {
            bool ctrl = (Keyboard.Modifiers & ModifierKeys.Control) != 0;
            if (e.Key == Key.C && ctrl && !_search.IsKeyboardFocusWithin)
            {
                Copy((Keyboard.Modifiers & ModifierKeys.Shift) != 0);
                e.Handled = true;
            }
            else if (e.Key == Key.F && ctrl)
            {
                _search.Focus();
                _search.SelectAll();
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _search.IsKeyboardFocusWithin)
            {
                if (_search.Text.Length > 0) _search.Clear(); else _grid.Focus();
                e.Handled = true;
            }
        }

        /// <summary>Selected cells as tab-separated text, in screen order (rows top to bottom, columns left to right).</summary>
        private void Copy(bool headers)
        {
            var cells = _grid.SelectedCells.Where(c => c.Item is ResultRow && c.Column != null).ToList();
            if (cells.Count == 0) return;
            var cols = cells.Select(c => c.Column).Distinct().OrderBy(c => c.DisplayIndex).ToList();
            var rowOrder = new Dictionary<ResultRow, int>();
            for (int i = 0; i < _rows.Count; i++) rowOrder[_rows[i]] = i;
            var rows = cells.Select(c => (ResultRow)c.Item).Distinct().OrderBy(r => rowOrder[r]).ToList();
            var selected = new HashSet<string>(cells.Select(c => ((ResultRow)c.Item).Index + ":" + c.Column.SortMemberPath));

            var sb = new StringBuilder();
            if (headers) sb.AppendLine(string.Join("\t", cols.Select(c => _table.Columns[int.Parse(c.SortMemberPath, CultureInfo.InvariantCulture)].Name)));
            foreach (var r in rows)
            {
                sb.AppendLine(string.Join("\t", cols.Select(c =>
                {
                    int ci = int.Parse(c.SortMemberPath, CultureInfo.InvariantCulture);
                    return selected.Contains(r.Index + ":" + c.SortMemberPath) ? r[ci] : "";
                })));
            }
            SetClipboard(sb.ToString());
            _totals.Text = "Copied " + rows.Count.ToString("N0") + " row" + (rows.Count == 1 ? "" : "s");
        }

        private void CopyInList()
        {
            var cells = _grid.SelectedCells.Where(c => c.Item is ResultRow && c.Column != null).ToList();
            if (cells.Count == 0) return;
            int ci = int.Parse(cells[0].Column.SortMemberPath, CultureInfo.InvariantCulture);
            var kind = _table.Columns[ci].Kind;
            var values = cells.Where(c => c.Column == cells[0].Column)
                              .Select(c => ((ResultRow)c.Item).Raw(ci))
                              .Where(v => v != null).Distinct()
                              .Select(v => ResultTable.SqlLiteral(v, kind)).ToList();
            if (values.Count == 0) return;
            SetClipboard("IN (" + string.Join(", ", values) + ")");
            _totals.Text = "Copied IN list with " + values.Count + " value" + (values.Count == 1 ? "" : "s");
        }

        private static void SetClipboard(string text)
        {
            for (int i = 0; i < 5; i++)
            {
                try { Clipboard.SetText(text); return; }
                catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(40); }
            }
        }

        private int CurrentColumn()
        {
            var c = _grid.CurrentCell;
            if (c.Column == null && _grid.SelectedCells.Count > 0) c = _grid.SelectedCells[0];
            return c.Column == null ? -1 : int.Parse(c.Column.SortMemberPath, CultureInfo.InvariantCulture);
        }

        private void FilterByCurrent(bool exclude)
        {
            var c = _grid.CurrentCell.Column != null ? _grid.CurrentCell : (_grid.SelectedCells.Count > 0 ? _grid.SelectedCells[0] : default(DataGridCellInfo));
            var row = c.Item as ResultRow;
            if (row == null || c.Column == null) return;
            int ci = int.Parse(c.Column.SortMemberPath, CultureInfo.InvariantCulture);
            string key = ColumnFilter.Key(row.Raw(ci));
            HashSet<string> allowed;
            if (exclude)
            {
                ColumnFilter existing;
                if (_table.Filters.TryGetValue(ci, out existing) && existing.Values != null) allowed = new HashSet<string>(existing.Values);
                else allowed = new HashSet<string>(_table.DistinctValues(ci, int.MaxValue).Select(v => v.Key));
                allowed.Remove(key);
            }
            else allowed = new HashSet<string> { key };
            ColumnFilter f;
            if (!_table.Filters.TryGetValue(ci, out f)) { f = new ColumnFilter(); _table.Filters[ci] = f; }
            f.Values = allowed;
            Refresh();
        }

        private void ExportCsv()
        {
            var dlg = new SaveFileDialog { Filter = "CSV file (*.csv)|*.csv", FileName = "results.csv", AddExtension = true };
            if (dlg.ShowDialog(this) != true) return;
            var cols = _grid.Columns.OrderBy(c => c.DisplayIndex).Select(c => int.Parse(c.SortMemberPath, CultureInfo.InvariantCulture)).ToList();
            using (var w = new StreamWriter(dlg.FileName, false, new UTF8Encoding(true)))
            {
                w.WriteLine(string.Join(",", cols.Select(c => Csv(_table.Columns[c].Name))));
                foreach (var r in _rows) w.WriteLine(string.Join(",", cols.Select(c => Csv(r.Raw(c)))));
            }
            _totals.Text = "Exported " + _rows.Count.ToString("N0") + " rows to " + Path.GetFileName(dlg.FileName);
        }

        private static string Csv(string v)
        {
            if (v == null) return "";
            return v.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + v.Replace("\"", "\"\"") + "\"" : v;
        }
    }
}
