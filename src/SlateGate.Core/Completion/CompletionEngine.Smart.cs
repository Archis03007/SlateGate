using System;
using System.Collections.Generic;
using System.Linq;
using SlateGate.Core.Settings;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Completion
{
    // Suggestions that depend on the exact spot: parameters, values, fill-ins, columns before FROM.
    public static partial class CompletionEngine
    {
        internal sealed class SelectItem
        {
            public int Start, End;      // expression without its alias; token range, End exclusive
            public string Name;         // resulting column name, null when it has none
            public bool HasAlias;
            public bool IsStar;
            public string StarOf;       // the "o" of o.*
        }

        private static readonly HashSet<string> SelectListEnd = new HashSet<string> { "FROM", "INTO", "WHERE", "GROUP", "HAVING", "ORDER", "UNION", "EXCEPT", "INTERSECT", "FOR", "OPTION" };

        /// <summary>First token of the column list, after DISTINCT and TOP.</summary>
        internal static int SelectListStart(List<Token> sig, int select, int end)
        {
            int k = select + 1;
            while (k < end && (sig[k].Is("DISTINCT") || sig[k].Is("ALL"))) k++;
            if (k < end && sig[k].Is("TOP"))
            {
                k++;
                if (k < end) k = sig[k].Kind == TokenKind.LParen ? Match(sig, k) + 1 : k + 1;
                if (k < end && sig[k].Is("PERCENT")) k++;
                if (k + 1 < end && sig[k].Is("WITH") && sig[k + 1].Is("TIES")) k += 2;
            }
            return k;
        }

        /// <summary>The columns of the SELECT at the given token.</summary>
        internal static List<SelectItem> SelectList(List<Token> sig, int select, int end)
        {
            var list = new List<SelectItem>();
            int k = SelectListStart(sig, select, end);
            int start = k, depth = 0;
            for (; k <= end; k++)
            {
                bool stop = k == end || k >= sig.Count || (depth == 0 && (sig[k].Kind == TokenKind.RParen || (sig[k].Kind == TokenKind.Word && SelectListEnd.Contains(sig[k].Upper))));
                if (stop || (depth == 0 && sig[k].Kind == TokenKind.Comma))
                {
                    if (k > start) list.Add(ParseSelectItem(sig, start, k));
                    if (stop) break;
                    start = k + 1;
                    continue;
                }
                if (sig[k].Kind == TokenKind.LParen) depth++;
                else if (sig[k].Kind == TokenKind.RParen) depth--;
            }
            return list;
        }

        private static SelectItem ParseSelectItem(List<Token> sig, int start, int end)
        {
            var item = new SelectItem { Start = start, End = end };
            var last = sig[end - 1];
            if (last.Text == "*" && (end - start == 1 || sig[end - 2].Kind == TokenKind.Dot))
            {
                item.IsStar = true;
                if (end - start >= 3) item.StarOf = SqlKeywords.Unquote(sig[end - 3].Text);
                return item;
            }
            if (end - start > 2 && sig[start + 1].Text == "=")      // alias = expression, or @variable = expression
            {
                item.Start = start + 2;
                item.HasAlias = true;
                if (sig[start].Kind != TokenKind.Variable) item.Name = SqlKeywords.Unquote(sig[start].Text);
                return item;
            }
            bool named = IsName(last) && last.Kind != TokenKind.Variable;
            if (end - start >= 3 && sig[end - 2].Is("AS"))
            {
                item.End = end - 2; item.HasAlias = true;
                item.Name = last.Kind == TokenKind.String ? last.Text.TrimStart('N', 'n').Trim('\'') : SqlKeywords.Unquote(last.Text);
            }
            else if (named && end - start >= 2 && sig[end - 2].Kind != TokenKind.Dot && sig[end - 2].Kind != TokenKind.Operator)
            {
                item.End = end - 1; item.HasAlias = true;
                item.Name = SqlKeywords.Unquote(last.Text);
            }
            else if (named && (end - start == 1 || sig[end - 2].Kind == TokenKind.Dot)) item.Name = SqlKeywords.Unquote(last.Text);
            return item;
        }

        /// <summary>Reads a name such as db.schema.table. "last" is the token index of its last part, or start - 1 when there is no name.</summary>
        internal static List<string> NameParts(List<Token> sig, int start, int end, out int last)
        {
            var parts = new List<string>();
            last = start - 1;
            bool expect = true;
            for (int k = start; k < end; k++)
            {
                if (expect && (IsName(sig[k]) || (k > start && sig[k].Kind == TokenKind.Word))) { parts.Add(SqlKeywords.Unquote(sig[k].Text)); expect = false; last = k; }
                else if (sig[k].Kind == TokenKind.Dot && k > start) { if (expect) parts.Add(""); expect = true; }
                else break;
            }
            return parts;
        }

        /// <summary>The table changed by an INSERT, UPDATE, DELETE or MERGE. "nameEnd" is the token index where its name ends.</summary>
        internal static TableRef DmlTarget(List<Token> sig, int s0, int s1, DatabaseMetadata md, Dictionary<string, LocalTable> locals, List<TableRef> refs, out int nameEnd)
        {
            nameEnd = -1;
            int depth = 0, k = s0;
            for (; k < s1; k++)
            {
                if (sig[k].Kind == TokenKind.LParen) depth++;
                else if (sig[k].Kind == TokenKind.RParen) depth--;
                else if (depth == 0 && (sig[k].Is("INSERT") || sig[k].Is("UPDATE") || sig[k].Is("DELETE") || sig[k].Is("MERGE"))) break;
                else if (depth == 0 && sig[k].Kind == TokenKind.Word && sig[k].Upper == "SELECT") return null;
            }
            if (++k >= s1) return null;
            if (sig[k].Is("TOP") && k + 1 < s1)
            {
                k = sig[k + 1].Kind == TokenKind.LParen ? Match(sig, k + 1) + 1 : k + 2;
                if (k < s1 && sig[k].Is("PERCENT")) k++;
            }
            if (k < s1 && (sig[k].Is("INTO") || sig[k].Is("FROM"))) k++;
            var parts = NameParts(sig, k, s1, out nameEnd);
            if (parts.Count == 0) { nameEnd = -1; return null; }
            if (parts.Count == 1)
            {
                int end = nameEnd;
                var hit = refs.FirstOrDefault(r => r.Alias != null && Eq(r.Alias, parts[0]) && r.NameIndex != end);
                if (hit != null) return hit;
            }
            var target = new TableRef { Parts = parts, NameIndex = nameEnd, End = sig[nameEnd].End };
            Resolve(target, md, locals);
            return target;
        }

        /// <summary>Data types of variables and parameters, read from their declarations.</summary>
        internal static Dictionary<string, string> VariableTypes(List<Token> sig)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 1 < sig.Count; i++)
            {
                if (sig[i].Kind != TokenKind.Variable || d.ContainsKey(sig[i].Text)) continue;
                int k = i + 1;
                if (sig[k].Is("AS") && k + 1 < sig.Count) k++;
                if (sig[k].Kind != TokenKind.Word || !SqlKeywords.DataTypes.Contains(sig[k].Upper)) continue;
                string type = sig[k].Text.ToLowerInvariant();
                if (k + 1 < sig.Count && sig[k + 1].Kind == TokenKind.LParen)
                    type += string.Concat(sig.Skip(k + 1).Take(Match(sig, k + 1) - k).Select(t => t.Text));
                d[sig[i].Text] = type;
            }
            return d;
        }

        // ------------------------------------------------------------ procedure parameters

        /// <summary>
        /// EXEC dbo.Proc | : its parameters. Returns true when the list is complete. After "@Param =" it returns false
        /// and sets the type that is expected.
        /// </summary>
        private static bool AddProcedureParameters(List<CompletionItem> items, List<Token> sig, int s0, int p, DatabaseMetadata md, ref string expectedType)
        {
            if (md == null || p < 0) return false;
            int exec = -1;
            for (int i = p; i >= s0; i--) if (sig[i].Is("EXEC") || sig[i].Is("EXECUTE")) { exec = i; break; }
            if (exec < 0) return false;
            int k = exec + 1;
            if (k + 1 < sig.Count && sig[k].Kind == TokenKind.Variable && sig[k + 1].Text == "=") k += 2;   // EXEC @result = proc
            int last;
            var parts = NameParts(sig, k, p + 1, out last);
            if (parts.Count == 0 || sig[last].Kind == TokenKind.Variable) return false;
            var proc = md.Dealias(md.Find(parts));
            if (proc == null || proc.Parameters.Count == 0) return false;

            if (p > last && sig[p].Text == "=" && sig[p - 1].Kind == TokenKind.Variable)
            {
                var hit = proc.Parameters.FirstOrDefault(x => Eq(x.Name, sig[p - 1].Text));
                if (hit != null) expectedType = hit.DataType;
                return false;
            }
            if (p != last && sig[p].Kind != TokenKind.Comma) return false;

            var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = last + 1; i < sig.Count && i <= p; i++)
                if (sig[i].Kind == TokenKind.Variable && i + 1 < sig.Count && sig[i + 1].Text == "=") used.Add(sig[i].Text);
            var left = proc.Parameters.Where(x => !used.Contains(x.Name)).ToList();
            if (left.Count > 1)
            {
                string all = string.Join(", ", left.Select(ParameterText));
                string first = left[0].Name + " = ";
                items.Add(new CompletionItem
                {
                    Display = (used.Count == 0 ? "All parameters" : "Remaining parameters") + " (" + left.Count + ")", Insert = all, FilterText = "@ all parameters", Kind = ItemKind.Parameter,
                    Description = proc.FullName + "\r\n" + string.Join("\r\n", left.Select(x => x.Name + "  " + x.DataType + (x.IsOutput ? "  OUTPUT" : ""))),
                    Priority = -3, CaretBack = all.Length - first.Length
                });
            }
            int n = 0;
            foreach (var x in left)
            {
                string text = ParameterText(x);
                items.Add(new CompletionItem
                {
                    Display = x.Name, Insert = text, FilterText = x.Name, Kind = ItemKind.Parameter, DataType = x.DataType,
                    Description = "Parameter " + x.Name + "  " + x.DataType + (x.IsOutput ? "  OUTPUT" : ""),
                    Priority = -2, Boost = Math.Max(0, 50 - n++), CaretBack = x.IsOutput ? " OUTPUT".Length : 0
                });
            }
            return true;
        }

        private static string ParameterText(DbParameter p) { return p.Name + " = " + (p.IsOutput ? " OUTPUT" : ""); }

        // ------------------------------------------------------------ comparisons

        private static bool IsComparison(Token t)
        {
            return t.Is("LIKE") || (t.Kind == TokenKind.Operator && (t.Text == "=" || t.Text == "<>" || t.Text == "!=" || t.Text == "<" || t.Text == ">" || t.Text == "<=" || t.Text == ">="));
        }

        /// <summary>The column on the left of the comparison (or IN list) the caret is in. "name" is that side as written, also when it is a variable.</summary>
        private static DbColumn ComparedColumn(List<Token> sig, int s0, int p, List<TableRef> refs, out string name)
        {
            name = null;
            if (p < s0 + 1) return null;
            int left = -1;
            if (IsComparison(sig[p])) left = p - 1;
            else
            {
                // col IN ( a, b, |
                int k = p;
                while (k > s0 && (sig[k].Kind == TokenKind.Comma || sig[k].Kind == TokenKind.String || sig[k].Kind == TokenKind.Number)) k--;
                if (sig[k].Kind == TokenKind.LParen && k - 1 > s0 && sig[k - 1].Is("IN") && (sig[p].Kind == TokenKind.Comma || p == k))
                    left = sig[k - 2].Is("NOT") ? k - 3 : k - 2;
            }
            if (left < s0 || !IsName(sig[left])) return null;
            string column = SqlKeywords.Unquote(sig[left].Text);
            string qualifier = left - 2 >= s0 && sig[left - 1].Kind == TokenKind.Dot ? SqlKeywords.Unquote(sig[left - 2].Text) : null;
            name = (qualifier != null ? SqlKeywords.Quote(qualifier) + "." : "") + (sig[left].Kind == TokenKind.Variable ? column : SqlKeywords.Quote(column));
            if (sig[left].Kind == TokenKind.Variable) return null;
            return refs.Where(r => r.Object != null && (qualifier == null || Eq(r.RefName, qualifier))).Select(r => r.Object.Column(column)).FirstOrDefault(c => c != null);
        }

        private static void AddValues(List<CompletionItem> items, DbColumn c)
        {
            if (c.AllowedValues != null)
                foreach (var v in c.AllowedValues) items.Add(Value(v, null, "Allowed by a CHECK constraint on " + c.Name));
            if (c.LookupValues != null)
                foreach (var kv in c.LookupValues) items.Add(Value(kv.Key, kv.Value, "Value from the lookup table"));
            if (SqlTypes.Family(c.DataType) == TypeFamily.Bit)
            {
                items.Add(Value("1", "true", "bit"));
                items.Add(Value("0", "false", "bit"));
            }
        }

        private static CompletionItem Value(string literal, string label, string description)
        {
            string plain = literal.TrimStart('N').Trim('\'');
            return new CompletionItem
            {
                Display = literal + (string.IsNullOrEmpty(label) ? "" : "  (" + label + ")"), Insert = literal, Kind = ItemKind.Value, Description = description, Priority = -2,
                FilterText = string.IsNullOrEmpty(label) ? plain : label
            };
        }

        /// <summary>Moves columns, variables and values of the expected data type to the top.</summary>
        private static void PreferType(List<CompletionItem> items, string type, string except)
        {
            var family = SqlTypes.Family(type);
            if (family == TypeFamily.Unknown) return;
            foreach (var i in items)
            {
                if ((i.Kind != ItemKind.Column && i.Kind != ItemKind.Variable) || SqlTypes.Family(i.DataType) != family || Eq(i.Insert, except)) continue;
                i.Priority = -1;
                i.Boost += 30;
            }
        }

        // ------------------------------------------------------------ INSERT, GROUP BY, ORDER BY

        private static string NewLine(string text) { return text.Contains("\r\n") || !text.Contains("\n") ? "\r\n" : "\n"; }

        // Local tables have names only; every column of those is offered.
        private static List<DbColumn> InsertColumns(TableRef t)
        {
            return t.Object != null ? t.Object.Columns.Where(c => c.IsInsertable).ToList()
                : (t.LocalColumns ?? new List<string>()).Select(c => new DbColumn { Name = c, DataType = "" }).ToList();
        }

        private static void AddInsertTemplate(List<CompletionItem> items, TableRef target, string newLine)
        {
            var cols = InsertColumns(target);
            if (cols.Count == 0) return;
            string list = "(" + string.Join(", ", cols.Select(c => SqlKeywords.Quote(c.Name))) + ")";
            // SSMS template placeholders: Ctrl+Shift+M opens a dialog to fill them in, and the query cannot run by accident before that.
            string values = "VALUES (" + string.Join(", ", cols.Select(c => "<" + c.Name.Replace(",", " ").Replace(">", " ") + ", " + c.DataType + ", >")) + ")";
            items.Add(new CompletionItem { Display = "(columns) VALUES (...)", Insert = list + newLine + values, FilterText = "values", Kind = ItemKind.Autofill, Priority = -3, Description = "Column list with matching values. Press Ctrl+Shift+M to fill in the placeholders.\r\n\r\n" + list });
            items.Add(new CompletionItem { Display = "(columns)", Insert = list, FilterText = "columns", Kind = ItemKind.Autofill, Priority = -2, Description = "Column list only, for INSERT ... SELECT\r\n\r\n" + list });
        }

        private static void AddInsertColumnList(List<CompletionItem> items, TableRef target)
        {
            var cols = InsertColumns(target);
            if (cols.Count < 2) return;
            string list = string.Join(", ", cols.Select(c => SqlKeywords.Quote(c.Name)));
            items.Add(new CompletionItem { Display = "All columns (" + cols.Count + ")", Insert = list, FilterText = "all columns", Kind = ItemKind.Autofill, Priority = -2, Description = list });
        }

        private static readonly HashSet<string> Aggregates = new HashSet<string> {
            "SUM", "COUNT", "COUNT_BIG", "AVG", "MIN", "MAX", "STDEV", "STDEVP", "VAR", "VARP", "STRING_AGG", "CHECKSUM_AGG", "GROUPING", "GROUPING_ID", "APPROX_COUNT_DISTINCT" };

        private static void AddByClause(List<CompletionItem> items, List<Token> sig, string text, int s0, int s1, int p, List<TableRef> refs)
        {
            // Find BY, then the SELECT it belongs to (same parenthesis level, same UNION branch).
            int by = p, depth = 0;
            for (; by > s0; by--)
            {
                if (sig[by].Kind == TokenKind.RParen) depth++;
                else if (sig[by].Kind == TokenKind.LParen) depth--;
                else if (depth == 0 && sig[by].Is("BY")) break;
            }
            if (by <= s0) return;
            bool group = sig[by - 1].Is("GROUP"), order = sig[by - 1].Is("ORDER");
            if (!group && !order) return;
            int select = -1;
            depth = 0;
            for (int k = by - 1; k >= s0; k--)
            {
                if (sig[k].Kind == TokenKind.RParen) depth++;
                else if (sig[k].Kind == TokenKind.LParen) { if (--depth < 0) break; }
                else if (depth == 0 && sig[k].Is("SELECT")) { select = k; break; }
            }
            if (select < 0) return;
            var list = SelectList(sig, select, by - 1);
            if (order)
            {
                foreach (var i in list.Where(i => i.HasAlias && i.Name != null))
                    items.Add(Item(SqlKeywords.Quote(i.Name), i.Name, ItemKind.Alias, "Column of this SELECT", -1));
                return;
            }
            if (p != by) return;
            var parts = new List<string>();
            foreach (var i in list)
            {
                if (i.IsStar || i.End <= i.Start) continue;
                var tokens = sig.GetRange(i.Start, i.End - i.Start);
                bool aggregate = false;
                for (int k = 0; k < tokens.Count; k++)
                    if (tokens[k].Is("SELECT") || tokens[k].Is("OVER") || (tokens[k].Kind == TokenKind.Word && Aggregates.Contains(tokens[k].Upper) && k + 1 < tokens.Count && tokens[k + 1].Kind == TokenKind.LParen)) { aggregate = true; break; }
                // Constants and variables do not belong in GROUP BY.
                if (aggregate || !tokens.Any(t => IsName(t) && t.Kind != TokenKind.Variable)) continue;
                string expr = text.Substring(tokens[0].Start, tokens[tokens.Count - 1].End - tokens[0].Start);
                if (!parts.Contains(expr, StringComparer.OrdinalIgnoreCase)) parts.Add(expr);
            }
            if (parts.Count == 0) return;
            string all = string.Join(", ", parts);
            items.Add(new CompletionItem { Display = all.Length > 80 ? all.Substring(0, 77).Replace("\r", "").Replace("\n", " ") + "..." : all, Insert = all, FilterText = all, Kind = ItemKind.Autofill, Priority = -3, Description = "Every selected column that is not aggregated\r\n\r\n" + all });
        }

        // ------------------------------------------------------------ columns before FROM, date parts

        /// <summary>SELECT Cust| with no FROM yet: columns of all tables; accepting one adds the FROM. Returns true when the list was cut short.</summary>
        private static bool AddColumnsBeforeFrom(List<CompletionItem> items, DatabaseMetadata md, string prefix, SlateGateSettings settings, string text, int position, UsageStore usage)
        {
            if (md == null) return false;
            const int max = 400;
            var hits = new List<KeyValuePair<int, CompletionItem>>();
            int lineStart = position > 0 ? text.LastIndexOf('\n', position - 1) + 1 : 0;
            int ws = lineStart;
            while (ws < position && (text[ws] == ' ' || text[ws] == '\t')) ws++;
            string newLine = NewLine(text) + text.Substring(lineStart, ws - lineStart);
            foreach (var o in md.Objects)
            {
                if (o.IsSystem || (o.Type != DbObjectType.Table && o.Type != DbObjectType.View)) continue;
                string from = null;
                foreach (var c in o.Columns)
                {
                    int score = Matcher.Score(c.Name, prefix);
                    if (score < 600) continue;
                    if (from == null) from = newLine + "FROM " + JoinText(o, settings.AutoAlias ? MakeAlias(o.Name, new TableRef[0]) : null, settings);
                    var item = new CompletionItem
                    {
                        Display = SqlKeywords.Quote(c.Name) + "  (" + o.FullName + ")", Insert = SqlKeywords.Quote(c.Name) + from, CaretBack = from.Length, FilterText = c.Name,
                        Kind = ItemKind.Column, DataType = c.DataType, Priority = 4, Description = o.FullName + "." + c.Name + "  " + c.DataType + "\r\nAlso adds FROM " + o.FullName
                    };
                    hits.Add(new KeyValuePair<int, CompletionItem>(score + (usage != null && settings.LearnFromUsage ? usage.Boost(item) : 0), item));
                }
            }
            items.AddRange(hits.OrderByDescending(h => h.Key).Take(max).Select(h => h.Value));
            return hits.Count > max;
        }

        private static readonly string[] DateParts = { "day", "month", "year", "hour", "minute", "second", "week", "quarter", "millisecond", "weekday", "dayofyear", "iso_week", "microsecond", "nanosecond" };

        private static void AddDateParts(List<CompletionItem> items, List<Token> sig, int position)
        {
            var call = SignatureHelp.FindCall(sig, position);
            if (call == null || call.Argument != 0 || call.Parts.Count != 1) return;
            switch (call.Parts[0].ToUpperInvariant())
            {
                case "DATEADD": case "DATEDIFF": case "DATEDIFF_BIG": case "DATEPART": case "DATENAME": case "DATETRUNC": case "DATE_BUCKET":
                    int n = 0;
                    foreach (var d in DateParts) items.Add(new CompletionItem { Display = d, Insert = d, FilterText = d, Kind = ItemKind.Value, Description = "Date part", Priority = -20 + n++ });
                    break;
            }
        }
    }
}
