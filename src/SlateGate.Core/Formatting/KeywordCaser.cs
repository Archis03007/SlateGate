using SlateGate.Core.Sql;

namespace SlateGate.Core.Formatting
{
    public sealed class CaseFix
    {
        public int Start;
        public int Length;
        public string Text;
    }

    /// <summary>
    /// Decides whether the word just finished by the user (select -> SELECT) should be re-cased.
    /// Works on the text before the typed separator, so it never touches comments, strings,
    /// [quoted] names, variables, or names after a dot.
    /// </summary>
    public static class KeywordCaser
    {
        private const int MaxScan = 400000;

        /// <param name="textBeforeWordEnd">Document text up to (not including) the separator that ended the word.</param>
        /// <param name="separator">The character typed after the word ('\n' for Enter).</param>
        public static CaseFix Check(string textBeforeWordEnd, char separator, FormatOptions options)
        {
            if (string.IsNullOrEmpty(textBeforeWordEnd) || options == null) return null;
            if (separator == '.' || char.IsLetterOrDigit(separator) || separator == '_' || separator == '@' || separator == '#' || separator == '$') return null;

            // Large scripts: only scan the tail. A block comment or string that started before the window is rare enough to accept.
            int offset = 0;
            string text = textBeforeWordEnd;
            if (text.Length > MaxScan)
            {
                offset = text.Length - MaxScan;
                int nl = text.IndexOf('\n', offset);
                if (nl > 0) offset = nl + 1;
                text = text.Substring(offset);
            }

            var tokens = Lexer.Tokenize(text);
            if (tokens.Count == 0) return null;
            var word = tokens[tokens.Count - 1];
            if (word.Kind != TokenKind.Word || word.End != text.Length) return null;

            Token prev = null;
            for (int i = tokens.Count - 2; i >= 0; i--)
                if (!tokens[i].IsTrivia) { prev = tokens[i]; break; }
            if (prev != null && prev.Kind == TokenKind.Dot) return null;   // dbo.Select, t.date

            CaseStyle style;
            if (word.IsKeyword) style = options.KeywordCase;
            else if (SqlKeywords.Functions.Contains(word.Upper) && separator == '(') style = options.FunctionCase;
            else if (SqlKeywords.DataTypes.Contains(word.Upper) && (separator == '(' || IsTypePosition(prev))) style = options.DataTypeCase;
            else return null;

            string cased;
            switch (style)
            {
                case CaseStyle.Upper: cased = word.Upper; break;
                case CaseStyle.Lower: cased = word.Text.ToLowerInvariant(); break;
                default: return null;
            }
            if (cased == word.Text) return null;
            return new CaseFix { Start = offset + word.Start, Length = word.Text.Length, Text = cased };
        }

        private static bool IsTypePosition(Token prev)
        {
            if (prev == null) return false;
            if (prev.Kind == TokenKind.Variable) return true;               // DECLARE @x int
            return prev.Kind == TokenKind.Word && (prev.Upper == "AS" || prev.Upper == "RETURNS");
        }
    }
}
