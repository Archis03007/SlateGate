using System;
using System.IO;
using System.Text;

namespace SlateGate.Core.Diagnostics
{
    /// <summary>
    /// Tiny file logger. Never throws: a logging failure must not take the host (SSMS) down.
    /// Logs go to %LOCALAPPDATA%\SlateGate\logs\slategate-yyyyMMdd.log.
    /// </summary>
    public static class Log
    {
        private static readonly object Gate = new object();
        private static string _directory;

        public static bool Verbose { get; set; }

        public static string Directory
        {
            get
            {
                if (_directory == null)
                {
                    _directory = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "SlateGate", "logs");
                }
                return _directory;
            }
            set { _directory = value; }
        }

        public static string CurrentFile
        {
            get { return Path.Combine(Directory, "slategate-" + DateTime.Now.ToString("yyyyMMdd") + ".log"); }
        }

        public static void Info(string message) { Write("INFO ", message, null); }

        public static void Debug(string message)
        {
            if (Verbose) Write("DEBUG", message, null);
        }

        public static void Warn(string message, Exception ex = null) { Write("WARN ", message, ex); }

        public static void Error(string message, Exception ex = null) { Write("ERROR", message, ex); }

        private static void Write(string level, string message, Exception ex)
        {
            try
            {
                var sb = new StringBuilder();
                sb.Append(DateTime.Now.ToString("HH:mm:ss.fff")).Append(' ').Append(level).Append(' ').Append(message);
                if (ex != null) sb.Append(" :: ").Append(ex);
                sb.AppendLine();
                lock (Gate)
                {
                    System.IO.Directory.CreateDirectory(Directory);
                    File.AppendAllText(CurrentFile, sb.ToString(), Encoding.UTF8);
                }
            }
            catch
            {
                // Swallow: logging is best effort.
            }
        }

        /// <summary>Deletes log files older than the given number of days. Best effort.</summary>
        public static void Prune(int keepDays)
        {
            try
            {
                if (!System.IO.Directory.Exists(Directory)) return;
                foreach (var f in System.IO.Directory.GetFiles(Directory, "slategate-*.log"))
                {
                    if (File.GetLastWriteTime(f) < DateTime.Now.AddDays(-keepDays)) File.Delete(f);
                }
            }
            catch
            {
            }
        }
    }
}
