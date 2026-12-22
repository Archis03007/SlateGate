using System;
using System.Collections.Generic;
using System.Linq;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Completion
{
    public sealed class FunctionSignature
    {
        public string Name;
        public List<string> Parameters = new List<string>();
        public string Returns = "";
        public string Description = "";
    }

    /// <summary>The function call the caret is in.</summary>
    public sealed class FunctionCall
    {
        public List<string> Parts;
        public int Argument;        // zero-based
        public int OpenPosition;    // text position of "("
    }

    public static class SignatureHelp
    {
        public static FunctionCall FindCall(List<Token> sig, int position)
        {
            int i = -1;
            for (int k = 0; k < sig.Count && sig[k].End <= position; k++) i = k;
            int depth = 0, commas = 0;
            for (; i > 0; i--)
            {
                var t = sig[i];
                if (t.Kind == TokenKind.RParen) depth++;
                else if (t.Kind == TokenKind.Comma && depth == 0) commas++;
                else if (t.Kind == TokenKind.Semicolon) return null;
                else if (t.Kind == TokenKind.LParen && --depth < 0)
                {
                    int start = i - 1;
                    if (sig[start].Kind != TokenKind.QuotedIdentifier && sig[start].Kind != TokenKind.Word) return null;
                    while (start >= 2 && sig[start - 1].Kind == TokenKind.Dot && CompletionEngine.IsName(sig[start - 2])) start -= 2;
                    return new FunctionCall { Parts = sig.Skip(start).Take(i - start).Where(x => x.Kind != TokenKind.Dot).Select(x => SqlKeywords.Unquote(x.Text)).ToList(), Argument = commas, OpenPosition = t.Start };
                }
            }
            return null;
        }

        public static FunctionSignature Find(string text, int position, DatabaseMetadata md, out FunctionCall call)
        {
            call = null;
            var all = Lexer.Tokenize(text ?? "");
            foreach (var t in all)
                if (t.Start < position && position <= t.End && (t.IsComment || t.Kind == TokenKind.String) && (t.Unterminated || position < t.End || t.Kind == TokenKind.LineComment)) return null;
            call = FindCall(all.Where(t => !t.IsTrivia).ToList(), position);
            return call == null ? null : Signature(call.Parts, md);
        }

        public static FunctionSignature Signature(List<string> parts, DatabaseMetadata md)
        {
            FunctionSignature s;
            if (parts.Count == 1) return BuiltIn.TryGetValue(parts[0], out s) ? s : null;
            var o = md != null ? md.Dealias(md.Find(parts)) : null;
            if (o == null || (o.Type != DbObjectType.ScalarFunction && o.Type != DbObjectType.TableFunction)) return null;
            return new FunctionSignature
            {
                Name = o.FullName, Parameters = o.Parameters.Select(p => p.Name + " " + p.DataType).ToList(),
                Returns = o.Type == DbObjectType.TableFunction ? "table" : o.ReturnType ?? "", Description = o.Description ?? ""
            };
        }

        public static readonly Dictionary<string, FunctionSignature> BuiltIn = Parse(@"
ABS(number) -> number : Absolute value.
APP_NAME() -> nvarchar(128) : Application name of this session.
ASCII(text) -> int : ASCII code of the first character.
AVG(expression) -> number : Average, ignoring NULLs.
CAST(expression AS type) -> type : Converts a value to another data type.
CEILING(number) -> number : Rounds up to the next whole number.
CHAR(code) -> char(1) : Character for an ASCII code.
CHARINDEX(find, text, start = 1) -> int : Position of one string in another; 0 when not found.
CHECKSUM(value, ...) -> int : Hash over one or more values.
CHOOSE(index, value1, value2, ...) -> value : Value at a 1-based index.
COALESCE(value1, value2, ...) -> value : First value that is not NULL.
COL_LENGTH(table, column) -> smallint : Defined length of a column in bytes.
COL_NAME(table_id, column_id) -> sysname : Column name.
CONCAT(value1, value2, ...) -> string : Joins values; NULL counts as an empty string.
CONCAT_WS(separator, value1, value2, ...) -> string : Joins values with a separator, skipping NULLs.
CONVERT(type, expression, style) -> type : Converts a value, with an optional style (120 = yyyy-mm-dd hh:mi:ss, 103 = dd/mm/yyyy).
COUNT(expression) -> int : Number of non-NULL values; COUNT(*) counts rows.
COUNT_BIG(expression) -> bigint : COUNT for very large results.
DATALENGTH(expression) -> int : Number of bytes used by a value.
DATEADD(datepart, number, date) -> date : Adds a number of date parts to a date.
DATEDIFF(datepart, start, end) -> int : Number of date part boundaries between two dates.
DATEDIFF_BIG(datepart, start, end) -> bigint : DATEDIFF for very large results.
DATEFROMPARTS(year, month, day) -> date : Builds a date.
DATENAME(datepart, date) -> nvarchar : Name of a date part, such as Monday.
DATEPART(datepart, date) -> int : Number of a date part.
DATETIME2FROMPARTS(year, month, day, hour, minute, second, fractions, precision) -> datetime2 : Builds a datetime2.
DATETIMEFROMPARTS(year, month, day, hour, minute, second, milliseconds) -> datetime : Builds a datetime.
DATETRUNC(datepart, date) -> date : Cuts a date down to a date part. SQL Server 2022 and later.
DATE_BUCKET(datepart, number, date, origin) -> date : Start of the bucket a date falls in. SQL Server 2022 and later.
DAY(date) -> int : Day of the month.
DB_ID(name) -> int : Database id.
DB_NAME(id) -> nvarchar(128) : Database name.
EOMONTH(date, months_to_add = 0) -> date : Last day of the month.
EXP(number) -> float : e to the given power.
FIRST_VALUE(expression) -> value : First value in the window; needs OVER (ORDER BY ...).
FLOOR(number) -> number : Rounds down to a whole number.
FORMAT(value, format, culture) -> nvarchar : Formats with a .NET format string. Slow on many rows.
GENERATE_SERIES(start, stop, step = 1) -> table : Series of numbers. SQL Server 2022 and later.
GREATEST(value1, value2, ...) -> value : Largest value. SQL Server 2022 and later.
GROUPING(column) -> tinyint : 1 when a row is a subtotal over the column.
HASHBYTES(algorithm, input) -> varbinary : Hash, for example with 'SHA2_256'.
IIF(condition, value_if_true, value_if_false) -> value : Short form of CASE.
ISDATE(text) -> int : 1 when the text is a valid date.
ISJSON(text) -> int : 1 when the text is valid JSON.
ISNULL(check, replacement) -> value : Replacement when the first value is NULL. The result has the type of the first value.
ISNUMERIC(text) -> int : 1 when the text can be converted to some number type.
JSON_MODIFY(json, path, new_value) -> nvarchar(max) : Changes a value in JSON text.
JSON_QUERY(json, path) -> nvarchar(max) : Object or array from JSON text.
JSON_VALUE(json, path) -> nvarchar(4000) : Single value from JSON text.
LAG(expression, offset = 1, default) -> value : Value from an earlier row; needs OVER (ORDER BY ...).
LAST_VALUE(expression) -> value : Last value in the window; mind the default window frame.
LEAD(expression, offset = 1, default) -> value : Value from a later row; needs OVER (ORDER BY ...).
LEAST(value1, value2, ...) -> value : Smallest value. SQL Server 2022 and later.
LEFT(text, length) -> string : First characters.
LEN(text) -> int : Number of characters, not counting trailing spaces.
LOG(number, base) -> float : Natural logarithm, or with the given base.
LOWER(text) -> string : Lower case.
LTRIM(text) -> string : Removes leading spaces.
MAX(expression) -> value : Largest value.
MIN(expression) -> value : Smallest value.
MONTH(date) -> int : Month number.
NCHAR(code) -> nchar(1) : Character for a Unicode code.
NTILE(groups) -> bigint : Splits rows into groups; needs OVER (ORDER BY ...).
NULLIF(value1, value2) -> value : NULL when both values are equal.
OBJECT_ID(name, type) -> int : Object id, or NULL when it does not exist.
OBJECT_NAME(object_id, database_id) -> sysname : Object name.
OBJECT_SCHEMA_NAME(object_id, database_id) -> sysname : Schema name of an object.
OPENJSON(json, path) -> table : Reads JSON as rows.
PARSE(text AS type USING culture) -> type : Converts text using a culture.
PATINDEX(pattern, text) -> int : Position of a LIKE pattern in text.
POWER(number, exponent) -> number : Raises to a power.
QUOTENAME(name, quote_character) -> nvarchar(258) : Puts brackets around a name.
RAND(seed) -> float : Random number between 0 and 1.
REPLACE(text, find, replacement) -> string : Replaces every occurrence.
REPLICATE(text, times) -> string : Repeats text.
REVERSE(text) -> string : Reverses text.
RIGHT(text, length) -> string : Last characters.
ROUND(number, decimals, truncate = 0) -> number : Rounds, or cuts off when the last argument is not 0.
RTRIM(text) -> string : Removes trailing spaces.
SCHEMA_ID(name) -> int : Schema id.
SCHEMA_NAME(id) -> sysname : Schema name.
SIGN(number) -> number : -1, 0 or 1.
SPACE(count) -> varchar : That many spaces.
SQRT(number) -> float : Square root.
SQUARE(number) -> float : Square.
STDEV(expression) -> float : Standard deviation of a sample.
STR(number, length = 10, decimals = 0) -> varchar : Number as right-aligned text.
STRING_AGG(expression, separator) -> string : Joins the values of a group. Add WITHIN GROUP (ORDER BY ...) to sort.
STRING_ESCAPE(text, type) -> nvarchar(max) : Escapes text for 'json'.
STRING_SPLIT(text, separator, enable_ordinal = 0) -> table : Splits text into rows.
STUFF(text, start, length, insert) -> string : Deletes characters and inserts others at the same place.
SUBSTRING(text, start, length) -> string : Part of a string, starting at 1.
SUM(expression) -> number : Total, ignoring NULLs.
SWITCHOFFSET(datetimeoffset, time_zone) -> datetimeoffset : Moves to another time zone offset.
TODATETIMEOFFSET(datetime, time_zone) -> datetimeoffset : Adds a time zone offset.
TRANSLATE(text, characters, translations) -> string : Replaces single characters one for one.
TRIM(text) -> string : Removes spaces on both sides.
TRY_CAST(expression AS type) -> type : CAST that returns NULL when it fails.
TRY_CONVERT(type, expression, style) -> type : CONVERT that returns NULL when it fails.
TRY_PARSE(text AS type USING culture) -> type : PARSE that returns NULL when it fails.
TYPE_NAME(type_id) -> sysname : Data type name.
UNICODE(text) -> int : Unicode code of the first character.
UPPER(text) -> string : Upper case.
USER_NAME(id) -> nvarchar(128) : Database user name.
VAR(expression) -> float : Variance of a sample.
YEAR(date) -> int : Year number.
GETDATE() -> datetime : Current date and time.
GETUTCDATE() -> datetime : Current UTC date and time.
SYSDATETIME() -> datetime2(7) : Current date and time, more precise.
SYSUTCDATETIME() -> datetime2(7) : Current UTC date and time, more precise.
SYSDATETIMEOFFSET() -> datetimeoffset(7) : Current date and time with time zone offset.
NEWID() -> uniqueidentifier : New random GUID.
SCOPE_IDENTITY() -> numeric(38,0) : Last identity value inserted in this scope.
ROW_NUMBER() -> bigint : Row number; needs OVER (ORDER BY ...).
RANK() -> bigint : Rank with gaps; needs OVER (ORDER BY ...).
DENSE_RANK() -> bigint : Rank without gaps; needs OVER (ORDER BY ...).
ERROR_MESSAGE() -> nvarchar(4000) : Message of the error that started the CATCH block.
ERROR_NUMBER() -> int : Number of the error that started the CATCH block.
XACT_STATE() -> smallint : 1 = open transaction, -1 = can only be rolled back, 0 = none.");

        private static Dictionary<string, FunctionSignature> Parse(string lines)
        {
            var d = new Dictionary<string, FunctionSignature>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in lines.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                int open = line.IndexOf('('), arrow = line.IndexOf(" -> ", StringComparison.Ordinal), colon = line.IndexOf(" : ", arrow, StringComparison.Ordinal);
                string args = line.Substring(open + 1, line.LastIndexOf(')', arrow) - open - 1);
                d[line.Substring(0, open)] = new FunctionSignature
                {
                    Name = line.Substring(0, open), Returns = line.Substring(arrow + 4, colon - arrow - 4), Description = line.Substring(colon + 3),
                    Parameters = args.Length == 0 ? new List<string>() : args.Split(new[] { ", " }, StringSplitOptions.None).ToList()
                };
            }
            return d;
        }
    }
}
