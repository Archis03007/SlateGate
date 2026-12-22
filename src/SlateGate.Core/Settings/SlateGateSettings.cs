using System;
using System.Collections.Generic;
using System.IO;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Formatting;
using SlateGate.Core.Util;

namespace SlateGate.Core.Settings
{
    /// <summary>User settings, stored as JSON in %APPDATA%\SlateGate\settings.json so they can be shared between colleagues.</summary>
    public sealed class SlateGateSettings
    {
        public FormatOptions Format = new FormatOptions();

        public bool AutoCaseKeywords = true;        // select -> SELECT while typing (uses the formatting case options)
        public bool CompletionEnabled = true;
        public bool AutoTrigger = true;
        public int MinTriggerLength = 1;
        public bool QualifyObjectsWithSchema = true;
        public bool AutoAlias = true;
        public bool AliasUseAs = true;              // dbo.Customers AS c  vs  dbo.Customers c
        public bool QualifyColumns = true;          // prefix columns with alias when several tables are in scope
        public bool SuppressBuiltInAutoList = true; // turn off SSMS "auto list members" so the two popups do not fight
        public bool CommitOnSpace = false;
        public bool SnippetsEnabled = true;
        public bool GridAggregatesEnabled = true;
        public bool LearnFromUsage = true;  // items you pick often move up
        public bool TypoTolerant = true;  // custmer finds Customers
        public bool SmartJoins = true;  // joins from existing code and matching column names
        public bool SuggestLookupValues = false;  // reads rows from small lookup tables, so opt-in
        public bool AutoRefreshSchema = true;  // reload when an object is created, altered or dropped
        public bool SignatureHelpEnabled = true;
        public bool HoverInfoEnabled = true;
        public bool LiveWarnings = true;
        public bool CheckForUpdates = true;  // asks GitHub for the latest version number once a day
        public bool VerboseLog = false;

        public static string Folder
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SlateGate"); }
        }

        public static string FilePath { get { return Path.Combine(Folder, "settings.json"); } }

        public static SlateGateSettings Current { get; private set; } = new SlateGateSettings();

        public static event EventHandler Changed;

        public static SlateGateSettings Load()
        {
            var s = new SlateGateSettings();
            try
            {
                if (File.Exists(FilePath)) s.Read(Json.ParseObject(File.ReadAllText(FilePath)));
            }
            catch (Exception ex)
            {
                Log.Error("Could not read settings, using defaults", ex);
            }
            Current = s;
            Log.Verbose = s.VerboseLog;
            return s;
        }

        public void Save()
        {
            try
            {
                Directory.CreateDirectory(Folder);
                File.WriteAllText(FilePath, Json.Write(ToDictionary()));
            }
            catch (Exception ex)
            {
                Log.Error("Could not save settings", ex);
            }
            Current = this;
            Log.Verbose = VerboseLog;
            var h = Changed;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void Read(Dictionary<string, object> d)
        {
            object fo;
            var f = d.TryGetValue("format", out fo) ? fo as Dictionary<string, object> : null;
            if (f != null)
            {
                Format.KeywordCase = Json.Enum(f, "keywordCase", Format.KeywordCase);
                Format.FunctionCase = Json.Enum(f, "functionCase", Format.FunctionCase);
                Format.DataTypeCase = Json.Enum(f, "dataTypeCase", Format.DataTypeCase);
                Format.IndentSize = Math.Max(1, Math.Min(16, Json.Int(f, "indentSize", Format.IndentSize)));
                Format.UseTabs = Json.Bool(f, "useTabs", Format.UseTabs);
                Format.LeadingCommas = Json.Bool(f, "leadingCommas", Format.LeadingCommas);
                Format.SelectListOnNewLine = Json.Bool(f, "selectListOnNewLine", Format.SelectListOnNewLine);
                Format.IndentJoins = Json.Bool(f, "indentJoins", Format.IndentJoins);
                Format.BreakAndOr = Json.Bool(f, "breakAndOr", Format.BreakAndOr);
                Format.MaxInlineParenLength = Math.Max(20, Json.Int(f, "maxInlineParenLength", Format.MaxInlineParenLength));
                Format.PreserveBlankLines = Json.Bool(f, "preserveBlankLines", Format.PreserveBlankLines);
            }
            AutoCaseKeywords = Json.Bool(d, "autoCaseKeywords", AutoCaseKeywords);
            CompletionEnabled = Json.Bool(d, "completionEnabled", CompletionEnabled);
            AutoTrigger = Json.Bool(d, "autoTrigger", AutoTrigger);
            MinTriggerLength = Math.Max(1, Json.Int(d, "minTriggerLength", MinTriggerLength));
            QualifyObjectsWithSchema = Json.Bool(d, "qualifyObjectsWithSchema", QualifyObjectsWithSchema);
            AutoAlias = Json.Bool(d, "autoAlias", AutoAlias);
            AliasUseAs = Json.Bool(d, "aliasUseAs", AliasUseAs);
            QualifyColumns = Json.Bool(d, "qualifyColumns", QualifyColumns);
            SuppressBuiltInAutoList = Json.Bool(d, "suppressBuiltInAutoList", SuppressBuiltInAutoList);
            CommitOnSpace = Json.Bool(d, "commitOnSpace", CommitOnSpace);
            SnippetsEnabled = Json.Bool(d, "snippetsEnabled", SnippetsEnabled);
            GridAggregatesEnabled = Json.Bool(d, "gridAggregatesEnabled", GridAggregatesEnabled);
            LearnFromUsage = Json.Bool(d, "learnFromUsage", LearnFromUsage);
            TypoTolerant = Json.Bool(d, "typoTolerant", TypoTolerant);
            SmartJoins = Json.Bool(d, "smartJoins", SmartJoins);
            SuggestLookupValues = Json.Bool(d, "suggestLookupValues", SuggestLookupValues);
            AutoRefreshSchema = Json.Bool(d, "autoRefreshSchema", AutoRefreshSchema);
            SignatureHelpEnabled = Json.Bool(d, "signatureHelpEnabled", SignatureHelpEnabled);
            HoverInfoEnabled = Json.Bool(d, "hoverInfoEnabled", HoverInfoEnabled);
            LiveWarnings = Json.Bool(d, "liveWarnings", LiveWarnings);
            CheckForUpdates = Json.Bool(d, "checkForUpdates", CheckForUpdates);
            VerboseLog = Json.Bool(d, "verboseLog", VerboseLog);
        }

        public Dictionary<string, object> ToDictionary()
        {
            return new Dictionary<string, object>
            {
                { "format", new Dictionary<string, object>
                    {
                        { "keywordCase", Format.KeywordCase }, { "functionCase", Format.FunctionCase }, { "dataTypeCase", Format.DataTypeCase },
                        { "indentSize", Format.IndentSize }, { "useTabs", Format.UseTabs }, { "leadingCommas", Format.LeadingCommas },
                        { "selectListOnNewLine", Format.SelectListOnNewLine }, { "indentJoins", Format.IndentJoins },
                        { "breakAndOr", Format.BreakAndOr }, { "maxInlineParenLength", Format.MaxInlineParenLength },
                        { "preserveBlankLines", Format.PreserveBlankLines }
                    } },
                { "autoCaseKeywords", AutoCaseKeywords }, { "completionEnabled", CompletionEnabled }, { "autoTrigger", AutoTrigger }, { "minTriggerLength", MinTriggerLength },
                { "qualifyObjectsWithSchema", QualifyObjectsWithSchema }, { "autoAlias", AutoAlias }, { "aliasUseAs", AliasUseAs }, { "qualifyColumns", QualifyColumns },
                { "suppressBuiltInAutoList", SuppressBuiltInAutoList }, { "commitOnSpace", CommitOnSpace },
                { "learnFromUsage", LearnFromUsage },
                { "typoTolerant", TypoTolerant },
                { "smartJoins", SmartJoins },
                { "suggestLookupValues", SuggestLookupValues },
                { "autoRefreshSchema", AutoRefreshSchema },
                { "signatureHelpEnabled", SignatureHelpEnabled },
                { "hoverInfoEnabled", HoverInfoEnabled },
                { "liveWarnings", LiveWarnings },
                { "checkForUpdates", CheckForUpdates },
                { "snippetsEnabled", SnippetsEnabled }, { "gridAggregatesEnabled", GridAggregatesEnabled }, { "verboseLog", VerboseLog }
            };
        }
    }
}
