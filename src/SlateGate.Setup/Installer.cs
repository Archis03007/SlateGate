using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using System.Xml;

namespace SlateGate.Setup
{
    internal sealed class SsmsInstance
    {
        public string Name;
        public string Path;          // ...\Release
        public string InstanceId;    // may be null when found without vswhere
        public string InstalledVersion;
        public string Installer { get { return System.IO.Path.Combine(Path, @"Common7\IDE\VSIXInstaller.exe"); } }
        public override string ToString() { return Name; }
    }

    internal sealed class StepResult
    {
        public bool Ok;
        public string Message;
    }

    internal static class Installer
    {
        public const string ExtensionId = "SlateGate.4e1b9c63-7a25-4f0d-b8e6-0c3d5a7f2b19";

        public static string Version
        {
            get
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                return v.Major + "." + v.Minor + "." + v.Build;
            }
        }

        public static bool SsmsRunning()
        {
            return Process.GetProcessesByName("Ssms").Length > 0;
        }

        public static List<SsmsInstance> FindSsms()
        {
            var list = new List<SsmsInstance>();
            try
            {
                string vswhere = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), @"Microsoft Visual Studio\Installer\vswhere.exe");
                if (File.Exists(vswhere))
                {
                    string json = Run(vswhere, "-all -prerelease -products Microsoft.VisualStudio.Product.Ssms -format json -utf8");
                    var arr = new JavaScriptSerializer().DeserializeObject(json) as object[];
                    if (arr != null)
                    {
                        foreach (var o in arr.OfType<Dictionary<string, object>>())
                        {
                            object path, id, name;
                            o.TryGetValue("installationPath", out path);
                            o.TryGetValue("instanceId", out id);
                            o.TryGetValue("displayName", out name);
                            if (path == null) continue;
                            list.Add(new SsmsInstance { Path = path.ToString(), InstanceId = id as string, Name = (name as string) ?? "SQL Server Management Studio" });
                        }
                    }
                }
            }
            catch { }
            if (list.Count == 0)
            {
                string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
                foreach (var v in new[] { "22", "21" })
                {
                    string p = System.IO.Path.Combine(pf, "Microsoft SQL Server Management Studio " + v, "Release");
                    if (File.Exists(System.IO.Path.Combine(p, @"Common7\IDE\SSMS.exe")))
                        list.Add(new SsmsInstance { Path = p, Name = "SQL Server Management Studio " + v });
                }
            }
            list.RemoveAll(i => !File.Exists(i.Installer));
            foreach (var i in list) i.InstalledVersion = InstalledVersion(i);
            return list;
        }

        /// <summary>Version of SlateGate installed for the current user in this SSMS, or null.</summary>
        private static string InstalledVersion(SsmsInstance i)
        {
            try
            {
                string root = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Microsoft\SSMS");
                if (!Directory.Exists(root)) return null;
                IEnumerable<string> hives = Directory.GetDirectories(root);
                if (!string.IsNullOrEmpty(i.InstanceId)) hives = hives.Where(h => h.EndsWith("_" + i.InstanceId, StringComparison.OrdinalIgnoreCase));
                foreach (var hive in hives)
                {
                    string ext = System.IO.Path.Combine(hive, "Extensions");
                    if (!Directory.Exists(ext)) continue;
                    foreach (var dir in Directory.GetDirectories(ext))
                    {
                        string m = System.IO.Path.Combine(dir, "extension.vsixmanifest");
                        if (!File.Exists(m)) continue;
                        var doc = new XmlDocument();
                        doc.Load(m);
                        var ns = new XmlNamespaceManager(doc.NameTable);
                        ns.AddNamespace("v", "http://schemas.microsoft.com/developer/vsx-schema/2011");
                        var idn = doc.SelectSingleNode("//v:Metadata/v:Identity", ns) as XmlElement;
                        if (idn != null && idn.GetAttribute("Id") == ExtensionId) return idn.GetAttribute("Version");
                    }
                }
            }
            catch { }
            return null;
        }

        private static string ExtractVsix()
        {
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SlateGate-Setup");
            Directory.CreateDirectory(dir);
            string path = System.IO.Path.Combine(dir, "SlateGate-" + Version + ".vsix");
            using (var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("SlateGate.vsix"))
            using (var f = File.Create(path))
                s.CopyTo(f);
            return path;
        }

        public static StepResult Install(SsmsInstance i)
        {
            string vsix = ExtractVsix();
            var args = "/quiet " + (i.InstanceId != null ? "/instanceIds:" + i.InstanceId + " " : "") + "\"" + vsix + "\"";
            int code = RunWait(i.Installer, args);
            switch (code)
            {
                case 0: return new StepResult { Ok = true, Message = i.Name + ": installed." };
                case 1001: return new StepResult { Ok = true, Message = i.Name + ": this version is already installed." };
                case 2004: return new StepResult { Message = i.Name + ": SSMS is still running. Close it and try again." };
                default: return new StepResult { Message = i.Name + ": installer failed (code " + code + "). " + LogHint() };
            }
        }

        public static StepResult Uninstall(SsmsInstance i)
        {
            var args = "/quiet " + (i.InstanceId != null ? "/instanceIds:" + i.InstanceId + " " : "") + "/uninstall:" + ExtensionId;
            int code = RunWait(i.Installer, args);
            switch (code)
            {
                case 0: return new StepResult { Ok = true, Message = i.Name + ": removed." };
                case 1002: return new StepResult { Ok = true, Message = i.Name + ": SlateGate was not installed." };
                case 2004: return new StepResult { Message = i.Name + ": SSMS is still running. Close it and try again." };
                default: return new StepResult { Message = i.Name + ": uninstall failed (code " + code + "). " + LogHint() };
            }
        }

        private static string LogHint()
        {
            return "Details: newest dd_VSIXInstaller_*.log in " + System.IO.Path.GetTempPath();
        }

        private static int RunWait(string exe, string args)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true }))
            {
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        private static string Run(string exe, string args)
        {
            var psi = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true,
                StandardOutputEncoding = System.Text.Encoding.UTF8
            };
            using (var p = Process.Start(psi))
            {
                string s = p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                return s;
            }
        }
    }
}
