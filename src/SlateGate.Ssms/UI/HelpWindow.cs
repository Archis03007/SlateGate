using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Help;
using SlateGate.Core.Snippets;

namespace SlateGate.Ssms.UI
{
    /// <summary>Searchable list of all features, shortcuts and snippets. Runs on its own thread, so it can stay open next to SSMS while typing.</summary>
    internal sealed class HelpWindow : Window
    {
        private static readonly object Gate = new object();
        private static HelpWindow _open;

        private readonly List<HelpItem> _items;
        private readonly StackPanel _list = new StackPanel { Margin = new Thickness(24, 4, 24, 24) };
        private readonly TextBox _search = new TextBox { FontSize = 14, Padding = new Thickness(8, 6, 8, 6) };

        internal HelpWindow(IEnumerable<HelpItem> items, bool? forceDark = null)
        {
            _items = items.ToList();
            bool dark = forceDark ?? SgTheme.SystemIsDark();
            var palette = new ResourceDictionary();
            SgTheme.ApplyPalette(palette, dark);
            Resources.MergedDictionaries.Add(SgTheme.Styles());
            Resources.MergedDictionaries.Add(palette);
            SetResourceReference(BackgroundProperty, "SgBg");
            SetResourceReference(ForegroundProperty, "SgText");
            Title = "SlateGate Help and Shortcuts";
            Width = 760;
            Height = Math.Min(820, SystemParameters.WorkArea.Height * 0.85);
            MinWidth = 480; MinHeight = 320;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new FontFamily("Segoe UI");
            FontSize = 13;
            UseLayoutRounding = true;
            SourceInitialized += (s, e) => SgTheme.TitleBar(this, dark);

            var root = new DockPanel();
            var top = new StackPanel { Margin = new Thickness(24, 18, 24, 10) };
            top.Children.Add(new TextBlock { Text = "Help and shortcuts", FontSize = 22, FontWeight = FontWeights.SemiBold });
            top.Children.Add(Sub("Search for a feature, a key or a snippet. Press Esc to close.", new Thickness(0, 2, 0, 10)));
            top.Children.Add(_search);
            DockPanel.SetDock(top, Dock.Top);
            root.Children.Add(top);
            root.Children.Add(new ScrollViewer { Content = _list, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Focusable = false });
            Content = root;

            _search.TextChanged += (s, e) => Fill();
            PreviewKeyDown += (s, e) =>
            {
                if (e.Key != Key.Escape) return;
                if (_search.Text.Length > 0) _search.Clear(); else Close();
                e.Handled = true;
            };
            Loaded += (s, e) => _search.Focus();
            Fill();
        }

        public static void Open()
        {
            lock (Gate)
            {
                if (_open != null)
                {
                    var w = _open;
                    w.Dispatcher.BeginInvoke(new Action(() => { if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal; w.Activate(); }));
                    return;
                }
            }
            var items = HelpContent.Items.Concat(SnippetStore.Current.All.Select(s => new HelpItem("Your snippets", s.Description, s.Shortcut + ", Tab", FirstLine(s.Body)))).ToList();
            var thread = new Thread(() =>
            {
                try
                {
                    Dispatcher.CurrentDispatcher.UnhandledException += (s, e) => { Log.Error("Help window error", e.Exception); e.Handled = true; };
                    HelpWindow w;
                    lock (Gate)
                    {
                        if (_open != null) return;
                        _open = w = new HelpWindow(items);
                    }
                    w.Closed += (s, e) =>
                    {
                        lock (Gate) _open = null;
                        Dispatcher.CurrentDispatcher.BeginInvokeShutdown(DispatcherPriority.Background);
                    };
                    w.Show();
                    w.Activate();
                    Dispatcher.Run();
                }
                catch (Exception ex)
                {
                    lock (Gate) _open = null;
                    Log.Error("Help window failed", ex);
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Name = "SlateGate Help";
            thread.Start();
        }

        private static string FirstLine(string body)
        {
            string s = string.Join(" ", (body ?? "").Replace("$CURSOR$", "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
            return s.Length > 110 ? s.Substring(0, 107) + "..." : s;
        }

        private static TextBlock Sub(string text, Thickness margin)
        {
            var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = margin };
            t.SetResourceReference(TextBlock.ForegroundProperty, "SgSubText");
            return t;
        }

        private void Fill()
        {
            _list.Children.Clear();
            var words = _search.Text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var hits = _items.Where(i => words.All(w => (i.Section + " " + i.Title + " " + i.Keys + " " + i.Text).IndexOf(w, StringComparison.OrdinalIgnoreCase) >= 0)).ToList();
            foreach (var section in hits.GroupBy(i => i.Section))
            {
                _list.Children.Add(new TextBlock { Text = section.Key, FontSize = 15, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 18, 0, 4) });
                foreach (var i in section) _list.Children.Add(Row(i));
            }
            if (hits.Count == 0) _list.Children.Add(Sub("Nothing found. Try a shorter word, such as join or grid.", new Thickness(0, 18, 0, 0)));
        }

        private static UIElement Row(HelpItem i)
        {
            var g = new System.Windows.Controls.Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var text = new StackPanel { Margin = new Thickness(0, 0, 16, 0) };
            text.Children.Add(new TextBlock { Text = i.Title, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap });
            text.Children.Add(Sub(i.Text, new Thickness(0, 1, 0, 0)));
            g.Children.Add(text);
            if (i.Keys.Length > 0)
            {
                var key = new Border
                {
                    BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8, 2, 8, 3), VerticalAlignment = VerticalAlignment.Top,
                    Child = new TextBlock { Text = i.Keys, FontSize = 12, MaxWidth = 240, TextWrapping = TextWrapping.Wrap }
                };
                key.SetResourceReference(Border.BorderBrushProperty, "SgBorderStrong");
                key.SetResourceReference(Border.BackgroundProperty, "SgSurface");
                System.Windows.Controls.Grid.SetColumn(key, 1);
                g.Children.Add(key);
            }
            var row = new Border { Child = g, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 8, 0, 9) };
            row.SetResourceReference(Border.BorderBrushProperty, "SgGridLine");
            return row;
        }
    }
}
