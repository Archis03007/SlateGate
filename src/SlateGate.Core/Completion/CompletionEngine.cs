using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SlateGate.Core.Settings;
using SlateGate.Core.Snippets;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Completion
{
    public enum ItemKind { Keyword, Table, View, Column, Function, Procedure, Schema, Database, Snippet, Alias, Variable, Join, Parameter, Value, Autofill }

    public sealed class CompletionItem
    {
        public string Display;
        public string Insert;
        public string FilterText;
        public string Description;
        public ItemKind Kind;
        public int Priority;        // lower sorts first among equally good matches
        public Snippet Snippet;
        public int Boost;           // added to the match score: learned from usage, or a fitting data type
        public string DataType;
        public int CaretBack;       // after inserting, move the caret this many characters back (1 = inside "()")
    }

    public sealed class CompletionRequest
    {
        public string Text;
        public int Caret;
        public DatabaseMetadata Metadata;
        public IList<Snippet> Snippets;
        public SlateGateSettings Settings;
        public UsageStore Usage;
    }

    public sealed class CompletionResult
    {
        public List<CompletionItem> Items = new List<CompletionItem>();
        public int ReplaceStart;
        public int ReplaceLength;
        public string Prefix = "";
        public bool Truncated;      // more items exist: ask again once more characters are typed
        /// <summary>Items that only make sense at this exact spot (parameters, values, fill-ins), worth showing right after a space.</summary>
        public bool HasContextItems { get { return Items.Any(i => i.Kind == ItemKind.Parameter || i.Kind == ItemKind.Value || i.Kind == ItemKind.Autofill); } }
    }

    public sealed class TableRef
    {
        public List<string> Parts = new List<string>();
        public string Alias;
        public List<string> LocalColumns;   // derived table / CTE / temp table columns
        public DbObject Object;
        public int End;
        public int NameIndex = -1;          // token index of the last name part
        public int AliasIndex = -1;         // token index of the alias
        public int Group = -1;              // token index of the parenthesis this table sits in
        public string Name { get { return Parts.Count > 0 ? Parts[Parts.Count - 1] : null; } }
        public string RefName { get { return Alias ?? Name; } }
    }

    /// <summary>A temp table, table variable, CTE, or the inserted / deleted table of a trigger.</summary>
    public sealed class LocalTable
    {
        public List<string> Columns = new List<string>();
        public DbObject Object;
        public int Start = -1;      // where it is declared; -1 for inserted / deleted
        public string What = "Local table";
    }

    public static class Matcher
    {
        /// <summary>0 = no match; higher = better.</summary>
        public static int Score(string candidate, string typed)
        {
            if (string.IsNullOrEmpty(typed)) return 1;
            if (string.IsNullOrEmpty(candidate)) return 0;
            if (candidate.StartsWith(typed, StringComparison.OrdinalIgnoreCase))
                return candidate.Length == typed.Length ? 1000 : 900 - Math.Min(100, candidate.Length - typed.Length);
            // word starts: "od" -> OrderDetails, order_details
            var humps = new StringBuilder();
            for (int i = 0; i < candidate.Length; i++)
            {
                char c = candidate[i];
                if (!char.IsLetterOrDigit(c)) continue;
                if (i == 0 || !char.IsLetterOrDigit(candidate[i - 1]) || (char.IsUpper(c) && !char.IsUpper(candidate[i - 1]))) humps.Append(c);
            }
            if (humps.Length > 1 && humps.ToString().StartsWith(typed, StringComparison.OrdinalIgnoreCase)) return 600;
            int idx = candidate.IndexOf(typed, StringComparison.OrdinalIgnoreCase);
            if (idx > 0) return 400 - Math.Min(100, idx);
            return 0;
        }

        /// <summary>Like Score, but also accepts small typing mistakes: "custmer" finds Customers. Such matches always score below 200.</summary>
        public static int ScoreWithTypos(string candidate, string typed)
        {
            int s = Score(candidate, typed);
            if (s > 0 || string.IsNullOrEmpty(candidate) || typed == null || typed.Length < 4 || candidate.Length < 3) return s;
            if (char.ToUpperInvariant(candidate[0]) != char.ToUpperInvariant(typed[0])) return 0;
            int allowed = typed.Length >= 8 ? 2 : 1;
            // Edit distance (with swapped neighbours) between what was typed and the best-fitting start of the candidate.
            int m = Math.Min(candidate.Length, typed.Length + allowed);
            int[] before = null, prev = new int[m + 1], row = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;
            for (int i = 1; i <= typed.Length; i++)
            {
                row[0] = i;
                int best = i;
                char a = char.ToUpperInvariant(typed[i - 1]);
                for (int j = 1; j <= m; j++)
                {
                    char b = char.ToUpperInvariant(candidate[j - 1]);
                    int v = Math.Min(Math.Min(prev[j] + 1, row[j - 1] + 1), prev[j - 1] + (a == b ? 0 : 1));
                    if (before != null && j > 1 && a == char.ToUpperInvariant(candidate[j - 2]) && char.ToUpperInvariant(typed[i - 2]) == b) v = Math.Min(v, before[j - 2] + 1);
                    row[j] = v;
                    if (v < best) best = v;
                }
                if (best > allowed) return 0;
                var t = before ?? new int[m + 1];
                before = prev; prev = row; row = t;
            }
            int d = prev.Min();
            return d > allowed ? 0 : 200 - 50 * d;
        }

        public const int TypoLimit = 200;

        /// <summary>Items matching what was typed, best first. Typo matches are only used when nothing matches properly.</summary>
        public static List<KeyValuePair<T, int>> Rank<T>(IEnumerable<T> source, Func<T, CompletionItem> item, string typed, bool typos)
        {
            bool empty = string.IsNullOrEmpty(typed);
            var list = source.Select(x => new KeyValuePair<T, int>(x, Score(item(x).FilterText, typed))).Where(x => x.Value > 0).ToList();
            if (list.Count == 0 && typos) list = source.Select(x => new KeyValuePair<T, int>(x, ScoreWithTypos(item(x).FilterText, typed))).Where(x => x.Value > 0).ToList();
            var ordered = empty
                ? list.OrderBy(x => item(x.Key).Priority).ThenByDescending(x => item(x.Key).Boost)
                : list.OrderByDescending(x => x.Value + (x.Value >= 1000 ? 100 : 0) + item(x.Key).Boost).ThenBy(x => item(x.Key).Priority);
            return ordered.ThenBy(x => item(x.Key).Display, StringComparer.OrdinalIgnoreCase).ToList();
        }
    }

    public static partial class CompletionEngine
    {
        private static readonly HashSet<string> TableIntro = new HashSet<string> { "FROM", "JOIN", "INTO", "UPDATE", "TABLE", "APPLY", "USING", "MERGE", "DELETE" };
        private static readonly HashSet<string> RefIntro = new HashSet<string> { "FROM", "JOIN", "INTO", "UPDATE", "APPLY", "USING", "MERGE" };
        private static readonly HashSet<string> ClauseWords = new HashSet<string> {
            "SELECT", "FROM", "WHERE", "ON", "GROUP", "ORDER", "HAVING", "SET", "INTO", "VALUES", "JOIN", "APPLY", "UPDATE", "EXEC", "EXECUTE", "USE",
            "DELETE", "INSERT", "DECLARE", "AND", "OR", "WHEN", "THEN", "ELSE", "BY", "USING", "MERGE", "OUTPUT", "TABLE", "DATABASE" };

        public static CompletionResult Complete(CompletionRequest rq)
        {
            string text = rq.Text ?? "";
            int caret = Math.Max(0, Math.Min(rq.Caret, text.Length));
            var settings = rq.Settings ?? SlateGateSettings.Current;
            var all = Lexer.Tokenize(text);

            // Token touching the caret on its left.
            Token at = null;
            foreach (var t in all) { if (t.Start < caret && caret <= t.End) { at = t; break; } if (t.Start >= caret) break; }
            if (at != null)
            {
                if (at.Kind == TokenKind.LineComment) return null;
                if (at.Kind == TokenKind.BlockComment && (at.Unterminated || caret < at.End)) return null;
                if (at.Kind == TokenKind.String && (at.Unterminated || caret < at.End)) return null;
                if (at.Kind == TokenKind.Number) return null;
            }

            var res = new CompletionResult { ReplaceStart = caret };
            if (at != null && (at.Kind == TokenKind.Word || at.Kind == TokenKind.Variable || (at.Kind == TokenKind.QuotedIdentifier && (at.Unterminated || caret < at.End))))
            {
                res.ReplaceStart = at.Start;
                res.ReplaceLength = caret - at.Start;
                res.Prefix = SqlKeywords.Unquote(text.Substring(at.Start, caret - at.Start));
            }

            var sig = all.Where(t => !t.IsTrivia).ToList();
            int p = -1;   // last significant token before the word being typed
            for (int i = 0; i < sig.Count; i++) { if (sig[i].End <= res.ReplaceStart) p = i; else break; }

            // Qualifier chain: a.  /  dbo.  /  db.dbo.
            var qualifier = new List<string>();
            while (p >= 0 && sig[p].Kind == TokenKind.Dot)
            {
                if (p - 1 >= 0 && (IsName(sig[p - 1]) || IsPseudoTable(sig[p - 1])) && sig[p - 1].End == sig[p].Start)
                {
                    qualifier.Insert(0, SqlKeywords.Unquote(sig[p - 1].Text));
                    res.ReplaceStart = Math.Min(res.ReplaceStart, res.ReplaceStart); // word only; qualifier stays
                    p -= 2;
                }
                else { qualifier.Insert(0, ""); p -= 1; }
            }
            Token prev = p >= 0 ? sig[p] : null;
            string pu = prev != null && prev.Kind == TokenKind.Word ? prev.Upper : null;

            // Statement bounds.
            int s0, s1;
            StatementBounds(sig, p + 1, out s0, out s1);

            var md = rq.Metadata;
            if (md != null) md.EnsureIndex();
            var locals = LocalTables(sig, md);
            var refs = TableRefs(sig, s0, s1, caret, md, locals);
            int targetEnd;
            var target = DmlTarget(sig, s0, s1, md, locals, refs, out targetEnd);

            // Nearest clause keyword, looking outwards through parentheses.
            string clause = null; bool leftParen = false;
            {
                int depth = 0;
                for (int i = p; i >= s0; i--)
                {
                    var t = sig[i];
                    if (t.Kind == TokenKind.RParen) depth++;
                    else if (t.Kind == TokenKind.LParen) { if (depth == 0) leftParen = true; else depth--; }
                    else if (depth == 0 && t.Kind == TokenKind.Word && ClauseWords.Contains(t.Upper)) { clause = t.Upper; break; }
                }
            }

            var items = res.Items;
            bool wantVariables = res.Prefix.StartsWith("@");

            if (qualifier.Count > 0)
            {
                AddQualified(items, qualifier, refs, target, locals, md, pu == "EXEC" || pu == "EXECUTE", clause != null && TableIntro.Contains(pu ?? clause) && (pu == null || TableIntro.Contains(pu)), settings);
                return Finish(res, rq, settings);
            }

            // Procedure arguments and comparisons: know what type of value is expected here.
            string expectedType = null;
            if (AddProcedureParameters(items, sig, s0, p, md, ref expectedType))
            {
                if (wantVariables) AddVariables(items, all, at);
                PreferType(items, expectedType, null);
                return Finish(res, rq, settings);
            }
            string comparedWith = null;
            var compared = ComparedColumn(sig, s0, p, refs, out comparedWith);
            if (compared != null) expectedType = compared.DataType;
            else if (expectedType == null && comparedWith != null && comparedWith.StartsWith("@")) VariableTypes(sig).TryGetValue(comparedWith, out expectedType);

            if (wantVariables)
            {
                AddVariables(items, all, at);
                PreferType(items, expectedType, comparedWith);
                return Finish(res, rq, settings);
            }

            if (pu == "USE" || pu == "DATABASE")
            {
                if (md != null) foreach (var d in md.Databases) items.Add(Item(SqlKeywords.Quote(d), d, ItemKind.Database, "Database", 0));
                return Finish(res, rq, settings);
            }
            if (pu == "EXEC" || pu == "EXECUTE")
            {
                AddObjects(items, md, null, o => o.Type == DbObjectType.Procedure, settings, false, refs);
                return Finish(res, rq, settings);
            }

            bool tableCtx = pu != null && TableIntro.Contains(pu) && !(pu == "INTO" && leftParen);
            if (!tableCtx && prev != null && prev.Kind == TokenKind.Comma && clause == "FROM" && !leftParen) tableCtx = true;
            if (pu == "TABLE" && clause != "TABLE") tableCtx = true;

            if (tableCtx)
            {
                if (pu == "JOIN" && !(p > 0 && sig[p - 1].Is("CROSS"))) AddJoinSuggestions(items, refs, md, settings, JoinWords(sig, p));
                AddObjects(items, md, null, o => o.Type == DbObjectType.Table || o.Type == DbObjectType.View || o.Type == DbObjectType.TableFunction || o.Type == DbObjectType.Synonym, settings, settings.AutoAlias && pu != "INTO" && pu != "TABLE" && pu != "UPDATE" && pu != "DELETE", refs);
                foreach (var kv in locals) items.Add(Item(kv.Key, kv.Key, ItemKind.Table, kv.Value.What, 1));
                if (md != null) foreach (var s in md.Schemas) items.Add(Item(SqlKeywords.Quote(s), s, ItemKind.Schema, "Schema", 6));
                AddSnippets(items, rq.Snippets, settings);
                return Finish(res, rq, settings);
            }

            // INSERT INTO t ( | )  -> columns of t
            if (clause == "INTO" && leftParen)
            {
                if (target != null)
                {
                    if (prev.Kind == TokenKind.LParen) AddInsertColumnList(items, target);
                    AddColumns(items, new List<TableRef> { target }, false);
                }
                return Finish(res, rq, settings);
            }

            if (target != null && p == targetEnd && sig[s0].Is("INSERT")) AddInsertTemplate(items, target, NewLine(text));
            if (clause == "BY" && !leftParen) AddByClause(items, sig, text, s0, s1, p, refs);

            bool afterTableName = (clause == "FROM" || clause == "JOIN" || clause == "APPLY" || clause == "UPDATE" || clause == "INTO" || clause == "DELETE" || clause == "USING")
                && prev != null && (IsName(prev) || prev.Kind == TokenKind.RParen) && !leftParen;
            bool statementStart = prev == null || prev.Kind == TokenKind.Semicolon || pu == "GO" || pu == "BEGIN" || pu == "ELSE" || pu == "THEN" && clause == null;

            if (afterTableName || statementStart)
            {
                AddKeywords(items);
                AddSnippets(items, rq.Snippets, settings);
                return Finish(res, rq, settings);
            }

            if (pu == "ON") AddOnSuggestions(items, refs, md, res.ReplaceStart, settings.SmartJoins);
            if (compared != null) AddValues(items, compared);
            AddDateParts(items, sig, res.ReplaceStart);
            if (pu == "OUTPUT" && target != null)
            {
                if (!sig[s0].Is("DELETE")) items.Add(Item("inserted", "inserted", ItemKind.Alias, "New values of the changed rows", 0));
                if (!sig[s0].Is("INSERT")) items.Add(Item("deleted", "deleted", ItemKind.Alias, "Old values of the changed rows", 0));
            }
            bool lastInStatement = s1 == 0 || sig[Math.Min(s1, sig.Count) - 1].Start <= res.ReplaceStart;
            if (clause == "SELECT" && !leftParen && refs.Count == 0 && res.Prefix.Length > 0 && lastInStatement)
                res.Truncated = AddColumnsBeforeFrom(items, md, res.Prefix, settings, text, res.ReplaceStart, rq.Usage);

            bool qualifyColumns = settings.QualifyColumns && refs.Count(r => r.Object != null || r.LocalColumns != null) > 1;
            AddColumns(items, refs, qualifyColumns);
            foreach (var r in refs)
                if (!string.IsNullOrEmpty(r.RefName))
                    items.Add(Item(SqlKeywords.Quote(r.RefName), r.RefName, ItemKind.Alias, r.Alias != null ? "Alias for " + string.Join(".", r.Parts) : "Table in this statement", 1));
            AddVariables(items, all, at);
            foreach (var f in SqlKeywords.Functions) items.Add(new CompletionItem { Display = f, Insert = f, FilterText = f, Kind = ItemKind.Function, Description = "Function", Priority = 5 });
            if (md != null)
                foreach (var o in md.Objects)
                    if (o.Type == DbObjectType.ScalarFunction && !o.IsSystem)
                        items.Add(Item(ObjectText(o, true), o.Name, ItemKind.Function, "Scalar function " + o.Schema + "." + o.Name, 5));
            AddKeywords(items);
            AddSnippets(items, rq.Snippets, settings);
            PreferType(items, expectedType, comparedWith);
            return Finish(res, rq, settings);
        }

        // Built-ins written without brackets in T-SQL.
        private static readonly HashSet<string> NoParenFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "CURRENT_TIMESTAMP", "CURRENT_USER", "SESSION_USER", "SYSTEM_USER" };

        // Built-ins usually called with no arguments: the caret goes after "()".
        private static readonly HashSet<string> NoArgFunctions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "GETDATE", "GETUTCDATE", "SYSDATETIME", "SYSDATETIMEOFFSET", "SYSUTCDATETIME", "NEWID", "NEWSEQUENTIALID", "SCOPE_IDENTITY",
            "ROW_NUMBER", "RANK", "DENSE_RANK", "CUME_DIST", "PERCENT_RANK", "ERROR_LINE", "ERROR_MESSAGE", "ERROR_NUMBER",
            "ERROR_PROCEDURE", "ERROR_SEVERITY", "ERROR_STATE", "XACT_STATE", "APP_NAME", "HOST_NAME", "ORIGINAL_LOGIN", "ROWCOUNT_BIG"
        };

        /// <summary>fnDummyName -> fnDummyName(), with the caret placed inside the brackets.</summary>
        private static void AddParentheses(CompletionItem i)
        {
            if (i.Kind != ItemKind.Function || i.Insert.EndsWith(")") || NoParenFunctions.Contains(i.FilterText)) return;
            i.Insert += "()";
            i.Display += "()";
            i.CaretBack = NoArgFunctions.Contains(i.FilterText) ? 0 : 1;
        }

        private static CompletionResult Finish(CompletionResult res, CompletionRequest rq, SlateGateSettings settings)
        {
            // De-duplicate on Insert text, keep the first (highest priority source).
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            res.Items = res.Items.Where(i => seen.Add(i.Kind == ItemKind.Snippet ? "snip:" + i.Display : i.Insert)).ToList();
            foreach (var i in res.Items)
            {
                if (rq.Usage != null && settings.LearnFromUsage) i.Boost += rq.Usage.Boost(i);
                AddParentheses(i);
            }
            return res;
        }

        internal static bool IsName(Token t)
        {
            return t.Kind == TokenKind.QuotedIdentifier || t.Kind == TokenKind.Variable || (t.Kind == TokenKind.Word && !t.IsKeyword);
        }

        private static CompletionItem Item(string insert, string filter, ItemKind kind, string description, int priority)
        {
            return new CompletionItem { Display = insert, Insert = insert, FilterText = filter, Kind = kind, Description = description, Priority = priority };
        }

        private static string ObjectText(DbObject o, bool qualify)
        {
            return (qualify ? SqlKeywords.Quote(o.Schema) + "." : "") + SqlKeywords.Quote(o.Name);
        }

        private static string Sep(SlateGateSettings s) { return s.AliasUseAs ? " AS " : " "; }

        public static string MakeAlias(string name, IEnumerable<TableRef> existing)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < name.Length; i++)
            {
                char c = name[i];
                if (!char.IsLetter(c)) continue;
                if (i == 0 || !char.IsLetter(name[i - 1]) || (char.IsUpper(c) && !char.IsUpper(name[i - 1]))) sb.Append(char.ToLowerInvariant(c));
            }
            string a = sb.Length == 0 ? "t" : sb.ToString();
            if (SqlKeywords.Reserved.Contains(a)) a += "1";
            string candidate = a; int n = 1;
            var used = new HashSet<string>(existing.Select(r => r.RefName ?? ""), StringComparer.OrdinalIgnoreCase);
            while (used.Contains(candidate)) candidate = a + (++n);
            return candidate;
        }

        private static void AddKeywords(List<CompletionItem> items)
        {
            int n = 0;
            foreach (var k in SqlKeywords.CompletionKeywords)
                items.Add(new CompletionItem { Display = k, Insert = k, FilterText = k, Kind = ItemKind.Keyword, Description = "Keyword", Priority = 7 + (n++ / 40) });
        }

        private static void AddSnippets(List<CompletionItem> items, IList<Snippet> snippets, SlateGateSettings settings)
        {
            if (snippets == null || !settings.SnippetsEnabled) return;
            foreach (var s in snippets)
                items.Add(new CompletionItem { Display = s.Shortcut, Insert = s.Shortcut, FilterText = s.Shortcut, Kind = ItemKind.Snippet, Description = s.Description + "\r\n\r\n" + s.Body, Priority = 3, Snippet = s });
        }

        private static void AddVariables(List<CompletionItem> items, List<Token> all, Token current)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var types = VariableTypes(all.Where(t => !t.IsTrivia).ToList());
            foreach (var t in all)
                if (t.Kind == TokenKind.Variable && t != current && !t.Text.StartsWith("@@") && t.Text.Length > 1 && seen.Add(t.Text))
                {
                    string type;
                    types.TryGetValue(t.Text, out type);
                    var i = Item(t.Text, t.Text, ItemKind.Variable, "Variable" + (type != null ? "  " + type : ""), 2);
                    i.DataType = type;
                    items.Add(i);
                }
        }

        private static void AddObjects(List<CompletionItem> items, DatabaseMetadata md, string schema, Func<DbObject, bool> filter, SlateGateSettings settings, bool alias, List<TableRef> refs)
        {
            if (md == null) return;
            foreach (var o in md.Objects)
            {
                if (!filter(o)) continue;
                if (schema != null && !string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase)) continue;
                bool qualify = schema == null && (settings.QualifyObjectsWithSchema || !string.Equals(o.Schema, "dbo", StringComparison.OrdinalIgnoreCase));
                string insert = ObjectText(o, qualify);
                string display = insert;
                if (alias && (o.HasColumns || o.Type == DbObjectType.Synonym) && o.Type != DbObjectType.TableFunction) insert += Sep(settings) + MakeAlias(o.Name, refs);
                ItemKind kind = o.Type == DbObjectType.Procedure ? ItemKind.Procedure
                    : o.Type == DbObjectType.View ? ItemKind.View
                    : o.Type == DbObjectType.ScalarFunction || o.Type == DbObjectType.TableFunction ? ItemKind.Function : ItemKind.Table;
                items.Add(new CompletionItem
                {
                    Display = display, Insert = insert, FilterText = o.Name, Kind = kind,
                    Description = o.Type + " " + o.Schema + "." + o.Name + (o.Columns.Count > 0 ? "\r\n" + string.Join(", ", o.Columns.Take(30).Select(c => c.Name)) + (o.Columns.Count > 30 ? ", ..." : "") : ""),
                    Priority = o.IsSystem ? 6 : 2
                });
            }
        }

        private static void AddColumns(List<CompletionItem> items, List<TableRef> refs, bool qualify)
        {
            foreach (var r in refs)
            {
                string q = qualify && !string.IsNullOrEmpty(r.RefName) ? SqlKeywords.Quote(r.RefName) + "." : "";
                if (r.Object != null)
                {
                    foreach (var c in r.Object.Columns)
                        items.Add(new CompletionItem
                        {
                            Display = q + SqlKeywords.Quote(c.Name), Insert = q + SqlKeywords.Quote(c.Name), FilterText = c.Name, Kind = ItemKind.Column,
                            Description = r.Object.Schema + "." + r.Object.Name + "." + c.Name + "  " + c.DataType + (c.Nullable ? " NULL" : " NOT NULL") + (c.IsIdentity ? " IDENTITY" : ""),
                            Priority = 0, DataType = c.DataType
                        });
                }
                else if (r.LocalColumns != null)
                {
                    foreach (var c in r.LocalColumns)
                        items.Add(new CompletionItem { Display = q + SqlKeywords.Quote(c), Insert = q + SqlKeywords.Quote(c), FilterText = c, Kind = ItemKind.Column, Description = "Column of " + r.RefName, Priority = 0 });
                }
            }
        }

        private static void AddQualified(List<CompletionItem> items, List<string> q, List<TableRef> refs, TableRef target, Dictionary<string, LocalTable> locals, DatabaseMetadata md, bool execCtx, bool tableCtx, SlateGateSettings settings)
        {
            string last = q[q.Count - 1];
            if (q.Count == 1 && !tableCtx)
            {
                var hit = refs.LastOrDefault(r => Eq(r.RefName, last)) ?? refs.LastOrDefault(r => Eq(r.Name, last));
                if (hit == null && (Eq(last, "inserted") || Eq(last, "deleted")))
                    hit = target ?? (locals.ContainsKey(last) ? new TableRef { Object = locals[last].Object } : null);
                if (hit != null) { AddColumns(items, new List<TableRef> { hit }, false); return; }
            }
            if (md == null) return;
            if (q.Count >= 2 && !tableCtx && !execCtx)
            {
                // schema.table.  or  db.schema.table.
                var o = md.Dealias(md.Find(q));
                if (o != null && o.Columns.Count > 0) { AddColumns(items, new List<TableRef> { new TableRef { Object = o } }, false); return; }
            }
            if (q.Count > 2) return;    // server.db.schema. : linked servers are not read

            // schema.  or  db.schema.  -> objects.   db.  -> schemas
            var source = md;
            string schema = last.Length == 0 ? "dbo" : last;
            if (q.Count == 2)
            {
                if (!md.HasDatabase(q[0])) return;
                source = md.Db(q[0]);
                if (source == null) return;     // still loading
            }
            if (source.HasSchema(schema))
            {
                foreach (var o in source.Objects)
                {
                    if (!Eq(o.Schema, schema)) continue;
                    if (tableCtx && o.Type != DbObjectType.Table && o.Type != DbObjectType.View && o.Type != DbObjectType.TableFunction && o.Type != DbObjectType.Synonym) continue;
                    if (execCtx && o.Type != DbObjectType.Procedure && o.Type != DbObjectType.Synonym) continue;
                    ItemKind kind = o.Type == DbObjectType.Procedure ? ItemKind.Procedure : o.Type == DbObjectType.View ? ItemKind.View
                        : o.Type == DbObjectType.Table || o.Type == DbObjectType.Synonym ? ItemKind.Table : ItemKind.Function;
                    string insert = SqlKeywords.Quote(o.Name);
                    if (tableCtx && settings.AutoAlias && (o.HasColumns || o.Type == DbObjectType.Synonym) && o.Type != DbObjectType.TableFunction) insert += Sep(settings) + MakeAlias(o.Name, refs);
                    items.Add(new CompletionItem { Display = SqlKeywords.Quote(o.Name), Insert = insert, FilterText = o.Name, Kind = kind, Description = o.Type + " " + o.Schema + "." + o.Name, Priority = 1 });
                }
                return;
            }
            if (q.Count == 1 && md.HasDatabase(last))
            {
                var other = md.Db(last);
                if (other != null) foreach (var s in other.Schemas) items.Add(Item(SqlKeywords.Quote(s), s, ItemKind.Schema, "Schema", 1));
            }
        }

        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        private static IEnumerable<ForeignKey> KeysBetween(DatabaseMetadata md, DbObject a, DbObject b, bool smart)
        {
            return md.Relations(a, smart).Where(k => (k.IsFrom(a) && k.IsTo(b)) || (k.IsFrom(b) && k.IsTo(a)));
        }

        private static bool Same(string schema, string name, DbObject o)
        {
            return string.Equals(schema, o.Schema, StringComparison.OrdinalIgnoreCase) && string.Equals(name, o.Name, StringComparison.OrdinalIgnoreCase);
        }

        private static string Condition(ForeignKey fk, DbObject left, string leftName, string rightName)
        {
            bool leftIsFrom = Same(fk.FromSchema, fk.FromTable, left);
            return string.Join(" AND ", fk.Columns.Select(c =>
                SqlKeywords.Quote(leftName) + "." + SqlKeywords.Quote(leftIsFrom ? c.Key : c.Value) + " = " +
                SqlKeywords.Quote(rightName) + "." + SqlKeywords.Quote(leftIsFrom ? c.Value : c.Key)));
        }

        private static void AddJoinSuggestions(List<CompletionItem> items, List<TableRef> refs, DatabaseMetadata md, SlateGateSettings settings, string joinWords)
        {
            if (md == null) return;
            var own = refs.Where(x => x.Object != null && x.Object.Owner == md).ToList();
            var direct = new HashSet<DbObject>(own.Select(r => r.Object));
            foreach (var r in own)
                foreach (var fk in md.Relations(r.Object, settings.SmartJoins))
                {
                    var other = OtherTable(md, fk, r.Object);
                    if (other == null) continue;
                    direct.Add(other);
                    string alias = settings.AutoAlias || other == r.Object ? MakeAlias(other.Name, refs) : null;
                    string text = JoinText(other, alias, settings) + " ON " + Condition(fk, other, alias ?? other.Name, r.RefName);
                    items.Add(new CompletionItem { Display = text, Insert = text, FilterText = other.Name, Kind = ItemKind.Join, Description = "Join from " + fk.Origin, Priority = fk.Source == JoinSource.ForeignKey ? -2 : -1 });
                }

            // Tables one step further away, joined through the table in between. Foreign keys only, to keep the list trustworthy.
            int added = 0;
            foreach (var r in own)
                foreach (var first in md.Relations(r.Object, false))
                {
                    var bridge = OtherTable(md, first, r.Object);
                    if (bridge == null || bridge == r.Object || own.Any(x => x.Object == bridge)) continue;
                    foreach (var second in md.Relations(bridge, false))
                    {
                        var far = OtherTable(md, second, bridge);
                        if (far == null || direct.Contains(far)) continue;
                        if (++added > 100) return;
                        string a1 = settings.AutoAlias ? MakeAlias(bridge.Name, refs) : null;
                        string a2 = settings.AutoAlias ? MakeAlias(far.Name, refs.Concat(new[] { new TableRef { Alias = a1 } })) : null;
                        string text = JoinText(bridge, a1, settings) + " ON " + Condition(first, bridge, a1 ?? bridge.Name, r.RefName) + " " + joinWords + " " +
                            JoinText(far, a2, settings) + " ON " + Condition(second, far, a2 ?? far.Name, a1 ?? bridge.Name);
                        items.Add(new CompletionItem { Display = far.FullName + "  (through " + bridge.FullName + ")", Insert = text, FilterText = far.Name, Kind = ItemKind.Join, Description = "Two joins from foreign keys:\r\n" + text, Priority = 0 });
                    }
                }
        }

        private static string JoinText(DbObject o, string alias, SlateGateSettings settings)
        {
            return ObjectText(o, settings.QualifyObjectsWithSchema || !Eq(o.Schema, "dbo")) + (alias != null ? Sep(settings) + alias : "");
        }

        private static DbObject OtherTable(DatabaseMetadata md, ForeignKey fk, DbObject one)
        {
            return fk.IsFrom(one) ? md.Find(fk.ToSchema, fk.ToTable) : md.Find(fk.FromSchema, fk.FromTable);
        }

        /// <summary>The join type being typed (INNER JOIN, LEFT JOIN ...), so a second join can use the same one.</summary>
        private static string JoinWords(List<Token> sig, int join)
        {
            int k = join;
            while (k > 0 && (sig[k - 1].Is("INNER") || sig[k - 1].Is("LEFT") || sig[k - 1].Is("RIGHT") || sig[k - 1].Is("FULL") || sig[k - 1].Is("OUTER"))) k--;
            return string.Join(" ", sig.Skip(k).Take(join - k + 1).Select(t => t.Text));
        }

        private static void AddOnSuggestions(List<CompletionItem> items, List<TableRef> refs, DatabaseMetadata md, int position, bool smart)
        {
            if (md == null) return;
            var before = refs.Where(r => r.End <= position && r.Object != null && r.Object.Owner == md).ToList();
            if (before.Count < 2) return;
            var joined = before[before.Count - 1];
            for (int i = before.Count - 2; i >= 0; i--)
            {
                foreach (var fk in KeysBetween(md, joined.Object, before[i].Object, smart))
                {
                    string text = Condition(fk, joined.Object, joined.RefName, before[i].RefName);
                    items.Add(new CompletionItem { Display = text, Insert = text, FilterText = text, Kind = ItemKind.Join, Description = "Join condition from " + fk.Origin, Priority = -1 });
                }
            }
        }

        // ------------------------------------------------------------ statement analysis

        internal static int Match(List<Token> sig, int open)
        {
            int depth = 0;
            for (int k = open; k < sig.Count; k++)
            {
                if (sig[k].Kind == TokenKind.LParen) depth++;
                else if (sig[k].Kind == TokenKind.RParen && --depth == 0) return k;
            }
            return sig.Count - 1;
        }

        /// <summary>Column names produced by the SELECT that starts right after the given "(". Null when it is not a SELECT.</summary>
        private static List<string> SelectColumns(List<Token> sig, int open, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            return open + 1 < sig.Count && sig[open + 1].Is("SELECT") ? SelectNames(sig, open + 1, Match(sig, open), md, locals) : null;
        }

        /// <summary>Column names of the SELECT at the given token. Stars are expanded where the tables are known.</summary>
        private static List<string> SelectNames(List<Token> sig, int select, int end, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            var cols = new List<string>();
            List<TableRef> refs = null;
            foreach (var item in SelectList(sig, select, end))
            {
                if (item.IsStar)
                {
                    if (refs == null) refs = TableRefs(sig, select, end, sig[select].End, md, locals);
                    foreach (var r in refs.Where(x => item.StarOf == null || Eq(x.RefName, item.StarOf)))
                        cols.AddRange(r.Object != null ? r.Object.Columns.Select(c => c.Name) : r.LocalColumns ?? new List<string>());
                }
                else if (item.Name != null) cols.Add(item.Name);
            }
            return cols;
        }

        /// <summary>Temp tables, table variables and CTEs declared anywhere in the script, plus inserted / deleted inside a trigger.</summary>
        internal static Dictionary<string, LocalTable> LocalTables(List<Token> sig, DatabaseMetadata md)
        {
            var d = new Dictionary<string, LocalTable>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i + 2 < sig.Count; i++)
            {
                var t = sig[i];
                // CREATE TABLE #x ( ... )   /   DECLARE @x TABLE ( ... )
                int open = -1; string name = null, what = null;
                if (t.Is("TABLE") && sig[i + 1].Kind == TokenKind.Word && sig[i + 1].Text.StartsWith("#") && sig[i + 2].Kind == TokenKind.LParen) { name = sig[i + 1].Text; open = i + 2; what = "Temp table"; }
                else if (t.Kind == TokenKind.Variable && sig[i + 1].Is("TABLE") && sig[i + 2].Kind == TokenKind.LParen) { name = t.Text; open = i + 2; what = "Table variable"; }
                if (open >= 0)
                {
                    var cols = new List<string>();
                    int close = Match(sig, open), depth = 0; bool first = true;
                    for (int k = open + 1; k < close; k++)
                    {
                        var x = sig[k];
                        if (x.Kind == TokenKind.LParen) depth++;
                        else if (x.Kind == TokenKind.RParen) depth--;
                        else if (depth == 0 && x.Kind == TokenKind.Comma) { first = true; continue; }
                        if (first && depth == 0)
                        {
                            first = false;
                            if (x.Kind == TokenKind.QuotedIdentifier || (x.Kind == TokenKind.Word && !x.IsKeyword)) cols.Add(SqlKeywords.Unquote(x.Text));
                        }
                    }
                    d[name] = new LocalTable { Columns = cols, Start = what == "Temp table" ? sig[i + 1].Start : t.Start, What = what };
                    continue;
                }
                // cte AS ( SELECT ...   /   cte (a, b) AS ( SELECT ...
                if (IsName(t) && t.Kind != TokenKind.Variable && i > 0 && (sig[i - 1].Is("WITH") || sig[i - 1].Kind == TokenKind.Comma || sig[i - 1].Kind == TokenKind.RParen))
                {
                    List<string> named = null;
                    int a = i + 1;
                    if (sig[a].Kind == TokenKind.LParen)
                    {
                        int close = Match(sig, a);
                        named = sig.Skip(a + 1).Take(close - a - 1).Where(IsName).Select(x => SqlKeywords.Unquote(x.Text)).ToList();
                        a = close + 1;
                    }
                    if (a + 2 < sig.Count && sig[a].Is("AS") && sig[a + 1].Kind == TokenKind.LParen && sig[a + 2].Is("SELECT"))
                        d[SqlKeywords.Unquote(t.Text)] = new LocalTable { Columns = named ?? SelectColumns(sig, a + 1, md, d) ?? new List<string>(), Start = t.Start, What = "Common table expression" };
                }
                // SELECT ... INTO #x : the columns of that SELECT
                if (t.Is("INTO") && sig[i + 1].Kind == TokenKind.Word && sig[i + 1].Text.StartsWith("#") && !d.ContainsKey(sig[i + 1].Text))
                {
                    int select = -1, depth = 0;
                    for (int k = i - 1; k >= 0; k--)
                    {
                        if (sig[k].Kind == TokenKind.RParen) depth++;
                        else if (sig[k].Kind == TokenKind.LParen) { if (--depth < 0) break; }
                        else if (depth == 0 && (sig[k].Kind == TokenKind.Semicolon || sig[k].Is("INSERT") || sig[k].Is("MERGE") || sig[k].Is("OUTPUT") || sig[k].Is("GO"))) break;
                        else if (depth == 0 && sig[k].Is("SELECT")) { select = k; break; }
                    }
                    if (select < 0) continue;
                    int s0, s1;
                    StatementBounds(sig, i, out s0, out s1);
                    d[sig[i + 1].Text] = new LocalTable { Columns = SelectNames(sig, select, s1, md, d), Start = sig[i + 1].Start, What = "Temp table" };
                }
            }
            // CREATE TRIGGER name ON table ... : inserted and deleted have the columns of that table.
            for (int i = 0; i + 3 < sig.Count; i++)
            {
                if (!sig[i].Is("TRIGGER") || i == 0 || !(sig[i - 1].Is("CREATE") || sig[i - 1].Is("ALTER"))) continue;
                int end;
                NameParts(sig, i + 1, sig.Count, out end);
                if (end + 2 >= sig.Count || !sig[end + 1].Is("ON")) continue;
                var parts = NameParts(sig, end + 2, sig.Count, out end);
                var o = md != null ? md.Dealias(md.Find(parts)) : null;
                foreach (var n in new[] { "inserted", "deleted" }) d[n] = new LocalTable { Object = o, What = "Rows of the triggering statement" };
                break;
            }
            return d;
        }

        private static bool IsPseudoTable(Token t) { return t.Is("INSERTED") || t.Is("DELETED"); }

        private static readonly HashSet<string> StatementStarters = new HashSet<string> {
            "SELECT", "INSERT", "UPDATE", "DELETE", "MERGE", "DECLARE", "SET", "IF", "ELSE", "WHILE", "BEGIN", "END", "EXEC", "EXECUTE",
            "PRINT", "RETURN", "CREATE", "ALTER", "DROP", "TRUNCATE", "USE", "THROW", "RAISERROR", "WITH", "OPEN", "CLOSE", "FETCH",
            "DEALLOCATE", "COMMIT", "ROLLBACK", "WAITFOR", "GRANT", "DENY", "REVOKE", "BREAK", "CONTINUE", "GOTO" };

        /// <summary>
        /// Finds the statement that contains token index <paramref name="at"/>. Statements end at ';' or GO, and also where a
        /// new statement keyword starts outside parentheses (T-SQL does not require semicolons), except where SQL continues
        /// the same statement: UNION SELECT, INSERT ... SELECT / EXEC, CTE ... SELECT, UPDATE ... SET, MERGE ... THEN UPDATE, etc.
        /// </summary>
        public static void StatementBounds(List<Token> sig, int at, out int s0, out int s1)
        {
            foreach (var s in Statements(sig))
                if (at <= s.LastCaret) { s0 = s.Start; s1 = s.End; return; }
            s0 = s1 = sig.Count;
        }

        internal struct Statement
        {
            public int Start, End;      // token range, End is exclusive
            public int LastCaret;       // highest token position that still belongs to it
        }

        /// <summary>Splits a script into statements, in order. The last one always runs to the end of the script.</summary>
        internal static IEnumerable<Statement> Statements(List<Token> sig)
        {
            int depth = 0, caseDepth = 0, start = 0;
            string kind = null;          // first keyword of the current statement
            for (int i = 0; i < sig.Count; i++)
            {
                var t = sig[i];
                bool boundaryBefore = false, boundaryAfter = false;
                if (t.Kind == TokenKind.LParen) depth++;
                else if (t.Kind == TokenKind.RParen) { if (depth > 0) depth--; }
                else if (t.Kind == TokenKind.Semicolon) { if (depth == 0) boundaryAfter = true; }
                else if (t.Kind == TokenKind.Word)
                {
                    string u = t.Upper;
                    if (u == "CASE") caseDepth++;
                    else if (u == "END" && caseDepth > 0) { caseDepth--; continue; }
                    if (u == "GO") { boundaryBefore = true; boundaryAfter = true; }
                    else if (depth == 0 && caseDepth == 0 && StatementStarters.Contains(u) && i > start && StartsNew(sig, i, kind))
                        boundaryBefore = true;
                }
                if (boundaryBefore)
                {
                    yield return new Statement { Start = start, End = i, LastCaret = i - 1 };
                    start = i; kind = null; depth = 0; caseDepth = 0;
                }
                if (kind == null && t.Kind == TokenKind.Word) kind = t.Upper;
                if (boundaryAfter)
                {
                    yield return new Statement { Start = start, End = i, LastCaret = i };
                    start = i + 1; kind = null; depth = 0; caseDepth = 0;
                }
            }
            yield return new Statement { Start = Math.Min(start, sig.Count), End = sig.Count, LastCaret = int.MaxValue };
        }

        private static bool StartsNew(List<Token> sig, int i, string kind)
        {
            string u = sig[i].Upper;
            var prev = sig[i - 1];
            string pu = prev.Kind == TokenKind.Word ? prev.Upper : null;
            switch (u)
            {
                case "SELECT":
                    if (pu == "UNION" || pu == "ALL" || pu == "EXCEPT" || pu == "INTERSECT" || pu == "AS" || pu == "FOR") return false;
                    if (kind == "INSERT" && !HasWordSince(sig, i, "SELECT", "VALUES", "EXEC", "EXECUTE")) return false;
                    if (kind == "WITH" && prev.Kind == TokenKind.RParen) return false;
                    if (kind == "DECLARE" && pu == "FOR") return false;
                    return true;
                case "INSERT": case "UPDATE": case "DELETE": case "MERGE":
                    if (pu == "THEN" || pu == "ON" || pu == "FOR" || pu == "AFTER" || pu == "OF" || pu == "INSTEAD" || pu == "GRANT" || pu == "DENY" || pu == "REVOKE") return false;
                    if (prev.Kind == TokenKind.Comma) return false;
                    if (kind == "WITH" && prev.Kind == TokenKind.RParen) return false;
                    return true;
                case "SET":
                    if (kind == "MERGE") return false;
                    if (kind == "WITH") return HasWordSince(sig, i, "SET") || !HasWordSince(sig, i, "UPDATE");   // CTE ... UPDATE x SET
                    if (kind == "UPDATE") return HasWordSince(sig, i, "SET");   // a second SET starts a new statement
                    if (pu == "DELETE" || pu == "UPDATE" || pu == "NULL") return false;   // ON DELETE SET NULL
                    return true;
                case "EXEC": case "EXECUTE":
                    if (kind == "INSERT" && !HasWordSince(sig, i, "SELECT", "VALUES", "EXEC", "EXECUTE")) return false;
                    if (pu == "WITH" || pu == "AS" || prev.Kind == TokenKind.Comma) return false;   // WITH EXECUTE AS
                    return true;
                case "WITH":
                    // CTE: WITH name AS ( / WITH name (cols) AS (.  Table hints and options use WITH ( or WITH keyword.
                    if (i + 2 >= sig.Count) return false;
                    var n1 = sig[i + 1];
                    if (n1.Kind != TokenKind.Word && n1.Kind != TokenKind.QuotedIdentifier) return false;
                    if (n1.Kind == TokenKind.Word && n1.IsKeyword) return false;
                    return sig[i + 2].Is("AS") || sig[i + 2].Kind == TokenKind.LParen;
                case "IF":
                    return pu != "ELSE" && !(pu == "EXISTS" || pu == "TABLE" || pu == "VIEW" || pu == "PROCEDURE" || pu == "PROC" || pu == "FUNCTION" || pu == "INDEX" || pu == "TRIGGER" || pu == "SCHEMA" || pu == "DATABASE");
                case "BEGIN":
                    return true;
                case "END":
                    return true;
                case "CLOSE": case "OPEN":
                    return pu != "WITH" && prev.Kind != TokenKind.Comma;
                case "DROP": case "ALTER": case "CREATE":
                    return !(kind == "ALTER" && u == "DROP") && pu != "OR";
                case "RETURN":
                    return true;
                case "USE":
                    return pu != "WITH";
                case "FETCH":
                    return pu != "OFFSET" && !(prev.Kind == TokenKind.Word && (pu == "ROWS" || pu == "ROW"));
                case "GRANT": case "DENY": case "REVOKE":
                    return prev.Kind != TokenKind.Comma && pu != "WITH";
                default:
                    return true;
            }
        }

        /// <summary>True when one of the words occurs at paren depth 0 between the start of the current statement and index i.</summary>
        private static bool HasWordSince(List<Token> sig, int i, params string[] words)
        {
            int depth = 0;
            for (int k = i - 1; k >= 0; k--)
            {
                var t = sig[k];
                if (t.Kind == TokenKind.RParen) depth++;
                else if (t.Kind == TokenKind.LParen) depth--;
                else if (t.Kind == TokenKind.Semicolon && depth == 0) return false;
                else if (depth == 0 && t.Kind == TokenKind.Word)
                {
                    if (t.Upper == "INSERT") return false;
                    foreach (var w in words) if (t.Upper == w) return true;
                }
            }
            return false;
        }

        public static List<TableRef> TableRefs(List<Token> sig, int s0, int s1, int caret, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            var refs = new List<TableRef>();

            // Scope: a table is visible from the caret when the FROM/JOIN that introduces it sits in the same
            // parenthesis group as the caret or in an enclosing one (so correlated subqueries see outer tables,
            // but the outer query does not see tables of derived tables, CTE bodies or sibling subqueries).
            int c = s0;
            while (c < s1 && sig[c].End <= caret) c++;
            var enclosing = new int[Math.Max(0, s1 - s0)];
            var stack = new Stack<int>();
            for (int i = s0; i < s1; i++)
            {
                enclosing[i - s0] = stack.Count > 0 ? stack.Peek() : -1;
                if (sig[i].Kind == TokenKind.LParen) stack.Push(i);
                else if (sig[i].Kind == TokenKind.RParen && stack.Count > 0) stack.Pop();
            }
            // UNION / EXCEPT / INTERSECT branches are separate scopes at the caret's level.
            int caretGroup = c < s1 ? enclosing[c - s0] : (stack.Count > 0 ? stack.Peek() : -1);
            int branchStart = s0, branchEnd = s1;
            for (int i = s0; i < s1; i++)
            {
                if (enclosing[i - s0] != caretGroup || sig[i].Kind != TokenKind.Word) continue;
                if (sig[i].Upper != "UNION" && sig[i].Upper != "EXCEPT" && sig[i].Upper != "INTERSECT") continue;
                if (i < c) branchStart = i + 1; else if (branchEnd == s1) branchEnd = i;
            }

            for (int i = s0; i < s1; i++)
            {
                if (sig[i].Kind != TokenKind.Word || !RefIntro.Contains(sig[i].Upper)) continue;
                int g = enclosing[i - s0];
                bool visible = g == -1 || (g < c && Match(sig, g) >= c);
                if (!visible) continue;
                if (g == caretGroup && (i < branchStart || i >= branchEnd)) continue;
                if (sig[i].Upper == "INTO" && i + 1 < s1 && sig[i + 1].Kind == TokenKind.Variable && !(i + 2 < s1 && sig[i + 2].Kind == TokenKind.LParen)) continue; // FETCH ... INTO @x
                int k = i + 1;
                bool list = sig[i].Upper == "FROM";
                while (k < s1)
                {
                    var r = new TableRef { Group = g };
                    int nameEnd = -1;
                    if (sig[k].Kind == TokenKind.LParen)
                    {
                        r.LocalColumns = SelectColumns(sig, k, md, locals);
                        k = Match(sig, k) + 1;
                    }
                    else
                    {
                        bool expectName = true; int startK = k;
                        while (k < s1)
                        {
                            if (expectName && (sig[k].Kind == TokenKind.QuotedIdentifier || sig[k].Kind == TokenKind.Variable || (sig[k].Kind == TokenKind.Word && (!sig[k].IsKeyword || k > startK || IsPseudoTable(sig[k])))))
                            {
                                r.Parts.Add(SqlKeywords.Unquote(sig[k].Text)); k++; expectName = false;
                            }
                            else if (sig[k].Kind == TokenKind.Dot) { if (expectName) r.Parts.Add(""); k++; expectName = true; }
                            else break;
                        }
                        if (r.Parts.Count == 0) break;
                        nameEnd = sig[k - 1].End;
                        r.NameIndex = k - 1;
                        if (k < s1 && sig[k].Kind == TokenKind.LParen) k = Match(sig, k) + 1;   // table-valued function arguments
                    }
                    if (k < s1 && sig[k].Is("AS")) k++;
                    if (k < s1 && (sig[k].Kind == TokenKind.QuotedIdentifier || (sig[k].Kind == TokenKind.Word && !sig[k].IsKeyword)) && !(sig[k].Start < caret && caret <= sig[k].End))
                    {
                        r.Alias = SqlKeywords.Unquote(sig[k].Text); r.AliasIndex = k; k++;
                    }
                    r.End = k > 0 ? sig[Math.Min(k, sig.Count) - 1].End : 0;
                    bool beingTyped = r.Parts.Count > 0 && nameEnd == caret && r.Alias == null;
                    if (!beingTyped && (r.Parts.Count > 0 || r.Alias != null))
                    {
                        Resolve(r, md, locals);
                        refs.Add(r);
                    }
                    if (list && k < s1 && sig[k].Kind == TokenKind.Comma) { k++; continue; }
                    break;
                }
            }
            return refs;
        }

        private static void Resolve(TableRef r, DatabaseMetadata md, Dictionary<string, LocalTable> locals)
        {
            if (r.Parts.Count == 0) return;
            LocalTable local;
            if (r.Parts.Count == 1 && locals != null && locals.TryGetValue(r.Name, out local)) { r.LocalColumns = local.Columns; r.Object = local.Object; return; }
            if (md != null) r.Object = md.Dealias(md.Find(r.Parts));
        }

        // ------------------------------------------------------------ SELECT * expansion

        public sealed class StarExpansion { public int Start; public int Length; public string Text; public string Error; }

        public static StarExpansion ExpandStar(string text, int caret, DatabaseMetadata md)
        {
            var all = Lexer.Tokenize(text ?? "");
            var sig = all.Where(t => !t.IsTrivia).ToList();
            int star = -1;
            for (int i = 0; i < sig.Count; i++)
                if (sig[i].Text == "*" && sig[i].Start <= caret && caret <= sig[i].End) { star = i; break; }
            if (star < 0)
            {
                // nearest star on the caret's statement to the left
                for (int i = sig.Count - 1; i >= 0; i--) if (sig[i].Text == "*" && sig[i].End <= caret) { star = i; break; }
            }
            if (star < 0) return new StarExpansion { Error = "Put the cursor on the * you want to expand." };
            if (md == null) return new StarExpansion { Error = "Schema information is not loaded yet. Connect the query window and try again in a moment." };

            int s0, s1;
            StatementBounds(sig, star, out s0, out s1);
            var refs = TableRefs(sig, s0, s1, sig[star].Start, md, LocalTables(sig, md));

            int start = sig[star].Start;
            List<TableRef> use = refs;
            if (star >= 2 && sig[star - 1].Kind == TokenKind.Dot && IsName(sig[star - 2]))
            {
                string q = SqlKeywords.Unquote(sig[star - 2].Text);
                use = refs.Where(r => string.Equals(r.RefName, q, StringComparison.OrdinalIgnoreCase)).Take(1).ToList();
                start = sig[star - 2].Start;
            }
            bool qualify = refs.Count > 1 || start != sig[star].Start;
            var cols = new List<string>();
            foreach (var r in use)
            {
                string q = qualify && !string.IsNullOrEmpty(r.RefName) ? SqlKeywords.Quote(r.RefName) + "." : "";
                if (r.Object != null) cols.AddRange(r.Object.Columns.Select(c => q + SqlKeywords.Quote(c.Name)));
                else if (r.LocalColumns != null) cols.AddRange(r.LocalColumns.Select(c => q + SqlKeywords.Quote(c)));
            }
            if (cols.Count == 0) return new StarExpansion { Error = "Could not find the columns for this * (unknown table or schema not loaded)." };
            int lineStart = text.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
            string pad = new string(' ', start - lineStart);
            string sep = cols.Count > 4 ? "," + (text.Contains("\r\n") ? "\r\n" : "\n") + pad : ", ";
            return new StarExpansion { Start = start, Length = sig[star].End - start, Text = string.Join(sep, cols) };
        }
    }
}
