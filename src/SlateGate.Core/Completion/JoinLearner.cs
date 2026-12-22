using System;
using System.Collections.Generic;
using System.Linq;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Completion
{
    /// <summary>Collects the joins used in the code of views, procedures, functions and triggers. Runs on a background thread.</summary>
    public sealed class JoinLearner
    {
        private sealed class Seen { public ForeignKey Join; public int Count; }

        private readonly DatabaseMetadata _md;
        private readonly Dictionary<string, Seen> _seen = new Dictionary<string, Seen>(StringComparer.OrdinalIgnoreCase);

        public JoinLearner(DatabaseMetadata md) { _md = md; }

        public void Add(string moduleName, string definition)
        {
            var sig = Lexer.Tokenize(definition).Where(t => !t.IsTrivia).ToList();
            if (sig.Count > 30000) return;
            Dictionary<string, LocalTable> locals = null;
            foreach (var s in CompletionEngine.Statements(sig))
            {
                for (int i = s.Start; i < s.End; i++)
                {
                    if (!sig[i].Is("ON") || i + 3 >= s.End) continue;
                    if (locals == null) locals = CompletionEngine.LocalTables(sig, _md);
                    AddCondition(moduleName, sig, s, i, locals);
                }
            }
        }

        private void AddCondition(string moduleName, List<Token> sig, CompletionEngine.Statement s, int on, Dictionary<string, LocalTable> locals)
        {
            List<TableRef> refs = null;
            var found = new Dictionary<string, ForeignKey>(StringComparer.OrdinalIgnoreCase);
            int depth = 0;
            for (int i = on + 1; i < s.End; i++)
            {
                var t = sig[i];
                if (t.Kind == TokenKind.LParen) { depth++; continue; }
                if (t.Kind == TokenKind.RParen) { if (--depth < 0) break; continue; }
                if (t.Kind == TokenKind.Word && t.IsKeyword && depth == 0 && !t.Is("AND")) break;   // OR and NOT make it a different kind of condition
                // a.x = b.y
                if (t.Text != "=" || i - 3 <= on || i + 3 >= sig.Count || sig[i - 2].Kind != TokenKind.Dot || sig[i + 2].Kind != TokenKind.Dot) continue;
                if (i + 4 < s.End && (sig[i + 4].Kind == TokenKind.Dot || sig[i + 4].Kind == TokenKind.LParen || sig[i + 4].Kind == TokenKind.Operator)) continue;
                if (sig[i - 4].Kind == TokenKind.Operator || sig[i - 4].Kind == TokenKind.Dot) continue;
                if (refs == null) refs = CompletionEngine.TableRefs(sig, s.Start, s.End, sig[on].End, _md, locals);
                var a = Find(refs, sig[i - 3]); var b = Find(refs, sig[i + 1]);
                if (a == null || b == null || a == b || a.Owner != _md || b.Owner != _md) continue;
                var ca = a.Column(SqlKeywords.Unquote(sig[i - 1].Text)); var cb = b.Column(SqlKeywords.Unquote(sig[i + 3].Text));
                if (ca == null || cb == null) continue;
                bool swap = string.Compare(a.FullName, b.FullName, StringComparison.OrdinalIgnoreCase) > 0;
                if (swap) { var o = a; a = b; b = o; var c = ca; ca = cb; cb = c; }
                string pair = a.FullName + "|" + b.FullName;
                ForeignKey k;
                if (!found.TryGetValue(pair, out k))
                    found[pair] = k = new ForeignKey { Name = moduleName, Source = JoinSource.ExistingCode, FromSchema = a.Schema, FromTable = a.Name, ToSchema = b.Schema, ToTable = b.Name };
                k.Columns.Add(new KeyValuePair<string, string>(ca.Name, cb.Name));
            }
            foreach (var kv in found)
            {
                string key = kv.Key + "|" + string.Join("&", kv.Value.Columns.Select(c => c.Key + "=" + c.Value).OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
                Seen e;
                if (!_seen.TryGetValue(key, out e)) _seen[key] = e = new Seen { Join = kv.Value };
                e.Count++;
            }
        }

        private static DbObject Find(List<TableRef> refs, Token name)
        {
            string n = SqlKeywords.Unquote(name.Text);
            var r = refs.LastOrDefault(x => string.Equals(x.RefName, n, StringComparison.OrdinalIgnoreCase));
            return r != null && r.Object != null && (r.Object.Type == DbObjectType.Table || r.Object.Type == DbObjectType.View) ? r.Object : null;
        }

        /// <summary>At most three joins per pair of tables, the most used first.</summary>
        public List<ForeignKey> Result()
        {
            return _seen.Values.GroupBy(s => s.Join.FromSchema + "." + s.Join.FromTable + "|" + s.Join.ToSchema + "." + s.Join.ToTable, StringComparer.OrdinalIgnoreCase)
                .SelectMany(g => g.OrderByDescending(s => s.Count).Take(3)).OrderByDescending(s => s.Count).Select(s => s.Join).ToList();
        }
    }
}
