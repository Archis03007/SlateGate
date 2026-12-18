using System;
using System.Collections.Generic;

namespace SlateGate.Core.Sql
{
    public enum TokenKind
    {
        Whitespace, LineComment, BlockComment, String, QuotedIdentifier, Word, Variable, Number,
        Operator, Comma, Dot, Semicolon, LParen, RParen, Other
    }

    public sealed class Token
    {
        public TokenKind Kind;
        public string Text;
        public int Start;
        /// <summary>Upper-cased text for words; null for everything else.</summary>
        public string Upper;
        public bool IsKeyword;      // reserved word (SELECT, FROM ...)
        public bool Unterminated;   // string / comment / bracket that runs to end of input

        public int End { get { return Start + Text.Length; } }
        public bool IsTrivia { get { return Kind == TokenKind.Whitespace || Kind == TokenKind.LineComment || Kind == TokenKind.BlockComment; } }
        public bool IsComment { get { return Kind == TokenKind.LineComment || Kind == TokenKind.BlockComment; } }
        public bool Is(string upper) { return Upper != null && Kind == TokenKind.Word && Upper == upper; }
        public override string ToString() { return Kind + ":" + Text; }
    }

    /// <summary>Error-tolerant T-SQL tokenizer. Never throws; every input character ends up in exactly one token.</summary>
    public static class Lexer
    {
        private static readonly string[] MultiOps = { "<=", ">=", "<>", "!=", "!<", "!>", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "||", "::" };

        public static List<Token> Tokenize(string sql)
        {
            var list = new List<Token>();
            if (string.IsNullOrEmpty(sql)) return list;
            int i = 0, n = sql.Length;
            while (i < n)
            {
                int start = i;
                char c = sql[i];
                var t = new Token { Start = start };
                if (char.IsWhiteSpace(c))
                {
                    while (i < n && char.IsWhiteSpace(sql[i])) i++;
                    t.Kind = TokenKind.Whitespace;
                }
                else if (c == '-' && i + 1 < n && sql[i + 1] == '-')
                {
                    while (i < n && sql[i] != '\n' && sql[i] != '\r') i++;
                    t.Kind = TokenKind.LineComment;
                }
                else if (c == '/' && i + 1 < n && sql[i + 1] == '*')
                {
                    int depth = 1; i += 2;
                    while (i < n && depth > 0)
                    {
                        if (sql[i] == '/' && i + 1 < n && sql[i + 1] == '*') { depth++; i += 2; }
                        else if (sql[i] == '*' && i + 1 < n && sql[i + 1] == '/') { depth--; i += 2; }
                        else i++;
                    }
                    t.Kind = TokenKind.BlockComment;
                    t.Unterminated = depth > 0;
                }
                else if (c == '\'' || ((c == 'N' || c == 'n') && i + 1 < n && sql[i + 1] == '\''))
                {
                    if (c != '\'') i++;
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (sql[i] == '\'')
                        {
                            if (i + 1 < n && sql[i + 1] == '\'') { i += 2; continue; }
                            i++; closed = true; break;
                        }
                        i++;
                    }
                    t.Kind = TokenKind.String;
                    t.Unterminated = !closed;
                }
                else if (c == '[' || c == '"')
                {
                    char close = c == '[' ? ']' : '"';
                    i++;
                    bool closed = false;
                    while (i < n)
                    {
                        if (sql[i] == close)
                        {
                            if (i + 1 < n && sql[i + 1] == close) { i += 2; continue; }
                            i++; closed = true; break;
                        }
                        if (sql[i] == '\n') break; // identifiers never span lines; treat as unterminated
                        i++;
                    }
                    t.Kind = TokenKind.QuotedIdentifier;
                    t.Unterminated = !closed;
                }
                else if (c == '@' || c == '#' || c == '_' || char.IsLetter(c))
                {
                    i++;
                    while (i < n && (char.IsLetterOrDigit(sql[i]) || sql[i] == '_' || sql[i] == '@' || sql[i] == '#' || sql[i] == '$')) i++;
                    t.Kind = c == '@' ? TokenKind.Variable : TokenKind.Word;
                }
                else if (char.IsDigit(c) || (c == '.' && i + 1 < n && char.IsDigit(sql[i + 1])))
                {
                    if (c == '0' && i + 1 < n && (sql[i + 1] == 'x' || sql[i + 1] == 'X'))
                    {
                        i += 2;
                        while (i < n && Uri.IsHexDigit(sql[i])) i++;
                    }
                    else
                    {
                        while (i < n && char.IsDigit(sql[i])) i++;
                        if (i < n && sql[i] == '.') { i++; while (i < n && char.IsDigit(sql[i])) i++; }
                        if (i < n && (sql[i] == 'e' || sql[i] == 'E'))
                        {
                            int save = i; i++;
                            if (i < n && (sql[i] == '+' || sql[i] == '-')) i++;
                            if (i < n && char.IsDigit(sql[i])) { while (i < n && char.IsDigit(sql[i])) i++; }
                            else i = save;
                        }
                    }
                    t.Kind = TokenKind.Number;
                }
                else if (c == ',') { i++; t.Kind = TokenKind.Comma; }
                else if (c == '.') { i++; t.Kind = TokenKind.Dot; }
                else if (c == ';') { i++; t.Kind = TokenKind.Semicolon; }
                else if (c == '(') { i++; t.Kind = TokenKind.LParen; }
                else if (c == ')') { i++; t.Kind = TokenKind.RParen; }
                else
                {
                    string two = i + 1 < n ? sql.Substring(i, 2) : null;
                    if (two != null && Array.IndexOf(MultiOps, two) >= 0) i += 2; else i++;
                    t.Kind = "+-*/%=<>!&|^~:".IndexOf(c) >= 0 ? TokenKind.Operator : TokenKind.Other;
                }
                t.Text = sql.Substring(start, i - start);
                if (t.Kind == TokenKind.Word)
                {
                    t.Upper = t.Text.ToUpperInvariant();
                    t.IsKeyword = SqlKeywords.Reserved.Contains(t.Upper);
                }
                list.Add(t);
            }
            return list;
        }
    }
}
