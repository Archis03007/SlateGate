using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Threading.Tasks;
using SlateGate.Core.Diagnostics;

namespace SlateGate.Core.Completion
{
    public enum DbObjectType { Table, View, Procedure, ScalarFunction, TableFunction, Synonym }

    public sealed class DbColumn
    {
        public string Name;
        public string DataType;
        public bool Nullable;
        public bool IsIdentity;
    }

    public sealed class DbObject
    {
        public string Schema;
        public string Name;
        public DbObjectType Type;
        public bool IsSystem;
        public readonly List<DbColumn> Columns = new List<DbColumn>();
        public bool HasColumns { get { return Type == DbObjectType.Table || Type == DbObjectType.View || Type == DbObjectType.TableFunction; } }
    }

    public sealed class ForeignKey
    {
        public string Name;
        public string FromSchema, FromTable, ToSchema, ToTable;
        public readonly List<KeyValuePair<string, string>> Columns = new List<KeyValuePair<string, string>>(); // from -> to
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

        private Dictionary<string, List<DbObject>> _byName;

        public void BuildIndex()
        {
            _byName = new Dictionary<string, List<DbObject>>(StringComparer.OrdinalIgnoreCase);
            foreach (var o in Objects)
            {
                List<DbObject> l;
                if (!_byName.TryGetValue(o.Name, out l)) _byName[o.Name] = l = new List<DbObject>();
                l.Add(o);
            }
        }

        public DbObject Find(string schema, string name)
        {
            if (_byName == null) BuildIndex();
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
SELECT s.name, o.name, c.name, TYPE_NAME(c.user_type_id), c.max_length, c.precision, c.scale, c.is_nullable, c.is_identity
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
                        IsIdentity = Convert.ToBoolean(r.GetValue(8))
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
            }
            md.BuildIndex();
            return md;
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
                if (e.Data != null) return e.Data;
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
                        lock (_gate) { e.Data = md; e.Loading = null; e.Error = null; }
                        LastError = null;
                        var h = Loaded;
                        if (h != null) h(key, md);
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
