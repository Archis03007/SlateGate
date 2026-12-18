using System;
using System.Collections.Generic;
using System.Text;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Formatting
{
    public enum CaseStyle { Upper, Lower, Preserve }

    public sealed class FormatOptions
    {
        public CaseStyle KeywordCase = CaseStyle.Upper;
        public CaseStyle FunctionCase = CaseStyle.Upper;
        public CaseStyle DataTypeCase = CaseStyle.Upper;
        public int IndentSize = 4;
        public bool UseTabs = false;
        public bool LeadingCommas = false;
        public bool SelectListOnNewLine = true;
        public bool IndentJoins = false;
        public bool BreakAndOr = true;
        public int MaxInlineParenLength = 90;
        public bool PreserveBlankLines = true;
    }

    public sealed class FormatResult
    {
        public string Text;
        public bool Changed;
        public string Error;
    }

    /// <summary>
    /// Token-stream T-SQL formatter. It only ever changes whitespace and the casing of keywords;
    /// a post-check verifies the token sequence is unchanged, otherwise the original text is returned.
    /// </summary>
    public static class SqlFormatter
    {
        public static FormatResult Format(string sql, FormatOptions options)
        {
            var result = new FormatResult { Text = sql };
            if (string.IsNullOrWhiteSpace(sql)) return result;
            try
            {
                var run = new Run(sql, options ?? new FormatOptions());
                string formatted = run.Execute();
                string problem = Verify(sql, formatted);
                if (problem != null)
                {
                    result.Error = "Formatting was cancelled to protect your code (" + problem + ").";
                    return result;
                }
                result.Text = formatted;
                result.Changed = !string.Equals(sql, formatted, StringComparison.Ordinal);
            }
            catch (Exception ex)
            {
                result.Error = "Formatter error: " + ex.Message;
            }
            return result;
        }

        /// <summary>Returns null when both texts contain the same tokens (ignoring whitespace and word casing).</summary>
        public static string Verify(string before, string after)
        {
            var a = Lexer.Tokenize(before).FindAll(t => t.Kind != TokenKind.Whitespace);
            var b = Lexer.Tokenize(after).FindAll(t => t.Kind != TokenKind.Whitespace);
            if (a.Count != b.Count) return "token count changed from " + a.Count + " to " + b.Count;
            for (int i = 0; i < a.Count; i++)
            {
                if (a[i].Kind != b[i].Kind) return "token " + i + " changed kind near '" + a[i].Text + "'";
                bool same = a[i].Kind == TokenKind.Word
                    ? string.Equals(a[i].Text, b[i].Text, StringComparison.OrdinalIgnoreCase)
                    : string.Equals(a[i].Text.TrimEnd(), b[i].Text.TrimEnd(), StringComparison.Ordinal);
                if (!same) return "token " + i + " changed near '" + a[i].Text + "'";
            }
            return null;
        }

        private sealed class Frame
        {
            public char Kind;            // R root, B begin/end, P block paren, I inline paren, C case
            public bool Sub;             // P frame holding a subquery (statement context)
            public bool Ddl;             // P frame holding column definitions
            public int Indent;
            public string Clause;
            public string Stmt;
            public bool CommaBreaks;
            public int ItemIndent;
            public int AndIndent = -1;
            public bool InOn;
            public bool Between;
            public int JoinIndent;
            public bool ModuleHeader;
            public bool FirstParamPending;
            public bool DdlParenPending;
            public int BreakBefore = -1;
        }

        private sealed class Run
        {
            private readonly FormatOptions _o;
            private readonly List<Token> _tk = new List<Token>();
            private readonly List<int> _nl = new List<int>();   // newlines before each token
            private readonly StringBuilder _sb = new StringBuilder();
            private readonly string _newline;
            private readonly bool _endsWithNewline;
            private readonly List<Frame> _stack = new List<Frame>();

            private int _pendingIndent = -1;
            private int _curIndent;
            private bool _extraBlank;
            private bool _stmtBoundary;
            private bool _joinPending;
            private bool _targetParen;
            private bool _noSpaceNext;
            private bool _lastWasComment;
            private Token _prev;       // previous significant token written
            private Token _prev2;

            private static readonly HashSet<string> JoinWords = new HashSet<string> { "INNER", "LEFT", "RIGHT", "FULL", "CROSS", "OUTER", "JOIN", "APPLY" };
            private static readonly HashSet<string> JoinHints = new HashSet<string> { "HASH", "LOOP", "MERGE", "REMOTE" };
            private static readonly HashSet<string> GuardPrev = new HashSet<string> { "ON", "FOR", "AFTER", "OF", "GRANT", "DENY", "REVOKE", "INSTEAD" };
            private static readonly HashSet<string> ObjectWords = new HashSet<string> { "TABLE", "VIEW", "PROCEDURE", "PROC", "FUNCTION", "TRIGGER", "INDEX", "SCHEMA", "DATABASE", "SYNONYM", "TYPE", "COLUMN", "CONSTRAINT", "SEQUENCE" };
            private static readonly HashSet<string> SimpleStarters = new HashSet<string> {
                "WHILE", "DECLARE", "PRINT", "RETURN", "USE", "EXEC", "EXECUTE", "CREATE", "ALTER", "DROP", "TRUNCATE", "COMMIT", "ROLLBACK",
                "THROW", "RAISERROR", "WAITFOR", "GOTO", "BREAK", "CONTINUE", "OPEN", "CLOSE", "FETCH", "DEALLOCATE", "GRANT", "DENY", "REVOKE",
                "DBCC", "BACKUP", "RESTORE", "KILL" };
            private static readonly HashSet<string> SelectEnd = new HashSet<string> {
                "FROM", "INTO", "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "EXCEPT", "INTERSECT", "OPTION", "FOR", "GO", "SELECT", "INSERT",
                "UPDATE", "DELETE", "DECLARE", "IF", "WHILE", "BEGIN", "END", "ELSE", "SET", "EXEC", "EXECUTE", "RETURN", "PRINT", "CREATE", "ALTER", "DROP" };
            private static readonly HashSet<string> TargetWords = new HashSet<string> { "INTO", "TABLE", "REFERENCES", "ON", "VIEW", "INSERT" };
            private static readonly HashSet<string> NoSpaceParen = new HashSet<string> { "LEFT", "RIGHT", "IDENTITY" };

            public Run(string sql, FormatOptions o)
            {
                _o = o;
                _newline = sql.IndexOf("\r\n", StringComparison.Ordinal) >= 0 || sql.IndexOf('\n') < 0 ? "\r\n" : "\n";
                _endsWithNewline = sql.EndsWith("\n", StringComparison.Ordinal);
                int nl = 0;
                foreach (var t in Lexer.Tokenize(sql))
                {
                    if (t.Kind == TokenKind.Whitespace)
                    {
                        foreach (char c in t.Text) if (c == '\n') nl++;
                        continue;
                    }
                    _tk.Add(t);
                    _nl.Add(nl);
                    nl = 0;
                }
                _stack.Add(new Frame { Kind = 'R', Indent = 0 });
            }

            private Frame Top { get { return _stack[_stack.Count - 1]; } }

            private int NextSig(int i)
            {
                for (int k = i + 1; k < _tk.Count; k++) if (!_tk[k].IsComment) return k;
                return -1;
            }

            private Token Tok(int i) { return i >= 0 && i < _tk.Count ? _tk[i] : null; }
            private static string Up(Token t) { return t == null ? null : t.Upper; }

            private int MatchParen(int open)
            {
                int depth = 0;
                for (int k = open; k < _tk.Count; k++)
                {
                    if (_tk[k].Kind == TokenKind.LParen) depth++;
                    else if (_tk[k].Kind == TokenKind.RParen && --depth == 0) return k;
                }
                return _tk.Count;
            }

            // ---------------------------------------------------------------- output

            private void NewLine(int indent) { _pendingIndent = Math.Max(0, indent); }

            private void Write(string text, bool space)
            {
                if (_pendingIndent >= 0)
                {
                    if (_sb.Length > 0)
                    {
                        while (_sb.Length > 0 && (_sb[_sb.Length - 1] == ' ' || _sb[_sb.Length - 1] == '\t')) _sb.Length--;
                        _sb.Append(_newline);
                        if (_extraBlank) _sb.Append(_newline);
                    }
                    if (_o.UseTabs) _sb.Append('\t', _pendingIndent); else _sb.Append(' ', _pendingIndent * Math.Max(1, _o.IndentSize));
                    _curIndent = _pendingIndent;
                    _pendingIndent = -1;
                }
                else if (space && _sb.Length > 0)
                {
                    _sb.Append(' ');
                }
                _extraBlank = false;
                _sb.Append(text);
            }

            private bool NeedSpace(Token cur)
            {
                if (_lastWasComment) return true;
                if (_prev == null) return false;
                if (_noSpaceNext) return false;
                if (_prev.Kind == TokenKind.LParen || _prev.Kind == TokenKind.Dot || cur.Kind == TokenKind.Dot) return false;
                if (_prev.Kind == TokenKind.Other || cur.Kind == TokenKind.Other) return false;
                if (_prev.Text == "::" || cur.Text == "::") return false;
                return true;
            }

            private void Emit(Token t, string text)
            {
                Write(text, NeedSpace(t));
                _noSpaceNext = false;
                _lastWasComment = false;
                _prev2 = _prev;
                _prev = t;
            }

            private string Cased(Token t, int index)
            {
                if (t.Kind != TokenKind.Word) return t.Text;
                var next = Tok(NextSig(index));
                if ((_prev != null && _prev.Kind == TokenKind.Dot) || (next != null && next.Kind == TokenKind.Dot)) return t.Text;
                CaseStyle style;
                if (t.IsKeyword) style = _o.KeywordCase;
                else if (SqlKeywords.Functions.Contains(t.Upper) && next != null && next.Kind == TokenKind.LParen) style = _o.FunctionCase;
                else if (SqlKeywords.DataTypes.Contains(t.Upper) && LooksLikeDataType()) style = _o.DataTypeCase;
                else return t.Text;
                switch (style)
                {
                    case CaseStyle.Upper: return t.Upper;
                    case CaseStyle.Lower: return t.Text.ToLowerInvariant();
                    default: return t.Text;
                }
            }

            private bool LooksLikeDataType()
            {
                if (_prev == null) return false;
                var top = Top;
                if (_prev.Kind == TokenKind.Variable) return true;
                if (_prev.Is("AS") && top.Kind == 'I') return true;
                if (_prev.Is("RETURNS")) return true;
                if (_prev.Kind == TokenKind.LParen && _prev2 != null && (_prev2.Is("CONVERT") || _prev2.Is("TRY_CONVERT"))) return true;
                if ((_prev.Kind == TokenKind.QuotedIdentifier || (_prev.Kind == TokenKind.Word && !_prev.IsKeyword)) && top.Ddl) return true;
                return false;
            }

            // ---------------------------------------------------------------- main loop

            public string Execute()
            {
                for (int i = 0; i < _tk.Count; i++)
                {
                    var t = _tk[i];
                    if (t.IsComment) { WriteComment(i); continue; }

                    if (_o.PreserveBlankLines && _nl[i] >= 2 && _sb.Length > 0) _extraBlank = true;

                    var top = Top;
                    bool atStart = _stmtBoundary || _prev == null;
                    if (_stmtBoundary && t.Kind != TokenKind.Semicolon && t.Kind != TokenKind.RParen)
                    {
                        if (IsStmtCtx(top)) { NewLine(top.Indent); Reset(top); }
                        _stmtBoundary = false;
                    }
                    if (i == top.BreakBefore) { NewLine(top.ItemIndent); top.BreakBefore = -1; }

                    switch (t.Kind)
                    {
                        case TokenKind.LParen: OpenParen(i, t); break;
                        case TokenKind.RParen: CloseParen(t); break;
                        case TokenKind.Comma:
                            if (top.Kind == 'I' || top.Kind == 'C' || !top.CommaBreaks) { Write(",", false); }
                            else if (_o.LeadingCommas) { NewLine(top.ItemIndent); Write(",", false); }
                            else { Write(",", false); NewLine(top.ItemIndent); }
                            Mark(t); _targetParen = false;
                            break;
                        case TokenKind.Semicolon:
                            if (!_lastWasComment) _pendingIndent = -1;
                            Write(";", false); Mark(t);
                            if (IsStmtCtx(top)) _stmtBoundary = true;
                            _targetParen = false;
                            break;
                        case TokenKind.Word:
                            i = Word(i, t, atStart);
                            break;
                        case TokenKind.Variable:
                            if (top.ModuleHeader && top.FirstParamPending && IsStmtCtx(top)) { NewLine(top.Indent + 1); top.FirstParamPending = false; }
                            Emit(t, t.Text);
                            break;
                        case TokenKind.Operator:
                            bool unary = (t.Text == "-" || t.Text == "+" || t.Text == "~") && IsUnaryPosition();
                            Emit(t, t.Text);
                            if (unary) _noSpaceNext = true;
                            break;
                        default:
                            Emit(t, t.Text);
                            break;
                    }
                }
                _pendingIndent = -1;
                while (_sb.Length > 0 && char.IsWhiteSpace(_sb[_sb.Length - 1])) _sb.Length--;
                if (_endsWithNewline) _sb.Append(_newline);
                return _sb.ToString();
            }

            private void Mark(Token t) { _noSpaceNext = false; _lastWasComment = false; _prev2 = _prev; _prev = t; }

            private bool IsUnaryPosition()
            {
                if (_prev == null) return true;
                switch (_prev.Kind)
                {
                    case TokenKind.Operator:
                    case TokenKind.LParen:
                    case TokenKind.Comma:
                        return true;
                    case TokenKind.Word:
                        return _prev.IsKeyword && !_prev.Is("END") && !_prev.Is("NULL");
                    default:
                        return false;
                }
            }

            private static bool IsStmtCtx(Frame f) { return f.Kind == 'R' || f.Kind == 'B' || (f.Kind == 'P' && f.Sub); }

            private static void Reset(Frame f)
            {
                f.Clause = null; f.Stmt = null; f.CommaBreaks = false; f.AndIndent = -1; f.InOn = false; f.Between = false;
                f.ModuleHeader = false; f.FirstParamPending = false; f.DdlParenPending = false; f.BreakBefore = -1;
            }

            private void WriteComment(int i)
            {
                var t = _tk[i];
                bool ownLine = _nl[i] > 0 || _sb.Length == 0;
                int resume;
                if (ownLine)
                {
                    int indent = _pendingIndent >= 0 ? _pendingIndent : (_stmtBoundary && IsStmtCtx(Top) ? Top.Indent : _curIndent);
                    if (_o.PreserveBlankLines && _nl[i] >= 2 && _sb.Length > 0) _extraBlank = true;
                    NewLine(indent);
                    Write(t.Text.TrimEnd(), false);
                    resume = indent;
                }
                else
                {
                    resume = _pendingIndent >= 0 ? _pendingIndent : _curIndent;
                    _pendingIndent = -1;
                    Write(t.Text.TrimEnd(), true);
                }
                bool nextOnNewLine = i + 1 >= _tk.Count || _nl[i + 1] > 0;
                if (t.Kind == TokenKind.LineComment || nextOnNewLine) NewLine(resume);
                _lastWasComment = true;
            }

            private void OpenParen(int i, Token t)
            {
                var top = Top;
                int close = MatchParen(i);
                var first = Tok(NextSig(i));
                bool sub = first != null && (first.Is("SELECT") || first.Is("WITH"));
                bool ddl = IsStmtCtx(top) && top.DdlParenPending;
                if (ddl) top.DdlParenPending = false;

                bool space = true;
                if (_prev != null && !_targetParen)
                {
                    if (_prev.Kind == TokenKind.QuotedIdentifier) space = false;
                    else if (_prev.Kind == TokenKind.Word)
                    {
                        if (!_prev.IsKeyword) space = false;
                        else if (NoSpaceParen.Contains(_prev.Upper)) space = false;
                    }
                }
                bool longList = false;
                if (!sub && !ddl)
                {
                    int len = 0, depth = 0; bool comma = false;
                    for (int k = i; k <= close && k < _tk.Count; k++)
                    {
                        var x = _tk[k];
                        if (x.Kind == TokenKind.LParen) depth++;
                        else if (x.Kind == TokenKind.RParen) depth--;
                        else if (x.Kind == TokenKind.Comma && depth == 1) comma = true;
                        if (x.Kind == TokenKind.LineComment) { comma = true; len = int.MaxValue / 2; }
                        len += x.Text.Length + 1;
                    }
                    longList = comma && len > _o.MaxInlineParenLength;
                }

                Write("(", space && NeedSpace(t));
                Mark(t);
                _targetParen = false;
                if (sub || ddl || longList)
                {
                    var f = new Frame { Kind = 'P', Sub = sub, Ddl = ddl, Indent = _curIndent + 1, CommaBreaks = !sub, ItemIndent = _curIndent + 1 };
                    _stack.Add(f);
                    NewLine(f.Indent);
                }
                else
                {
                    _stack.Add(new Frame { Kind = 'I', Indent = _curIndent });
                }
            }

            private void CloseParen(Token t)
            {
                int idx = -1;
                for (int k = _stack.Count - 1; k > 0; k--)
                {
                    char kind = _stack[k].Kind;
                    if (kind == 'P' || kind == 'I') { idx = k; break; }
                    if (kind == 'B') break;
                }
                if (idx > 0)
                {
                    var f = _stack[idx];
                    _stack.RemoveRange(idx, _stack.Count - idx);
                    if (f.Kind == 'P') NewLine(f.Indent - 1); else if (!_lastWasComment) _pendingIndent = -1;
                }
                Write(")", false);
                Mark(t);
                _stmtBoundary = false;
            }

            private void Plain(Token t, int i)
            {
                Emit(t, Cased(t, i));
                if (t.IsKeyword) _targetParen = TargetWords.Contains(t.Upper);
            }

            private void Line(Frame f, Token t, int i, int indent)
            {
                NewLine(indent);
                Plain(t, i);
            }

            private bool GuardedDml(Frame top)
            {
                if (_prev == null) return false;
                if (_prev.Kind == TokenKind.Word && GuardPrev.Contains(_prev.Upper)) return true;
                if (_prev.Kind == TokenKind.Comma && (top.Stmt == "GRANT" || top.Stmt == "DENY" || top.Stmt == "REVOKE" || top.ModuleHeader)) return true;
                return false;
            }

            private bool IsJoinStart(int i)
            {
                int k = i;
                for (int guard = 0; guard < 4; guard++)
                {
                    var x = Tok(k);
                    if (x == null || x.Kind != TokenKind.Word) return false;
                    if (x.Upper == "JOIN" || x.Upper == "APPLY") return true;
                    if (!JoinWords.Contains(x.Upper) && !JoinHints.Contains(x.Upper)) return false;
                    k = NextSig(k);
                }
                return false;
            }

            private int Word(int i, Token t, bool atStart)
            {
                string u = t.Upper;
                var top = Top;
                var next = Tok(NextSig(i));
                string nu = Up(next);
                string pu = _prev != null && _prev.Kind == TokenKind.Word ? _prev.Upper : null;
                bool afterDot = _prev != null && _prev.Kind == TokenKind.Dot;

                if (afterDot || (next != null && next.Kind == TokenKind.Dot)) { Plain(t, i); return i; }

                if (_joinPending)
                {
                    Plain(t, i);
                    if (u == "JOIN" || u == "APPLY") _joinPending = false;
                    return i;
                }

                if (u == "CASE")
                {
                    Plain(t, i);
                    _stack.Add(new Frame { Kind = 'C', Indent = _curIndent + 1 });
                    return i;
                }
                if (top.Kind == 'C')
                {
                    if (u == "WHEN" || u == "ELSE") { Line(top, t, i, top.Indent); return i; }
                    if (u == "END")
                    {
                        _stack.RemoveAt(_stack.Count - 1);
                        Line(top, t, i, top.Indent - 1);
                        return i;
                    }
                    Plain(t, i);
                    return i;
                }
                if (u == "END")
                {
                    int idx = -1;
                    for (int k = _stack.Count - 1; k > 0; k--) if (_stack[k].Kind == 'B') { idx = k; break; }
                    if (idx < 0) { Plain(t, i); return i; }
                    var f = _stack[idx];
                    _stack.RemoveRange(idx, _stack.Count - idx);
                    Line(f, t, i, f.Indent - 1);
                    if (nu == "TRY" || nu == "CATCH") { i = NextSig(i); Plain(_tk[i], i); }
                    _stmtBoundary = true;
                    return i;
                }
                if (u == "GO" && (_nl[i] > 0 || _prev == null) && (next == null || _nl[NextSig(i)] > 0 || next.Kind == TokenKind.Number))
                {
                    _stack.RemoveRange(1, _stack.Count - 1);
                    Reset(_stack[0]);
                    Line(_stack[0], t, i, 0);
                    if (next != null && next.Kind == TokenKind.Number && _nl[NextSig(i)] == 0) { i = NextSig(i); Emit(_tk[i], _tk[i].Text); }
                    _stmtBoundary = true;
                    return i;
                }
                if (!IsStmtCtx(top))
                {
                    if (u == "BETWEEN") top.Between = true;
                    Plain(t, i);
                    return i;
                }

                switch (u)
                {
                    case "BEGIN":
                        if (nu == "TRAN" || nu == "TRANSACTION" || nu == "DISTRIBUTED" || nu == "DIALOG" || nu == "CONVERSATION")
                        {
                            Reset(top); Line(top, t, i, top.Indent); top.Stmt = "BEGINTRAN";
                            return i;
                        }
                        Reset(top);
                        Line(top, t, i, top.Indent);
                        if (nu == "TRY" || nu == "CATCH") { i = NextSig(i); Plain(_tk[i], i); }
                        _stack.Add(new Frame { Kind = 'B', Indent = top.Indent + 1 });
                        _stmtBoundary = true;
                        return i;

                    case "SELECT":
                        if (GuardedDml(top)) { Plain(t, i); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = "SELECT"; top.CommaBreaks = true; top.ItemIndent = top.Indent + 1; top.AndIndent = -1; top.InOn = false;
                        PrepareSelectList(i, top);
                        return i;

                    case "FROM":
                        if (pu == "DELETE") { Plain(t, i); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = "FROM"; top.CommaBreaks = true; top.ItemIndent = top.Indent + 1; top.InOn = false; top.AndIndent = -1;
                        top.JoinIndent = top.Indent + (_o.IndentJoins ? 1 : 0);
                        return i;

                    case "WHERE":
                    case "HAVING":
                        Line(top, t, i, top.Indent);
                        top.Clause = u; top.CommaBreaks = false; top.AndIndent = top.Indent + 1; top.InOn = false; top.Between = false;
                        return i;

                    case "GROUP":
                    case "ORDER":
                        if (pu == "WITHIN") { Plain(t, i); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = u; top.CommaBreaks = false; top.AndIndent = -1; top.InOn = false;
                        return i;

                    case "UNION":
                    case "EXCEPT":
                    case "INTERSECT":
                        Line(top, t, i, top.Indent);
                        top.Clause = null; top.CommaBreaks = false; top.AndIndent = -1; top.InOn = false;
                        return i;

                    case "INNER": case "LEFT": case "RIGHT": case "FULL": case "CROSS": case "OUTER": case "JOIN": case "APPLY":
                        if (next != null && next.Kind == TokenKind.LParen && u != "APPLY" && u != "JOIN") { Plain(t, i); return i; }
                        if (u == "JOIN" || u == "APPLY" || IsJoinStart(i))
                        {
                            int ji = top.Indent + (_o.IndentJoins ? 1 : 0);
                            Line(top, t, i, ji);
                            top.Clause = "FROM"; top.JoinIndent = ji; top.InOn = false; top.AndIndent = -1; top.CommaBreaks = true;
                            _joinPending = !(u == "JOIN" || u == "APPLY");
                            return i;
                        }
                        Plain(t, i);
                        return i;

                    case "ON":
                        if (top.Clause == "FROM" || top.Stmt == "MERGE")
                        {
                            int oi = (top.Clause == "FROM" ? top.JoinIndent : top.Indent) + 1;
                            Line(top, t, i, oi);
                            top.InOn = true; top.AndIndent = oi; top.Between = false;
                            _targetParen = false;
                            return i;
                        }
                        Plain(t, i);
                        return i;

                    case "AND":
                    case "OR":
                        bool isBetweenAnd = u == "AND" && top.Between;
                        if (_o.BreakAndOr && top.AndIndent >= 0 && !isBetweenAnd && (top.Clause == "WHERE" || top.Clause == "HAVING" || top.InOn))
                            NewLine(top.AndIndent);
                        if (u == "AND") top.Between = false;
                        Plain(t, i);
                        return i;

                    case "BETWEEN":
                        top.Between = true;
                        Plain(t, i);
                        return i;

                    case "INSERT": case "UPDATE": case "DELETE": case "MERGE":
                        if (GuardedDml(top)) { Plain(t, i); return i; }
                        if (pu == "THEN") { Line(top, t, i, top.Indent + 1); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = null; top.CommaBreaks = false; top.AndIndent = -1; top.InOn = false;
                        if (top.Stmt != "MERGE") top.Stmt = u;
                        return i;

                    case "INTO":
                        if (pu != "INSERT" && pu != "MERGE" && top.Clause == "SELECT")
                        {
                            Line(top, t, i, top.Indent);
                            top.Clause = "INTO"; top.CommaBreaks = false;
                            return i;
                        }
                        Plain(t, i);
                        return i;

                    case "SET":
                        if (pu == "UPDATE" || pu == "DELETE") { Plain(t, i); top.CommaBreaks = false; return i; }
                        if (top.Stmt == "UPDATE")
                        {
                            Line(top, t, i, top.Indent);
                            top.Clause = "SET"; top.CommaBreaks = true; top.ItemIndent = top.Indent + 1; top.InOn = false; top.AndIndent = -1;
                            return i;
                        }
                        Reset(top);
                        Line(top, t, i, top.Indent);
                        top.Stmt = "SET";
                        return i;

                    case "VALUES":
                        if (pu == "DEFAULT") { Plain(t, i); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = "VALUES"; top.CommaBreaks = true; top.ItemIndent = top.Indent + 1;
                        return i;

                    case "OUTPUT":
                        if (top.ModuleHeader || top.Stmt == "EXEC" || top.Stmt == "EXECUTE" || top.Stmt == "DECLARE") { Plain(t, i); return i; }
                        Line(top, t, i, top.Indent);
                        top.Clause = "OUTPUT"; top.CommaBreaks = false;
                        return i;

                    case "OPTION":
                        if (next != null && next.Kind == TokenKind.LParen) Line(top, t, i, top.Indent); else Plain(t, i);
                        return i;

                    case "WHEN":
                        Line(top, t, i, top.Indent);
                        top.Clause = null; top.CommaBreaks = false; top.InOn = false; top.AndIndent = -1;
                        return i;

                    case "ELSE":
                        Reset(top);
                        Line(top, t, i, top.Indent);
                        if (nu != "IF") _stmtBoundary = true;
                        return i;

                    case "IF":
                        if (pu == "ELSE") { Plain(t, i); return i; }
                        if (pu != null && ObjectWords.Contains(pu)) { Plain(t, i); return i; }
                        Reset(top);
                        Line(top, t, i, top.Indent);
                        top.Stmt = "IF";
                        return i;

                    case "TABLE":
                        Plain(t, i);
                        if (top.Stmt == "CREATE" || top.Stmt == "DECLARE" || pu == "RETURNS" || (_prev2 != null && _prev2.Is("RETURNS"))) top.DdlParenPending = true;
                        return i;

                    case "RETURNS":
                        if (top.ModuleHeader) Line(top, t, i, top.Indent); else Plain(t, i);
                        return i;

                    case "AS":
                        if (top.ModuleHeader && pu != "EXECUTE" && pu != "EXEC")
                        {
                            Line(top, t, i, top.Indent);
                            Reset(top);
                            _stmtBoundary = true;
                            return i;
                        }
                        Plain(t, i);
                        return i;

                    case "WITH":
                        if (atStart && (next == null || next.Kind != TokenKind.LParen))
                        {
                            Reset(top);
                            Line(top, t, i, top.Indent);
                            top.Stmt = "WITH"; top.CommaBreaks = true; top.ItemIndent = top.Indent;
                            return i;
                        }
                        Plain(t, i);
                        return i;
                }

                if (SimpleStarters.Contains(u))
                {
                    bool plain = false;
                    if (pu != null && (pu == "GRANT" || pu == "DENY" || pu == "REVOKE" || pu == "WITH")) plain = true;
                    if (_prev != null && _prev.Kind == TokenKind.Comma && (top.Stmt == "GRANT" || top.Stmt == "DENY" || top.Stmt == "REVOKE")) plain = true;
                    if (u == "DROP" && top.Stmt == "ALTER") plain = true;
                    if (u == "FETCH" && top.Clause == "ORDER") plain = true;
                    if ((u == "OPEN" || u == "CLOSE" || u == "RETURN" || u == "USE" || u == "KILL") && !(atStart || _nl[i] > 0)) plain = u != "RETURN";
                    if (plain) { Plain(t, i); return i; }

                    Reset(top);
                    Line(top, t, i, top.Indent);
                    top.Stmt = u;
                    if (u == "DECLARE") { top.CommaBreaks = true; top.ItemIndent = top.Indent + 1; }
                    else if (u == "CREATE" || u == "ALTER")
                    {
                        int k = NextSig(i);
                        for (int guard = 0; guard < 4 && k >= 0; guard++)
                        {
                            string w = Up(Tok(k));
                            if (w == "OR" || w == "ALTER" || w == "UNIQUE" || w == "CLUSTERED" || w == "NONCLUSTERED") { k = NextSig(k); continue; }
                            if (w == "PROC" || w == "PROCEDURE")
                            {
                                top.ModuleHeader = true; top.FirstParamPending = true; top.CommaBreaks = true; top.ItemIndent = top.Indent + 1;
                            }
                            else if (w == "FUNCTION" || w == "TRIGGER" || w == "VIEW") top.ModuleHeader = true;
                            break;
                        }
                    }
                    return i;
                }

                Plain(t, i);
                return i;
            }

            private void PrepareSelectList(int selectIndex, Frame f)
            {
                int j = NextSig(selectIndex);
                var x = Tok(j);
                if (x != null && (x.Is("DISTINCT") || x.Is("ALL"))) { j = NextSig(j); x = Tok(j); }
                if (x != null && x.Is("TOP"))
                {
                    j = NextSig(j); x = Tok(j);
                    if (x != null && x.Kind == TokenKind.LParen) j = NextSig(MatchParen(j)); else j = NextSig(j);
                    x = Tok(j);
                    if (x != null && x.Is("PERCENT")) { j = NextSig(j); x = Tok(j); }
                    if (x != null && x.Is("WITH") && Tok(NextSig(j)) != null && Tok(NextSig(j)).Is("TIES")) { j = NextSig(NextSig(j)); }
                }
                if (j < 0) return;
                int items = 1, depth = 0, caseDepth = 0;
                for (int k = j; k < _tk.Count; k++)
                {
                    var y = _tk[k];
                    if (y.IsComment) continue;
                    if (y.Kind == TokenKind.LParen) depth++;
                    else if (y.Kind == TokenKind.RParen) { if (depth == 0) break; depth--; }
                    else if (depth == 0)
                    {
                        if (y.Kind == TokenKind.Semicolon) break;
                        if (y.Is("CASE")) caseDepth++;
                        else if (y.Is("END") && caseDepth > 0) caseDepth--;
                        else if (y.Kind == TokenKind.Comma && caseDepth == 0) items++;
                        else if (y.Kind == TokenKind.Word && caseDepth == 0 && SelectEnd.Contains(y.Upper)) break;
                    }
                }
                if (items > 1 && _o.SelectListOnNewLine) f.BreakBefore = j;
            }
        }
    }
}
