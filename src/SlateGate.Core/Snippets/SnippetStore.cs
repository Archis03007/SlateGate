using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Settings;
using SlateGate.Core.Util;

namespace SlateGate.Core.Snippets
{
    public sealed class Snippet
    {
        public string Shortcut = "";
        public string Description = "";
        public string Body = "";
        public override string ToString() { return Shortcut + " - " + Description; }
    }

    public sealed class SnippetContext
    {
        public string Server = "";
        public string Database = "";
        public string User = "";
        public string SelectedText = "";
        public string Clipboard = "";
        public string Indent = "";
        public string NewLine = "\r\n";
    }

    public sealed class SnippetExpansion
    {
        public string Text;
        public int CaretOffset;   // offset inside Text where the caret should land
    }

    /// <summary>Snippets live in %APPDATA%\SlateGate\snippets.json. Placeholders: $CURSOR$ $DATE$ $TIME$ $DATETIME$ $USER$ $SERVER$ $DBNAME$ $SELECTEDTEXT$ $PASTE$ $GUID$.</summary>
    public sealed class SnippetStore
    {
        private readonly Dictionary<string, Snippet> _byShortcut = new Dictionary<string, Snippet>(StringComparer.OrdinalIgnoreCase);

        public static string FilePath { get { return Path.Combine(SlateGateSettings.Folder, "snippets.json"); } }

        public static SnippetStore Current { get; private set; } = new SnippetStore();

        public IList<Snippet> All { get { return _byShortcut.Values.OrderBy(s => s.Shortcut, StringComparer.OrdinalIgnoreCase).ToList(); } }

        public Snippet Find(string shortcut)
        {
            Snippet s;
            return shortcut != null && _byShortcut.TryGetValue(shortcut, out s) ? s : null;
        }

        public void Set(IEnumerable<Snippet> snippets)
        {
            _byShortcut.Clear();
            foreach (var s in snippets)
                if (!string.IsNullOrWhiteSpace(s.Shortcut)) _byShortcut[s.Shortcut.Trim()] = s;
        }

        public static SnippetStore Load()
        {
            var store = new SnippetStore();
            try
            {
                if (File.Exists(FilePath))
                {
                    var root = Json.ParseObject(File.ReadAllText(FilePath));
                    object arr;
                    var list = new List<Snippet>();
                    if (root.TryGetValue("snippets", out arr) && arr is List<object>)
                    {
                        foreach (var o in (List<object>)arr)
                        {
                            var d = o as Dictionary<string, object>;
                            if (d == null) continue;
                            list.Add(new Snippet { Shortcut = Json.Str(d, "shortcut", ""), Description = Json.Str(d, "description", ""), Body = Json.Str(d, "body", "") });
                        }
                    }
                    store.Set(list);
                }
                else
                {
                    store.Set(Defaults());
                    store.Save();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Could not read snippets, using defaults", ex);
                store.Set(Defaults());
            }
            Current = store;
            return store;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(SlateGateSettings.Folder);
                var list = new List<object>();
                foreach (var s in All)
                    list.Add(new Dictionary<string, object> { { "shortcut", s.Shortcut }, { "description", s.Description }, { "body", s.Body } });
                File.WriteAllText(FilePath, Json.Write(new Dictionary<string, object> { { "snippets", list } }));
            }
            catch (Exception ex)
            {
                Log.Error("Could not save snippets", ex);
            }
            Current = this;
        }

        public static SnippetExpansion Expand(Snippet snippet, SnippetContext ctx)
        {
            ctx = ctx ?? new SnippetContext();
            var now = DateTime.Now;
            string body = snippet.Body.Replace("\r\n", "\n").Replace("\r", "\n");
            body = body
                .Replace("$DATE$", now.ToString("yyyy-MM-dd"))
                .Replace("$TIME$", now.ToString("HH:mm:ss"))
                .Replace("$DATETIME$", now.ToString("yyyy-MM-dd HH:mm:ss"))
                .Replace("$USER$", ctx.User ?? "")
                .Replace("$SERVER$", ctx.Server ?? "")
                .Replace("$DBNAME$", ctx.Database ?? "")
                .Replace("$GUID$", Guid.NewGuid().ToString())
                .Replace("$SELECTEDTEXT$", (ctx.SelectedText ?? "").Replace("\r\n", "\n"))
                .Replace("$PASTE$", (ctx.Clipboard ?? "").Replace("\r\n", "\n"));
            // Keep the indentation of the line the snippet is expanded on.
            body = body.Replace("\n", "\n" + (ctx.Indent ?? ""));
            int caret = body.IndexOf("$CURSOR$", StringComparison.Ordinal);
            body = body.Replace("$CURSOR$", "");
            if (caret < 0) caret = body.Length;
            string nl = ctx.NewLine ?? "\r\n";
            if (nl != "\n")
            {
                int before = 0;
                for (int i = 0; i < caret && i < body.Length; i++) if (body[i] == '\n') before++;
                caret += before * (nl.Length - 1);
                body = body.Replace("\n", nl);
            }
            return new SnippetExpansion { Text = body, CaretOffset = caret };
        }

        private static Snippet S(string shortcut, string description, string body)
        {
            return new Snippet { Shortcut = shortcut, Description = description, Body = body };
        }

        public static List<Snippet> Defaults()
        {
            return new List<Snippet>
            {
                S("ssf", "SELECT * FROM", "SELECT * FROM $CURSOR$"),
                S("st100", "SELECT TOP 100 * FROM", "SELECT TOP 100 * FROM $CURSOR$"),
                S("st1000", "SELECT TOP 1000 * FROM", "SELECT TOP 1000 * FROM $CURSOR$"),
                S("scf", "SELECT COUNT(*) FROM", "SELECT COUNT(*) FROM $CURSOR$"),
                S("sd", "SELECT DISTINCT", "SELECT DISTINCT $CURSOR$\nFROM "),
                S("ij", "INNER JOIN", "INNER JOIN $CURSOR$"),
                S("lj", "LEFT JOIN", "LEFT JOIN $CURSOR$"),
                S("rj", "RIGHT JOIN", "RIGHT JOIN $CURSOR$"),
                S("fj", "FULL JOIN", "FULL JOIN $CURSOR$"),
                S("cj", "CROSS JOIN", "CROSS JOIN $CURSOR$"),
                S("ca", "CROSS APPLY", "CROSS APPLY $CURSOR$"),
                S("oa", "OUTER APPLY", "OUTER APPLY $CURSOR$"),
                S("gb", "GROUP BY", "GROUP BY $CURSOR$"),
                S("ob", "ORDER BY", "ORDER BY $CURSOR$"),
                S("wh", "WHERE", "WHERE $CURSOR$"),
                S("ii", "INSERT INTO ... VALUES", "INSERT INTO $CURSOR$ ()\nVALUES ()"),
                S("iis", "INSERT INTO ... SELECT", "INSERT INTO $CURSOR$ ()\nSELECT \nFROM "),
                S("upd", "UPDATE ... SET ... WHERE", "UPDATE $CURSOR$\nSET \nWHERE "),
                S("df", "DELETE FROM ... WHERE", "DELETE FROM $CURSOR$\nWHERE "),
                S("bt", "BEGIN TRANSACTION", "BEGIN TRANSACTION;\n$CURSOR$"),
                S("ct", "COMMIT TRANSACTION", "COMMIT TRANSACTION;"),
                S("rt", "ROLLBACK TRANSACTION", "ROLLBACK TRANSACTION;"),
                S("btc", "BEGIN TRY ... CATCH with transaction", "BEGIN TRY\n    BEGIN TRANSACTION;\n\n    $CURSOR$\n\n    COMMIT TRANSACTION;\nEND TRY\nBEGIN CATCH\n    IF @@TRANCOUNT > 0\n        ROLLBACK TRANSACTION;\n    THROW;\nEND CATCH;"),
                S("tc", "TRY ... CATCH", "BEGIN TRY\n    $CURSOR$\nEND TRY\nBEGIN CATCH\n    SELECT ERROR_NUMBER() AS ErrorNumber, ERROR_MESSAGE() AS ErrorMessage;\nEND CATCH;"),
                S("be", "BEGIN ... END", "BEGIN\n    $CURSOR$\nEND"),
                S("ifb", "IF ... BEGIN ... END", "IF $CURSOR$\nBEGIN\n    \nEND"),
                S("ife", "IF EXISTS", "IF EXISTS (SELECT 1 FROM $CURSOR$)\nBEGIN\n    \nEND"),
                S("wl", "WHILE loop", "WHILE $CURSOR$\nBEGIN\n    \nEND"),
                S("dv", "DECLARE variable", "DECLARE @$CURSOR$ INT = 0;"),
                S("dtt", "DECLARE table variable", "DECLARE @$CURSOR$ TABLE\n(\n    Id INT NOT NULL PRIMARY KEY\n);"),
                S("ctt", "CREATE temp table", "CREATE TABLE #$CURSOR$\n(\n    Id INT NOT NULL PRIMARY KEY\n);"),
                S("dtemp", "Drop temp table if exists", "DROP TABLE IF EXISTS #$CURSOR$;"),
                S("ct2", "CREATE TABLE", "CREATE TABLE dbo.$CURSOR$\n(\n    Id INT IDENTITY(1, 1) NOT NULL,\n    CreatedAt DATETIME2 NOT NULL DEFAULT SYSDATETIME(),\n    CONSTRAINT PK_ PRIMARY KEY CLUSTERED (Id)\n);"),
                S("cp", "CREATE PROCEDURE", "CREATE OR ALTER PROCEDURE dbo.$CURSOR$\n    @Param INT\nAS\nBEGIN\n    SET NOCOUNT ON;\n\n    \nEND;\nGO"),
                S("cfn", "CREATE scalar FUNCTION", "CREATE OR ALTER FUNCTION dbo.$CURSOR$ (@Param INT)\nRETURNS INT\nAS\nBEGIN\n    RETURN @Param;\nEND;\nGO"),
                S("cv", "CREATE VIEW", "CREATE OR ALTER VIEW dbo.$CURSOR$\nAS\nSELECT \nFROM ;\nGO"),
                S("ci", "CREATE INDEX", "CREATE NONCLUSTERED INDEX IX_$CURSOR$ ON dbo. ();"),
                S("cte", "Common table expression", "WITH cte AS\n(\n    SELECT $CURSOR$\n    FROM \n)\nSELECT *\nFROM cte;"),
                S("cs", "CASE expression", "CASE\n    WHEN $CURSOR$ THEN \n    ELSE \nEND"),
                S("rn", "ROW_NUMBER()", "ROW_NUMBER() OVER (PARTITION BY $CURSOR$ ORDER BY ) AS rn"),
                S("cur", "Cursor loop", "DECLARE @Id INT;\nDECLARE c CURSOR LOCAL FAST_FORWARD FOR\n    SELECT $CURSOR$;\nOPEN c;\nFETCH NEXT FROM c INTO @Id;\nWHILE @@FETCH_STATUS = 0\nBEGIN\n    \n    FETCH NEXT FROM c INTO @Id;\nEND;\nCLOSE c;\nDEALLOCATE c;"),
                S("sno", "SET NOCOUNT ON", "SET NOCOUNT ON;"),
                S("nl", "WITH (NOLOCK)", "WITH (NOLOCK)"),
                S("hdr", "Comment header", "/*\n    Author : $USER$\n    Date   : $DATE$\n    Purpose: $CURSOR$\n*/"),
                S("sp", "sp_helptext", "EXEC sp_helptext '$CURSOR$';"),
                S("who", "Active requests", "SELECT r.session_id, r.status, r.command, r.blocking_session_id, r.wait_type, r.total_elapsed_time, t.text\nFROM sys.dm_exec_requests AS r\nCROSS APPLY sys.dm_exec_sql_text(r.sql_handle) AS t\nWHERE r.session_id <> @@SPID;"),
                S("fk", "Find foreign keys for a table", "SELECT fk.name, OBJECT_NAME(fk.parent_object_id) AS child_table, OBJECT_NAME(fk.referenced_object_id) AS parent_table\nFROM sys.foreign_keys AS fk\nWHERE fk.referenced_object_id = OBJECT_ID('$CURSOR$') OR fk.parent_object_id = OBJECT_ID('');"),
                S("fcol", "Find column by name", "SELECT s.name AS schema_name, o.name AS object_name, c.name AS column_name\nFROM sys.columns AS c\nINNER JOIN sys.objects AS o ON o.object_id = c.object_id\nINNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id\nWHERE c.name LIKE '%$CURSOR$%';")
            };
        }
    }
}
