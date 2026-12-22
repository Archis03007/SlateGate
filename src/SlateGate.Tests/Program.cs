using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using SlateGate.Core.Analysis;
using SlateGate.Core.Completion;
using SlateGate.Core.Help;
using SlateGate.Core.Settings;
using SlateGate.Core.Snippets;
using SlateGate.Core.Updates;

namespace SlateGate.Tests
{
    /// <summary>
    /// Dependency-free tests for SlateGate.Core. In the SQL below | marks the caret.
    /// SlateGate.Tests.exe --sql "connection string" also runs the schema loader against a real server,
    /// in a database that it creates and drops again.
    /// </summary>
    internal static class Program
    {
        private static int _failed, _passed;
        private static readonly SlateGateSettings Settings = new SlateGateSettings();
        private static readonly DatabaseMetadata Md = Sample();

        private static int Main(string[] args)
        {
            SlateGate.Core.Diagnostics.Log.Directory = Path.Combine(Path.GetTempPath(), "SlateGate.Tests");
            var tests = typeof(Program).GetMethods(System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
                .Where(m => m.Name.StartsWith("Test_"));
            foreach (var t in tests) Run(t.Name, () => t.Invoke(null, null));
            int sql = Array.IndexOf(args, "--sql");
            if (sql >= 0) Run("Sql", () => SqlTest(args[sql + 1]));
            Console.WriteLine(_failed == 0 ? "All " + _passed + " checks passed." : _failed + " failed, " + _passed + " passed.");
            return _failed == 0 ? 0 : 1;
        }

        private static string _name;

        private static void Run(string name, Action a)
        {
            _name = name;
            try { a(); }
            catch (Exception ex) { _failed++; Console.WriteLine("FAIL " + name + ": " + (ex.InnerException ?? ex)); }
        }

        private static void Is(bool ok, string what)
        {
            if (ok) { _passed++; return; }
            _failed++;
            Console.WriteLine("FAIL " + _name + ": " + what);
        }

        private static void Equal(string expected, string actual, string what)
        {
            Is(expected == actual, what + "\n   expected: " + expected + "\n   actual:   " + actual);
        }

        // ------------------------------------------------------------ sample schema

        private static DbObject Table(DatabaseMetadata md, string schema, string name, string columns, DbObjectType type = DbObjectType.Table)
        {
            var o = new DbObject { Schema = schema, Name = name, Type = type };
            foreach (var c in columns.Split(';'))
            {
                var p = c.Trim().Split(' ');
                o.Columns.Add(new DbColumn { Name = p[0], DataType = p[1], IsPrimaryKey = p.Contains("pk"), IsIdentity = p.Contains("identity"), IsComputed = p.Contains("computed") });
            }
            md.Objects.Add(o);
            return o;
        }

        private static void Fk(DatabaseMetadata md, string from, string column, string to, string key)
        {
            var fk = new ForeignKey { Name = "FK_" + from + "_" + to, FromSchema = "dbo", FromTable = from, ToSchema = "dbo", ToTable = to };
            fk.Columns.Add(new KeyValuePair<string, string>(column, key));
            md.ForeignKeys.Add(fk);
        }

        private static DatabaseMetadata Sample()
        {
            var md = new DatabaseMetadata { Server = "s", Database = "Shop" };
            md.Schemas.AddRange(new[] { "dbo", "sales" });
            md.Databases.AddRange(new[] { "Shop", "Archive" });
            Table(md, "dbo", "Customers", "Id int pk identity; Name nvarchar(50); City nvarchar(50); IsActive bit");
            var orders = Table(md, "dbo", "Orders", "Id int pk identity; CustomerId int; OrderDate datetime; Status varchar(10); Total decimal(10,2); Doubled decimal(10,2) computed");
            orders.Column("Status").AllowedValues = new List<string> { "'New'", "'Paid'" };
            Table(md, "dbo", "OrderLines", "Id int pk identity; OrderId int; ProductId int; Qty int");
            Table(md, "dbo", "Products", "Id int pk; Title nvarchar(100)");
            Table(md, "dbo", "Regions", "RegionCode char(2) pk; RegionName nvarchar(50)");
            Table(md, "dbo", "Shops", "ShopId int pk; RegionCode char(2)");
            Table(md, "dbo", "Audit", "AuditId int pk; Who nvarchar(50); What nvarchar(50)");
            Fk(md, "Orders", "CustomerId", "Customers", "Id");
            Fk(md, "OrderLines", "OrderId", "Orders", "Id");
            Fk(md, "OrderLines", "ProductId", "Products", "Id");
            md.Objects.Add(new DbObject { Schema = "dbo", Name = "Cust", Type = DbObjectType.Synonym, SynonymFor = "[dbo].[Customers]" });
            var proc = new DbObject { Schema = "dbo", Name = "GetOrders", Type = DbObjectType.Procedure };
            proc.Parameters.Add(new DbParameter { Name = "@CustomerId", DataType = "int" });
            proc.Parameters.Add(new DbParameter { Name = "@From", DataType = "date" });
            proc.Parameters.Add(new DbParameter { Name = "@Count", DataType = "int", IsOutput = true });
            md.Objects.Add(proc);
            var fn = new DbObject { Schema = "dbo", Name = "fnTax", Type = DbObjectType.ScalarFunction, ReturnType = "decimal(10,2)" };
            fn.Parameters.Add(new DbParameter { Name = "@Amount", DataType = "decimal(10,2)" });
            fn.Parameters.Add(new DbParameter { Name = "@Rate", DataType = "float" });
            md.Objects.Add(fn);
            md.BuildIndex();

            var archive = new DatabaseMetadata { Server = "s", Database = "Archive" };
            archive.Schemas.AddRange(new[] { "dbo", "old" });
            archive.Databases.AddRange(md.Databases);
            Table(archive, "dbo", "OldOrders", "OldId int pk; OldTotal money");
            archive.BuildIndex();
            md.OtherDatabase = n => string.Equals(n, "Archive", StringComparison.OrdinalIgnoreCase) ? archive : null;
            return md;
        }

        // ------------------------------------------------------------ helpers

        private static CompletionResult Complete(string sql, UsageStore usage = null)
        {
            int caret = sql.IndexOf('|');
            return CompletionEngine.Complete(new CompletionRequest { Text = sql.Remove(caret, 1), Caret = caret, Metadata = Md, Snippets = new List<Snippet>(), Settings = Settings, Usage = usage });
        }

        private static List<CompletionItem> Ranked(string sql, UsageStore usage = null)
        {
            var r = Complete(sql, usage);
            return r == null ? new List<CompletionItem>() : Matcher.Rank(r.Items, i => i, r.Prefix, true).Select(x => x.Key).ToList();
        }

        /// <summary>The script after accepting the item, with | at the caret.</summary>
        private static string Accept(string sql, Func<CompletionItem, bool> which)
        {
            var r = Complete(sql);
            var i = r.Items.FirstOrDefault(which);
            if (i == null) return "(no such item)";
            string text = sql.Remove(sql.IndexOf('|'), 1);
            string done = text.Remove(r.ReplaceStart, r.ReplaceLength).Insert(r.ReplaceStart, i.Insert);
            return done.Insert(r.ReplaceStart + i.Insert.Length - i.CaretBack, "|");
        }

        private static bool Has(string sql, string display) { return Ranked(sql).Any(i => i.Display == display); }
        private static string Lint(string sql) { return string.Join(" / ", Linter.Check(sql, Md).Select(i => sql.Substring(i.Start, i.Length))); }

        // ------------------------------------------------------------ tests

        private static void Test_Basics()
        {
            Is(Has("SELECT o.| FROM dbo.Orders o", "CustomerId"), "alias columns");
            Is(Has("SELECT * FROM |", "dbo.Orders"), "tables after FROM");
            Is(Has("SELECT c.| FROM dbo.Cust c", "City"), "columns behind a synonym");
            Is(Complete("SELECT '|' FROM dbo.Orders") == null, "nothing inside strings");
            Equal("SELECT * FROM dbo.Orders AS o|", Accept("SELECT * FROM |", i => i.Display == "dbo.Orders"), "auto alias");
            Is(Has("SELECT 1\nSELECT o.| FROM Orders o\nSELECT x.Name FROM Customers x", "Total"), "statement in the middle");
            Is(!Has("SELECT 1\nSELECT | FROM Orders o\nSELECT x.Name FROM Customers x", "City"), "other statements stay out");
        }

        private static void Test_ProcedureParameters()
        {
            Equal("EXEC dbo.GetOrders @CustomerId = |, @From = , @Count =  OUTPUT", Accept("EXEC dbo.GetOrders |", i => i.Display.StartsWith("All parameters")), "all parameters");
            var second = Ranked("EXEC dbo.GetOrders @CustomerId = 1, |");
            Is(second.Any(i => i.Display == "@From") && second.All(i => i.Display != "@CustomerId"), "used parameters are left out");
            Is(Has("EXEC @r = GetOrders |", "@From"), "with a return value");
            Equal("@d", Ranked("DECLARE @a int, @d datetime; EXEC dbo.GetOrders @From = |").First(i => i.Kind == ItemKind.Variable).Display, "variable of the right type first");
            Is(Complete("EXEC dbo.GetOrders |").HasContextItems, "opens after a space");
            Is(Has("EXEC dbo.GetOrders\n|", "@From"), "on the next line");
        }

        private static void Test_GroupByOrderBy()
        {
            Equal("SELECT c.City, YEAR(o.OrderDate) AS y, SUM(o.Total) t FROM Orders o GROUP BY c.City, YEAR(o.OrderDate)|",
                Accept("SELECT c.City, YEAR(o.OrderDate) AS y, SUM(o.Total) t FROM Orders o GROUP BY |", i => i.Kind == ItemKind.Autofill), "GROUP BY");
            Equal("SELECT TOP (5) a = Status, 1, COUNT(*) FROM Orders GROUP BY Status|", Accept("SELECT TOP (5) a = Status, 1, COUNT(*) FROM Orders GROUP BY |", i => i.Kind == ItemKind.Autofill), "alias = column, constants skipped");
            Is(!Complete("SELECT COUNT(*) FROM Orders GROUP BY |").HasContextItems, "nothing to group");
            Is(Has("SELECT SUM(Total) AS Revenue FROM Orders ORDER BY |", "Revenue"), "ORDER BY offers select aliases");
            Is(!Complete("SELECT Id, ROW_NUMBER() OVER (PARTITION BY |) FROM Orders").HasContextItems, "PARTITION BY is not GROUP BY");
        }

        private static void Test_Insert()
        {
            Equal("INSERT INTO dbo.Orders (CustomerId, OrderDate, Status, Total)\r\nVALUES (<CustomerId, int, >, <OrderDate, datetime, >, <Status, varchar(10), >, <Total, decimal(10,2), >)|",
                Accept("INSERT INTO dbo.Orders |", i => i.FilterText == "values"), "identity and computed left out");
            Equal("INSERT INTO dbo.Products (Id, Title|)", Accept("INSERT INTO dbo.Products (|)", i => i.Kind == ItemKind.Autofill), "column list, bracket already closed");
            Is(Has("INSERT INTO dbo.Products (Id, |)", "Title"), "columns one by one");
            Is(!Complete("SELECT Id INTO #x |").HasContextItems, "not for SELECT INTO");
        }

        private static void Test_Signatures()
        {
            FunctionCall call;
            var s = SignatureHelp.Find("SELECT DATEADD(day, 1, ", 23, Md, out call);
            Is(s != null && s.Name == "DATEADD" && call.Argument == 2 && s.Parameters.Count == 3, "built-in, third argument");
            s = SignatureHelp.Find("SELECT dbo.fnTax(ISNULL(a, 0), ", 31, Md, out call);
            Is(s != null && s.Name == "dbo.fnTax" && call.Argument == 1, "own function, nested call before");
            Is(SignatureHelp.Find("SELECT COUNT(*) ", 16, Md, out call) == null, "outside the brackets");
            Is(SignatureHelp.BuiltIn.Count > 100 && SignatureHelp.BuiltIn["ISNULL"].Parameters.Count == 2, "table parsed");
            Equal("day", Ranked("SELECT DATEADD(|)").First().Display, "date parts");
        }

        private static void Test_OtherDatabase()
        {
            var items = Ranked("SELECT * FROM Archive.dbo.|");
            Is(items.Any(i => i.Display == "OldOrders") && items.All(i => i.Display != "Orders"), "objects of the other database, not this one");
            Is(Has("SELECT * FROM Archive.|", "old"), "schemas of the other database");
            Is(Has("SELECT a.| FROM Archive.dbo.OldOrders a", "OldTotal"), "columns of the other database");
            Is(Ranked("SELECT * FROM Srv.Archive.dbo.|").Count == 0, "linked servers offer nothing");
            Is(Has("SELECT * FROM Shop.dbo.|", "Orders"), "this database by name");
        }

        private static void Test_Joins()
        {
            Is(Has("SELECT * FROM Orders o JOIN |", "dbo.Customers AS c ON c.Id = o.CustomerId"), "foreign key");
            Is(Has("SELECT * FROM Shops s JOIN |", "dbo.Regions AS r ON r.RegionCode = s.RegionCode"), "same column name");
            Equal("SELECT * FROM Orders o LEFT JOIN dbo.OrderLines AS ol ON ol.OrderId = o.Id LEFT JOIN dbo.Products AS p ON p.Id = ol.ProductId|",
                Accept("SELECT * FROM Orders o LEFT JOIN |", i => i.Display.StartsWith("dbo.Products  (through")), "two steps");
            Is(!Ranked("SELECT * FROM Orders o CROSS JOIN |").Any(i => i.Kind == ItemKind.Join), "no condition for CROSS JOIN");
            Is(Has("SELECT * FROM Orders o JOIN Customers c ON |", "c.Id = o.CustomerId"), "ON");

            var learner = new JoinLearner(Md);
            learner.Add("dbo.vAudit", "CREATE VIEW dbo.vAudit AS SELECT 1 AS x FROM dbo.Audit a INNER JOIN dbo.Customers c ON a.Who = c.Name AND a.What = c.City WHERE c.Id = a.AuditId");
            learner.Add("dbo.p", "CREATE PROC dbo.p AS SELECT 1 FROM Audit x LEFT JOIN Customers y ON (y.Name = x.Who AND y.City = x.What)");
            var learned = learner.Result();
            Is(learned.Count == 1 && learned[0].Columns.Count == 2, "learned once from two modules: " + learned.Count);
            Md.LearnedJoins = learned;
            Is(Has("SELECT * FROM Audit a JOIN |", "dbo.Customers AS c ON c.Name = a.Who AND c.City = a.What"), "learned join offered");
            Settings.SmartJoins = false;
            Is(!Ranked("SELECT * FROM Audit a JOIN |").Any(i => i.Kind == ItemKind.Join), "can be turned off");
            Settings.SmartJoins = true;
            Md.LearnedJoins = new List<ForeignKey>();
        }

        private static void Test_BeforeFrom()
        {
            Equal("SELECT CustomerId|\r\nFROM dbo.Orders AS o", Accept("SELECT Cust|", i => i.FilterText == "CustomerId"), "adds FROM");
            Is(!Ranked("SELECT Cust| FROM Products p").Any(i => i.Insert.Contains("FROM")), "not when FROM exists");
            Is(!Ranked("SELECT SUM(Tot|").Any(i => i.Insert.Contains("FROM")), "not inside brackets");
        }

        private static void Test_Values()
        {
            Equal("'New'", Ranked("SELECT * FROM Orders o WHERE o.Status = |").First().Display, "CHECK values first");
            Is(Has("SELECT * FROM Orders WHERE Status IN ('New', |)", "'Paid'"), "in an IN list");
            Is(Has("UPDATE Customers SET IsActive = |", "1  (true)"), "bit");
            Equal("o.CustomerId", Ranked("SELECT * FROM Orders o JOIN Audit a ON a.AuditId = |").First(i => i.Kind == ItemKind.Column && i.Insert.StartsWith("o.")).Display, "same type first");
            string column; List<string> values;
            Is(MetadataLoader.ParseCheck("([Status]='B' OR [Status]='A')", out column, out values) && column == "Status" && string.Join("", values) == "'A''B'", "CHECK with a list");
            Is(MetadataLoader.ParseCheck("([Kind]=(2) OR [Kind]=(1))", out column, out values) && string.Join(",", values) == "1,2", "CHECK with numbers");
            Is(!MetadataLoader.ParseCheck("([Total]>(0))", out column, out values), "other CHECKs ignored");
        }

        private static void Test_Matching()
        {
            Equal("dbo.Customers", Ranked("SELECT * FROM custmer|").First().Display, "missing letter");
            Is(Matcher.ScoreWithTypos("Orders", "odrers") > 0, "swapped letters");
            Is(Matcher.ScoreWithTypos("Products", "customer") == 0, "different word");
            Is(Matcher.Rank(new[] { new CompletionItem { FilterText = "Customers", Display = "x" } }, i => i, "custmer", false).Count == 0, "can be turned off");
            var usage = new UsageStore(null);
            var before = Ranked("SELECT * FROM O|", usage).Take(2).Select(i => i.Display).ToList();
            for (int k = 0; k < 5; k++) usage.Record(new CompletionItem { Kind = ItemKind.Table, FilterText = "OrderLines" });
            Is(before[0] == "dbo.Orders" && Ranked("SELECT * FROM O|", usage)[0].Display == "dbo.OrderLines", "used items move up");
            string file = Path.GetTempFileName();
            var a = new UsageStore(file);
            a.Record(new CompletionItem { Kind = ItemKind.Table, FilterText = "T1" });
            a.Record(new CompletionItem { Kind = ItemKind.Value, FilterText = "secret" });
            a.Flush();
            Is(new UsageStore(file).Boost(new CompletionItem { Kind = ItemKind.Table, FilterText = "T1" }) > 0, "saved and read again");
            Is(!File.ReadAllText(file).Contains("secret"), "values are never stored");
            File.Delete(file);
        }

        private static void Test_LocalTables()
        {
            Is(Has("SELECT o.Id, Total AS Amount INTO #t FROM Orders o\nSELECT t.| FROM #t t", "Amount"), "SELECT INTO");
            Is(Has("SELECT * INTO #t FROM Orders\nSELECT t.| FROM #t t", "CustomerId"), "SELECT * INTO");
            Is(Has("WITH c (Nr, Label) AS (SELECT Id, Name FROM Customers) SELECT c.| FROM c", "Label"), "CTE with a column list");
            Is(Has("WITH c AS (SELECT * FROM Customers), d AS (SELECT * FROM c) SELECT d.| FROM d", "City"), "star through two CTEs");
            Is(Has("SELECT x.| FROM (SELECT o.*, 1 AS One FROM Orders o) x", "Status"), "star in a derived table");
            Is(Has("CREATE TRIGGER tr ON dbo.Orders AFTER UPDATE AS SELECT i.| FROM inserted i", "Status"), "inserted in a trigger");
            Is(Has("UPDATE o SET Total = 1 OUTPUT deleted.| FROM Orders o", "Status"), "OUTPUT deleted, through the alias");
            Is(Has("INSERT INTO Products (Id) OUTPUT inserted.| VALUES (1)", "Title"), "OUTPUT inserted");
            Is(Has("DELETE FROM Orders OUTPUT |", "deleted"), "OUTPUT offers deleted");
            Is(Has("CREATE TABLE #a (X int, Y int); SELECT a.| FROM #a a", "Y"), "CREATE TABLE #");
        }

        private static void Test_Hover()
        {
            Func<string, string> card = sql =>
            {
                int p = sql.IndexOf('|');
                var s = Symbols.Find(sql.Remove(p, 1), p, Md);
                List<string> lines;
                return s == null ? "" : Symbols.Describe(s, out lines) + " # " + string.Join(" # ", lines);
            };
            string c = card("SELECT o.Custom|erId FROM Orders o");
            Is(c.Contains("dbo.Orders.CustomerId  int") && c.Contains("Foreign key to dbo.Customers.Id"), "column: " + c);
            Is(card("SELECT o|.Id FROM Orders o").StartsWith("o = Table Shop.dbo.Orders"), "alias: " + card("SELECT o|.Id FROM Orders o"));
            Is(card("SELECT * FROM dbo.Ord|ers").StartsWith("Table Shop.dbo.Orders"), "table");
            Is(card("EXEC dbo.GetOrd|ers").Contains("@From  date"), "procedure");
            Is(card("DECLARE @x decimal(9,2); SELECT @|x").Contains("decimal(9,2)"), "variable");
            Is(card("SELECT DATE|ADD(day, 1, x)").Contains("datepart"), "function");
            Is(card("SEL|ECT 1") == "", "keyword");
            Is(card("SELECT 'Ord|ers' FROM Orders") == "", "string");
        }

        private static void Test_Definition()
        {
            string sql = "DECLARE @x int; WITH c AS (SELECT 1 a) SELECT y.a, @x FROM c y";
            Is(Symbols.Find(sql, sql.IndexOf("y.a"), Md).DeclaredAt == sql.LastIndexOf('y'), "alias");
            Is(Symbols.Find(sql, sql.IndexOf("c y"), Md).DeclaredAt == sql.IndexOf("c AS"), "CTE");
            Is(Symbols.Find(sql, sql.IndexOf("@x FROM"), Md).DeclaredAt == 8, "variable");
            string script = Symbols.TableScript(Md.Find("dbo", "Orders"));
            Is(script.Contains("CustomerId int NOT NULL") && script.Contains("REFERENCES dbo.Customers (Id)"), "table script");
        }

        private static void Test_Warnings()
        {
            Equal("DELETE FROM dbo.Orders", Lint("DELETE FROM dbo.Orders"), "DELETE without WHERE");
            Equal("UPDATE Orders", Lint("UPDATE Orders SET Total = 0\nSELECT 1"), "UPDATE without WHERE, next statement");
            Equal("DELETE o", Lint("DELETE o FROM Orders o"), "DELETE alias");
            Equal("UPDATE x", Lint("WITH x AS (SELECT * FROM Orders WHERE Id = 1) UPDATE x SET Total = 0"), "WHERE inside the CTE does not count");
            foreach (var ok in new[]
            {
                "DELETE FROM Orders WHERE Id = 1", "UPDATE o SET Total = 1 FROM Orders o JOIN Customers c ON c.Id = o.CustomerId", "DELETE FROM #t", "DELETE @t", "UPDATE STATISTICS dbo.Orders",
                "CREATE TRIGGER t ON Orders AFTER UPDATE, DELETE AS IF UPDATE(Total) SELECT 1", "CREATE TABLE t (a int REFERENCES x (a) ON DELETE CASCADE ON UPDATE CASCADE)", "GRANT SELECT, UPDATE ON dbo.Orders TO x",
                "MERGE Orders t USING Customers s ON t.Id = s.Id WHEN MATCHED THEN UPDATE SET Total = 1 WHEN NOT MATCHED BY SOURCE THEN DELETE;",
                "UPDATE Orders SET Status = NULL WHERE Id = 1", "DECLARE @a int = NULL", "SET @a = NULL", "EXEC dbo.GetOrders @From = NULL", "SELECT x = NULL FROM Orders", "CREATE PROC p @a int = NULL AS SELECT 1",
                "SELECT CASE WHEN Id IS NULL THEN 1 END FROM Orders", "SELECT * FROM Orders o CROSS JOIN Customers c", "SELECT * FROM Orders o JOIN Customers c JOIN Products p ON p.Id = c.Id ON o.Id = c.Id",
                "SELECT o.Id FROM dbo.Orders o", "SELECT dbo.Orders.Id FROM dbo.Orders", "SELECT dbo.fnTax(1, 2) FROM Orders dbo", "SELECT z.Foo FROM #t z", "SELECT x.Nope FROM (SELECT 1 Nope) x",
                "ALTER TABLE Orders ADD Extra int\nGO\nSELECT o.Extra FROM Orders o", "SELECT o.Id FROM Orders o UNION SELECT o.Name FROM Customers o", "SELECT * FROM Orders o WHERE EXISTS (SELECT 1 FROM Customers c WHERE c.Id = o.CustomerId)",
                "SELECT Archive.dbo.OldOrders.OldId FROM Archive.dbo.OldOrders", "DECLARE c CURSOR FOR SELECT Id FROM Orders FOR UPDATE", "SELECT * FROM Orders o LEFT JOIN Customers c ON o.CustomerId = c.Id WHERE c.Id IS NULL"
            }) Equal("", Lint(ok), "no false alarm: " + ok);
            Equal("= NULL", Lint("SELECT * FROM Orders WHERE Status = NULL"), "= NULL");
            Equal("<> NULL", Lint("SELECT * FROM Orders WHERE (Id = 1 AND Status <> NULL)"), "<> NULL");
            Equal("= NULL", Lint("IF @a = NULL SELECT 1"), "IF = NULL");
            Equal("Nope", Lint("SELECT o.Nope, o.Id FROM Orders o"), "unknown column");
            Equal("Nope", Lint("SELECT 1 FROM Customers c WHERE EXISTS (SELECT 1 FROM Orders o WHERE o.CustomerId = c.Nope)"), "unknown outer column");
            Equal("JOIN Customers", Lint("SELECT * FROM Orders o JOIN Customers c WHERE o.Id = 1"), "JOIN without ON");
            Equal("o.Id = o.Id", Lint("SELECT * FROM Orders o JOIN Customers c ON o.Id = o.Id"), "same column on both sides");
            string typing = "SELECT * FROM Orders o JOIN Customers c";
            Is(Linter.Check(typing, Md, typing.Length).Count == 0, "quiet while the join is being typed");
        }

        private static void Test_Rename()
        {
            Func<string, string, string> rename = (sql, to) =>
            {
                int p = sql.IndexOf('|');
                string text = sql.Remove(p, 1);
                var r = AliasRenamer.Find(text, p);
                if (r.Error != null) return "error";
                if (r.Check(to) != null) return r.Check(to);
                foreach (var s in r.Spans.OrderByDescending(s => s.Key)) text = text.Remove(s.Key, s.Value).Insert(s.Key, to);
                return text;
            };
            Equal("SELECT ord.Id, c.Name FROM Orders ord JOIN Customers c ON c.Id = ord.CustomerId", rename("SELECT o|.Id, c.Name FROM Orders o JOIN Customers c ON c.Id = o.CustomerId", "ord"), "all uses");
            Equal("UPDATE x SET Total = 1 FROM Orders x WHERE x.Id = 1", rename("UPDATE o SET Total = 1 FROM Orders |o WHERE o.Id = 1", "x"), "UPDATE target, from the declaration");
            Equal("SELECT a.Id FROM Orders a WHERE EXISTS (SELECT 1 FROM Customers o WHERE o.Id = 1) AND a.Id = 2",
                rename("SELECT o|.Id FROM Orders o WHERE EXISTS (SELECT 1 FROM Customers o WHERE o.Id = 1) AND o.Id = 2", "a"), "inner table with the same alias is left alone");
            Is(rename("SELECT o|.Id FROM Orders o JOIN Customers c ON 1 = 1", "c").Contains("already used"), "taken name");
            Equal("error", rename("SELECT Id| FROM Orders o", "x"), "not an alias");
            Equal("SELECT o.Id FROM Orders o; SELECT z.Id FROM Orders z", rename("SELECT o.Id FROM Orders o; SELECT |o.Id FROM Orders o", "z"), "only this statement");
        }

        private static void Test_MultiCursor()
        {
            // | marks the cursor; the result shows each selection in <>, and < > with nothing in it is a plain cursor.
            Func<string, IEnumerable<TextRange>, string> mark = (text, ranges) =>
            {
                foreach (var r in ranges.OrderByDescending(r => r.Start)) text = text.Insert(r.End, ">").Insert(r.Start, "<");
                return text;
            };
            Func<string, Func<string, int, IEnumerable<TextRange>>, string> at = (sql, f) => { int p = sql.IndexOf('|'); string t = sql.Remove(p, 1); return mark(t, f(t, p)); };
            Func<string, string> all = sql => at(sql, (t, p) => MultiCursor.Occurrences(t, new TextRange(p, 0)));
            Func<string, string> here = sql => at(sql, (t, p) => MultiCursor.InStatement(t, new TextRange(p, 0)));
            Func<string, string> items = sql => at(sql, (t, p) => { int c; return MultiCursor.ListItems(t, p, out c); });
            Func<string, string> column = sql => at(sql, (t, p) => MultiCursor.SameColumnInRows(t, p));

            Equal("SELECT <Id>, OrderId, [<Id>] FROM x -- Id\nWHERE a = 'Id' AND <id> = 1", all("SELECT I|d, OrderId, [Id] FROM x -- Id\nWHERE a = 'Id' AND id = 1"), "whole names in code only");
            Equal("SELECT <Id> FROM a WHERE <Id> = 1; SELECT Id FROM b", here("SELECT Id| FROM a WHERE Id = 1; SELECT Id FROM b"), "this statement");
            Equal("SELECT <o>.o FROM Orders <o> WHERE EXISTS (SELECT 1 FROM Customers o WHERE o.Id = 1)", here("SELECT |o.o FROM Orders o WHERE EXISTS (SELECT 1 FROM Customers o WHERE o.Id = 1)"), "an alias, not a column or inner alias");
            Equal("SET <@a> = <@a> + @ab", all("SET @a| = @a + @ab"), "variables");
            string plain = "x = 'ab-ab' -- ab-";
            Equal("x = '<ab->ab' -- <ab->", mark(plain, MultiCursor.Occurrences(plain, new TextRange(5, 3))), "other selections are plain text");

            var occ = MultiCursor.Occurrences("a b a b a", new TextRange(4, 1));
            var chosen = new List<TextRange> { new TextRange(4, 1) };
            var next = MultiCursor.Next(occ, chosen, 5);
            Is(next.Value.Start == 8, "next one below");
            chosen.Add(next.Value);
            Is(MultiCursor.Next(occ, chosen, 9).Value.Start == 0, "continues at the top");
            chosen.Add(new TextRange(0, 1));
            Is(MultiCursor.Next(occ, chosen, 1) == null, "stops when all are selected");

            Equal("SELECT TOP (5) <a.Id>, <SUM(x, y) AS s>, <b> FROM t, u", items("SELECT TOP (5) a.Id, SUM(x, y) AS s, b| FROM t, u"), "SELECT list");
            Equal("SELECT a, COALESCE(<b>, <c>) FROM t", items("SELECT a, COALESCE(b|, c) FROM t"), "function arguments");
            Equal("SELECT <a>, <MAX(b)> FROM t", items("SELECT a, MAX(b|) FROM t"), "one argument: the list around it");
            Equal("UPDATE t SET <a = 1>, <b = 2> WHERE c = 3", items("UPDATE t SET a = |1, b = 2 WHERE c = 3"), "SET");
            Equal("SELECT 1 FROM t WHERE x IN (<1>, <2>, <3>)", items("SELECT 1 FROM t WHERE x IN (1, 2|, 3)"), "IN");
            Equal("INSERT INTO t (<a>, <b>) VALUES (1, 2)", items("INSERT INTO t (a, |b) VALUES (1, 2)"), "INSERT columns");
            Equal("SELECT x FROM t GROUP BY <a>, <b> ORDER BY c, d", items("SELECT x FROM t GROUP BY a, b| ORDER BY c, d"), "GROUP BY");
            Equal("SELECT a, b FROM t WHERE c = 1", items("SELECT a, b FROM t WHERE c| = 1"), "no list here");
            Equal("INSERT INTO t VALUES (1, <'a'>), (2, <f(3, 4)>), (3, <>)", column("INSERT INTO t VALUES (1, 'a'|), (2, f(3, 4)), (3, )"), "same column in every row");
            Equal("INSERT INTO t VALUES (1, 2)", column("INSERT INTO t VALUES (1|, 2)"), "one row only");

            // The case from a real script: names with a different number of parts must stay in step.
            string l1 = "SELECT * FROM mstr.head_count_requisition AS hcr", l2 = "SELECT * FROM mstr.head_count_requisition_history AS hcrh", two = l1 + "\r\n" + l2;
            var grow = new List<KeyValuePair<int, int>> { new KeyValuePair<int, int>(14, 14), new KeyValuePair<int, int>(l1.Length + 16, l1.Length + 16) };
            Func<string> shown = () => string.Join(" | ", grow.Select(g => two.Substring(Math.Min(g.Key, g.Value), Math.Abs(g.Value - g.Key))));
            var steps = new[] { "mstr | mstr", "mstr.head_count_requisition | mstr.head_count_requisition_history", "mstr.head_count_requisition AS | mstr.head_count_requisition_history AS",
                "mstr.head_count_requisition AS hcr | mstr.head_count_requisition_history AS hcrh" };
            foreach (string step in steps) { grow = MultiCursor.Extend(two, grow, true); Equal(step, shown(), "grow right"); }
            grow = MultiCursor.Extend(two, grow, true);
            Equal(steps[3], shown(), "stays on its line");
            for (int i = 2; i >= 0; i--) { grow = MultiCursor.Extend(two, grow, false); Equal(steps[i], shown(), "left undoes right"); }
            grow = MultiCursor.Extend(two, grow, false);
            Equal(" | ", shown(), "back to plain cursors");
            grow = MultiCursor.Extend(two, grow, false);
            Equal("FROM  | FROM ", shown(), "then grows to the left");
            grow = MultiCursor.Extend(two, grow, true);
            Equal(" | ", shown(), "right undoes left");
            Func<string, int, bool, string> one = (sql, p, right) => { var g = MultiCursor.Extend(sql, new[] { new KeyValuePair<int, int>(p, p) }, right)[0]; return sql.Substring(Math.Min(g.Key, g.Value), Math.Abs(g.Value - g.Key)); };
            Equal("b_c", one("a.b_c", 5, false), "left: the name without its dot");
            Equal("\r\nb", one("a\r\nb", 1, true), "a single cursor crosses lines");
            Equal(" [x y]", one("a [x y] z", 1, true), "bracketed name");
            Equal("two", one("'one two three'", 5, true), "words inside a string");
            Equal("", one("a ", 2, true), "end of the script");

            string lines = "ab  \r\n\r\ncd\r\nef";
            Equal("ab<>  \r\n\r\ncd<>\r\nef", mark(lines, MultiCursor.LineEnds(lines, TextRange.Between(0, 12))), "line ends, blank lines skipped");
            string v = "abcdef\r\nab\r\nabcdef";
            var down = MultiCursor.Vertical(v, new[] { 4 }, false, 4).Value;
            Is(down.Start == 10, "short line: at its end");
            Is(MultiCursor.Vertical(v, new[] { 4, 10 }, false, 4).Value.Start == 16, "back to the wanted column");
            Is(MultiCursor.Vertical(v, new[] { 4 }, true, 4) == null && MultiCursor.Vertical(v, new[] { 14 }, true, 4).Value.Start == 10, "up, and stop at the top");
            Is(MultiCursor.Vertical("\tx\n    x", new[] { 1 }, false, 4).Value.Start == 7, "tabs count by width");

            Equal("1,2,3", string.Join(",", MultiCursor.Sequence(new[] { "", "", "" })), "numbers");
            Equal("5,6,7", string.Join(",", MultiCursor.Sequence(new[] { "5", "x", "" })), "from the first number");
            Equal("10,20,30", string.Join(",", MultiCursor.Sequence(new[] { "10", "20", "0" })), "with a step");
            Equal("a.<Cu>, b.<cu>, <>", mark("a.Cu, b.cu, ", MultiCursor.ReplaceTyped("a.Cu, b.cu, ", new[] { 4, 10, 12 }, "cu")), "accepting at every cursor");
        }

        private static void Test_Updates()
        {
            Func<string, string> read = url => { var v = UpdateChecker.VersionIn(url); return v == null ? "none" : v.ToString(); };
            Equal("1.10.0", read("https://github.com/a/b/releases/tag/v1.10.0"), "version of a release");
            Equal("none", read("https://github.com/a/b/releases"), "no release yet");
            Equal("none", read("https://github.com/a/b/releases/tag/v1.5.0-beta"), "not a plain version");

            string file = Path.Combine(Path.GetTempPath(), "slategate-update-" + Guid.NewGuid().ToString("N") + ".json");
            var now = new DateTime(2030, 1, 1, 9, 0, 0);
            string answer = "https://github.com/x/y/releases/tag/v1.10.0";
            int calls = 0;
            Func<string, string> web = url => { calls++; if (answer == null) throw new System.Net.WebException("offline"); return calls == 1 ? "https://github.com/renamed/y/releases/latest" : answer; };
            Func<string, UpdateChecker> open = version => new UpdateChecker(new Version(version), file, web, () => now);
            try
            {
                var c = open("1.9.0.0");
                Is(c.IsDue && c.Available == null && !c.ShouldShowBar, "first start: nothing known, check is due");
                Is(c.Check() && calls == 2, "follows a renamed repository");
                Is(c.Available.ToString() == "1.10.0" && c.ShouldShowBar && !c.IsDue, "1.10 is newer than 1.9");
                c.BarShown();
                Is(!c.ShouldShowBar && c.Offered != null, "bar once, menu entry stays");
                c = open("1.9.0.0");
                Is(!c.ShouldShowBar && c.Offered != null && !c.IsDue, "remembered after a restart");
                now = now.AddHours(25);
                Is(c.ShouldShowBar && c.IsDue, "again the next day");
                c.Skip(c.Available);
                c = open("1.9.0.0");
                Is(!c.ShouldShowBar && c.Offered == null && c.Available != null, "skipped");
                answer = answer.Replace("1.10.0", "1.11.0");
                Is(c.Check() && c.ShouldShowBar, "a later version is offered again");
                Is(open("1.11.0.0").Available == null && open("2.0.0.0").Available == null, "same or older: nothing");
                now = now.AddHours(25);
                answer = null;
                Is(!c.Check() && !c.IsDue && c.Available != null, "offline: keeps what it knew, no immediate retry");
                now = now.AddHours(5);
                Is(c.IsDue, "retries later");
                answer = "https://login.example.com/wifi";
                Is(!c.Check() && c.Available != null, "a sign-in page is not an answer from GitHub");
                now = now.AddHours(5);
                now = now.AddYears(-1);
                Is(c.IsDue, "a changed clock does not stop the checks");
                File.WriteAllText(file, "broken");
                Is(open("1.9.0.0").IsDue, "damaged file");
            }
            finally { File.Delete(file); }
        }

        private static void Test_Help()
        {
            Is(HelpContent.Items.All(i => i.Title.Length > 0 && i.Text.Length > 0), "every entry has text");
        }

        // Unfinished and odd scripts must never throw, at any caret position.
        private static void Test_Robust()
        {
            var scripts = new[]
            {
                "WITH c (a AS (SELECT", "INSERT INTO", "INSERT INTO dbo.Orders (", "EXEC", "EXEC @r =", "SELECT * FROM (((", "GROUP BY", "SELECT , FROM , WHERE = NULL", "a.b.c.d.e.f", "UPDATE", "DELETE TOP (", "MERGE INTO", "[", "'", "/*",
                "CREATE TRIGGER x ON", "SELECT TOP", "SELECT x = ", ")))", "JOIN ON ON ON", "SELECT * INTO #t", "DECLARE @t TABLE (", "ON a.b = c.", "DATEADD(", "DATEADD(,,,",
                "SELECT o.Id, (SELECT MAX(x.Id) FROM Orders x) AS m INTO #q FROM Orders o INNER JOIN Customers c ON c.Id = o.CustomerId WHERE o.Status IN ('New', 'Paid') GROUP BY o.Id ORDER BY m; EXEC dbo.GetOrders @From = '2024-01-01', @CustomerId = 3"
            };
            foreach (var s in scripts)
                for (int i = 0; i <= s.Length; i++)
                {
                    string cutOff = s.Substring(0, i);
                    foreach (var t in new[] { s, cutOff })
                    {
                        Complete(t.Insert(i, "|"));
                        FunctionCall call;
                        SignatureHelp.Find(t, i, Md, out call);
                        var sym = Symbols.Find(t, i, Md);
                        List<string> lines;
                        if (sym != null) Symbols.Describe(sym, out lines);
                        AliasRenamer.Find(t, i);
                        int item;
                        MultiCursor.ListItems(t, i, out item);
                        MultiCursor.SameColumnInRows(t, i);
                        MultiCursor.InStatement(t, new TextRange(i, 0));
                        MultiCursor.LineEnds(t, new TextRange(0, i));
                        MultiCursor.Extend(t, new[] { new KeyValuePair<int, int>(i, i) }, true);
                        MultiCursor.Extend(t, new[] { new KeyValuePair<int, int>(i, i), new KeyValuePair<int, int>(0, i) }, false);
                        MultiCursor.Vertical(t, new[] { i }, true, 4);
                    }
                    Linter.Check(cutOff, Md, i);
                }
            Is(true, "no exceptions");
            var big = string.Join("\n", Enumerable.Repeat("SELECT o.Id, c.Name FROM dbo.Orders o JOIN dbo.Customers c ON c.Id = o.CustomerId WHERE o.Total > 5;", 1200));
            var sw = System.Diagnostics.Stopwatch.StartNew();
            Linter.Check(big, Md);
            long lint = sw.ElapsedMilliseconds; sw.Restart();
            Complete(big + "\nSELECT o.| FROM Orders o");
            Console.WriteLine("1200 statements: warnings " + lint + " ms, suggestions " + sw.ElapsedMilliseconds + " ms");
            Is(lint < 3000 && sw.ElapsedMilliseconds < 1000, "fast enough on a big script");
        }

        // ------------------------------------------------------------ real server

        private static void SqlTest(string connectionString)
        {
            string db = "SlateGateTest_" + Guid.NewGuid().ToString("N").Substring(0, 8);
            Action<string, string> run = (database, sql) =>
            {
                using (var c = new SqlConnection(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = database, Pooling = false }.ConnectionString))
                {
                    c.Open();
                    using (var cmd = new SqlCommand(sql, c)) cmd.ExecuteNonQuery();
                }
            };
            Func<SqlConnection> connect = () => new SqlConnection(new SqlConnectionStringBuilder(connectionString) { InitialCatalog = db, Pooling = false }.ConnectionString);
            run("master", "CREATE DATABASE " + db);
            try
            {
                run(db, @"CREATE TABLE dbo.Kinds (KindId int NOT NULL PRIMARY KEY, Label nvarchar(20)); INSERT INTO dbo.Kinds VALUES (1, N'Small'), (2, N'Large');
                    CREATE TABLE dbo.Items (Id int IDENTITY PRIMARY KEY, KindId int NOT NULL REFERENCES dbo.Kinds (KindId), Code varchar(5) CHECK (Code IN ('A', 'B')), Twice AS Id * 2, V rowversion, Made datetime2 DEFAULT SYSDATETIME());
                    CREATE TABLE dbo.Notes (NoteId int PRIMARY KEY, ItemCode varchar(5)); CREATE INDEX IX_Notes ON dbo.Notes (ItemCode) INCLUDE (NoteId);
                    CREATE SYNONYM dbo.Things FOR dbo.Items;
                    EXEC sp_addextendedproperty N'MS_Description', N'All items', N'SCHEMA', N'dbo', N'TABLE', N'Items';");
                run(db, "CREATE PROCEDURE dbo.DoIt @Id int, @Name nvarchar(30), @Out decimal(9,2) OUTPUT AS SELECT 1");
                run(db, "CREATE FUNCTION dbo.fnX (@A int) RETURNS bigint AS BEGIN RETURN @A END");
                run(db, "CREATE VIEW dbo.vNotes AS SELECT n.NoteId FROM dbo.Notes n JOIN dbo.Items i ON i.Code = n.ItemCode");
                string before = MetadataLoader.Fingerprint(connect(), db);
                var md = MetadataLoader.Load(connect(), "x", db);
                MetadataLoader.Enrich(connect(), md, true, true);
                var items = md.Find("dbo", "Items");
                Is(items.Column("Id").IsPrimaryKey && items.Column("Id").IsIdentity, "primary key");
                Is(!items.Column("Twice").IsInsertable && !items.Column("V").IsInsertable && items.Column("Made").HasDefault, "computed, rowversion, default");
                Equal("'A','B'", string.Join(",", items.Column("Code").AllowedValues ?? new List<string>()), "CHECK values");
                Equal("1=Small,2=Large", string.Join(",", (items.Column("KindId").LookupValues ?? new List<KeyValuePair<string, string>>()).Select(v => v.Key + "=" + v.Value)), "lookup values");
                Is(items.Description == "All items" && items.RowCount == 0 && md.Find("dbo", "Kinds").RowCount == 2, "description and row counts");
                Is(md.Find("dbo", "Notes").Indexes.Any(i => i == "nonclustered IX_Notes (ItemCode) INCLUDE (NoteId)"), "indexes: " + string.Join("; ", md.Find("dbo", "Notes").Indexes ?? new List<string>()));
                Equal("@Id int,@Name nvarchar(30),@Out decimal(9,2)", string.Join(",", md.Find("dbo", "DoIt").Parameters.Select(p => p.Name + " " + p.DataType)), "parameters");
                Is(md.Find("dbo", "DoIt").Parameters[2].IsOutput && md.Find("dbo", "fnX").ReturnType == "bigint" && md.Find("dbo", "fnX").Parameters.Count == 1, "output and return type");
                Is(md.Dealias(md.Find("dbo", "Things")) == items, "synonym");
                Is(md.LearnedJoins.Count == 1 && md.LearnedJoins[0].Name == "dbo.vNotes", "join learned from the view");
                Is(MetadataLoader.Definition(connect(), db, "dbo", "DoIt").StartsWith("CREATE PROCEDURE"), "definition");
                Is(before == MetadataLoader.Fingerprint(connect(), db), "fingerprint is stable");
                run(db, "ALTER TABLE dbo.Notes ADD Extra int");
                Is(before != MetadataLoader.Fingerprint(connect(), db), "fingerprint changes after ALTER TABLE");
            }
            finally { run("master", "ALTER DATABASE " + db + " SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE " + db); }
        }
    }
}
