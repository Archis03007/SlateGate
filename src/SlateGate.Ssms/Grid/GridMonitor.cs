using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using System.Windows.Threading;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Grid;
using SlateGate.Core.Settings;

namespace SlateGate.Ssms.Grid
{
    /// <summary>
    /// Watches the focused control. When it is an SSMS results grid with more than one selected cell,
    /// the aggregates of the selection are shown in the status bar. Polling keeps this independent of
    /// SSMS internal events, so it survives SSMS updates better.
    /// </summary>
    internal sealed class GridMonitor
    {
        private const string GridTypeName = "Microsoft.SqlServer.Management.UI.Grid.GridControl";
        private const long MaxCells = 5000000;

        [DllImport("user32.dll")] private static extern IntPtr GetFocus();

        private sealed class Block { public long Y, H; public int X, W; }

        private readonly DispatcherTimer _timer;
        private string _signature;
        private string _shownText;
        private IEnumerator _work;
        private bool _loggedFailure;
        private bool _loggedGrid;
        private bool _loggedResult;

        public static string LastSummary { get; private set; }

        private static WeakReference _lastGrid;

        /// <summary>The results grid that had focus most recently (still alive and on screen), or null.</summary>
        public static Control LastGrid
        {
            get
            {
                var g = _lastGrid != null ? _lastGrid.Target as Control : null;
                return g != null && !g.IsDisposed && g.IsHandleCreated ? g : null;
            }
        }

        /// <summary>Raised once for each results grid seen, so a menu item can be added to its right-click menu.</summary>
        public static event Action<Control> GridSeen;
        private readonly HashSet<IntPtr> _seen = new HashSet<IntPtr>();

        public GridMonitor()
        {
            _timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(350) };
            _timer.Tick += (s, e) => Tick();
        }

        public void Start() { _timer.Start(); }

        private void Tick()
        {
            try
            {
                if (_work != null) { Pump(); return; }

                Control grid = FocusedGrid();
                if (grid == null) { Clear(); return; }
                if (!_loggedGrid) { _loggedGrid = true; Log.Info("Results grid detected: " + grid.GetType().AssemblyQualifiedName); }
                _lastGrid = new WeakReference(grid);
                if (_seen.Add(grid.Handle) && GridSeen != null) { try { GridSeen(grid); } catch (Exception ex) { Log.Warn("Grid hook failed", ex); } }

                if (!SlateGateSettings.Current.GridAggregatesEnabled) { Clear(); return; }
                var blocks = ReadSelection(grid);
                object storage = R.Get(grid, "GridStorage");
                if (blocks == null || storage == null) { Clear(); return; }

                long cells = 0;
                var sig = new StringBuilder();
                sig.Append(grid.Handle.ToInt64()).Append(':').Append(RuntimeHelpersHash(storage)).Append(':');
                foreach (var b in blocks) { cells += b.H * b.W; sig.Append(b.X).Append(',').Append(b.Y).Append(',').Append(b.W).Append(',').Append(b.H).Append(';'); }
                string signature = sig.ToString();
                if (signature == _signature)
                {
                    // Something else overwrote the status bar: put our text back while the grid has focus.
                    if (!string.IsNullOrEmpty(_shownText) && SsmsBridge.StatusText() != _shownText) SsmsBridge.Status(_shownText);
                    return;
                }
                _signature = signature;
                if (cells <= 1) { Show(""); return; }
                if (cells > MaxCells) { Show("SlateGate: selection too large to aggregate (" + cells.ToString("N0") + " cells)"); return; }

                _work = Compute(grid, storage, blocks);
                Pump();
            }
            catch (Exception ex)
            {
                _work = null;
                if (!_loggedFailure) { _loggedFailure = true; Log.Error("Grid aggregates failed (logged once)", ex); }
            }
        }

        private static int RuntimeHelpersHash(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }

        private void Pump()
        {
            var sw = Stopwatch.StartNew();
            while (_work != null && sw.ElapsedMilliseconds < 60)
            {
                if (!_work.MoveNext()) _work = null;
            }
        }

        private void Clear()
        {
            _work = null;
            _signature = null;
            if (!string.IsNullOrEmpty(_shownText))
            {
                if (SsmsBridge.StatusText() == _shownText) SsmsBridge.Status("Ready");
                _shownText = null;
            }
        }

        private void Show(string text)
        {
            LastSummary = text;
            if (string.IsNullOrEmpty(text))
            {
                if (!string.IsNullOrEmpty(_shownText) && SsmsBridge.StatusText() == _shownText) SsmsBridge.Status("Ready");
                _shownText = null;
                return;
            }
            _shownText = text;
            SsmsBridge.Status(text);
        }

        private static Control FocusedGrid()
        {
            IntPtr h = GetFocus();
            if (h == IntPtr.Zero) return null;
            for (Control c = Control.FromChildHandle(h); c != null; c = c.Parent)
                if (R.IsA(c.GetType(), GridTypeName)) return c;
            return null;
        }

        private static List<Block> ReadSelection(Control grid)
        {
            var selected = R.Get(grid, "SelectedCells") as IEnumerable;
            if (selected == null) return null;
            var list = new List<Block>();
            foreach (object b in selected)
            {
                if (b == null) continue;
                var blk = new Block
                {
                    X = Convert.ToInt32(R.Get(b, "X")), Y = Convert.ToInt64(R.Get(b, "Y")),
                    W = Convert.ToInt32(R.Get(b, "Width")), H = Convert.ToInt64(R.Get(b, "Height"))
                };
                if (blk.W > 0 && blk.H > 0) list.Add(blk);
            }
            return list;
        }

        private IEnumerator Compute(Control grid, object storage, List<Block> blocks)
        {
            // IGridStorage.GetCellDataAsString(long row, int column), bound once as a fast delegate.
            Func<long, int, string> getCell = null;
            foreach (var itf in storage.GetType().GetInterfaces())
            {
                if (itf.Name != "IGridStorage") continue;
                var mi = itf.GetMethod("GetCellDataAsString");
                if (mi != null) getCell = (Func<long, int, string>)Delegate.CreateDelegate(typeof(Func<long, int, string>), storage, mi);
            }
            if (getCell == null)
            {
                var mi = storage.GetType().GetMethod("GetCellDataAsString", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
                if (mi == null) yield break;
                getCell = (r, c) => mi.Invoke(storage, new object[] { r, c }) as string;
            }
            Func<int, int> toStorage = null;
            var conv = grid.GetType().GetMethod("GetStorageColumnIndexByUIIndex", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (conv != null) toStorage = ui => Convert.ToInt32(conv.Invoke(grid, new object[] { ui }));

            var agg = new Aggregator();
            int n = 0;
            foreach (var b in blocks)
            {
                for (int x = b.X; x < b.X + b.W; x++)
                {
                    if (x == 0) continue;     // UI column 0 is the row-number column
                    int col = x;
                    if (toStorage != null) { try { col = toStorage(x); } catch { col = x; } }
                    if (col < 0) continue;
                    for (long y = b.Y; y < b.Y + b.H; y++)
                    {
                        string cell;
                        try { cell = getCell(y, col); } catch { cell = null; }
                        agg.Add(cell);
                        if (++n % 2000 == 0) yield return null;
                    }
                }
            }
            string summary = agg.Summary();
            if (!_loggedResult) { _loggedResult = true; Log.Info("First grid aggregate: " + (string.IsNullOrEmpty(summary) ? "(no numeric cells)" : summary)); }
            Show(string.IsNullOrEmpty(summary) ? "" : summary);
        }
    }
}
