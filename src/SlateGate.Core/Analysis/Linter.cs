using System;
using System.Collections.Generic;
using System.Linq;
using SlateGate.Core.Completion;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Analysis
{
    public sealed class LintIssue
    {
        public int Start, Length;
        public string Message;
    }

    /// <summary>Finds common mistakes while typing. It prefers to stay silent over raising a false alarm.</summary>
    public static class Linter
    {
        private const int MaxTokens = 40000;

        /// <param name="caret">Unfinished joins next to the caret are not reported; -1 reports everything.</param>
        public static List<LintIssue> Check(string text, DatabaseMetadata md, int caret = -1)
        {
            var issues = new List<LintIssue>();
            var sig = Lexer.Tokenize(text ?? "").Where(t => !t.IsTrivia).ToList();
            if (sig.Count == 0 || sig.Count > MaxTokens) return issues;
            // One schema cannot be right for a script that switches between databases.
            if (Enumerable.Range(0, sig.Count - 1).Where(i => sig[i].Is("USE")).Select(i => SqlKeywords.Unquote(sig[i + 1].Text)).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1) md = null;
            var locals = CompletionEngine.LocalTables(sig, md);
            foreach (var s in CompletionEngine.Statements(sig))
            {
                if (s.End <= s.Start) continue;
                MissingWhere(issues, sig, s, md, locals);
                NullComparisons(issues, sig, s);
                Joins(issues, sig, s, caret);
                if (md != null) UnknownColumns(issues, sig, s, md, locals);
            }
            return issues;
        }

        private static void Add(List<LintIssue> issues, Token from, Token to, string message)
        {
            issues.Add(new LintIssue { Start = from.Start, Length = to.End - from.Start, Message = message });
        }

        private static void MissingWhere(List<LintIssue> issues, List<Token> sig, CompletionEngine.Statement s, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            int dml = -1, depth = 0;
            for (int i = s.Start; i < s.End; i++)
            {
                var t = sig[i];
                if (t.Kind == TokenKind.LParen) depth++;
                else if (t.Kind == TokenKind.RParen) depth--;
                if (depth != 0 || t.Kind != TokenKind.Word) continue;
                if (dml < 0)
                {
                    if (t.Is("UPDATE") || t.Is("DELETE")) dml = i;
                    else if (i == s.Start && !t.Is("WITH")) return;    // some other statement
                }
                else if (t.Is("WHERE") || t.Is("JOIN") || t.Is("APPLY")) return;
            }
            if (dml < 0 || dml + 1 >= s.End || sig[dml + 1].Is("STATISTICS") || sig[dml + 1].Kind == TokenKind.LParen) return;
            if (sig[dml].Is("UPDATE") && !Enumerable.Range(dml, s.End - dml).Any(i => sig[i].Is("SET"))) return;    // still being typed
            int nameEnd;
            var refs = CompletionEngine.TableRefs(sig, s.Start, s.End, sig[dml].End, md, locals);
            var target = CompletionEngine.DmlTarget(sig, dml, s.End, md, locals, refs, out nameEnd);
            if (target == null) return;
            // Changing every row of a temp table or table variable is normal.
            if (target.Name.StartsWith("#") || target.Name.StartsWith("@")) return;
            Add(issues, sig[dml], sig[Math.Max(dml, nameEnd)], "This " + sig[dml].Upper + " has no WHERE clause, so it changes every row of " + target.Name + ".");
        }

        private static readonly HashSet<string> Conditions = new HashSet<string> { "WHERE", "ON", "HAVING", "WHEN", "IF", "WHILE" };
        private static readonly HashSet<string> NotConditions = new HashSet<string> { "SET", "SELECT", "DECLARE", "EXEC", "EXECUTE", "VALUES", "THEN", "ELSE", "PROCEDURE", "PROC", "FUNCTION", "RETURN", "BY", "WITH", "OUTPUT" };

        private static void NullComparisons(List<LintIssue> issues, List<Token> sig, CompletionEngine.Statement s)
        {
            for (int i = s.Start + 1; i < s.End; i++)
            {
                if (!sig[i].Is("NULL")) continue;
                string op = sig[i - 1].Text;
                if (op != "=" && op != "<>" && op != "!=") continue;
                if (op == "=" && !InCondition(sig, s.Start, i - 1)) continue;
                Add(issues, sig[i - 1], sig[i], "A comparison with NULL is never true. Use " + (op == "=" ? "IS NULL" : "IS NOT NULL") + ".");
            }
        }

        private static bool InCondition(List<Token> sig, int start, int from)
        {
            int depth = 0;
            for (int i = from; i >= start; i--)
            {
                if (sig[i].Kind == TokenKind.RParen) depth++;
                else if (sig[i].Kind == TokenKind.LParen) { if (depth > 0) depth--; }
                else if (depth == 0 && sig[i].Kind == TokenKind.Word)
                {
                    if (Conditions.Contains(sig[i].Upper)) return true;
                    if (NotConditions.Contains(sig[i].Upper)) return false;
                }
            }
            return false;
        }

        private static readonly HashSet<string> AfterFrom = new HashSet<string> { "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "EXCEPT", "INTERSECT", "FOR", "OPTION", "SET", "SELECT", "WHEN" };

        private static void Joins(List<LintIssue> issues, List<Token> sig, CompletionEngine.Statement s, int caret)
        {
            bool typing = caret >= sig[s.Start].Start && s.End > 0 && caret >= sig[s.End - 1].Start && caret <= sig[s.End - 1].End + 2;
            // One stack of open joins per parenthesis level: A JOIN B JOIN C ON ... ON ... is valid.
            var levels = new Stack<List<int>>();
            levels.Push(new List<int>());
            Action<List<int>> report = open =>
            {
                if (typing) return;
                foreach (int j in open) Add(issues, sig[j], sig[Math.Min(j + 1, s.End - 1)], "This JOIN has no ON condition.");
            };
            for (int i = s.Start; i < s.End; i++)
            {
                var t = sig[i];
                if (t.Kind == TokenKind.LParen) levels.Push(new List<int>());
                else if (t.Kind == TokenKind.RParen) { if (levels.Count > 1) report(levels.Pop()); }
                else if (t.Is("JOIN") && i > s.Start && !sig[i - 1].Is("CROSS")) levels.Peek().Add(i);
                else if (t.Is("ON"))
                {
                    var l = levels.Peek();
                    if (l.Count > 0) l.RemoveAt(l.Count - 1);
                    // ON a.Id = a.Id
                    if (i + 7 < sig.Count && i + 7 < s.End && sig[i + 2].Kind == TokenKind.Dot && sig[i + 4].Text == "=" && sig[i + 6].Kind == TokenKind.Dot
                        && Eq(sig[i + 1].Text, sig[i + 5].Text) && Eq(sig[i + 3].Text, sig[i + 7].Text))
                        Add(issues, sig[i + 1], sig[i + 7], "Both sides of this condition are the same column, so every row matches.");
                }
                else if (t.Kind == TokenKind.Word && AfterFrom.Contains(t.Upper) && levels.Peek().Count > 0) { report(levels.Peek()); levels.Peek().Clear(); }
            }
            while (levels.Count > 0) report(levels.Pop());
        }

        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // Only alias.column where the alias stands for a table whose columns are known.
        private static void UnknownColumns(List<LintIssue> issues, List<Token> sig, CompletionEngine.Statement s, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            var cache = new Dictionary<string, List<TableRef>>();
            var open = new Stack<int>();
            var unions = new Dictionary<int, int>();
            for (int i = s.Start; i < s.End; i++)
            {
                var t = sig[i];
                if (t.Kind == TokenKind.LParen) { open.Push(i); continue; }
                if (t.Kind == TokenKind.RParen) { if (open.Count > 0) open.Pop(); continue; }
                int group = open.Count > 0 ? open.Peek() : -1, branch;
                unions.TryGetValue(group, out branch);
                if (t.Is("UNION") || t.Is("EXCEPT") || t.Is("INTERSECT")) { unions[group] = branch + 1; continue; }
                if (t.Kind != TokenKind.Dot || i - 1 < s.Start || i + 1 >= s.End) continue;
                if (!CompletionEngine.IsName(sig[i - 1]) || sig[i - 1].Kind == TokenKind.Variable || (i - 2 >= s.Start && sig[i - 2].Kind == TokenKind.Dot)) continue;
                var column = sig[i + 1];
                if (column.Kind != TokenKind.Word && column.Kind != TokenKind.QuotedIdentifier) continue;
                if (column.Unterminated || (i + 2 < s.End && sig[i + 2].Kind == TokenKind.LParen)) continue;    // schema.function(
                List<TableRef> refs;
                string key = group + ":" + branch;
                if (!cache.TryGetValue(key, out refs)) cache[key] = refs = CompletionEngine.TableRefs(sig, s.Start, s.End, sig[i - 1].Start, md, locals);
                string alias = SqlKeywords.Unquote(sig[i - 1].Text), name = SqlKeywords.Unquote(column.Text);
                if (refs.Any(r => r.NameIndex >= i - 1 && r.NameIndex <= i + 3 && r.Parts.Count > 1)) continue;    // part of a table name
                var hits = refs.Where(r => Eq(r.RefName, alias)).ToList();
                if (hits.Count == 0 || hits.Any(r => r.Object == null || r.Object.Columns.Count == 0 || r.Object.Column(name) != null)) continue;
                var o = hits[hits.Count - 1].Object;
                if (ChangedInScript(sig, o.Name)) continue;
                Add(issues, column, column, o.FullName + " has no column '" + name + "'.");
            }
        }

        private static bool ChangedInScript(List<Token> sig, string table)
        {
            for (int i = 1; i + 1 < sig.Count; i++)
            {
                if (!(sig[i].Is("TABLE") || sig[i].Is("VIEW")) || !(sig[i - 1].Is("CREATE") || sig[i - 1].Is("ALTER"))) continue;
                int last;
                var parts = CompletionEngine.NameParts(sig, i + 1, sig.Count, out last);
                if (parts.Count > 0 && Eq(parts[parts.Count - 1], table)) return true;
            }
            return false;
        }
    }
}
