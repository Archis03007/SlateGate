using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using System.Text.RegularExpressions;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Sql;

namespace SlateGate.Core.Completion
{
    public enum DbObjectType { Table, View, Procedure, ScalarFunction, TableFunction, Synonym }

    public sealed class DbColumn
    {
        public string Name;
        public string DataType;
        public bool Nullable;
        public bool IsIdentity;
        public bool IsComputed;         // computed, or GENERATED ALWAYS
        public bool HasDefault;
        public bool IsPrimaryKey;
        public string Description;      // MS_Description
        public List<string> AllowedValues;                          // literals from a CHECK constraint
        public List<KeyValuePair<string, string>> LookupValues;     // literal -> label, from a small lookup table (opt-in)
        /// <summary>False for columns SQL Server fills in itself.</summary>
        public bool IsInsertable
        {
            get
            {
                return !IsIdentity && !IsComputed && !string.Equals(DataType, "timestamp", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(DataType, "rowversion", StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    public sealed class DbParameter
    {
        public string Name;
        public string DataType;
        public bool IsOutput;
    }

    public sealed class DbObject
    {
        public string Schema;
        public string Name;
        public DbObjectType Type;
        public bool IsSystem;
        public readonly List<DbColumn> Columns = new List<DbColumn>();
        public readonly List<DbParameter> Parameters = new List<DbParameter>();
        public string ReturnType;       // scalar functions
        public string SynonymFor;       // base object name of a synonym
        public string Description;      // MS_Description
        public long RowCount = -1;      // -1 = unknown
        public List<string> Indexes;    // readable index descriptions
        public DatabaseMetadata Owner;
        public string FullName { get { return Schema + "." + Name; } }
        public DbColumn Column(string name)
        {
            return Columns.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
        }
        public bool HasColumns { get { return Type == DbObjectType.Table || Type == DbObjectType.View || Type == DbObjectType.TableFunction; } }
    }

    /// <summary>Where a join suggestion comes from, best source first.</summary>
    public enum JoinSource { ForeignKey, ExistingCode, NameMatch }

    /// <summary>A way to join two tables: a real foreign key, a join seen in existing code, or a match on column names.</summary>
    public sealed class ForeignKey
    {
        public string Name;
        public JoinSource Source;
        public string Origin
        {
            get
            {
                return Source == JoinSource.ForeignKey ? "foreign key " + Name
                    : Source == JoinSource.ExistingCode ? "a join used in " + Name : "matching column names";
            }
        }
        public string FromSchema, FromTable, ToSchema, ToTable;
        public readonly List<KeyValuePair<string, string>> Columns = new List<KeyValuePair<string, string>>(); // from -> to

        private static bool Eq(string a, string b) { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
        public bool IsFrom(DbObject o) { return Eq(FromTable, o.Name) && Eq(FromSchema, o.Schema); }
        public bool IsTo(DbObject o) { return Eq(ToTable, o.Name) && Eq(ToSchema, o.Schema); }
        public bool Touches(DbObject o) { return IsFrom(o) || IsTo(o); }
        public string OtherSide(DbObject o) { return IsFrom(o) ? ToSchema + "." + ToTable : FromSchema + "." + FromTable; }
    }

    public sealed class DatabaseMetadata
    {
        public string Server = "";
        public string Database = "";
        public DateTime LoadedAt = DateTime.Now;
        public readonly List<DbObject> Objects = new List<DbObject>();
        public readonly List<ForeignKey> ForeignKeys = new List<ForeignKey>();
        public readonly List<string> Databases = new List<string>();
        public readonly List<string> Schemas = new List<string>();

        /// <summary>Joins found in the code of views, procedures and functions. Replaced as a whole when the background load finishes.</summary>
        public volatile List<ForeignKey> LearnedJoins = new List<ForeignKey>();

        /// <summary>Returns the metadata of another database on the same server, or null while it is loading.</summary>
        public Func<string, DatabaseMetadata> OtherDatabase;

        private Dictionary<string, List<DbObject>> _byName;
        private readonly Dictionary<DbObject, List<ForeignKey>> _nameMatches = new Dictionary<DbObject, List<ForeignKey>>();

        public void BuildIndex()
        {
            _byName = new Dictionary<string, List<DbObject>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Objects)
            {
                List<DbObject> l;
                if (!_byName.TryGetValue(o.Name, out l)) _byName[o.Name] = l = new List<DbObject>();
                l.Add(o);
                o.Owner = this;
            }
        }

        public bool HasDatabase(string name)
        {
            return !string.IsNullOrEmpty(name) && (string.Equals(name, Database, StringComparison.OrdinalIgnoreCase)
                || Databases.Any(d => string.Equals(d, name, StringComparison.OrdinalIgnoreCase)));
        }

        /// <summary>Metadata of the named database: this one, another one on the server, or null when unknown or still loading.</summary>
        public DatabaseMetadata Db(string name)
        {
            if (string.IsNullOrEmpty(name) || string.Equals(name, Database, StringComparison.OrdinalIgnoreCase)) return this;
            var f = OtherDatabase;
            return f != null && HasDatabase(name) ? f(name) : null;
        }

        /// <summary>Finds an object by its one to three part name. Four part (linked server) names are not resolved.</summary>
        public DbObject Find(IList<string> parts)
        {
            if (parts == null || parts.Count == 0 || parts.Count > 3) return null;
            var db = parts.Count == 3 ? Db(parts[0]) : this;
            return db == null ? null : db.Find(parts.Count >= 2 ? parts[parts.Count - 2] : null, parts[parts.Count - 1]);
        }

        /// <summary>Follows a synonym to the object it stands for. Returns the object itself when it is not a synonym or cannot be followed.</summary>
        public DbObject Dealias(DbObject o)
        {
            if (o == null || o.Type != DbObjectType.Synonym || string.IsNullOrEmpty(o.SynonymFor)) return o;
            var parts = Lexer.Tokenize(o.SynonymFor).Where(t => t.Kind == TokenKind.Word || t.Kind == TokenKind.QuotedIdentifier).Select(t => SqlKeywords.Unquote(t.Text)).ToList();
            var target = Find(parts);
            return target != null && target.Type != DbObjectType.Synonym ? target : o;
        }

        /// <summary>
        /// Every known way to join the table to another one, best source first. Weaker sources are only used
        /// for pairs of tables that have no better one.
        /// </summary>
        public List<ForeignKey> Relations(DbObject o, bool smart)
        {
            var list = ForeignKeys.Where(k => k.Touches(o)).ToList();
            if (!smart) return list;
            var known = new HashSet<string>(list.Select(k => k.OtherSide(o)), StringComparer.OrdinalIgnoreCase);
            foreach (var source in new[] { LearnedJoins.Where(k => k.Touches(o)).ToList(), NameMatches(o) })
            {
                var extra = source.Where(k => !known.Contains(k.OtherSide(o))).ToList();
                list.AddRange(extra);
                foreach (var k in extra) known.Add(k.OtherSide(o));
            }
            return list;
        }

        // Orders.CustomerId = Customers.CustomerId, or Orders.CustomerId = Customers.Id, when the types agree.
        private List<ForeignKey> NameMatches(DbObject o)
        {
            lock (_nameMatches)
            {
                List<ForeignKey> list;
                if (_nameMatches.TryGetValue(o, out list)) return list;
                list = new List<ForeignKey>();
                if (o.Type == DbObjectType.Table || o.Type == DbObjectType.View)
                {
                    foreach (var other in Objects)
                    {
                        if (other == o || other.IsSystem || (other.Type != DbObjectType.Table && other.Type != DbObjectType.View)) continue;
                        var k = NameMatch(o, other) ?? NameMatch(other, o);
                        if (k != null) list.Add(k);
                        if (list.Count >= 200) break;
                    }
                }
                _nameMatches[o] = list;
                return list;
            }
        }

        private static ForeignKey NameMatch(DbObject from, DbObject to)
        {
            var keys = to.Columns.Where(c => c.IsPrimaryKey).Take(2).ToList();
            if (keys.Count != 1) return null;
            var key = keys[0];
            DbColumn hit = null;
            bool generic = string.Equals(key.Name, "id", StringComparison.OrdinalIgnoreCase);
            if (!generic) hit = from.Column(key.Name);
            else
                foreach (var stem in Singulars(to.Name))
                    if ((hit = from.Column(stem + "Id") ?? from.Column(stem + "_id")) != null) break;
            if (hit == null || !string.Equals(hit.DataType, key.DataType, StringComparison.OrdinalIgnoreCase)) return null;
            var fk = new ForeignKey { Name = "", Source = JoinSource.NameMatch, FromSchema = from.Schema, FromTable = from.Name, ToSchema = to.Schema, ToTable = to.Name };
            fk.Columns.Add(new KeyValuePair<string, string>(hit.Name, key.Name));
            return fk;
        }

        private static IEnumerable<string> Singulars(string name)
        {
            yield return name;
            if (name.EndsWith("ies", StringComparison.OrdinalIgnoreCase)) yield return name.Substring(0, name.Length - 3) + "y";
            if (name.EndsWith("es", StringComparison.OrdinalIgnoreCase)) yield return name.Substring(0, name.Length - 2);
            if (name.EndsWith("s", StringComparison.OrdinalIgnoreCase)) yield return name.Substring(0, name.Length - 1);
        }

        public void EnsureIndex() { if (_byName == null) BuildIndex(); }

        public DbObject Find(string schema, string name)
        {
            EnsureIndex();
            List<DbObject> l;
            if (name == null || !_byName.TryGetValue(name, out l)) return null;
            if (!string.IsNullOrEmpty(schema))
                return l.FirstOrDefault(o => string.Equals(o.Schema, schema, StringComparison.OrdinalIgnoreCase));
            return l.FirstOrDefault(o => string.Equals(o.Schema, "dbo", StringComparison.OrdinalIgnoreCase))
                ?? l.FirstOrDefault(o => !o.IsSystem) ?? l[0];
        }

        public bool HasSchema(string name)
        {
            return Schemas.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));
        }
    }

    public static class MetadataLoader
    {
        private const string ObjectsSql = @"
SELECT s.name, o.name, RTRIM(o.type), o.is_ms_shipped
FROM sys.all_objects AS o
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.type IN ('U','V','IF','TF','FN','P','SN')
  AND (o.is_ms_shipped = 0 OR o.type = 'V' OR (o.type IN ('P','IF','TF','FN') AND s.name = 'sys' AND (o.name LIKE 'sp[_]%' OR o.name LIKE 'dm[_]%' OR o.name LIKE 'fn[_]%')))
  AND s.name <> 'INFORMATION_SCHEMA'";

        private const string ColumnsSql = @"
SELECT s.name, o.name, c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity, c.is_computed, c.default_object_id
FROM sys.all_columns AS c
INNER JOIN sys.all_objects AS o ON o.object_id = c.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.type IN ('U','V','IF','TF') AND s.name <> 'INFORMATION_SCHEMA'
ORDER BY c.object_id, c.column_id";

        private const string ForeignKeysSql = @"
SELECT fk.name, ps.name, pt.name, pc.name, rs.name, rt.name, rc.name
FROM sys.foreign_key_columns AS k
INNER JOIN sys.foreign_keys AS fk ON fk.object_id = k.constraint_object_id
INNER JOIN sys.tables AS pt ON pt.object_id = k.parent_object_id
INNER JOIN sys.schemas AS ps ON ps.schema_id = pt.schema_id
INNER JOIN sys.columns AS pc ON pc.object_id = k.parent_object_id AND pc.column_id = k.parent_column_id
INNER JOIN sys.tables AS rt ON rt.object_id = k.referenced_object_id
INNER JOIN sys.schemas AS rs ON rs.schema_id = rt.schema_id
INNER JOIN sys.columns AS rc ON rc.object_id = k.referenced_object_id AND rc.column_id = k.referenced_column_id
ORDER BY fk.object_id, k.constraint_column_id";

        private const string ParametersSql = @"
SELECT s.name, o.name, p.name, TYPE_NAME(p.user_type_id), p.max_length, p.precision, p.scale, p.is_output, p.parameter_id
FROM sys.all_parameters AS p
INNER JOIN sys.all_objects AS o ON o.object_id = p.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.type IN ('P','FN','IF','TF') AND (o.is_ms_shipped = 0 OR (s.name = 'sys' AND (o.name LIKE 'sp[_]%' OR o.name LIKE 'dm[_]%' OR o.name LIKE 'fn[_]%')))
ORDER BY p.object_id, p.parameter_id";

        private const string PrimaryKeysSql = @"
SELECT s.name, t.name, c.name
FROM sys.indexes AS i
INNER JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
INNER JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
INNER JOIN sys.tables AS t ON t.object_id = i.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE i.is_primary_key = 1";

        private const string GeneratedSql = @"
SELECT s.name, t.name, c.name
FROM sys.columns AS c
INNER JOIN sys.tables AS t ON t.object_id = c.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE c.generated_always_type <> 0";

        private const string ChecksSql = @"
SELECT s.name, t.name, k.definition
FROM sys.check_constraints AS k
INNER JOIN sys.tables AS t ON t.object_id = k.parent_object_id
INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE k.definition IS NOT NULL AND k.is_disabled = 0";

        private const string SynonymsSql = @"
SELECT s.name, y.name, y.base_object_name
FROM sys.synonyms AS y
INNER JOIN sys.schemas AS s ON s.schema_id = y.schema_id";

        private const string RowCountsSql = @"
SELECT s.name, t.name, SUM(p.rows)
FROM sys.partitions AS p
INNER JOIN sys.tables AS t ON t.object_id = p.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE p.index_id IN (0, 1)
GROUP BY s.name, t.name";

        private const string IndexesSql = @"
SELECT s.name, t.name, i.name, i.type_desc, i.is_unique, i.is_primary_key, c.name, ic.is_included_column
FROM sys.indexes AS i
INNER JOIN sys.index_columns AS ic ON ic.object_id = i.object_id AND ic.index_id = i.index_id
INNER JOIN sys.columns AS c ON c.object_id = ic.object_id AND c.column_id = ic.column_id
INNER JOIN sys.objects AS t ON t.object_id = i.object_id AND t.type IN ('U','V')
INNER JOIN sys.schemas AS s ON s.schema_id = t.schema_id
WHERE i.name IS NOT NULL AND i.is_hypothetical = 0
ORDER BY i.object_id, i.is_primary_key DESC, i.index_id, ic.is_included_column, ic.key_ordinal, ic.index_column_id";

        private const string DescriptionsSql = @"
SELECT s.name, o.name, c.name, CONVERT(nvarchar(1000), e.value)
FROM sys.extended_properties AS e
INNER JOIN sys.objects AS o ON o.object_id = e.major_id
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
LEFT JOIN sys.columns AS c ON c.object_id = e.major_id AND c.column_id = e.minor_id AND e.minor_id > 0
WHERE e.class = 1 AND e.name = N'MS_Description' AND e.value IS NOT NULL";

        private const string ModulesSql = @"
SELECT TOP (2000) s.name, o.name, m.definition
FROM sys.sql_modules AS m
INNER JOIN sys.objects AS o ON o.object_id = m.object_id
INNER JOIN sys.schemas AS s ON s.schema_id = o.schema_id
WHERE o.is_ms_shipped = 0 AND m.definition LIKE '%JOIN%' AND DATALENGTH(m.definition) < 200000
ORDER BY o.modify_date DESC";

        /// <summary>Changes whenever an object in the database is created, altered or dropped.</summary>
        private const string FingerprintSql = "SELECT CONVERT(varchar(20), COUNT_BIG(*)) + '|' + ISNULL(CONVERT(varchar(30), MAX(modify_date), 126), '') + '|' + ISNULL(CONVERT(varchar(40), SUM(CONVERT(bigint, object_id))), '') FROM sys.objects";

        public static string Fingerprint(DbConnection connection, string database)
        {
            using (connection)
            {
                Open(connection, database);
                string v = null;
                Read(connection, FingerprintSql, r => v = r.GetString(0));
                return v;
            }
        }

        private static void Open(DbConnection connection, string database)
        {
            if (connection.State != ConnectionState.Open) connection.Open();
            if (!string.IsNullOrEmpty(database) && !string.Equals(connection.Database, database, StringComparison.OrdinalIgnoreCase))
                connection.ChangeDatabase(database);
        }

        /// <summary>Source of a procedure, view, function or trigger; null when it does not exist, is encrypted or may not be read.</summary>
        public static string Definition(DbConnection connection, string database, string schema, string name)
        {
            using (connection)
            {
                Open(connection, database);
                using (var cmd = connection.CreateCommand())
                {
                    cmd.CommandText = "SELECT OBJECT_DEFINITION(OBJECT_ID(@n))";
                    cmd.CommandTimeout = 30;
                    var p = cmd.CreateParameter();
                    p.ParameterName = "@n";
                    p.Value = "[" + schema.Replace("]", "]]") + "].[" + name.Replace("]", "]]") + "]";
                    cmd.Parameters.Add(p);
                    return cmd.ExecuteScalar() as string;
                }
            }
        }

        private static void Optional(string what, Action action)
        {
            try { action(); }
            catch (Exception ex) { Log.Warn(what + " could not be loaded", ex); }
        }

        /// <summary>
        /// Second, slower pass: row counts, indexes, descriptions, joins used in existing code and (when allowed) lookup values.
        /// Runs after suggestions are already available. Each value is assigned in one step, so readers never see half of it.
        /// </summary>
        public static void Enrich(DbConnection connection, DatabaseMetadata md, bool learnJoins, bool lookupValues)
        {
            using (connection)
            {
                Open(connection, md.Database);
                Optional("Row counts", () => Read(connection, RowCountsSql, r =>
                {
                    var o = md.Find(r.GetString(0), r.GetString(1));
                    if (o != null && !r.IsDBNull(2)) o.RowCount = Convert.ToInt64(r.GetValue(2));
                }));
                Optional("Descriptions", () => Read(connection, DescriptionsSql, r =>
                {
                    var o = md.Find(r.GetString(0), r.GetString(1));
                    if (o == null || r.IsDBNull(3)) return;
                    if (r.IsDBNull(2)) { o.Description = r.GetString(3); return; }
                    var c = o.Column(r.GetString(2));
                    if (c != null) c.Description = r.GetString(3);
                }));
                Optional("Indexes", () => LoadIndexes(connection, md));
                if (lookupValues) Optional("Lookup values", () => LoadLookups(connection, md));
                if (learnJoins)
                    Optional("Joins in existing code", () =>
                    {
                        var learner = new JoinLearner(md);
                        Read(connection, ModulesSql, r => learner.Add(r.GetString(0) + "." + r.GetString(1), r.GetString(2)));
                        md.LearnedJoins = learner.Result();
                    });
            }
        }

        private static void LoadIndexes(DbConnection connection, DatabaseMetadata md)
        {
            var all = new Dictionary<DbObject, List<string>>();
            DbObject cur = null; string curName = null, head = null;
            var keys = new List<string>(); var included = new List<string>();
            Action flush = () =>
            {
                if (cur == null) return;
                List<string> l;
                if (!all.TryGetValue(cur, out l)) all[cur] = l = new List<string>();
                l.Add(head + (keys.Count > 0 ? " (" + string.Join(", ", keys) + ")" : "") + (included.Count > 0 ? " INCLUDE (" + string.Join(", ", included) + ")" : ""));
            };
            Read(connection, IndexesSql, r =>
            {
                var o = md.Find(r.GetString(0), r.GetString(1));
                string name = r.GetString(2);
                if (o != cur || name != curName)
                {
                    flush();
                    cur = o; curName = name; keys.Clear(); included.Clear();
                    head = (Convert.ToBoolean(r.GetValue(5)) ? "PRIMARY KEY " : Convert.ToBoolean(r.GetValue(4)) ? "UNIQUE " : "") + r.GetString(3).ToLowerInvariant() + " " + name;
                }
                (Convert.ToBoolean(r.GetValue(7)) ? included : keys).Add(r.GetString(6));
            });
            flush();
            foreach (var kv in all) kv.Key.Indexes = kv.Value;
        }

        // Foreign keys that point at a table of at most 50 rows: offer the key values, labelled with the first text column.
        private static void LoadLookups(DbConnection connection, DatabaseMetadata md)
        {
            var loaded = new Dictionary<DbObject, List<KeyValuePair<string, string>>>();
            foreach (var fk in md.ForeignKeys.Where(k => k.Columns.Count == 1))
            {
                var target = md.Find(fk.ToSchema, fk.ToTable);
                var from = md.Find(fk.FromSchema, fk.FromTable);
                var column = from != null ? from.Column(fk.Columns[0].Key) : null;
                if (target == null || column == null || target.RowCount < 1 || target.RowCount > 50) continue;
                List<KeyValuePair<string, string>> values;
                if (!loaded.TryGetValue(target, out values))
                {
                    if (loaded.Count >= 200) return;
                    var key = target.Column(fk.Columns[0].Value);
                    if (key == null) continue;
                    var label = target.Columns.FirstOrDefault(c => c != key && SqlTypes.Family(c.DataType) == TypeFamily.Text);
                    bool text = SqlTypes.Family(key.DataType) == TypeFamily.Text;
                    if (!text && SqlTypes.Family(key.DataType) != TypeFamily.Number) continue;
                    var found = new List<KeyValuePair<string, string>>();
                    Optional("Values of " + target.FullName, () => Read(connection,
                        "SELECT TOP (50) CONVERT(nvarchar(200), " + Bracket(key.Name) + "), " + (label != null ? "CONVERT(nvarchar(200), " + Bracket(label.Name) + ")" : "NULL") +
                        " FROM " + Bracket(target.Schema) + "." + Bracket(target.Name) + " ORDER BY 1",
                        r =>
                        {
                            if (r.IsDBNull(0)) return;
                            string v = r.GetString(0);
                            found.Add(new KeyValuePair<string, string>(text ? "'" + v.Replace("'", "''") + "'" : v, r.IsDBNull(1) ? "" : r.GetString(1)));
                        }));
                    loaded[target] = values = found;
                }
                if (values.Count > 0) column.LookupValues = values;
            }
        }

        private static string Bracket(string name) { return "[" + name.Replace("]", "]]") + "]"; }

        private static readonly Regex CheckValue = new Regex(@"^\[(?<c>(?:[^\]]|\]\])+)\]=(?<v>N?'(?:[^']|'')*'|\(-?[0-9.]+\))$", RegexOptions.Compiled);

        /// <summary>
        /// Reads the values out of a CHECK that only lists them. SQL Server stores IN ('A','B') as ([Status]='B' OR [Status]='A').
        /// Anything more complicated is ignored.
        /// </summary>
        public static bool ParseCheck(string definition, out string column, out List<string> values)
        {
            column = null; values = new List<string>();
            string d = (definition ?? "").Trim();
            if (d.StartsWith("(") && d.EndsWith(")")) d = d.Substring(1, d.Length - 2);
            foreach (var part in Regex.Split(d, @"\s+OR\s+(?=\[)"))
            {
                var m = CheckValue.Match(part.Trim());
                if (!m.Success) return false;
                string c = m.Groups["c"].Value.Replace("]]", "]");
                if (column != null && !string.Equals(column, c, StringComparison.OrdinalIgnoreCase)) return false;
                column = c;
                string v = m.Groups["v"].Value;
                values.Add(v.StartsWith("(") ? v.Substring(1, v.Length - 2) : v);
            }
            values.Reverse();   // stored in reverse order of how they were written
            return column != null;
        }

        public static DatabaseMetadata Load(DbConnection connection, string server, string database)
        {
            var md = new DatabaseMetadata { Server = server ?? "", Database = database ?? "" };
            using (connection)
            {
                if (connection.State != ConnectionState.Open) connection.Open();
                if (!string.IsNullOrEmpty(database) && !string.Equals(connection.Database, database, StringComparison.OrdinalIgnoreCase))
                {
                    try { connection.ChangeDatabase(database); }
                    catch (Exception ex) { Log.Warn("ChangeDatabase(" + database + ") failed", ex); }
                }
                md.Database = connection.Database;

                Read(connection, "SELECT name FROM sys.databases ORDER BY name", r => md.Databases.Add(r.GetString(0)));
                Read(connection, "SELECT name FROM sys.schemas WHERE name NOT LIKE 'db[_]%' ORDER BY name", r => md.Schemas.Add(r.GetString(0)));

                var map = new Dictionary<string, DbObject>(StringComparer.OrdinalIgnoreCase);
                Read(connection, ObjectsSql, r =>
                {
                    var o = new DbObject { Schema = r.GetString(0), Name = r.GetString(1), IsSystem = Convert.ToBoolean(r.GetValue(3)) };
                    switch (r.GetString(2))
                    {
                        case "U": o.Type = DbObjectType.Table; break;
                        case "V": o.Type = DbObjectType.View; break;
                        case "P": o.Type = DbObjectType.Procedure; break;
                        case "FN": o.Type = DbObjectType.ScalarFunction; break;
                        case "SN": o.Type = DbObjectType.Synonym; break;
                        default: o.Type = DbObjectType.TableFunction; break;
                    }
                    md.Objects.Add(o);
                    map[o.Schema + "." + o.Name] = o;
                });
                Read(connection, ColumnsSql, r =>
                {
                    DbObject o;
                    if (!map.TryGetValue(r.GetString(0) + "." + r.GetString(1), out o)) return;
                    o.Columns.Add(new DbColumn
                    {
                        Name = r.GetString(2),
                        DataType = TypeText(r.IsDBNull(3) ? "" : r.GetString(3), Convert.ToInt32(r.GetValue(4)), Convert.ToInt32(r.GetValue(5)), Convert.ToInt32(r.GetValue(6))),
                        Nullable = Convert.ToBoolean(r.GetValue(7)),
                        IsIdentity = Convert.ToBoolean(r.GetValue(8)),
                        IsComputed = Convert.ToBoolean(r.GetValue(9)),
                        HasDefault = Convert.ToInt32(r.GetValue(10)) != 0
                    });
                });
                try
                {
                    ForeignKey cur = null;
                    Read(connection, ForeignKeysSql, r =>
                    {
                        string name = r.GetString(0);
                        if (cur == null || cur.Name != name || cur.FromTable != r.GetString(2))
                        {
                            cur = new ForeignKey { Name = name, FromSchema = r.GetString(1), FromTable = r.GetString(2), ToSchema = r.GetString(4), ToTable = r.GetString(5) };
                            md.ForeignKeys.Add(cur);
                        }
                        cur.Columns.Add(new KeyValuePair<string, string>(r.GetString(3), r.GetString(6)));
                    });
                }
                catch (Exception ex) { Log.Warn("Foreign key load failed", ex); }

                Func<DbDataReader, DbObject> find = r =>
                {
                    DbObject o;
                    return map.TryGetValue(r.GetString(0) + "." + r.GetString(1), out o) ? o : null;
                };
                Optional("Parameters", () => Read(connection, ParametersSql, r =>
                {
                    var o = find(r);
                    if (o == null) return;
                    string type = TypeText(r.IsDBNull(3) ? "" : r.GetString(3), Convert.ToInt32(r.GetValue(4)), Convert.ToInt32(r.GetValue(5)), Convert.ToInt32(r.GetValue(6)));
                    if (Convert.ToInt32(r.GetValue(8)) == 0) { o.ReturnType = type; return; }
                    o.Parameters.Add(new DbParameter { Name = r.IsDBNull(2) ? "" : r.GetString(2), DataType = type, IsOutput = Convert.ToBoolean(r.GetValue(7)) });
                }));
                Optional("Primary keys", () => Read(connection, PrimaryKeysSql, r => WithColumn(find(r), r.GetString(2), c => c.IsPrimaryKey = true)));
                Optional("Generated columns", () => Read(connection, GeneratedSql, r => WithColumn(find(r), r.GetString(2), c => c.IsComputed = true)));
                Optional("Check constraints", () => Read(connection, ChecksSql, r =>
                {
                    string column; List<string> values;
                    if (ParseCheck(r.GetString(2), out column, out values)) WithColumn(find(r), column, c => c.AllowedValues = values);
                }));
                Optional("Synonyms", () => Read(connection, SynonymsSql, r => { var o = find(r); if (o != null) o.SynonymFor = r.GetString(2); }));
            }
            md.BuildIndex();
            return md;
        }

        private static void WithColumn(DbObject o, string column, Action<DbColumn> action)
        {
            var c = o != null ? o.Column(column) : null;
            if (c != null) action(c);
        }

        private static string TypeText(string type, int maxLength, int precision, int scale)
        {
            switch (type.ToLowerInvariant())
            {
                case "varchar": case "char": case "varbinary": case "binary":
                    return type + "(" + (maxLength < 0 ? "max" : maxLength.ToString()) + ")";
                case "nvarchar": case "nchar":
                    return type + "(" + (maxLength < 0 ? "max" : (maxLength / 2).ToString()) + ")";
                case "decimal": case "numeric":
                    return type + "(" + precision + "," + scale + ")";
                case "datetime2": case "time": case "datetimeoffset":
                    return type + "(" + scale + ")";
                default:
                    return type;
            }
        }

        private static void Read(DbConnection c, string sql, Action<DbDataReader> row)
        {
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = sql;
                cmd.CommandTimeout = 60;
                using (var r = cmd.ExecuteReader())
                    while (r.Read()) row(r);
            }
        }
    }

    /// <summary>Per server+database cache. Loading happens on a background thread; callers get null until it is ready.</summary>
    public sealed class MetadataCache
    {
        private sealed class Entry
        {
            public DatabaseMetadata Data;
            public Task Loading;
            public DateTime FailedAt = DateTime.MinValue;
            public string Error;
            public string Fingerprint;
            public DateTime CheckedAt = DateTime.Now;
            public bool Checking;
        }

        private readonly Dictionary<string, Entry> _entries = new Dictionary<string, Entry>(StringComparer.OrdinalIgnoreCase);
        private readonly object _gate = new object();

        public static readonly MetadataCache Instance = new MetadataCache();

        /// <summary>Raised (on a worker thread) when a database finished loading. Argument: "server|database".</summary>
        public event Action<string, DatabaseMetadata> Loaded;

        public string LastError { get; private set; }

        public DatabaseMetadata Get(string server, string database, Func<DbConnection> connectionFactory)
        {
            if (string.IsNullOrEmpty(server)) return null;
            string key = server + "|" + (database ?? "");
            lock (_gate)
            {
                Entry e;
                if (!_entries.TryGetValue(key, out e)) _entries[key] = e = new Entry();
                if (e.Data != null) { CheckForChanges(e, key, server, database, connectionFactory); return e.Data; }
                if (e.Loading != null) return null;
                // After a failure wait 10 minutes (or "Refresh Suggestions") so a bad login cannot cause repeated prompts.
                if ((DateTime.Now - e.FailedAt).TotalSeconds < 600) return null;
                if (connectionFactory == null) return null;
                e.Loading = Task.Run(() =>
                {
                    try
                    {
                        var sw = System.Diagnostics.Stopwatch.StartNew();
                        var conn = connectionFactory();
                        if (conn == null) throw new InvalidOperationException("No connection available");
                        var md = MetadataLoader.Load(conn, server, database);
                        Log.Info("Metadata loaded for " + key + ": " + md.Objects.Count + " objects, " + md.ForeignKeys.Count + " foreign keys in " + sw.ElapsedMilliseconds + " ms");
                        lock (_gate) { e.Data = md; e.Loading = null; e.Error = null; e.CheckedAt = DateTime.Now; }
                        LastError = null;
                        var h = Loaded;
                        if (h != null) h(key, md);
                        Finish(e, md, key, connectionFactory);
                    }
                    catch (Exception ex)
                    {
                        Log.Error("Metadata load failed for " + key, ex);
                        LastError = ex.Message;
                        lock (_gate) { e.Loading = null; e.FailedAt = DateTime.Now; e.Error = ex.Message; }
                    }
                });
                return null;
            }
        }

        /// <summary>The schema if it is already loaded. Never connects.</summary>
        public DatabaseMetadata Peek(string server, string database)
        {
            Entry e;
            lock (_gate) return _entries.TryGetValue(server + "|" + (database ?? ""), out e) ? e.Data : null;
        }

        // Slower details, loaded once suggestions already work. A failure here never affects the basic suggestions.
        private void Finish(Entry e, DatabaseMetadata md, string key, Func<DbConnection> connectionFactory)
        {
            try
            {
                string print = MetadataLoader.Fingerprint(connectionFactory(), md.Database);
                lock (_gate) e.Fingerprint = print;
                var s = Settings.SlateGateSettings.Current;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                MetadataLoader.Enrich(connectionFactory(), md, s.SmartJoins, s.SuggestLookupValues);
                Log.Info("Details loaded for " + key + ": " + md.LearnedJoins.Count + " joins learned from code in " + sw.ElapsedMilliseconds + " ms");
            }
            catch (Exception ex) { Log.Warn("Details load failed for " + key, ex); }
        }

        /// <summary>
        /// At most every 10 seconds, and only while suggestions are being used, asks the server whether any object changed.
        /// The old data stays in use until the new data is ready. Call with the lock held.
        /// </summary>
        private void CheckForChanges(Entry e, string key, string server, string database, Func<DbConnection> connectionFactory)
        {
            if (e.Checking || e.Fingerprint == null || connectionFactory == null || !Settings.SlateGateSettings.Current.AutoRefreshSchema) return;
            if ((DateTime.Now - e.CheckedAt).TotalSeconds < 10) return;
            e.Checking = true;
            string before = e.Fingerprint;
            Task.Run(() =>
            {
                try
                {
                    string now = MetadataLoader.Fingerprint(connectionFactory(), database);
                    if (now == before) return;
                    var md = MetadataLoader.Load(connectionFactory(), server, database);
                    lock (_gate) e.Data = md;
                    Log.Info("Schema changed, reloaded " + key);
                    var h = Loaded;
                    if (h != null) h(key, md);
                    Finish(e, md, key, connectionFactory);
                }
                catch (Exception ex)
                {
                    // Stop checking this database: a login that needs a prompt must not be asked again and again.
                    Log.Warn("Schema change check failed for " + key + "; automatic refresh is off until the next manual refresh", ex);
                    lock (_gate) e.Fingerprint = null;
                }
                finally { lock (_gate) { e.CheckedAt = DateTime.Now; e.Checking = false; } }
            });
        }

        public void Clear()
        {
            lock (_gate)
            {
                foreach (var k in _entries.Keys.ToList())
                    if (_entries[k].Loading == null) _entries.Remove(k);
            }
        }
    }
}
