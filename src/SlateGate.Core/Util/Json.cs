using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace SlateGate.Core.Util
{
    /// <summary>Minimal dependency-free JSON reader/writer. Objects are Dictionary&lt;string, object&gt;, arrays are List&lt;object&gt;.</summary>
    public static class Json
    {
        public static object Parse(string text)
        {
            int i = 0;
            var v = ReadValue(text, ref i);
            return v;
        }

        public static Dictionary<string, object> ParseObject(string text)
        {
            return Parse(text) as Dictionary<string, object> ?? new Dictionary<string, object>();
        }

        private static void Skip(string s, ref int i)
        {
            while (i < s.Length)
            {
                if (char.IsWhiteSpace(s[i])) i++;
                else if (s[i] == '/' && i + 1 < s.Length && s[i + 1] == '/') { while (i < s.Length && s[i] != '\n') i++; }
                else break;
            }
        }

        private static object ReadValue(string s, ref int i)
        {
            Skip(s, ref i);
            if (i >= s.Length) throw new FormatException("Unexpected end of JSON");
            char c = s[i];
            if (c == '{')
            {
                var d = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                i++;
                while (true)
                {
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == '}') { i++; return d; }
                    string key = ReadString(s, ref i);
                    Skip(s, ref i);
                    if (i >= s.Length || s[i] != ':') throw new FormatException("Expected ':' at " + i);
                    i++;
                    d[key] = ReadValue(s, ref i);
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == '}') { i++; return d; }
                    throw new FormatException("Expected ',' or '}' at " + i);
                }
            }
            if (c == '[')
            {
                var l = new List<object>();
                i++;
                while (true)
                {
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ']') { i++; return l; }
                    l.Add(ReadValue(s, ref i));
                    Skip(s, ref i);
                    if (i < s.Length && s[i] == ',') { i++; continue; }
                    if (i < s.Length && s[i] == ']') { i++; return l; }
                    throw new FormatException("Expected ',' or ']' at " + i);
                }
            }
            if (c == '"') return ReadString(s, ref i);
            if (string.CompareOrdinal(s, i, "true", 0, 4) == 0) { i += 4; return true; }
            if (string.CompareOrdinal(s, i, "false", 0, 5) == 0) { i += 5; return false; }
            if (string.CompareOrdinal(s, i, "null", 0, 4) == 0) { i += 4; return null; }
            int start = i;
            while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
            if (start == i) throw new FormatException("Unexpected character '" + c + "' at " + i);
            return double.Parse(s.Substring(start, i - start), CultureInfo.InvariantCulture);
        }

        private static string ReadString(string s, ref int i)
        {
            Skip(s, ref i);
            if (i >= s.Length || s[i] != '"') throw new FormatException("Expected string at " + i);
            i++;
            var sb = new StringBuilder();
            while (i < s.Length)
            {
                char c = s[i++];
                if (c == '"') return sb.ToString();
                if (c != '\\') { sb.Append(c); continue; }
                if (i >= s.Length) break;
                char e = s[i++];
                switch (e)
                {
                    case 'n': sb.Append('\n'); break;
                    case 'r': sb.Append('\r'); break;
                    case 't': sb.Append('\t'); break;
                    case 'b': sb.Append('\b'); break;
                    case 'f': sb.Append('\f'); break;
                    case 'u':
                        sb.Append((char)int.Parse(s.Substring(i, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        i += 4;
                        break;
                    default: sb.Append(e); break;
                }
            }
            throw new FormatException("Unterminated string");
        }

        public static string Write(object value)
        {
            var sb = new StringBuilder();
            WriteValue(sb, value, 0);
            return sb.ToString();
        }

        private static void WriteValue(StringBuilder sb, object v, int indent)
        {
            if (v == null) sb.Append("null");
            else if (v is string) WriteString(sb, (string)v);
            else if (v is bool) sb.Append((bool)v ? "true" : "false");
            else if (v is IDictionary<string, object>)
            {
                var d = (IDictionary<string, object>)v;
                if (d.Count == 0) { sb.Append("{}"); return; }
                sb.Append("{\r\n");
                int n = 0;
                foreach (var kv in d)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteString(sb, kv.Key);
                    sb.Append(": ");
                    WriteValue(sb, kv.Value, indent + 1);
                    if (++n < d.Count) sb.Append(',');
                    sb.Append("\r\n");
                }
                sb.Append(' ', indent * 2).Append('}');
            }
            else if (v is System.Collections.IEnumerable)
            {
                var items = new List<object>();
                foreach (var x in (System.Collections.IEnumerable)v) items.Add(x);
                if (items.Count == 0) { sb.Append("[]"); return; }
                sb.Append("[\r\n");
                for (int k = 0; k < items.Count; k++)
                {
                    sb.Append(' ', (indent + 1) * 2);
                    WriteValue(sb, items[k], indent + 1);
                    if (k < items.Count - 1) sb.Append(',');
                    sb.Append("\r\n");
                }
                sb.Append(' ', indent * 2).Append(']');
            }
            else if (v is Enum) WriteString(sb, v.ToString());
            else sb.Append(Convert.ToString(v, CultureInfo.InvariantCulture));
        }

        private static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default:
                        if (c < 32) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c);
                        break;
                }
            }
            sb.Append('"');
        }

        public static string Str(IDictionary<string, object> d, string key, string fallback)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is string ? (string)v : fallback;
        }

        public static bool Bool(IDictionary<string, object> d, string key, bool fallback)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is bool ? (bool)v : fallback;
        }

        public static int Int(IDictionary<string, object> d, string key, int fallback)
        {
            object v;
            return d != null && d.TryGetValue(key, out v) && v is double ? (int)(double)v : fallback;
        }

        public static T Enum<T>(IDictionary<string, object> d, string key, T fallback) where T : struct
        {
            T parsed;
            string s = Str(d, key, null);
            return s != null && System.Enum.TryParse(s, true, out parsed) ? parsed : fallback;
        }
    }
}
