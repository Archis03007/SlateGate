using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using SlateGate.Core.Completion;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Analysis
{
    /// <summary>A selection in the script. Length 0 is a plain cursor.</summary>
    public struct TextRange : IEquatable<TextRange>
    {
        public int Start, Length;
        public int End { get { return Start + Length; } }
        public TextRange(int start, int length) { Start = start; Length = length; }
        public static TextRange Between(int start, int end) { return new TextRange(start, end - start); }
        public bool Equals(TextRange o) { return Start == o.Start && Length == o.Length; }
        public override bool Equals(object o) { return o is TextRange && Equals((TextRange)o); }
        public override int GetHashCode() { return Start * 397 ^ Length; }
    }

    /// <summary>Works out where cursors go. Understands SQL, so names in strings and comments are not mistaken for code.</summary>
    public static class MultiCursor
    {
        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The name inside a token, without its brackets or quotes, so brackets survive an edit.</summary>
        private static TextRange Inner(Token t)
        {
            return t.Kind == TokenKind.QuotedIdentifier && !t.Unterminated && t.Text.Length >= 2 ? new TextRange(t.Start + 1, t.Text.Length - 2) : new TextRange(t.Start, t.Text.Length);
        }

        private static bool IsWord(Token t)
        {
            return t.Kind == TokenKind.Word || t.Kind == TokenKind.QuotedIdentifier || t.Kind == TokenKind.Variable || t.Kind == TokenKind.Number;
        }

        private static Token WordAt(List<Token> sig, TextRange at)
        {
            if (at.Length > 0) return sig.FirstOrDefault(t => IsWord(t) && (Inner(t).Equals(at) || (t.Start == at.Start && t.End == at.End)));
            return sig.LastOrDefault(t => IsWord(t) && t.Start <= at.Start && at.Start <= t.End);
        }

        /// <summary>The word at the cursor, or the selection itself. Null when there is nothing to look for.</summary>
        public static TextRange? Target(string text, TextRange at)
        {
            var word = WordAt(Lexer.Tokenize(text), at);
            if (word != null) return Inner(word);
            return at.Length > 0 ? at : (TextRange?)null;
        }

        /// <summary>
        /// Every occurrence in the script, in order. A whole name matches whole names in code: Id does not match OrderId,
        /// and [Name] equals Name. Any other selection is searched as plain text.
        /// </summary>
        public static List<TextRange> Occurrences(string text, TextRange at)
        {
            var tokens = Lexer.Tokenize(text);
            var word = WordAt(tokens, at);
            if (word != null)
            {
                string name = SqlKeywords.Unquote(word.Text);
                return tokens.Where(t => IsWord(t) && Eq(SqlKeywords.Unquote(t.Text), name)).Select(Inner).ToList();
            }
            var list = new List<TextRange>();
            if (at.Length == 0) return list;
            string find = text.Substring(at.Start, at.Length);
            // Keep the selection itself in the result, even when it overlaps an earlier match.
            for (int i = text.IndexOf(find, StringComparison.OrdinalIgnoreCase); i >= 0; i = i + find.Length <= text.Length ? text.IndexOf(find, i + find.Length, StringComparison.OrdinalIgnoreCase) : -1)
            {
                if (i < at.Start && i + find.Length > at.Start) i = at.Start;
                list.Add(new TextRange(i, find.Length));
            }
            return list;
        }

        /// <summary>
        /// Occurrences in the statement around the cursor. For a table alias only the uses of that alias, not a column or
        /// an inner table with the same name.
        /// </summary>
        public static List<TextRange> InStatement(string text, TextRange at)
        {
            var all = Occurrences(text, at);
            var sig = Significant(text);
            int index = IndexAt(sig, at.Start);
            if (index < 0) return all;
            if (WordAt(sig, at) != null)
            {
                var alias = AliasRenamer.Find(text, at.Start);
                if (alias.Error == null)
                {
                    var starts = new HashSet<int>(alias.Spans.Select(s => s.Key));
                    return sig.Where(t => starts.Contains(t.Start)).Select(Inner).ToList();
                }
            }
            int s0, s1;
            CompletionEngine.StatementBounds(sig, index, out s0, out s1);
            if (s1 <= s0) return all;
            int from = sig[s0].Start, to = sig[s1 - 1].End;
            var local = all.Where(r => r.Start >= from && r.End <= to).ToList();
            return local.Count > 0 ? local : all;
        }

        /// <summary>The next occurrence after "after" that is not selected yet, continuing at the top of the script. Null when all are.</summary>
        public static TextRange? Next(List<TextRange> occurrences, ICollection<TextRange> selected, int after)
        {
            var open = occurrences.Where(o => !selected.Contains(o)).ToList();
            if (open.Count == 0) return null;
            foreach (var o in open) if (o.Start >= after) return o;
            return open[0];
        }

        private static List<Token> Significant(string text) { return Lexer.Tokenize(text).Where(t => !t.IsTrivia).ToList(); }

        /// <summary>Token at the position, or the last one before it.</summary>
        private static int IndexAt(List<Token> sig, int position)
        {
            int index = -1;
            for (int i = 0; i < sig.Count && sig[i].Start <= position; i++) index = i;
            // At "a|," the cursor belongs to a, and at "a,|b" to b.
            return index > 0 && sig[index].Start == position && sig[index - 1].End == position && !IsWord(sig[index]) && sig[index].Kind != TokenKind.LParen && sig[index].Kind != TokenKind.String ? index - 1 : index;
        }

        // ------------------------------------------------------------ lists

        private static readonly HashSet<string> ListClauses = new HashSet<string> { "SELECT", "SET", "BY", "VALUES", "DECLARE", "FROM" };
        private static readonly HashSet<string> ClauseEnds = new HashSet<string> {
            "SELECT", "SET", "BY", "VALUES", "DECLARE", "FROM", "INTO", "WHERE", "GROUP", "ORDER", "HAVING", "UNION", "EXCEPT", "INTERSECT", "OUTPUT", "OPTION", "FOR", "ON", "USING", "WHEN", "OFFSET", "INSERT", "UPDATE", "DELETE", "OVER", "PARTITION" };

        /// <summary>
        /// The items of the comma-separated list around the cursor: SELECT columns, SET assignments, GROUP BY, an IN list,
        /// function arguments, a VALUES row. "current" is the item with the cursor.
        /// </summary>
        public static List<TextRange> ListItems(string text, int position, out int current)
        {
            current = -1;
            var sig = Significant(text);
            int index = IndexAt(sig, position);
            if (index < 0) return new List<TextRange>();
            int s0, s1;
            CompletionEngine.StatementBounds(sig, index, out s0, out s1);
            if (index >= s1) return new List<TextRange>();

            // From the innermost brackets outwards, until something with at least two items is found.
            int from = index;
            while (true)
            {
                int open = Enclosing(sig, s0, from, position);
                int a = open < 0 ? s0 : open + 1, b = open < 0 ? s1 : Close(sig, open, s1);
                var items = ItemsIn(sig, a, b, position);
                if (items.Count > 1)
                {
                    current = items.FindLastIndex(r => r.Start <= position);
                    if (current < 0) current = 0;
                    return items;
                }
                if (open < 0) return new List<TextRange>();
                from = open - 1;
                position = sig[open].Start;
                if (from < s0) return new List<TextRange>();
            }
        }

        private static int Close(List<Token> sig, int open, int end)
        {
            int depth = 0;
            for (int i = open; i < end; i++)
            {
                if (sig[i].Kind == TokenKind.LParen) depth++;
                else if (sig[i].Kind == TokenKind.RParen && --depth == 0) return i;
            }
            return end;
        }

        private static int Enclosing(List<Token> sig, int s0, int from, int position)
        {
            int depth = 0;
            for (int i = from; i >= s0; i--)
            {
                if (sig[i].Kind == TokenKind.RParen) { if (sig[i].End <= position) depth++; }
                else if (sig[i].Kind == TokenKind.LParen)
                {
                    if (depth > 0) depth--;
                    else if (sig[i].End <= position) return i;
                }
            }
            return -1;
        }

        private static List<TextRange> ItemsIn(List<Token> sig, int a, int b, int position)
        {
            // The clause the cursor is in, at this bracket level.
            int clause = -1, end = b, depth = 0;
            bool any = false;
            for (int i = a; i < b; i++)
            {
                if (sig[i].Kind == TokenKind.LParen) depth++;
                else if (sig[i].Kind == TokenKind.RParen) depth--;
                else if (depth == 0 && sig[i].Kind == TokenKind.Word && ClauseEnds.Contains(sig[i].Upper))
                {
                    any = true;
                    if (sig[i].Start <= position) clause = i;
                    else { end = i; break; }
                }
            }
            var items = new List<TextRange>();
            if (any && (clause < 0 || !ListClauses.Contains(sig[clause].Upper))) return items;
            int start = clause < 0 ? a : sig[clause].Is("SELECT") ? CompletionEngine.SelectListStart(sig, clause, end) : clause + 1;
            depth = 0;
            for (int i = start; i <= end; i++)
            {
                if (i == end || (depth == 0 && (sig[i].Kind == TokenKind.Comma || sig[i].Kind == TokenKind.Semicolon)))
                {
                    if (i > start) items.Add(TextRange.Between(sig[start].Start, sig[i - 1].End));
                    start = i + 1;
                    if (i == end || sig[i].Kind == TokenKind.Semicolon) break;
                }
                else if (sig[i].Kind == TokenKind.LParen) depth++;
                else if (sig[i].Kind == TokenKind.RParen) depth--;
            }
            return items;
        }

        /// <summary>The same column in every row of a VALUES list. Empty when the cursor is not in one with at least two rows.</summary>
        public static List<TextRange> SameColumnInRows(string text, int position)
        {
            var result = new List<TextRange>();
            var sig = Significant(text);
            int index = IndexAt(sig, position);
            if (index < 0) return result;
            int s0, s1;
            CompletionEngine.StatementBounds(sig, index, out s0, out s1);
            if (index >= s1) return result;

            int depth = 0;
            for (int i = s0; i < s1; i++)
            {
                if (!sig[i].Is("VALUES")) continue;
                var rows = new List<KeyValuePair<int, int>>();
                int k = i + 1;
                while (k < s1 && sig[k].Kind == TokenKind.LParen)
                {
                    int close = Close(sig, k, s1);
                    rows.Add(new KeyValuePair<int, int>(k, close));
                    k = close + 1;
                    if (k < s1 && sig[k].Kind == TokenKind.Comma) k++; else break;
                }
                if (rows.Count < 2 || !rows.Any(r => sig[r.Key].End <= position && (r.Value >= s1 || position <= sig[r.Value].Start))) continue;
                int column = 0;
                var home = rows.First(r => sig[r.Key].End <= position && (r.Value >= s1 || position <= sig[r.Value].Start));
                for (int j = home.Key + 1; j < home.Value && sig[j].End <= position; j++)
                {
                    if (sig[j].Kind == TokenKind.LParen) depth++;
                    else if (sig[j].Kind == TokenKind.RParen) depth--;
                    else if (depth == 0 && sig[j].Kind == TokenKind.Comma) column++;
                }
                foreach (var row in rows)
                {
                    var items = SplitRow(sig, row.Key + 1, row.Value);
                    if (column < items.Count) result.Add(items[column]);
                }
                return result;
            }
            return result;
        }

        private static List<TextRange> SplitRow(List<Token> sig, int a, int b)
        {
            var items = new List<TextRange>();
            int depth = 0, start = a;
            for (int i = a; i <= b; i++)
            {
                if (i == b || (depth == 0 && sig[i].Kind == TokenKind.Comma))
                {
                    // An empty value still counts, so later columns stay in line.
                    if (i > start) items.Add(TextRange.Between(sig[start].Start, sig[i - 1].End));
                    else items.Add(new TextRange(i < sig.Count ? sig[i].Start : sig[start - 1].End, 0));
                    start = i + 1;
                }
                else if (sig[i].Kind == TokenKind.LParen) depth++;
                else if (sig[i].Kind == TokenKind.RParen) depth--;
            }
            return items;
        }

        // ------------------------------------------------------------ growing a selection

        /// <summary>
        /// Moves the active end of every selection by one whole SQL item: a name, keyword, number or operator, never part of a
        /// name, so cursors on lines with names of different length stay in step. A dot goes together with the name next to it.
        /// Going back leaves out the item taken last. With several cursors each one stays on its line.
        /// Key is the fixed end, Value the moving end. The result has the same order.
        /// </summary>
        public static List<KeyValuePair<int, int>> Extend(string text, IList<KeyValuePair<int, int>> selections, bool forward)
        {
            var starts = new List<int>();
            var ends = new List<int>();
            var tokens = Lexer.Tokenize(text);
            for (int i = 0; i < tokens.Count; i++)
            {
                var t = tokens[i];
                if (string.IsNullOrWhiteSpace(t.Text)) continue;
                if (t.Kind == TokenKind.String || t.IsTrivia)
                {
                    // Word by word inside strings and comments.
                    for (int k = 0; k < t.Text.Length; k++)
                    {
                        if (char.IsWhiteSpace(t.Text[k])) continue;
                        if (k == 0 || char.IsWhiteSpace(t.Text[k - 1])) starts.Add(t.Start + k);
                        if (k == t.Text.Length - 1 || char.IsWhiteSpace(t.Text[k + 1])) ends.Add(t.Start + k + 1);
                    }
                    continue;
                }
                bool dot = t.Kind == TokenKind.Dot;
                if (!dot || i == 0 || tokens[i - 1].IsTrivia) starts.Add(t.Start);
                if (!dot || i == tokens.Count - 1 || tokens[i + 1].IsTrivia) ends.Add(t.End);
            }

            var result = new List<KeyValuePair<int, int>>();
            foreach (var s in selections)
            {
                int anchor = s.Key, active = s.Value, to;
                if (forward)
                {
                    to = After(active < anchor ? starts : ends, active, text.Length);
                    if (active < anchor) to = Math.Min(to, anchor);
                    else if (selections.Count > 1) to = Math.Min(to, Math.Max(active, TrimmedLineEnd(text, active)));
                }
                else
                {
                    to = Before(active > anchor ? ends : starts, active);
                    if (active > anchor) to = Math.Max(to, anchor);
                    else if (selections.Count > 1) to = Math.Max(to, Math.Min(active, TrimmedLineStart(text, active)));
                }
                result.Add(new KeyValuePair<int, int>(anchor, to));
            }
            return result;
        }

        private static int After(List<int> stops, int position, int none)
        {
            int i = stops.BinarySearch(position + 1);
            if (i < 0) i = ~i;
            return i < stops.Count ? stops[i] : none;
        }

        private static int Before(List<int> stops, int position)
        {
            int i = stops.BinarySearch(position);
            if (i < 0) i = ~i;
            return i > 0 ? stops[i - 1] : 0;
        }

        private static int TrimmedLineEnd(string text, int position)
        {
            int start = LineStart(text, position), end = LineEnd(text, position);
            while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
            return end;
        }

        private static int TrimmedLineStart(string text, int position)
        {
            int start = LineStart(text, position), end = LineEnd(text, position);
            while (start < end && char.IsWhiteSpace(text[start])) start++;
            return start;
        }

        // ------------------------------------------------------------ lines

        /// <summary>A cursor at the end of every line of the selection that is not blank.</summary>
        public static List<TextRange> LineEnds(string text, TextRange selection)
        {
            var list = new List<TextRange>();
            int start = LineStart(text, selection.Start);
            while (true)
            {
                int end = LineEnd(text, start);
                // A selection that stops at the start of a line does not include that line.
                if (start > selection.Start && start >= selection.End) break;
                int trimmed = end;
                while (trimmed > start && (text[trimmed - 1] == ' ' || text[trimmed - 1] == '\t')) trimmed--;
                if (trimmed > start) list.Add(new TextRange(trimmed, 0));
                start = NextLine(text, end);
                if (start < 0) break;
            }
            return list;
        }

        /// <summary>A cursor in the same column on the line above the first, or below the last, cursor. Null at the edge of the script.</summary>
        public static TextRange? Vertical(string text, IList<int> cursors, bool up, int tabSize)
        {
            // Short lines pull a cursor to the left, so the widest one tells the intended column.
            int column = cursors.Max(c => Column(text, c, tabSize));
            int edge = up ? cursors.Min() : cursors.Max();
            int line = LineStart(text, edge);
            if (up)
            {
                if (line == 0) return null;
                int before = line - 1;
                if (before > 0 && text[before] == '\n' && text[before - 1] == '\r') before--;
                line = LineStart(text, before);
            }
            else
            {
                line = NextLine(text, LineEnd(text, edge));
                if (line < 0) return null;
            }
            int end = LineEnd(text, line), at = line, width = 0;
            while (at < end && width < column) { width = text[at] == '\t' ? (width / tabSize + 1) * tabSize : width + 1; at++; }
            return new TextRange(at, 0);
        }

        private static int Column(string text, int position, int tabSize)
        {
            int width = 0;
            for (int i = LineStart(text, position); i < position; i++) width = text[i] == '\t' ? (width / tabSize + 1) * tabSize : width + 1;
            return width;
        }

        private static int LineStart(string text, int position)
        {
            while (position > 0 && text[position - 1] != '\n' && !(text[position - 1] == '\r' && (position >= text.Length || text[position] != '\n'))) position--;
            return position;
        }

        private static int LineEnd(string text, int position)
        {
            while (position < text.Length && text[position] != '\r' && text[position] != '\n') position++;
            return position;
        }

        private static int NextLine(string text, int lineEnd)
        {
            if (lineEnd >= text.Length) return -1;
            return lineEnd + (text[lineEnd] == '\r' && lineEnd + 1 < text.Length && text[lineEnd + 1] == '\n' ? 2 : 1);
        }

        // ------------------------------------------------------------ numbers

        /// <summary>
        /// Numbers for the cursors, top to bottom: 1, 2, 3 ... When the first two selections are numbers they set the start
        /// and the step (10, 20 gives 30, 40); when only the first is, counting starts there.
        /// </summary>
        public static List<string> Sequence(IList<string> selected)
        {
            long first, second, start = 1, step = 1;
            if (selected.Count > 0 && Number(selected[0], out first))
            {
                start = first;
                if (selected.Count > 1 && Number(selected[1], out second) && second != first) step = second - first;
            }
            return selected.Select((s, i) => (start + i * step).ToString(CultureInfo.InvariantCulture)).ToList();
        }

        private static bool Number(string s, out long value)
        {
            value = 0;
            return s != null && s.Length < 16 && long.TryParse(s, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out value);
        }

        // ------------------------------------------------------------ accepting a suggestion everywhere

        /// <summary>
        /// Where to insert an accepted suggestion: replaces what was typed at every cursor that has the same text before it,
        /// and inserts at the others. In script order.
        /// </summary>
        public static List<TextRange> ReplaceTyped(string text, IEnumerable<int> cursors, string typed)
        {
            var list = new List<TextRange>();
            foreach (int c in cursors.Distinct().OrderBy(c => c))
            {
                int start = c - typed.Length;
                bool same = start >= 0 && string.Compare(text, start, typed, 0, typed.Length, StringComparison.OrdinalIgnoreCase) == 0 && (list.Count == 0 || start >= list[list.Count - 1].End);
                list.Add(same ? new TextRange(start, typed.Length) : new TextRange(c, 0));
            }
            return list;
        }
    }
}
