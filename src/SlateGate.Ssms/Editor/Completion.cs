using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Media;
using Microsoft.VisualStudio;
using Microsoft.VisualStudio.Editor;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.OLE.Interop;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.TextManager.Interop;
using Microsoft.VisualStudio.Utilities;
using SlateGate.Core.Completion;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Formatting;
using SlateGate.Core.Settings;
using SlateGate.Core.Snippets;
using SlateGate.Core.Sql;

namespace SlateGate.Ssms.Editor
{
    internal static class SgKeys
    {
        public const string Result = "SlateGate.CompletionResult";
        public const string Soft = "SlateGate.SoftSelection";
        public const string Signature = "SlateGate.Signature";
    }

    internal sealed class SgCompletion : Completion
    {
        public readonly CompletionItem Item;
        public SgCompletion(CompletionItem item, ImageSource icon)
            : base(item.Display, item.Insert, item.Description, icon, item.Kind.ToString())
        {
            Item = item;
        }
    }

    internal sealed class SgCompletionSet : CompletionSet
    {
        private readonly List<SgCompletion> _all;
        private readonly BulkObservableCollection<Completion> _visible = new BulkObservableCollection<Completion>();

        // Opened by itself after a space: Enter must still start a new line until the user picks something. Tab accepts.
        private readonly bool _soft;

        public SgCompletionSet(ITrackingSpan applicableTo, List<SgCompletion> all, bool soft)
            : base("SlateGate", "SlateGate", applicableTo, null, null)
        {
            _all = all;
            _soft = soft;
            Refresh();
        }

        public override IList<Completion> Completions { get { return _visible; } }

        public string Typed
        {
            get { return SqlKeywords.Unquote(ApplicableTo.GetText(ApplicableTo.TextBuffer.CurrentSnapshot)); }
        }

        public override void Filter() { Refresh(); }
        public override void SelectBestMatch() { Refresh(); }
        public override void Recalculate() { Refresh(); }

        private void Refresh()
        {
            string typed = Typed;
            var hits = Matcher.Rank(_all, c => c.Item, typed, SlateGateSettings.Current.TypoTolerant);
            bool guess = typed.Length > 0 && hits.Count > 0 && hits[0].Value < Matcher.TypoLimit;
            var ranked = hits.Take(400).Select(x => (Completion)x.Key).ToList();
            _visible.BeginBulkOperation();
            try
            {
                _visible.Clear();
                _visible.AddRange(ranked);
            }
            finally { _visible.EndBulkOperation(); }
            SelectionStatus = ranked.Count > 0
                ? new CompletionSelectionStatus(ranked[0], !guess && !(_soft && typed.Length == 0), ranked.Count == 1 && !guess)
                : new CompletionSelectionStatus(null, false, false);
        }
    }

    [Export(typeof(ICompletionSourceProvider))]
    [ContentType("SQL")]
    [Name("SlateGate completion")]
    [Order(Before = "default")]
    internal sealed class SgCompletionSourceProvider : ICompletionSourceProvider
    {
        [Import] internal IGlyphService Glyphs { get; set; }

        public ICompletionSource TryCreateCompletionSource(ITextBuffer textBuffer)
        {
            return new SgCompletionSource(this, textBuffer);
        }
    }

    internal sealed class SgCompletionSource : ICompletionSource
    {
        private readonly SgCompletionSourceProvider _provider;
        private readonly ITextBuffer _buffer;
        private readonly Dictionary<ItemKind, ImageSource> _icons = new Dictionary<ItemKind, ImageSource>();

        public SgCompletionSource(SgCompletionSourceProvider provider, ITextBuffer buffer)
        {
            _provider = provider;
            _buffer = buffer;
        }

        private ImageSource Icon(ItemKind kind)
        {
            ImageSource img;
            if (_icons.TryGetValue(kind, out img)) return img;
            StandardGlyphGroup g;
            switch (kind)
            {
                case ItemKind.Table: g = StandardGlyphGroup.GlyphGroupStruct; break;
                case ItemKind.View: g = StandardGlyphGroup.GlyphGroupInterface; break;
                case ItemKind.Column: g = StandardGlyphGroup.GlyphGroupField; break;
                case ItemKind.Function: case ItemKind.Procedure: g = StandardGlyphGroup.GlyphGroupMethod; break;
                case ItemKind.Schema: g = StandardGlyphGroup.GlyphGroupNamespace; break;
                case ItemKind.Database: g = StandardGlyphGroup.GlyphAssembly; break;
                case ItemKind.Snippet: g = StandardGlyphGroup.GlyphCSharpExpansion; break;
                case ItemKind.Alias: case ItemKind.Variable: g = StandardGlyphGroup.GlyphGroupVariable; break;
                case ItemKind.Join: g = StandardGlyphGroup.GlyphGroupOperator; break;
                case ItemKind.Parameter: g = StandardGlyphGroup.GlyphGroupVariable; break;
                case ItemKind.Value: g = StandardGlyphGroup.GlyphGroupEnumMember; break;
                case ItemKind.Autofill: g = StandardGlyphGroup.GlyphCSharpExpansion; break;
                default: g = StandardGlyphGroup.GlyphKeyword; break;
            }
            try { img = _provider.Glyphs.GetGlyph(g, StandardGlyphItem.GlyphItemPublic); } catch { img = null; }
            _icons[kind] = img;
            return img;
        }

        public void AugmentCompletionSession(ICompletionSession session, IList<CompletionSet> completionSets)
        {
            // Only sessions started by SlateGate carry a result; SSMS' own sessions are left alone.
            CompletionResult result;
            if (!session.Properties.TryGetProperty(SgKeys.Result, out result) || result == null) return;
            var snapshot = _buffer.CurrentSnapshot;
            if (result.ReplaceStart + result.ReplaceLength > snapshot.Length) return;
            var span = snapshot.CreateTrackingSpan(new Span(result.ReplaceStart, result.ReplaceLength), SpanTrackingMode.EdgeInclusive);
            var all = result.Items.Select(i => new SgCompletion(i, Icon(i.Kind))).ToList();
            completionSets.Add(new SgCompletionSet(span, all, session.Properties.ContainsProperty(SgKeys.Soft)));
        }

        public void Dispose() { }
    }

    [Export(typeof(IVsTextViewCreationListener))]
    [ContentType("SQL")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    [Name("SlateGate completion controller")]
    internal sealed class SgViewListener : IVsTextViewCreationListener
    {
        [Import] internal IVsEditorAdaptersFactoryService Adapters { get; set; }
        [Import] internal ICompletionBroker Broker { get; set; }
        [Import] internal ISignatureHelpBroker SignatureBroker { get; set; }

        private static bool _nativeHandled;

        public void VsTextViewCreated(IVsTextView textViewAdapter)
        {
            try
            {
                SgServices.EnsureLoaded();
                var view = Adapters.GetWpfTextView(textViewAdapter);
                if (view == null) return;
                var filter = new SgCommandFilter(view, Broker, SignatureBroker);
                IOleCommandTarget next;
                if (textViewAdapter.AddCommandFilter(filter, out next) == VSConstants.S_OK) filter.Next = next;
                SuppressNativeAutoList(textViewAdapter);
            }
            catch (Exception ex)
            {
                Log.Error("VsTextViewCreated failed", ex);
            }
        }

        /// <summary>Turns off SSMS' own "Auto list members" and "Parameter information" for T-SQL so two popups do not compete.</summary>
        private static void SuppressNativeAutoList(IVsTextView adapter)
        {
            var s = SlateGateSettings.Current;
            if (_nativeHandled || !s.CompletionEnabled || !s.SuppressBuiltInAutoList) return;
            _nativeHandled = true;
            try
            {
                ThreadHelper.ThrowIfNotOnUIThread();
                IVsTextLines lines;
                if (adapter.GetBuffer(out lines) != VSConstants.S_OK || lines == null) return;
                Guid lang;
                if (lines.GetLanguageServiceID(out lang) != VSConstants.S_OK) return;
                var tm = ServiceProvider.GlobalProvider.GetService(typeof(SVsTextManager)) as IVsTextManager4;
                if (tm == null) return;
                var prefs = new LANGPREFERENCES3[1];
                prefs[0].guidLang = lang;
                if (tm.GetUserPreferences4(null, prefs, null) != VSConstants.S_OK) return;
                bool list = prefs[0].fAutoListMembers != 0, parameters = s.SignatureHelpEnabled && prefs[0].fAutoListParams != 0;
                if (list || parameters)
                {
                    prefs[0].fAutoListMembers = 0;
                    if (parameters) prefs[0].fAutoListParams = 0;
                    int hr = tm.SetUserPreferences4(null, prefs, null);
                    Log.Info("Turned off SSMS built-in 'Auto list members'" + (parameters ? " and 'Parameter information'" : "") + " for language " + lang + " (hr=" + hr + ")");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("Could not change SSMS auto list members", ex);
            }
        }
    }

    internal sealed class SgCommandFilter : IOleCommandTarget
    {
        private static readonly HashSet<string> SpaceTriggers = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "FROM", "JOIN", "INTO", "UPDATE", "EXEC", "EXECUTE", "USE", "ON", "APPLY", "TABLE" };

        private readonly IWpfTextView _view;
        private readonly ICompletionBroker _broker;
        private ICompletionSession _session;
        private readonly ISignatureHelpBroker _signatureBroker;
        private ISignatureHelpSession _signature;
        private ITrackingPoint _signatureOpen;     // the "(" the signature belongs to

        public IOleCommandTarget Next;

        public SgCommandFilter(IWpfTextView view, ICompletionBroker broker, ISignatureHelpBroker signatureBroker)
        {
            _view = view;
            _broker = broker;
            _signatureBroker = signatureBroker;
            _view.Caret.PositionChanged += OnCaretMoved;
            _view.Closed += (s, e) => _view.Caret.PositionChanged -= OnCaretMoved;
        }

        private static SgCompletion Selected(SgCompletionSet set, bool acceptSoft)
        {
            return set != null && set.SelectionStatus != null && (set.SelectionStatus.IsSelected || acceptSoft) ? set.SelectionStatus.Completion as SgCompletion : null;
        }

        private static bool IsGoToDefinition(Guid group, uint id)
        {
            return group == VSConstants.GUID_VSStandardCommandSet97 && id == (uint)VSConstants.VSStd97CmdID.GotoDefn;
        }

        /// <summary>SlateGate's version of the editor's own multiple cursor commands, which do not know SQL. Null for any other command.</summary>
        private static Action<IWpfTextView> MultiCursorCommand(Guid group, uint id)
        {
            if (group != EditorCommandSet) return null;
            switch (id)
            {
                case 4: return MultiCursorCommands.AddNext;         // InsertNextMatchingCaret
                case 5: return MultiCursorCommands.AddAll;          // InsertCaretsAtAllMatching
                case 24: return MultiCursorCommands.RemoveLast;     // RemoveLastSecondaryCaret
                case 25: return MultiCursorCommands.SkipNext;       // MoveLastCaretDown
                case 84: return MultiCursorCommands.ExtendRight;    // MoveToNextSubWordExtend
                case 85: return MultiCursorCommands.ExtendLeft;     // MoveToPreviousSubWordExtend
                default: return null;
            }
        }

        private static readonly Guid EditorCommandSet = new Guid("160961B3-909D-4B28-9353-A1BEF587B4A6");

        private bool HasSession { get { return _session != null && !_session.IsDismissed; } }

        public int QueryStatus(ref Guid pguidCmdGroup, uint cCmds, OLECMD[] prgCmds, IntPtr pCmdText)
        {
            if (cCmds == 1 && prgCmds != null && (IsGoToDefinition(pguidCmdGroup, prgCmds[0].cmdID) || MultiCursorCommand(pguidCmdGroup, prgCmds[0].cmdID) != null))
            {
                prgCmds[0].cmdf = (uint)(OLECMDF.OLECMDF_SUPPORTED | OLECMDF.OLECMDF_ENABLED);
                return VSConstants.S_OK;
            }
            return Next != null ? Next.QueryStatus(ref pguidCmdGroup, cCmds, prgCmds, pCmdText) : (int)Constants.OLECMDERR_E_NOTSUPPORTED;
        }

        public int Exec(ref Guid pguidCmdGroup, uint nCmdID, uint nCmdexecopt, IntPtr pvaIn, IntPtr pvaOut)
        {
            if (Next == null) return (int)Constants.OLECMDERR_E_NOTSUPPORTED;
            var settings = SlateGateSettings.Current;
            if (IsGoToDefinition(pguidCmdGroup, nCmdID))
            {
                try { EditorCommands.GoToDefinition(); } catch (Exception ex) { Log.Error("Go to definition failed", ex); }
                return VSConstants.S_OK;
            }
            var multi = MultiCursorCommand(pguidCmdGroup, nCmdID);
            if (multi != null && SsmsBridge.IsSql(_view))
            {
                try { multi(_view); } catch (Exception ex) { Log.Error("Multiple cursors failed", ex); }
                return VSConstants.S_OK;
            }
            if (pguidCmdGroup != VSConstants.VSStd2K || VsShellUtilities.IsInAutomationFunction(ServiceProvider.GlobalProvider))
                return Next.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);

            var cmd = (VSConstants.VSStd2KCmdID)nCmdID;
            char ch = '\0';
            try
            {
                if (cmd == VSConstants.VSStd2KCmdID.TYPECHAR && pvaIn != IntPtr.Zero)
                    ch = (char)(ushort)Marshal.GetObjectForNativeVariant(pvaIn);

                switch (cmd)
                {
                    case VSConstants.VSStd2KCmdID.RETURN:
                    case VSConstants.VSStd2KCmdID.TAB:
                        if (HasSession)
                        {
                            var set = _session.SelectedCompletionSet as SgCompletionSet;
                            var sel = Selected(set, cmd == VSConstants.VSStd2KCmdID.TAB);
                            bool sameAsTyped = sel != null && sel.Item.Kind != ItemKind.Snippet && cmd == VSConstants.VSStd2KCmdID.RETURN
                                && string.Equals(sel.Item.Insert, set.Typed, StringComparison.OrdinalIgnoreCase);
                            if (sel != null && !sameAsTyped) { Commit(sel, set); return VSConstants.S_OK; }
                            _session.Dismiss();
                        }
                        else if (cmd == VSConstants.VSStd2KCmdID.TAB && settings.SnippetsEnabled && TryExpandSnippetAtCaret())
                        {
                            return VSConstants.S_OK;
                        }
                        break;

                    case VSConstants.VSStd2KCmdID.CANCEL:
                        if (HasSession) { _session.Dismiss(); return VSConstants.S_OK; }
                        if (_signature != null) { _signature.Dismiss(); return VSConstants.S_OK; }
                        if (MultiCursorCommands.HasMany(_view)) { _view.GetMultiSelectionBroker().ClearSecondarySelections(); return VSConstants.S_OK; }
                        break;

                    case VSConstants.VSStd2KCmdID.COMPLETEWORD:
                    case VSConstants.VSStd2KCmdID.SHOWMEMBERLIST:
                    case VSConstants.VSStd2KCmdID.AUTOCOMPLETE:
                        if (settings.CompletionEnabled && SsmsBridge.IsSql(_view) && Trigger(true)) return VSConstants.S_OK;
                        break;

                    case VSConstants.VSStd2KCmdID.TYPECHAR:
                        if (HasSession && ch == ' ' && settings.CommitOnSpace)
                        {
                            var set = _session.SelectedCompletionSet as SgCompletionSet;
                            var sel = Selected(set, false);
                            if (sel != null && set.Typed.Length > 0 && sel.Item.Kind != ItemKind.Snippet) Commit(sel, set);
                        }
                        break;
                }
            }
            catch (Exception ex)
            {
                Log.Error("Completion pre-processing failed", ex);
            }

            // Remember where the word ends before the separator goes in, so it can be re-cased afterwards.
            List<ITrackingPoint> wordEnds = null;
            char separator = ch;
            try
            {
                if (cmd == VSConstants.VSStd2KCmdID.RETURN) separator = '\n';
                else if (cmd == VSConstants.VSStd2KCmdID.TAB) separator = '\t';
                bool sepCmd = (cmd == VSConstants.VSStd2KCmdID.TYPECHAR && ch != '\0') || cmd == VSConstants.VSStd2KCmdID.RETURN || cmd == VSConstants.VSStd2KCmdID.TAB;
                if (sepCmd && settings.AutoCaseKeywords && SsmsBridge.IsSql(_view))
                {
                    var selections = _view.GetMultiSelectionBroker().AllSelections;
                    if (selections.Count <= 50 && selections.All(s => s.IsEmpty))
                        wordEnds = selections.Select(s => _view.TextSnapshot.CreateTrackingPoint(s.InsertionPoint.Position.Position, PointTrackingMode.Negative)).ToList();
                }
            }
            catch { wordEnds = null; }

            int hr = Next.Exec(ref pguidCmdGroup, nCmdID, nCmdexecopt, pvaIn, pvaOut);

            if (wordEnds != null) foreach (var end in wordEnds) FixKeywordCase(end, separator);

            try
            {
                if (!SsmsBridge.IsSql(_view)) return hr;
                if (cmd == VSConstants.VSStd2KCmdID.TYPECHAR && ch == '(') ShowSignature();
                if (!settings.CompletionEnabled) return hr;
                if (cmd == VSConstants.VSStd2KCmdID.TYPECHAR)
                {
                    bool ident = char.IsLetterOrDigit(ch) || ch == '_' || ch == '@' || ch == '#' || ch == '$';
                    if (HasSession)
                    {
                        if (ident) FilterSession();
                        else { _session.Dismiss(); if (ch == '.' && settings.AutoTrigger) Trigger(false); }
                    }
                    else if (settings.AutoTrigger)
                    {
                        if ((ident && !char.IsDigit(ch)) || ch == '.' || ch == '[') Trigger(false);
                        else if (ch == ' ' && SpaceTriggers.Contains(WordBeforeCaret(1))) Trigger(true);
                        else if ((ch == ' ' && MayHaveContext()) || ch == '(') Trigger(false, true);
                    }
                }
                else if (cmd == VSConstants.VSStd2KCmdID.BACKSPACE || cmd == VSConstants.VSStd2KCmdID.DELETE)
                {
                    if (HasSession) FilterSession();
                }
            }
            catch (Exception ex)
            {
                Log.Error("Completion post-processing failed", ex);
            }
            return hr;
        }

        private void FixKeywordCase(ITrackingPoint wordEnd, char separator)
        {
            try
            {
                var snapshot = _view.TextSnapshot;
                int end = wordEnd.GetPosition(snapshot);
                if (end <= 0) return;
                var fix = KeywordCaser.Check(snapshot.GetText(0, end), separator, SlateGateSettings.Current.Format);
                if (fix == null) return;
                // A separator ends the word, so any open list on it is finished too.
                if (HasSession) _session.Dismiss();
                snapshot.TextBuffer.Replace(new Span(fix.Start, fix.Length), fix.Text);
            }
            catch (Exception ex)
            {
                Log.Warn("Keyword casing failed", ex);
            }
        }

        private void FilterSession()
        {
            // Filter() can dismiss the session, which clears _session through the Dismissed event: work on a local copy.
            var session = _session;
            if (session == null || session.IsDismissed) return;
            var set = session.SelectedCompletionSet as SgCompletionSet;
            if (set == null) { session.Dismiss(); return; }
            CompletionResult result;
            if (session.Properties.TryGetProperty(SgKeys.Result, out result) && result.Truncated)
            {
                // The list was cut short for the first letters: build it again for what is typed now.
                session.Dismiss();
                Trigger(false);
                return;
            }
            session.Filter();
            if (session.IsDismissed) return;
            if (set.Completions.Count == 0 || _view.Caret.Position.BufferPosition.Position < set.ApplicableTo.GetStartPoint(_view.TextSnapshot).Position)
                session.Dismiss();
        }

        private string WordBeforeCaret(int skip)
        {
            var snapshot = _view.TextSnapshot;
            int end = _view.Caret.Position.BufferPosition.Position - skip;
            int start = end;
            while (start > 0 && (char.IsLetterOrDigit(snapshot[start - 1]) || snapshot[start - 1] == '_')) start--;
            return end > start ? snapshot.GetText(start, end - start) : "";
        }

        private ActiveConnection Connection(string textBeforeCaret)
        {
            return SsmsBridge.GetActiveConnection(textBeforeCaret);
        }

        /// <summary>Cheap test before looking for parameters, values or fill-ins after a space, so ordinary typing stays fast.</summary>
        private bool MayHaveContext()
        {
            var snapshot = _view.TextSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            if (caret < 2) return false;
            if ("=<>(,".IndexOf(snapshot[caret - 2]) >= 0) return true;
            if (string.Equals(WordBeforeCaret(1), "BY", StringComparison.OrdinalIgnoreCase)) return true;
            var line = snapshot.GetLineFromPosition(caret);
            string before = snapshot.GetText(line.Start.Position, caret - line.Start.Position);
            return before.IndexOf("EXEC", StringComparison.OrdinalIgnoreCase) >= 0 || before.IndexOf("INSERT", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ------------------------------------------------------------ function arguments

        private void ShowSignature()
        {
            if (_signature != null) _signature.Dismiss();
            if (!SlateGateSettings.Current.SignatureHelpEnabled) return;
            var snapshot = _view.TextSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            string text = snapshot.GetText();
            FunctionCall call;
            var signature = SignatureHelp.Find(text, caret, SsmsBridge.Metadata(Connection(text.Substring(0, caret))), out call);
            if (signature == null || signature.Parameters.Count == 0) return;
            var span = snapshot.CreateTrackingSpan(Span.FromBounds(call.OpenPosition, caret), SpanTrackingMode.EdgeInclusive);
            var session = _signatureBroker.CreateSignatureHelpSession(_view, snapshot.CreateTrackingPoint(call.OpenPosition, PointTrackingMode.Negative), false);
            session.Properties.AddProperty(SgKeys.Signature, new SgSignature(signature, span, call.Argument));
            _signatureOpen = snapshot.CreateTrackingPoint(call.OpenPosition, PointTrackingMode.Negative);
            _signature = session;
            session.Dismissed += (s, e) => { if (_signature == session) _signature = null; };
            session.Start();
        }

        private void OnCaretMoved(object sender, CaretPositionChangedEventArgs e)
        {
            var session = _signature;
            if (session == null) return;
            try
            {
                var snapshot = _view.TextSnapshot;
                int caret = _view.Caret.Position.BufferPosition.Position;
                FunctionCall call;
                SignatureHelp.Find(snapshot.GetText(), caret, null, out call);
                SgSignature signature;
                // Inside a nested call the outer one is still the one shown, until its own bracket is left.
                if (call == null || call.OpenPosition < _signatureOpen.GetPosition(snapshot) || !session.Properties.TryGetProperty(SgKeys.Signature, out signature)) { session.Dismiss(); return; }
                if (call.OpenPosition == _signatureOpen.GetPosition(snapshot)) signature.SetArgument(call.Argument);
            }
            catch (Exception ex)
            {
                Log.Warn("Signature update failed", ex);
                session.Dismiss();
            }
        }

        /// <param name="contextOnly">Only open for parameters, values and fill-ins.</param>
        private bool Trigger(bool explicitRequest, bool contextOnly = false)
        {
            if (HasSession) return true;
            if (!_view.Selection.IsEmpty && !explicitRequest) return false;
            var settings = SlateGateSettings.Current;
            var snapshot = _view.TextSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            string text = snapshot.GetText();

            var conn = Connection(text.Substring(0, caret));
            DatabaseMetadata md = SsmsBridge.Metadata(conn);

            var result = CompletionEngine.Complete(new CompletionRequest
            {
                Text = text, Caret = caret, Metadata = md, Snippets = MultiCursorCommands.HasMany(_view) ? new List<Snippet>() : SnippetStore.Current.All, Settings = settings, Usage = UsageStore.Instance
            });
            if (result == null || result.Items.Count == 0) return false;
            if (contextOnly && !result.HasContextItems) return false;
            if (!explicitRequest && result.Prefix.Length > 0 && result.Prefix.Length < settings.MinTriggerLength) return false;
            if (!result.Items.Any(i => (settings.TypoTolerant ? Matcher.ScoreWithTypos(i.FilterText, result.Prefix) : Matcher.Score(i.FilterText, result.Prefix)) > 0)) return false;

            _session = _broker.CreateCompletionSession(_view, snapshot.CreateTrackingPoint(caret, PointTrackingMode.Positive), true);
            _session.Properties.AddProperty(SgKeys.Result, result);
            if (contextOnly) _session.Properties.AddProperty(SgKeys.Soft, true);
            _session.Dismissed += (s, e) => { _session = null; };
            _session.Start();
            if (_session != null && !_session.IsDismissed && _session.SelectedCompletionSet == null) _session.Dismiss();
            return HasSession;
        }

        private void Commit(SgCompletion completion, SgCompletionSet set)
        {
            var buffer = set.ApplicableTo.TextBuffer;
            var span = set.ApplicableTo.GetSpan(buffer.CurrentSnapshot);
            _session.Dismiss();
            if (SlateGateSettings.Current.LearnFromUsage) UsageStore.Instance.Record(completion.Item);
            if (completion.Item.Kind == ItemKind.Snippet && completion.Item.Snippet != null)
            {
                ExpandSnippet(span, completion.Item.Snippet);
                return;
            }
            string text = completion.Item.Insert;
            if (completion.Item.Kind == ItemKind.Keyword)
            {
                var style = SlateGateSettings.Current.Format.KeywordCase;
                if (style == CaseStyle.Lower) text = text.ToLowerInvariant();
            }
            int caretBack = completion.Item.CaretBack;
            if (text.EndsWith("()"))
            {
                // Brackets already typed after the word (e.g. editing "fnOld(x)"): do not add a second pair.
                var snap = buffer.CurrentSnapshot;
                int after = span.End.Position;
                while (after < snap.Length && (snap[after] == ' ' || snap[after] == '\t')) after++;
                if (after < snap.Length && snap[after] == '(') { text = text.Substring(0, text.Length - 2); caretBack = 0; }
            }
            if (MultiCursorCommands.HasMany(_view))
            {
                var snap = buffer.CurrentSnapshot;
                var cursors = _view.GetMultiSelectionBroker().AllSelections.Select(s => s.InsertionPoint.Position.Position);
                MultiCursorCommands.ReplaceAll(_view, Core.Analysis.MultiCursor.ReplaceTyped(snap.GetText(), cursors, span.GetText()), i => text, caretBack);
                return;
            }
            buffer.Replace(span, text);
            _view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, span.Start.Position + text.Length - caretBack));
            _view.Caret.EnsureVisible();
            if (caretBack == 1 && text.EndsWith("()")) ShowSignature();
        }

        private bool TryExpandSnippetAtCaret()
        {
            if (!_view.Selection.IsEmpty || !SsmsBridge.IsSql(_view) || MultiCursorCommands.HasMany(_view)) return false;
            var snapshot = _view.TextSnapshot;
            int caret = _view.Caret.Position.BufferPosition.Position;
            if (caret < snapshot.Length && (char.IsLetterOrDigit(snapshot[caret]) || snapshot[caret] == '_')) return false;
            string word = WordBeforeCaret(0);
            if (word.Length == 0) return false;
            int start = caret - word.Length;
            if (start > 0 && (snapshot[start - 1] == '.' || snapshot[start - 1] == '@' || snapshot[start - 1] == '#' || snapshot[start - 1] == '[')) return false;
            var snippet = SnippetStore.Current.Find(word);
            if (snippet == null) return false;
            // Do not expand inside comments or strings.
            var line = snapshot.GetLineFromPosition(caret);
            string before = snapshot.GetText(line.Start.Position, start - line.Start.Position);
            if (before.Contains("--") || (before.Count(c => c == '\'') % 2) == 1) return false;
            ExpandSnippet(new SnapshotSpan(snapshot, start, word.Length), snippet);
            return true;
        }

        private void ExpandSnippet(SnapshotSpan span, Snippet snippet)
        {
            var snapshot = span.Snapshot;
            var line = snapshot.GetLineFromPosition(span.Start.Position);
            string lineText = line.GetText();
            int ws = 0;
            while (ws < lineText.Length && (lineText[ws] == ' ' || lineText[ws] == '\t')) ws++;
            var conn = Connection(snapshot.GetText(0, span.Start.Position));
            string clip = "";
            try { if (snippet.Body.Contains("$PASTE$") && System.Windows.Clipboard.ContainsText()) clip = System.Windows.Clipboard.GetText(); } catch { }
            var exp = SnippetStore.Expand(snippet, new SnippetContext
            {
                Indent = lineText.Substring(0, Math.Min(ws, span.Start.Position - line.Start.Position)),
                NewLine = line.LineBreakLength > 0 ? line.GetLineBreakText() : "\r\n",
                Server = conn != null ? conn.Server : "",
                Database = conn != null ? conn.Database : "",
                User = conn != null ? conn.User : Environment.UserName,
                Clipboard = clip
            });
            snapshot.TextBuffer.Replace(span, exp.Text);
            _view.Caret.MoveTo(new SnapshotPoint(snapshot.TextBuffer.CurrentSnapshot, span.Start.Position + exp.CaretOffset));
            _view.Caret.EnsureVisible();
        }
    }
}
