using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace SlateGate.Core.Grid
{
    public enum ColumnKind { Text, Number, Date }

    public sealed class ResultColumn
    {
        public string Name;
        public ColumnKind Kind;
        public int Index;
        public string SqlType;      // e.g. varchar(50), decimal(18,2); null when SSMS did not expose it
        public bool? Nullable;
        public ColumnKind? KnownKind;   // from the SQL type, overrides guessing from the values

        /// <summary>Kind implied by a SQL Server type name, or null for types that are shown as text.</summary>
        public static ColumnKind? KindOf(string typeName)
        {
            switch ((typeName ?? "").ToLowerInvariant())
            {
                case "bigint": case "int": case "smallint": case "tinyint": case "decimal": case "numeric":
                case "money": case "smallmoney": case "float": case "real": case "bit":
                    return ColumnKind.Number;
                case "date": case "datetime": case "datetime2": case "smalldatetime": case "datetimeoffset": case "time":
                    return ColumnKind.Date;
                case "": return null;
                default: return ColumnKind.Text;
            }
        }
    }

    public enum FilterOp { Contains, NotContains, Equals, NotEquals, StartsWith, EndsWith, Greater, GreaterOrEqual, Less, LessOrEqual, IsNull, IsNotNull }

    /// <summary>Filter on one column: a set of allowed values (tick list) and/or one custom condition.</summary>
    public sealed class ColumnFilter
    {
        public const string NullKey = "\u0000NULL";
        public HashSet<string> Values;          // null = no value list; keys are cell text, NullKey for NULL
        public FilterOp? Op;
        public string Operand;

        public bool IsActive { get { return Values != null || Op.HasValue; } }

        public static string Key(string cell) { return cell ?? NullKey; }
    }

    public sealed class SortKey
    {
        public int Column;
        public bool Descending;
    }

    /// <summary>
    /// An in-memory copy of one result set with sorting, per-column filters and a quick search.
    /// Cells are strings as SSMS shows them; null means SQL NULL.
    /// </summary>
    public sealed class ResultTable
    {
        public readonly List<ResultColumn> Columns = new List<ResultColumn>();
        public readonly List<string[]> Rows = new List<string[]>();
        public readonly Dictionary<int, ColumnFilter> Filters = new Dictionary<int, ColumnFilter>();
        public readonly List<SortKey> Sort = new List<SortKey>();
        public string Search;
        public bool Truncated;

        private double?[][] _num;     // parsed numbers / dates (as ticks) per column, filled lazily

        public ResultTable(IList<string> headers)
        {
            for (int i = 0; i < headers.Count; i++)
                Columns.Add(new ResultColumn { Name = string.IsNullOrEmpty(headers[i]) ? "(No column name)" : headers[i], Index = i });
        }

        /// <summary>Call after all rows were added: decides each column's type from its values.</summary>
        public void Complete()
        {
            _num = new double?[Columns.Count][];
            foreach (var c in Columns)
            {
                if (c.KnownKind.HasValue) { c.Kind = c.KnownKind.Value; continue; }
                int nums = 0, dates = 0, nonNull = 0;
                foreach (var r in Rows)
                {
                    string v = r[c.Index];
                    if (v == null) continue;
                    nonNull++;
                    double d;
                    DateTime dt;
                    if (TryNumber(v, out d)) nums++;
                    else if (TryDate(v, out dt)) dates++;
                    if (nonNull >= 2000) break;
                }
                c.Kind = nonNull == 0 ? ColumnKind.Text : nums == nonNull ? ColumnKind.Number : dates == nonNull ? ColumnKind.Date : ColumnKind.Text;
            }
        }

        private double? Value(int row, int col)
        {
            var arr = _num[col];
            if (arr == null)
            {
                arr = new double?[Rows.Count];
                var kind = Columns[col].Kind;
                for (int i = 0; i < Rows.Count; i++)
                {
                    string v = Rows[i][col];
                    if (v == null) continue;
                    double d; DateTime dt;
                    if (kind == ColumnKind.Number && TryNumber(v, out d)) arr[i] = d;
                    else if (kind == ColumnKind.Date && TryDate(v, out dt)) arr[i] = dt.Ticks;
                }
                _num[col] = arr;
            }
            return arr[row];
        }

        public static bool TryNumber(string s, out double d)
        {
            return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d);
        }

        public static bool TryDate(string s, out DateTime d)
        {
            if (s.Length < 8 || !char.IsDigit(s[0])) { d = default(DateTime); return false; }
            return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out d);
        }

        /// <summary>Indexes of the rows that pass the filters and search, in sort order.</summary>
        public List<int> Apply()
        {
            var result = new List<int>(Rows.Count);
            var active = Filters.Where(f => f.Value.IsActive).ToList();
            string search = string.IsNullOrWhiteSpace(Search) ? null : Search.Trim();
            for (int i = 0; i < Rows.Count; i++)
            {
                if (search != null && !RowContains(Rows[i], search)) continue;
                bool ok = true;
                foreach (var f in active) if (!Passes(i, f.Key, f.Value)) { ok = false; break; }
                if (ok) result.Add(i);
            }
            if (Sort.Count > 0)
            {
                var keys = Sort.ToArray();
                var stable = result.ToArray();
                var order = new int[stable.Length];
                for (int i = 0; i < order.Length; i++) order[i] = i;
                Array.Sort(order, (a, b) =>
                {
                    foreach (var k in keys)
                    {
                        int c = CompareCells(stable[a], stable[b], k.Column);
                        if (c != 0) return k.Descending ? -c : c;
                    }
                    return a.CompareTo(b);
                });
                result = order.Select(o => stable[o]).ToList();
            }
            return result;
        }

        private static bool RowContains(string[] row, string search)
        {
            foreach (var v in row)
                if (v != null && v.IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }

        /// <summary>NULLs sort first (as in SQL Server ascending order).</summary>
        public int CompareCells(int a, int b, int col)
        {
            string x = Rows[a][col], y = Rows[b][col];
            if (x == null || y == null) return x == null ? (y == null ? 0 : -1) : 1;
            if (Columns[col].Kind != ColumnKind.Text)
            {
                double? dx = Value(a, col), dy = Value(b, col);
                if (dx.HasValue && dy.HasValue) return dx.Value.CompareTo(dy.Value);
            }
            return string.Compare(x, y, StringComparison.CurrentCultureIgnoreCase);
        }

        private bool Passes(int row, int col, ColumnFilter f)
        {
            string v = Rows[row][col];
            if (f.Values != null && !f.Values.Contains(ColumnFilter.Key(v))) return false;
            if (!f.Op.HasValue) return true;
            string o = f.Operand ?? "";
            switch (f.Op.Value)
            {
                case FilterOp.IsNull: return v == null;
                case FilterOp.IsNotNull: return v != null;
            }
            if (v == null) return f.Op.Value == FilterOp.NotContains || f.Op.Value == FilterOp.NotEquals;
            switch (f.Op.Value)
            {
                case FilterOp.Contains: return v.IndexOf(o, StringComparison.OrdinalIgnoreCase) >= 0;
                case FilterOp.NotContains: return v.IndexOf(o, StringComparison.OrdinalIgnoreCase) < 0;
                case FilterOp.StartsWith: return v.StartsWith(o, StringComparison.OrdinalIgnoreCase);
                case FilterOp.EndsWith: return v.EndsWith(o, StringComparison.OrdinalIgnoreCase);
                case FilterOp.Equals: return Compare(row, col, v, o) == 0;
                case FilterOp.NotEquals: return Compare(row, col, v, o) != 0;
                case FilterOp.Greater: return Compare(row, col, v, o) > 0;
                case FilterOp.GreaterOrEqual: return Compare(row, col, v, o) >= 0;
                case FilterOp.Less: return Compare(row, col, v, o) < 0;
                case FilterOp.LessOrEqual: return Compare(row, col, v, o) <= 0;
            }
            return true;
        }

        private int Compare(int row, int col, string v, string operand)
        {
            var kind = Columns[col].Kind;
            double d; DateTime dt;
            if (kind == ColumnKind.Number && TryNumber(operand.Trim(), out d))
            {
                double? x = Value(row, col);
                if (x.HasValue) return x.Value.CompareTo(d);
            }
            if (kind == ColumnKind.Date && DateTime.TryParse(operand.Trim(), CultureInfo.CurrentCulture, DateTimeStyles.AllowWhiteSpaces, out dt))
            {
                double? x = Value(row, col);
                if (x.HasValue) return x.Value.CompareTo((double)dt.Ticks);
            }
            return string.Compare(v, operand, StringComparison.CurrentCultureIgnoreCase);
        }

        /// <summary>Distinct values of a column with their counts (rows that pass the other filters), sorted like the column.</summary>
        public List<KeyValuePair<string, int>> DistinctValues(int col, int max)
        {
            var saved = Filters.ContainsKey(col) ? Filters[col] : null;
            Filters.Remove(col);
            var savedSort = Sort.ToList();
            Sort.Clear();
            List<int> rows;
            try { rows = Apply(); }
            finally
            {
                if (saved != null) Filters[col] = saved;
                Sort.AddRange(savedSort);
            }
            var counts = new Dictionary<string, int>();
            var first = new Dictionary<string, int>();
            foreach (int r in rows)
            {
                string k = ColumnFilter.Key(Rows[r][col]);
                int n;
                counts.TryGetValue(k, out n);
                counts[k] = n + 1;
                if (n == 0) first[k] = r;
            }
            var keys = counts.Keys.ToList();
            keys.Sort((a, b) => CompareCells(first[a], first[b], col));
            return keys.Take(max).Select(k => new KeyValuePair<string, int>(k, counts[k])).ToList();
        }

        public static string SqlLiteral(string cell, ColumnKind kind)
        {
            if (cell == null) return "NULL";
            if (kind == ColumnKind.Number) return cell;
            return "'" + cell.Replace("'", "''") + "'";
        }
    }
}
