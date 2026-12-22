using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using SlateGate.Core.Completion;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Analysis
{
    /// <summary>What the word at a position in the script refers to.</summary>
    public sealed class Symbol
    {
        public int Start, Length;
        public string Name;
        public DbObject Object;             // table, view, procedure, function
        public DbColumn Column;             // set together with Object for a column
        public string Alias;                // set when the word is a table alias
        public LocalTable Local;            // temp table, table variable, CTE
        public string Variable, VariableType;
        public FunctionSignature Function;  // built-in function
        public int DeclaredAt = -1;         // position in this script where it is declared
    }

    public static class Symbols
    {
        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        public static Symbol Find(string text, int position, DatabaseMetadata md)
        {
            var sig = Lexer.Tokenize(text ?? "").Where(t => !t.IsTrivia).ToList();
            int at = -1;
            for (int i = 0; i < sig.Count && sig[i].Start <= position; i++)
                if (position <= sig[i].End && (sig[i].Kind == TokenKind.Word || sig[i].Kind == TokenKind.QuotedIdentifier || sig[i].Kind == TokenKind.Variable)) at = i;
            if (at < 0) return null;
            var tok = sig[at];
            string name = SqlKeywords.Unquote(tok.Text);
            var s = new Symbol { Start = tok.Start, Length = tok.Text.Length, Name = name };
            if (md != null) md.EnsureIndex();
            var locals = CompletionEngine.LocalTables(sig, md);
            LocalTable local;

            if (tok.Kind == TokenKind.Variable)
            {
                if (locals.TryGetValue(tok.Text, out local)) { s.Local = local; s.DeclaredAt = local.Start; return s; }
                s.Variable = tok.Text;
                CompletionEngine.VariableTypes(sig).TryGetValue(tok.Text, out s.VariableType);
                s.DeclaredAt = sig.First(t => Eq(t.Text, tok.Text)).Start;
                return s;
            }

            // Full name up to this word: schema.table, alias.column ...
            var parts = new List<string> { name };
            int first = at;
            while (first >= 2 && sig[first - 1].Kind == TokenKind.Dot && (CompletionEngine.IsName(sig[first - 2]) || sig[first - 2].Kind == TokenKind.Word))
            {
                first -= 2;
                parts.Insert(0, SqlKeywords.Unquote(sig[first].Text));
            }
            bool call = at + 1 < sig.Count && sig[at + 1].Kind == TokenKind.LParen;
            if (parts.Count == 1 && call && SignatureHelp.BuiltIn.TryGetValue(name, out s.Function)) return s;
            if (parts.Count == 1 && tok.IsKeyword && !tok.Is("INSERTED") && !tok.Is("DELETED")) return null;

            int s0, s1;
            CompletionEngine.StatementBounds(sig, at, out s0, out s1);
            var refs = CompletionEngine.TableRefs(sig, s0, s1, tok.Start, md, locals);

            if (parts.Count == 1)
            {
                var hit = refs.LastOrDefault(r => r.Alias != null && Eq(r.Alias, name) && r.NameIndex != at);
                if (hit != null)
                {
                    s.Alias = name; s.Object = hit.Object; s.DeclaredAt = hit.AliasIndex >= 0 ? sig[hit.AliasIndex].Start : -1;
                    if (hit.Parts.Count == 1 && locals.TryGetValue(hit.Name, out local)) s.Local = local;
                    return s;
                }
                if (locals.TryGetValue(name, out local)) { s.Local = local; s.Object = local.Object; s.DeclaredAt = local.Start; return s; }
                hit = refs.LastOrDefault(r => Eq(r.Name, name));
                if (hit != null && hit.Object != null) { s.Object = hit.Object; return s; }
                var before = at > 0 ? sig[at - 1] : null;
                bool objectSpot = before != null && (before.Is("EXEC") || before.Is("EXECUTE") || before.Is("FROM") || before.Is("JOIN") || before.Is("INTO") || before.Is("UPDATE") || before.Is("TABLE") || before.Is("VIEW") || before.Is("PROCEDURE") || before.Is("PROC") || before.Is("FUNCTION") || before.Text == "=");
                foreach (var r in refs)
                    if (r.Object != null && (s.Column = r.Object.Column(name)) != null) { s.Object = r.Object; return s; }
                if (objectSpot && md != null && (s.Object = md.Dealias(md.Find(null, name))) != null) return s;
                return null;
            }
            if (parts.Count == 2)
            {
                var hit = refs.LastOrDefault(r => Eq(r.RefName, parts[0]));
                if (hit == null && (Eq(parts[0], "inserted") || Eq(parts[0], "deleted")))
                {
                    int e;
                    hit = CompletionEngine.DmlTarget(sig, s0, s1, md, locals, refs, out e);
                    if (hit == null && locals.TryGetValue(parts[0], out local)) hit = new TableRef { Object = local.Object };
                }
                if (hit != null && hit.Object != null && (s.Column = hit.Object.Column(name)) != null) { s.Object = hit.Object; return s; }
                if (hit != null && hit.NameIndex != at) return null;
            }
            if (md == null) return null;
            s.Object = md.Dealias(md.Find(parts));
            if (s.Object != null) return s;
            var owner = md.Dealias(md.Find(parts.Take(parts.Count - 1).ToList()));      // schema.table.column
            if (owner != null && (s.Column = owner.Column(name)) != null) { s.Object = owner; return s; }
            return null;
        }

        /// <summary>Text for the hover card: a title and detail lines.</summary>
        public static string Describe(Symbol s, out List<string> lines)
        {
            lines = new List<string>();
            if (s.Variable != null)
            {
                if (s.VariableType == null) return null;
                return "Variable " + s.Variable + "  " + s.VariableType;
            }
            if (s.Function != null)
            {
                lines.Add(s.Function.Description);
                return s.Function.Name + "(" + string.Join(", ", s.Function.Parameters) + ")  returns " + s.Function.Returns;
            }
            if (s.Column != null)
            {
                var c = s.Column;
                if (!string.IsNullOrEmpty(c.Description)) lines.Add(c.Description);
                if (c.IsPrimaryKey) lines.Add("Primary key");
                if (s.Object.Owner != null)
                    foreach (var fk in s.Object.Owner.ForeignKeys.Where(k => k.IsFrom(s.Object)))
                        foreach (var pair in fk.Columns.Where(p => Eq(p.Key, c.Name))) lines.Add("Foreign key to " + fk.ToSchema + "." + fk.ToTable + "." + pair.Value);
                if (c.IsIdentity) lines.Add("Identity");
                if (c.IsComputed) lines.Add("Computed or generated");
                if (c.HasDefault) lines.Add("Has a default");
                if (c.AllowedValues != null) lines.Add("Allowed values: " + string.Join(", ", c.AllowedValues.Take(15)) + (c.AllowedValues.Count > 15 ? ", ..." : ""));
                foreach (var i in (s.Object.Indexes ?? new List<string>()).Where(i => i.Contains("(" + c.Name + ")") || i.Contains("(" + c.Name + ",")).Take(3)) lines.Add("Index: " + i);
                return s.Object.FullName + "." + c.Name + "  " + c.DataType + (c.Nullable ? " NULL" : " NOT NULL");
            }
            if (s.Object != null)
            {
                var o = s.Object;
                if (!string.IsNullOrEmpty(o.Description)) lines.Add(o.Description);
                if (o.RowCount >= 0) lines.Add("About " + o.RowCount.ToString("N0") + " rows");
                if (o.Parameters.Count > 0) lines.AddRange(o.Parameters.Take(25).Select(p => p.Name + "  " + p.DataType + (p.IsOutput ? "  OUTPUT" : "")));
                if (o.Columns.Count > 0) lines.Add(o.Columns.Count + " columns: " + string.Join(", ", o.Columns.Take(20).Select(c => c.Name)) + (o.Columns.Count > 20 ? ", ..." : ""));
                if (o.Indexes != null) lines.AddRange(o.Indexes.Take(8));
                string db = o.Owner != null ? o.Owner.Database + "." : "";
                return (s.Alias != null ? s.Alias + " = " : "") + o.Type + " " + db + o.FullName + (o.ReturnType != null ? "  returns " + o.ReturnType : "");
            }
            if (s.Local != null)
            {
                if (s.Local.Columns.Count > 0) lines.Add(string.Join(", ", s.Local.Columns.Take(40)));
                return s.Local.What + " " + s.Name;
            }
            return null;
        }

        /// <summary>A readable CREATE TABLE for a table, built from what is known. For reading, not for deployment.</summary>
        public static string TableScript(DbObject o)
        {
            var sb = new StringBuilder();
            sb.Append("-- Overview of ").Append(o.FullName).Append(" made by SlateGate. Defaults, constraints and options are not complete.\r\n");
            sb.Append("CREATE TABLE ").Append(SqlKeywords.Quote(o.Schema)).Append('.').Append(SqlKeywords.Quote(o.Name)).Append("\r\n(\r\n");
            var lines = o.Columns.Select(c => "    " + SqlKeywords.Quote(c.Name) + " " + c.DataType + (c.IsIdentity ? " IDENTITY" : "") + (c.Nullable ? " NULL" : " NOT NULL")
                + (c.IsComputed ? " /* computed or generated */" : "")).ToList();
            var pk = o.Columns.Where(c => c.IsPrimaryKey).Select(c => SqlKeywords.Quote(c.Name)).ToList();
            if (pk.Count > 0) lines.Add("    PRIMARY KEY (" + string.Join(", ", pk) + ")");
            if (o.Owner != null)
                foreach (var fk in o.Owner.ForeignKeys.Where(k => k.IsFrom(o)))
                    lines.Add("    CONSTRAINT " + SqlKeywords.Quote(fk.Name) + " FOREIGN KEY (" + string.Join(", ", fk.Columns.Select(c => SqlKeywords.Quote(c.Key))) + ") REFERENCES "
                        + SqlKeywords.Quote(fk.ToSchema) + "." + SqlKeywords.Quote(fk.ToTable) + " (" + string.Join(", ", fk.Columns.Select(c => SqlKeywords.Quote(c.Value))) + ")");
            sb.Append(string.Join(",\r\n", lines)).Append("\r\n);\r\n");
            if (o.Indexes != null && o.Indexes.Count > 0) sb.Append("\r\n-- Indexes\r\n").Append(string.Join("\r\n", o.Indexes.Select(i => "-- " + i))).Append("\r\n");
            return sb.ToString();
        }
    }

    public sealed class AliasRename
    {
        public string OldName;
        public string Error;
        public List<KeyValuePair<int, int>> Spans = new List<KeyValuePair<int, int>>();     // start, length
        internal HashSet<string> Taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        /// <summary>Null when the name can be used, otherwise the reason why not.</summary>
        public string Check(string newName)
        {
            newName = (newName ?? "").Trim();
            if (newName.Length == 0) return "Type a name.";
            if (newName.Length > 128) return "The name is too long.";
            if (newName.IndexOfAny(new[] { '[', ']', '"', '\r', '\n' }) >= 0) return "Leave out brackets and quotes; they are added when needed.";
            if (newName[0] == '@' || newName[0] == '#') return "An alias cannot start with @ or #.";
            if (!string.Equals(newName, OldName, StringComparison.OrdinalIgnoreCase) && Taken.Contains(newName)) return "'" + newName + "' is already used in this statement.";
            return null;
        }
    }

    public static class AliasRenamer
    {
        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>Finds the table alias at the caret and every place in the statement that uses it.</summary>
        public static AliasRename Find(string text, int caret)
        {
            var result = new AliasRename { Error = "Put the cursor on a table alias, such as the c in c.Name." };
            var sig = Lexer.Tokenize(text ?? "").Where(t => !t.IsTrivia).ToList();
            int at = -1;
            for (int i = 0; i < sig.Count && sig[i].Start <= caret; i++)
                if (caret <= sig[i].End && CompletionEngine.IsName(sig[i])) at = i;
            if (at < 0) return result;
            string name = SqlKeywords.Unquote(sig[at].Text);
            int s0, s1;
            CompletionEngine.StatementBounds(sig, at, out s0, out s1);
            int target = Declaration(sig, s0, s1, at, name);
            if (target < 0) return result;

            result.Error = null;
            result.OldName = name;
            for (int i = s0; i < s1; i++)
            {
                if (!CompletionEngine.IsName(sig[i])) continue;
                string n = SqlKeywords.Unquote(sig[i].Text);
                if (Eq(n, name) && Declaration(sig, s0, s1, i, name) == target) result.Spans.Add(new KeyValuePair<int, int>(sig[i].Start, sig[i].Text.Length));
            }
            foreach (var r in AllRefs(sig, s0, s1)) if (r.RefName != null) result.Taken.Add(r.RefName);
            return result;
        }

        private static IEnumerable<TableRef> AllRefs(List<Token> sig, int s0, int s1)
        {
            var positions = new List<int> { sig[s0].Start };
            for (int i = s0; i < s1; i++) if (sig[i].Kind == TokenKind.LParen) positions.Add(sig[i].End);
            return positions.SelectMany(p => CompletionEngine.TableRefs(sig, s0, s1, p, null, null));
        }

        /// <summary>Token index of the declaration the alias at token i belongs to; -1 when the token is not an alias.</summary>
        private static int Declaration(List<Token> sig, int s0, int s1, int i, string name)
        {
            bool declared = false;
            // A use is "alias." or the target of UPDATE alias / DELETE alias; a declaration is found by its token index.
            bool qualifier = i + 1 < s1 && sig[i + 1].Kind == TokenKind.Dot && !(i > s0 && sig[i - 1].Kind == TokenKind.Dot);
            bool target = false;
            for (int k = i - 1; k >= s0 && !target; k--)
            {
                if (sig[k].Is("UPDATE") || sig[k].Is("DELETE")) target = true;
                else if (!(sig[k].Is("TOP") || sig[k].Is("FROM") || sig[k].Is("PERCENT") || sig[k].Kind == TokenKind.LParen || sig[k].Kind == TokenKind.RParen || sig[k].Kind == TokenKind.Number)) break;
            }
            var hits = CompletionEngine.TableRefs(sig, s0, s1, sig[i].Start, null, null).Where(r => r.Alias != null && r.AliasIndex >= 0 && Eq(r.Alias, name)).ToList();
            declared = hits.Any(r => r.AliasIndex == i);
            if (declared) return i;
            if (!qualifier && !target) return -1;
            // A name such as dbo.Orders in FROM is not a use of an alias called dbo.
            if (qualifier && hits.Any(r => r.NameIndex >= i && r.NameIndex <= i + 6 && r.Parts.Count > 1 && Eq(r.Parts[0], name) && r.NameIndex - 2 * (r.Parts.Count - 1) == i)) return -1;
            var best = hits.OrderByDescending(r => r.Group).FirstOrDefault();   // the innermost one wins
            return best != null ? best.AliasIndex : -1;
        }
    }
}
