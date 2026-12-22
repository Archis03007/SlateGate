using System;
using System.Collections.Specialized;
using System.Data;
using System.Data.Common;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.ComponentModelHost;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Shell.Interop;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using SlateGate.Core.Completion;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Settings;
using SlateGate.Core.Snippets;

namespace SlateGate.Ssms
{
    /// <summary>Reflection helpers: SSMS internals are reached by name so a new SSMS build cannot break loading of the extension.</summary>
    internal static class R
    {
        private const BindingFlags Flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.FlattenHierarchy;

        public static object Get(object target, string name)
        {
            if (target == null) return null;
            for (var t = target.GetType(); t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, Flags);
                if (p != null && p.GetIndexParameters().Length == 0) return p.GetValue(target, null);
                var f = t.GetField(name, Flags);
                if (f != null) return f.GetValue(target);
            }
            return null;
        }

        public static object GetStatic(Type type, string name)
        {
            var p = type.GetProperty(name, Flags);
            return p != null ? p.GetValue(null, null) : null;
        }

        public static Type FindType(string fullName)
        {
            foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    var t = a.GetType(fullName, false);
                    if (t != null) return t;
                }
                catch { }
            }
            return null;
        }

        public static bool IsA(Type type, string fullName)
        {
            for (var t = type; t != null; t = t.BaseType) if (t.FullName == fullName) return true;
            return false;
        }
    }

    internal sealed class ActiveConnection
    {
        public string Server;
        public string Database;
        public string User;
        public Func<DbConnection> Factory;
        /// <summary>Connection factory for another database on the same server.</summary>
        public Func<string, Func<DbConnection>> ForDatabase;
        /// <summary>SSMS' own connection object (UIConnectionInfo), for opening another query window.</summary>
        public object Native;
    }

    internal static class SgServices
    {
        private static bool _loaded;

        public static void EnsureLoaded()
        {
            if (_loaded) return;
            _loaded = true;
            SlateGateSettings.Load();
            SnippetStore.Load();
        }
    }

    internal static class SsmsBridge
    {
        private static readonly Regex UseRegex = new Regex(@"^\s*USE\s+(\[(?<n>[^\]]+)\]|(?<n>[A-Za-z0-9_$#@]+))", RegexOptions.IgnoreCase | RegexOptions.Multiline | RegexOptions.Compiled);
        private static Type _serviceCache;
        private static Type _sqlConnection;

        public static IWpfTextView ActiveView()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            try
            {
                var tm = ServiceProvider.GlobalProvider.GetService(typeof(SVsTextManager)) as IVsTextManager;
                if (tm == null) return null;
                IVsTextView v;
                if (tm.GetActiveView(1, null, out v) != 0 || v == null) return null;
                var cm = ServiceProvider.GlobalProvider.GetService(typeof(SComponentModel)) as IComponentModel;
                return cm == null ? null : cm.GetService<IVsEditorAdaptersFactoryService>().GetWpfTextView(v);
            }
            catch (Exception ex)
            {
                Log.Warn("ActiveView failed", ex);
                return null;
            }
        }

        public static void Status(string text)
        {
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                var sb = ServiceProvider.GlobalProvider.GetService(typeof(SVsStatusbar)) as IVsStatusbar;
                if (sb == null) return;
                int frozen;
                sb.IsFrozen(out frozen);
                if (frozen == 0) sb.SetText(text ?? "");
            }
            catch { }
        }

        public static IntPtr MainWindowHandle()
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var shell = ServiceProvider.GlobalProvider.GetService(typeof(SVsUIShell)) as IVsUIShell;
            IntPtr h = IntPtr.Zero;
            if (shell != null) shell.GetDialogOwnerHwnd(out h);
            return h;
        }

        public static string StatusText()
        {
            try
            {
                var sb = ServiceProvider.GlobalProvider.GetService(typeof(SVsStatusbar)) as IVsStatusbar;
                string s = null;
                if (sb != null) sb.GetText(out s);
                return s;
            }
            catch { return null; }
        }

        /// <summary>Connection of the active query window, or null when it is not connected. Call on the UI thread.</summary>
        public static ActiveConnection GetActiveConnection(string scriptBeforeCaret)
        {
            try
            {
                if (_serviceCache == null) _serviceCache = R.FindType("Microsoft.SqlServer.Management.UI.VSIntegration.ServiceCache");
                if (_serviceCache == null) return null;
                object factory = R.GetStatic(_serviceCache, "ScriptFactory");
                object wnd = R.Get(factory, "CurrentlyActiveWndConnectionInfo");
                object ui = R.Get(wnd, "UIConnectionInfo");
                if (ui == null) return null;

                string server = R.Get(ui, "ServerName") as string;
                if (string.IsNullOrEmpty(server)) return null;
                string user = R.Get(ui, "UserName") as string;
                string password = R.Get(ui, "Password") as string;
                int auth = Convert.ToInt32(R.Get(ui, "AuthenticationType") ?? 0);
                var adv = R.Get(ui, "AdvancedOptions") as NameValueCollection;
                string database = adv != null ? adv["DATABASE"] : null;

                if (!string.IsNullOrEmpty(scriptBeforeCaret))
                {
                    var m = UseRegex.Matches(scriptBeforeCaret);
                    if (m.Count > 0) database = m[m.Count - 1].Groups["n"].Value;
                }
                if (string.IsNullOrEmpty(database)) database = "master";

                var b = new DbConnectionStringBuilder();
                b["Data Source"] = server;
                b["Initial Catalog"] = database;
                b["Application Name"] = "SlateGate";
                b["Connect Timeout"] = 10;
                switch (auth)
                {
                    case 0: b["Integrated Security"] = "True"; break;
                    case 1: b["User ID"] = user ?? ""; b["Password"] = password ?? ""; break;
                    case 2: b["Authentication"] = "Active Directory Password"; b["User ID"] = user ?? ""; b["Password"] = password ?? ""; break;
                    case 3: b["Authentication"] = "Active Directory Integrated"; break;
                    default:
                        b["Authentication"] = "Active Directory Interactive";
                        if (!string.IsNullOrEmpty(user)) b["User ID"] = user;
                        break;
                }
                if (adv != null)
                {
                    string enc = adv["ENCRYPT_CONNECTION"];
                    if (!string.IsNullOrEmpty(enc)) b["Encrypt"] = enc;
                    string trust = adv["TRUST_SERVER_CERTIFICATE"];
                    if (!string.IsNullOrEmpty(trust)) b["TrustServerCertificate"] = trust;
                    string host = adv["HOST_NAME_IN_CERTIFICATE"];
                    if (!string.IsNullOrEmpty(host)) b["HostNameInCertificate"] = host;
                }
                string cs = b.ConnectionString;

                return new ActiveConnection
                {
                    Server = server,
                    Database = database,
                    User = string.IsNullOrEmpty(user) ? Environment.UserName : user,
                    Factory = () => CreateConnection(cs),
                    ForDatabase = db =>
                    {
                        var other = new DbConnectionStringBuilder { ConnectionString = cs };
                        other["Initial Catalog"] = db;
                        string ocs = other.ConnectionString;
                        return () => CreateConnection(ocs);
                    },
                    Native = ui
                };
            }
            catch (Exception ex)
            {
                Log.Warn("GetActiveConnection failed", ex);
                return null;
            }
        }

        /// <summary>Schema of the connection's database, or null while it is loading. Other databases on the server load when first asked for.</summary>
        public static DatabaseMetadata Metadata(ActiveConnection conn)
        {
            if (conn == null) return null;
            var md = MetadataCache.Instance.Get(conn.Server, conn.Database, conn.Factory);
            if (md != null) md.OtherDatabase = db => MetadataCache.Instance.Get(conn.Server, db, conn.ForDatabase(db));
            return md;
        }

        /// <summary>Opens a new query window with the given text on the same connection. Returns false when SSMS does not cooperate.</summary>
        public static bool OpenScript(ActiveConnection conn, string text)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var before = ActiveView();
            object factory = R.GetStatic(_serviceCache, "ScriptFactory");
            if (factory == null) return false;
            var create = factory.GetType().GetMethods().FirstOrDefault(m =>
            {
                var a = m.GetParameters();
                return m.Name == "CreateNewBlankScript" && a.Length == 3 && a[0].ParameterType.IsEnum && a[1].ParameterType.IsInstanceOfType(conn.Native) && a[2].ParameterType.IsAssignableFrom(typeof(IDbConnection));
            });
            if (create == null) { Log.Warn("CreateNewBlankScript was not found in this SSMS version"); return false; }
            create.Invoke(factory, new[] { Enum.Parse(create.GetParameters()[0].ParameterType, "Sql"), conn.Native, null });
            var view = ActiveView();
            // Never write into the window the user came from.
            if (view == null || view == before || !IsSql(view)) return false;
            view.TextBuffer.Insert(0, text);
            view.Caret.MoveTo(new Microsoft.VisualStudio.Text.SnapshotPoint(view.TextSnapshot, 0));
            view.Caret.EnsureVisible();
            return true;
        }

        private static DbConnection CreateConnection(string connectionString)
        {
            if (_sqlConnection == null)
            {
                _sqlConnection = R.FindType("Microsoft.Data.SqlClient.SqlConnection");
                if (_sqlConnection == null)
                {
                    // Not loaded yet in this process: ask the runtime for it, then fall back to System.Data.
                    try { _sqlConnection = Assembly.Load("Microsoft.Data.SqlClient").GetType("Microsoft.Data.SqlClient.SqlConnection"); } catch { }
                }
                if (_sqlConnection == null) _sqlConnection = typeof(System.Data.SqlClient.SqlConnection);
                Log.Info("Using connection type " + _sqlConnection.AssemblyQualifiedName);
            }
            return (DbConnection)Activator.CreateInstance(_sqlConnection, connectionString);
        }

        public static bool IsSql(IWpfTextView view)
        {
            return view != null && view.TextBuffer.ContentType.IsOfType("SQL");
        }
    }
}
