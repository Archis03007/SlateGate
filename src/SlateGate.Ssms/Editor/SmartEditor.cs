using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel.Composition;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using SlateGate.Core.Analysis;
using SlateGate.Core.Completion;
using SlateGate.Core.Diagnostics;
using SlateGate.Core.Settings;

namespace SlateGate.Ssms.Editor
{
    // ---------------------------------------------------------------- function arguments

    internal sealed class SgParameter : IParameter
    {
        public string Documentation { get { return ""; } }
        public Span Locus { get; internal set; }
        public Span PrettyPrintedLocus { get { return Locus; } }
        public string Name { get; internal set; }
        public ISignature Signature { get; internal set; }
    }

    internal sealed class SgSignature : ISignature
    {
        private IParameter _current;

        public SgSignature(FunctionSignature f, ITrackingSpan span, int argument)
        {
            ApplicableToSpan = span;
            Documentation = f.Description;
            var text = new StringBuilder(f.Name).Append('(');
            var list = new List<IParameter>();
            for (int i = 0; i < f.Parameters.Count; i++)
            {
                if (i > 0) text.Append(", ");
                list.Add(new SgParameter { Name = f.Parameters[i], Locus = new Span(text.Length, f.Parameters[i].Length), Signature = this });
                text.Append(f.Parameters[i]);
            }
            text.Append(')');
            if (f.Returns.Length > 0) text.Append("  returns ").Append(f.Returns);
            Content = text.ToString();
            Parameters = new ReadOnlyCollection<IParameter>(list);
            SetArgument(argument);
        }

        public ITrackingSpan ApplicableToSpan { get; private set; }
        public string Content { get; private set; }
        public string PrettyPrintedContent { get { return Content; } }
        public string Documentation { get; private set; }
        public ReadOnlyCollection<IParameter> Parameters { get; private set; }
        public IParameter CurrentParameter { get { return _current; } }
        public event EventHandler<CurrentParameterChangedEventArgs> CurrentParameterChanged;

        public void SetArgument(int index)
        {
            if (Parameters.Count == 0) return;
            // "..." repeats, so it stays current for every further argument.
            var next = index < Parameters.Count ? Parameters[index] : Parameters[Parameters.Count - 1].Name == "..." ? Parameters[Parameters.Count - 1] : null;
            if (next == _current) return;
            var old = _current;
            _current = next;
            var h = CurrentParameterChanged;
            if (h != null) h(this, new CurrentParameterChangedEventArgs(old, next));
        }
    }

    [Export(typeof(ISignatureHelpSourceProvider))]
    [ContentType("SQL")]
    [Name("SlateGate signature help")]
    [Order(Before = "default")]
    internal sealed class SgSignatureSourceProvider : ISignatureHelpSourceProvider
    {
        public ISignatureHelpSource TryCreateSignatureHelpSource(ITextBuffer textBuffer) { return new SgSignatureSource(); }
    }

    internal sealed class SgSignatureSource : ISignatureHelpSource
    {
        public void AugmentSignatureHelpSession(ISignatureHelpSession session, IList<ISignature> signatures)
        {
            // Only sessions started by SlateGate carry a signature.
            SgSignature s;
            if (session.Properties.TryGetProperty(SgKeys.Signature, out s)) signatures.Insert(0, s);
        }

        public ISignature GetBestMatch(ISignatureHelpSession session)
        {
            SgSignature s;
            return session.Properties.TryGetProperty(SgKeys.Signature, out s) ? s : null;
        }

        public void Dispose() { }
    }

    // ---------------------------------------------------------------- hover cards

    [Export(typeof(IAsyncQuickInfoSourceProvider))]
    [ContentType("SQL")]
    [Name("SlateGate hover")]
    [Order]
    internal sealed class SgQuickInfoSourceProvider : IAsyncQuickInfoSourceProvider
    {
        public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer)
        {
            return textBuffer.Properties.GetOrCreateSingletonProperty(() => new SgQuickInfoSource(textBuffer));
        }
    }

    internal sealed class SgQuickInfoSource : IAsyncQuickInfoSource
    {
        private readonly ITextBuffer _buffer;
        public SgQuickInfoSource(ITextBuffer buffer) { _buffer = buffer; }

        public async Task<QuickInfoItem> GetQuickInfoItemAsync(IAsyncQuickInfoSession session, CancellationToken cancellationToken)
        {
            if (!SlateGateSettings.Current.HoverInfoEnabled) return null;
            try
            {
                var snapshot = _buffer.CurrentSnapshot;
                var point = session.GetTriggerPoint(snapshot);
                if (!point.HasValue) return null;
                await ThreadHelper.JoinableTaskFactory.SwitchToMainThreadAsync(cancellationToken);
                int position = point.Value.Position;
                var md = SsmsBridge.Metadata(SsmsBridge.GetActiveConnection(snapshot.GetText(0, position)));
                var symbol = await Task.Run(() => Symbols.Find(snapshot.GetText(), position, md), cancellationToken);
                if (symbol == null) return null;
                List<string> lines;
                string title = Symbols.Describe(symbol, out lines);
                if (title == null) return null;
                var parts = new List<object> { new ClassifiedTextElement(new ClassifiedTextRun("text", title, ClassifiedTextRunStyle.Bold)) };
                parts.AddRange(lines.Select(l => (object)new ClassifiedTextElement(new ClassifiedTextRun("text", l))));
                return new QuickInfoItem(snapshot.CreateTrackingSpan(new Span(symbol.Start, symbol.Length), SpanTrackingMode.EdgeInclusive),
                    new ContainerElement(ContainerElementStyle.Stacked, parts));
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                Log.Warn("Hover failed", ex);
                return null;
            }
        }

        public void Dispose() { _buffer.Properties.RemoveProperty(typeof(SgQuickInfoSource)); }
    }

    // ---------------------------------------------------------------- live warnings

    [Export(typeof(IViewTaggerProvider))]
    [ContentType("SQL")]
    [TextViewRole(PredefinedTextViewRoles.Editable)]
    [TagType(typeof(IErrorTag))]
    internal sealed class SgWarningTaggerProvider : IViewTaggerProvider
    {
        public ITagger<T> CreateTagger<T>(ITextView textView, ITextBuffer buffer) where T : ITag
        {
            if (textView == null || buffer != textView.TextBuffer) return null;
            return textView.Properties.GetOrCreateSingletonProperty(() => new SgWarningTagger(textView)) as ITagger<T>;
        }
    }

    internal sealed class SgWarningTagger : ITagger<IErrorTag>
    {
        private readonly ITextView _view;
        private readonly DispatcherTimer _timer;
        private ITextSnapshot _snapshot;
        private List<LintIssue> _issues = new List<LintIssue>();
        private DatabaseMetadata _md;

        public event EventHandler<SnapshotSpanEventArgs> TagsChanged;

        public SgWarningTagger(ITextView view)
        {
            _view = view;
            SgServices.EnsureLoaded();
            _timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(700) };
            _timer.Tick += OnTick;
            _view.TextBuffer.Changed += OnChanged;
            _view.GotAggregateFocus += OnFocus;
            _view.Closed += OnClosed;
            MetadataCache.Instance.Loaded += OnSchemaLoaded;
            SlateGateSettings.Changed += OnSettings;
            _timer.Start();
        }

        private void Restart() { _timer.Stop(); _timer.Start(); }
        private void OnChanged(object sender, TextContentChangedEventArgs e) { Restart(); }
        private void OnFocus(object sender, EventArgs e) { Restart(); }
        private void OnSettings(object sender, EventArgs e) { Restart(); }
        private void OnSchemaLoaded(string key, DatabaseMetadata md) { _timer.Dispatcher.BeginInvoke(new Action(() => { if (!_view.IsClosed) Restart(); })); }

        private void OnClosed(object sender, EventArgs e)
        {
            _timer.Stop();
            _view.TextBuffer.Changed -= OnChanged;
            _view.GotAggregateFocus -= OnFocus;
            _view.Closed -= OnClosed;
            MetadataCache.Instance.Loaded -= OnSchemaLoaded;
            SlateGateSettings.Changed -= OnSettings;
        }

        private async void OnTick(object sender, EventArgs e)
        {
            _timer.Stop();
            try
            {
                var snapshot = _view.TextBuffer.CurrentSnapshot;
                var issues = new List<LintIssue>();
                if (SlateGateSettings.Current.LiveWarnings)
                {
                    string text = snapshot.GetText();
                    // The connection belongs to the active window, so only ask while this is the one.
                    // Never connect just to check: a login could ask for a password. Suggestions load the schema.
                    var conn = _view.HasAggregateFocus ? SsmsBridge.GetActiveConnection(text) : null;
                    if (conn != null) _md = MetadataCache.Instance.Peek(conn.Server, conn.Database);
                    var md = _md;
                    int caret = _view.Caret.Position.BufferPosition.Position;
                    issues = await Task.Run(() => Linter.Check(text, md, caret));
                }
                if (_view.IsClosed || snapshot != _view.TextBuffer.CurrentSnapshot) return;     // a newer check is on its way
                if (issues.Count == 0 && _issues.Count == 0) return;
                _snapshot = snapshot;
                _issues = issues;
                var h = TagsChanged;
                if (h != null) h(this, new SnapshotSpanEventArgs(new SnapshotSpan(snapshot, 0, snapshot.Length)));
            }
            catch (Exception ex) { Log.Warn("Warnings failed", ex); }
        }

        public IEnumerable<ITagSpan<IErrorTag>> GetTags(NormalizedSnapshotSpanCollection spans)
        {
            var snapshot = _snapshot;
            if (snapshot == null || spans.Count == 0) yield break;
            foreach (var i in _issues)
            {
                var span = new SnapshotSpan(snapshot, i.Start, i.Length).TranslateTo(spans[0].Snapshot, SpanTrackingMode.EdgeExclusive);
                if (span.Length > 0 && spans.IntersectsWith(new NormalizedSnapshotSpanCollection(span)))
                    yield return new TagSpan<IErrorTag>(span, new ErrorTag(PredefinedErrorTypeNames.Warning, "SlateGate: " + i.Message));
            }
        }
    }
}
