using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text.RegularExpressions;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Util;

namespace SlateGate.Core.Updates
{
    /// <summary>
    /// Asks GitHub which SlateGate release is the latest. Reads only where the "latest release" page redirects to, so there is
    /// no API key and no rate limit, and nothing about the user is sent. Never throws.
    /// </summary>
    public sealed class UpdateChecker
    {
        private const string Releases = "https://github.com/Archis03007/SlateGate/releases";
        private static readonly TimeSpan Interval = TimeSpan.FromHours(24), RetryAfterFailure = TimeSpan.FromHours(4);

        private readonly object _gate = new object();
        private readonly string _file;
        private readonly Func<string, string> _redirect;
        private readonly Func<DateTime> _now;
        private DateTime _checked, _failed, _shown;
        private Version _latest, _skipped;

        public Version Current { get; private set; }

        public UpdateChecker(Version current) : this(current, DefaultFile, Redirect, () => DateTime.UtcNow) { }

        /// <summary>For tests: "redirect" returns where a page redirects to, or null.</summary>
        public UpdateChecker(Version current, string file, Func<string, string> redirect, Func<DateTime> now)
        {
            Current = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
            _file = file;
            _redirect = redirect;
            _now = now;
            Load();
        }

        private static string DefaultFile
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SlateGate", "update.json"); }
        }

        /// <summary>The newer version found, or null. Also right after a restart, without asking GitHub again.</summary>
        public Version Available { get { lock (_gate) return _latest != null && _latest > Current ? _latest : null; } }

        /// <summary>The newer version, unless the user chose to skip it.</summary>
        public Version Offered { get { lock (_gate) { var v = Available; return v != null && !v.Equals(_skipped) ? v : null; } } }

        /// <summary>The bar appears at most once a day. The menu entry stays visible in between.</summary>
        public bool ShouldShowBar { get { lock (_gate) return Offered != null && Passed(_shown, Interval); } }

        public bool IsDue { get { lock (_gate) return Passed(_checked, Interval) && Passed(_failed, RetryAfterFailure); } }

        /// <summary>A time in the future means the clock was changed, and must not stop the checks.</summary>
        private bool Passed(DateTime since, TimeSpan time) { var now = _now(); return since > now || now - since >= time; }

        public static string PageFor(Version version) { return Releases + "/tag/v" + version.ToString(3); }

        /// <summary>Asks GitHub now. False when it could not be reached. Blocks: call it on a background thread.</summary>
        public bool Check()
        {
            try
            {
                string url = Releases + "/latest";
                Version found = null;
                // More than one step only when the repository was renamed.
                for (int hop = 0; hop < 4 && url != null; hop++)
                {
                    url = _redirect(url);
                    if (url == null || !url.StartsWith("https://github.com/", StringComparison.OrdinalIgnoreCase)) throw new WebException("another site answered");
                    found = VersionIn(url);
                    if (found != null || !url.EndsWith("/releases/latest", StringComparison.OrdinalIgnoreCase)) break;
                }
                lock (_gate)
                {
                    _checked = _now();
                    _failed = DateTime.MinValue;
                    _latest = found;
                    Save();
                }
                Log.Info("Update check: latest release is " + (found == null ? "unknown" : found.ToString(3)));
                return found != null;
            }
            catch (Exception ex)
            {
                lock (_gate) _failed = _now();
                Log.Info("Update check: GitHub could not be reached (" + ex.Message + ")");
                return false;
            }
        }

        public void Skip(Version version) { lock (_gate) { _skipped = version; Save(); } }

        public void BarShown() { lock (_gate) { _shown = _now(); Save(); } }

        /// <summary>The version at the end of a release address. Null for anything but vMAJOR.MINOR.PATCH.</summary>
        public static Version VersionIn(string url)
        {
            var m = Regex.Match(url ?? "", @"/releases/tag/v(\d{1,6}\.\d{1,6}\.\d{1,6})$", RegexOptions.CultureInvariant);
            return m.Success ? new Version(m.Groups[1].Value) : null;
        }

        private static string Redirect(string url)
        {
            var request = (HttpWebRequest)WebRequest.Create(url);
            request.Method = "HEAD";
            request.AllowAutoRedirect = false;
            request.UserAgent = "SlateGate";
            request.Timeout = 15000;
            using (var response = (HttpWebResponse)request.GetResponse())
            {
                string location = response.Headers[HttpResponseHeader.Location];
                // A company proxy or sign-in page may answer instead of GitHub.
                if (location == null) throw new WebException("unexpected answer " + (int)response.StatusCode);
                return new Uri(new Uri(url), location).AbsoluteUri;
            }
        }

        // ------------------------------------------------------------ remembered between sessions

        private void Load()
        {
            try
            {
                if (!File.Exists(_file)) return;
                var d = Json.ParseObject(File.ReadAllText(_file));
                _checked = Time(d, "checked");
                _shown = Time(d, "shown");
                _latest = Ver(d, "latest");
                _skipped = Ver(d, "skipped");
            }
            catch (Exception ex) { Log.Warn("Could not read " + _file, ex); }
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_file));
                File.WriteAllText(_file, Json.Write(new Dictionary<string, object>
                {
                    { "checked", _checked.ToString("s", CultureInfo.InvariantCulture) }, { "shown", _shown.ToString("s", CultureInfo.InvariantCulture) },
                    { "latest", _latest == null ? "" : _latest.ToString(3) }, { "skipped", _skipped == null ? "" : _skipped.ToString(3) }
                }));
            }
            catch (Exception ex) { Log.Warn("Could not save " + _file, ex); }
        }

        private static DateTime Time(Dictionary<string, object> d, string key)
        {
            object o;
            DateTime t;
            return d.TryGetValue(key, out o) && DateTime.TryParseExact(o as string, "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out t) ? t : DateTime.MinValue;
        }

        private static Version Ver(Dictionary<string, object> d, string key)
        {
            object o;
            Version v;
            return d.TryGetValue(key, out o) && Version.TryParse(o as string, out v) && v.Build >= 0 ? v : null;
        }
    }
}
