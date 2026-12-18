using System;
using System.Collections.Generic;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;
using SlateGate.Core.Grid;

namespace SlateGate.Ssms.Grid
{
    /// <summary>Copies the contents of an SSMS results grid (GridControl) into a <see cref="ResultTable"/>.</summary>
    internal static class GridReader
    {
        public const int MaxRows = 500000;

        public static ResultTable Read(Control grid)
        {
            object storage = R.Get(grid, "GridStorage");
            if (storage == null) throw new InvalidOperationException("The results grid has no data.");
            int uiColumns = Convert.ToInt32(R.Get(grid, "ColumnsNumber"));

            var t = grid.GetType();
            var headerInfo = FindMethod(t, "GetHeaderInfo", typeof(Bitmap));
            var toStorage = t.GetMethod("GetStorageColumnIndexByUIIndex", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            var headers = new List<string>();
            var storageCols = new List<int>();
            for (int ui = 1; ui < uiColumns; ui++)   // UI column 0 is the row-number column
            {
                string name = null;
                if (headerInfo != null)
                {
                    var args = new object[] { ui, null, null };
                    try { headerInfo.Invoke(grid, args); name = args[1] as string; } catch { }
                }
                int col = ui;
                if (toStorage != null) { try { col = Convert.ToInt32(toStorage.Invoke(grid, new object[] { ui })); } catch { col = ui; } }
                headers.Add(name ?? "Column" + ui);
                storageCols.Add(col);
            }

            Func<long, int, string> getCell = Bind(storage);
            long rows = 0;
            var numRows = storage.GetType().GetMethod("NumRows", Type.EmptyTypes) ?? InterfaceMethod(storage, "NumRows");
            if (numRows != null) rows = Convert.ToInt64(numRows.Invoke(storage, null));

            var table = new ResultTable(headers);
            try { ApplySchema(storage, storageCols, headers, table); }
            catch (Exception ex) { LogOnce("Column types unavailable: " + ex.Message); }
            long take = Math.Min(rows, MaxRows);
            table.Truncated = rows > take;
            for (long r = 0; r < take; r++)
            {
                var row = new string[storageCols.Count];
                for (int c = 0; c < storageCols.Count; c++)
                {
                    string v;
                    try { v = getCell(r, storageCols[c]); } catch { v = null; }
                    row[c] = v == "NULL" ? null : v;
                }
                table.Rows.Add(row);
            }
            table.Complete();
            return table;
        }

        private static bool _logged;
        private static void LogOnce(string msg) { if (!_logged) { _logged = true; SlateGate.Core.Diagnostics.Log.Info(msg); } }

        /// <summary>
        /// SSMS keeps the result set's schema table next to the grid storage (IGridResultSet.GetSchemaRow).
        /// Finds it by walking the storage object's fields, then formats each column type as T-SQL (varchar(50), decimal(18,2)).
        /// </summary>
        private static void ApplySchema(object storage, List<int> storageCols, List<string> headers, ResultTable table)
        {
            MethodInfo getRow;
            object src = FindSchemaSource(storage, 0, new HashSet<object>(ReferenceEqualityComparer.Instance), out getRow);
            if (src == null) { LogOnce("Column types: no schema source on " + storage.GetType().FullName); return; }

            var names = R.Get(src, "ColumnNames") as System.Collections.IList;
            int offset = -1;
            foreach (int off in new[] { 1, 0 })
            {
                if (names == null) break;
                bool ok = true;
                for (int i = 0; i < storageCols.Count && ok; i++)
                {
                    int k = storageCols[i] - off;
                    ok = k >= 0 && k < names.Count && string.Equals(names[k] as string ?? "", headers[i] ?? "", StringComparison.Ordinal);
                }
                if (ok) { offset = off; break; }
            }
            if (offset < 0) { int min = int.MaxValue; foreach (int c in storageCols) min = Math.Min(min, c); offset = min == int.MaxValue ? 0 : min; }

            int found = 0;
            for (int i = 0; i < storageCols.Count; i++)
            {
                System.Data.DataRow row = null;
                try { row = getRow.Invoke(src, new object[] { storageCols[i] - offset }) as System.Data.DataRow; } catch { }
                if (row == null) continue;
                string name = Cell(row, "DataTypeName") as string;
                if (string.IsNullOrEmpty(name)) { var dt = Cell(row, "DataType") as Type; name = dt != null ? dt.Name : null; }
                if (string.IsNullOrEmpty(name)) continue;
                var col = table.Columns[i];
                col.SqlType = FormatType(name, ToInt(Cell(row, "ColumnSize")), ToInt(Cell(row, "NumericPrecision")), ToInt(Cell(row, "NumericScale")));
                object nul = Cell(row, "AllowDBNull");
                if (nul is bool) col.Nullable = (bool)nul;
                col.KnownKind = ResultColumn.KindOf(name.Contains(".") ? "" : name);
                found++;
            }
            LogOnce("Column types read for " + found + " of " + storageCols.Count + " columns (" + src.GetType().Name + ", offset " + offset + ")");
        }

        private static object FindSchemaSource(object o, int depth, HashSet<object> seen, out MethodInfo getRow)
        {
            getRow = null;
            if (o == null || depth > 3 || !seen.Add(o)) return null;
            var t = o.GetType();
            if (t.IsPrimitive || o is string || t.IsEnum) return null;
            getRow = t.GetMethod("GetSchemaRow", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, new[] { typeof(int) }, null);
            if (getRow == null)
                foreach (var itf in t.GetInterfaces())
                    if (itf.Name == "IGridResultSet") { getRow = itf.GetMethod("GetSchemaRow"); if (getRow != null) break; }
            if (getRow != null) return o;
            for (var bt = t; bt != null && bt != typeof(object); bt = bt.BaseType)
            {
                if (bt.Namespace != null && (bt.Namespace.StartsWith("System") && !bt.Namespace.StartsWith("System.Data"))) break;
                foreach (var f in bt.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.FieldType.IsPrimitive || f.FieldType == typeof(string) || f.FieldType.IsEnum || typeof(Delegate).IsAssignableFrom(f.FieldType)) continue;
                    object v;
                    try { v = f.GetValue(o); } catch { continue; }
                    var hit = FindSchemaSource(v, depth + 1, seen, out getRow);
                    if (hit != null) return hit;
                }
            }
            getRow = null;
            return null;
        }

        private static object Cell(System.Data.DataRow row, string column)
        {
            if (!row.Table.Columns.Contains(column)) return null;
            object v = row[column];
            return v is DBNull ? null : v;
        }

        private static int ToInt(object v)
        {
            if (v == null) return -1;
            try { return Convert.ToInt32(v); } catch { return -1; }
        }

        public static string FormatType(string name, int size, int precision, int scale)
        {
            string n = name.ToLowerInvariant();
            switch (n)
            {
                case "char": case "varchar": case "binary": case "varbinary": case "nchar": case "nvarchar":
                    if (size <= 0 || size >= 0x3FFFFFFF || (size > 8000 && !n.StartsWith("n")) || (size > 4000 && n.StartsWith("n"))) return n + "(max)";
                    return n + "(" + size + ")";
                case "decimal": case "numeric":
                    return precision > 0 ? n + "(" + precision + "," + Math.Max(0, scale) + ")" : n;
                case "datetime2": case "time": case "datetimeoffset":
                    return scale >= 0 && scale <= 7 ? n + "(" + scale + ")" : n;
                case "float":
                    return precision == 24 ? "real" : n;
                default:
                    return name.Contains(".") ? name.Substring(name.LastIndexOf('.') + 1) : n;
            }
        }

        private sealed class ReferenceEqualityComparer : IEqualityComparer<object>
        {
            public static readonly ReferenceEqualityComparer Instance = new ReferenceEqualityComparer();
            public new bool Equals(object x, object y) { return ReferenceEquals(x, y); }
            public int GetHashCode(object o) { return System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o); }
        }

        private static MethodInfo FindMethod(Type t, string name, Type thirdParam)
        {
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.Instance))
            {
                if (m.Name != name) continue;
                var p = m.GetParameters();
                if (p.Length == 3 && p[2].ParameterType.GetElementType() == thirdParam) return m;
            }
            return null;
        }

        private static MethodInfo InterfaceMethod(object o, string name)
        {
            foreach (var itf in o.GetType().GetInterfaces())
                if (itf.Name == "IGridStorage") return itf.GetMethod(name);
            return null;
        }

        private static Func<long, int, string> Bind(object storage)
        {
            var mi = InterfaceMethod(storage, "GetCellDataAsString");
            if (mi != null) return (Func<long, int, string>)Delegate.CreateDelegate(typeof(Func<long, int, string>), storage, mi);
            mi = storage.GetType().GetMethod("GetCellDataAsString", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (mi == null) throw new InvalidOperationException("Cannot read cells from this results grid.");
            return (r, c) => mi.Invoke(storage, new object[] { r, c }) as string;
        }
    }
}
