using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Settings;
using SlateGate.Core.Util;

namespace SlateGate.Core.Completion
{
    /// <summary>
    /// Counts which suggestions are accepted, so they can be ranked higher next time.
    /// Kept in %APPDATA%\SlateGate\usage.json on this PC only. Holds object names, never data values.
    /// </summary>
    public sealed class UsageStore
    {
        private sealed class Entry { public int Count; public DateTime Last; }

        private const int MaxEntries = 2000;
        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();
        private readonly object _file = new object();
        private readonly string _path;
        private Timer _timer;
        private bool _dirty;

        public static string FilePath { get { return Path.Combine(SlateGateSettings.Folder, "usage.json"); } }
        public static readonly UsageStore Instance = new UsageStore(FilePath);

        public UsageStore(string path)
        {
            _path = path;
            try
            {
                if (path == null || !File.Exists(path)) return;
                foreach (var kv in Json.ParseObject(File.ReadAllText(path)))
                {
                    var d = kv.Value as Dictionary<string, object>;
                    DateTime last;
                    if (d == null || !DateTime.TryParse(Json.Str(d, "last", ""), System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out last)) continue;
                    _entries[kv.Key] = new Entry { Count = Json.Int(d, "count", 1), Last = last };
                }
            }
            catch (Exception ex) { Log.Warn("Could not read usage.json, starting fresh", ex); }
        }

        private static string Key(CompletionItem item)
        {
            switch (item.Kind)
            {
                case ItemKind.Table: case ItemKind.View: case ItemKind.Procedure: case ItemKind.Function:
                case ItemKind.Column: case ItemKind.Schema: case ItemKind.Database:
                    return item.Kind + ":" + item.FilterText;
                case ItemKind.Join: return item.Kind + ":" + item.Insert;
                default: return null;   // keywords, snippets, variables and values are not tracked
            }
        }

        public void Record(CompletionItem item)
        {
            string key = item != null ? Key(item) : null;
            if (key == null) return;
            lock (_gate)
            {
                Entry e;
                if (!_entries.TryGetValue(key, out e)) _entries[key] = e = new Entry();
                e.Count++;
                e.Last = DateTime.Now;
                _dirty = true;
                if (_path == null) return;
                if (_timer == null) _timer = new Timer(_ => Flush(), null, 10000, Timeout.Infinite);
                else _timer.Change(10000, Timeout.Infinite);
            }
        }

        /// <summary>0 (never used) to 60. Fades when an item has not been used for a while.</summary>
        public int Boost(CompletionItem item)
        {
            string key = Key(item);
            if (key == null) return 0;
            lock (_gate)
            {
                Entry e;
                if (!_entries.TryGetValue(key, out e)) return 0;
                double days = Math.Max(0, (DateTime.Now - e.Last).TotalDays);
                return (int)Math.Min(60, 15 * Math.Log(1 + e.Count, 2) * Math.Pow(0.5, days / 30));
            }
        }

        public void Clear()
        {
            lock (_gate) { _entries.Clear(); _dirty = true; }
            Flush();
        }

        public void Flush()
        {
            try
            {
                lock (_file)
                {
                    Dictionary<string, object> d;
                    lock (_gate)
                    {
                        if (!_dirty || _path == null) return;
                        _dirty = false;
                        d = _entries.OrderByDescending(k => k.Value.Last).Take(MaxEntries).ToDictionary(k => k.Key,
                            k => (object)new Dictionary<string, object> { { "count", k.Value.Count }, { "last", k.Value.Last.ToString("s") } });
                    }
                    Directory.CreateDirectory(Path.GetDirectoryName(_path));
                    File.WriteAllText(_path, Json.Write(d));
                }
            }
            catch (Exception ex) { Log.Warn("Could not save usage.json", ex); }
        }
    }
}
