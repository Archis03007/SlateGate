using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.VisualStudio.Shell;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using SlateGate.Core.Analysis;
using SlateGate.Core.Diagnostics;

namespace SlateGate.Ssms.Editor
{
    /// <summary>Multiple cursors. The editor itself types, deletes, copies and undoes at every cursor; this decides where they go.</summary>
    internal static class MultiCursorCommands
    {
        private const int MaxCursors = 2000;

        /// <summary>The order in which selections were added, so the last one can be skipped or removed.</summary>
        private sealed class Added
        {
            public ITextSnapshot Snapshot;
            public List<TextRange> Order = new List<TextRange>();
        }

        public static void Run(Action<IWpfTextView> command)
        {
            ThreadHelper.ThrowIfNotOnUIThread();
            var view = SsmsBridge.ActiveView();
            if (view == null || !SsmsBridge.IsSql(view)) { SsmsBridge.Status("SlateGate: click inside a query window first."); return; }
            command(view);
        }

        // ------------------------------------------------------------ helpers

        private static TextRange Range(Selection s)
        {
            return TextRange.Between(s.Extent.SnapshotSpan.Start.Position, s.Extent.SnapshotSpan.End.Position);
        }

        private static List<TextRange> Current(IWpfTextView view)
        {
            return view.GetMultiSelectionBroker().AllSelections.Select(Range).OrderBy(r => r.Start).ToList();
        }

        private static List<TextRange> Order(IWpfTextView view)
        {
            var current = Current(view);
            Added added;
            if (view.Properties.TryGetProperty(typeof(Added), out added) && added.Snapshot == view.TextSnapshot
                && added.Order.Count == current.Count && added.Order.All(current.Contains)) return added.Order.ToList();
            // Made in another way: treat the lowest one as the latest.
            return current;
        }

        private static void Set(IWpfTextView view, List<TextRange> ranges, TextRange primary, TextRange show)
        {
            var broker = view.GetMultiSelectionBroker();
            var snapshot = view.TextSnapshot;
            if (ranges.Count > MaxCursors) { SsmsBridge.Status("SlateGate: " + ranges.Count.ToString("N0") + " places is too many for multiple cursors."); return; }
            Func<TextRange, Selection> selection = r => new Selection(new SnapshotSpan(snapshot, r.Start, r.Length), false);
            if (broker.IsBoxSelection) broker.BreakBoxSelection();
            broker.SetSelectionRange(ranges.Select(selection).ToList(), selection(primary));
            broker.TryEnsureVisible(selection(show), EnsureSpanVisibleOptions.None);
            view.Properties[typeof(Added)] = new Added { Snapshot = snapshot, Order = ranges.ToList() };
        }

        private static void Report(int cursors, int of = 0)
        {
            SsmsBridge.Status("SlateGate: " + cursors + (cursors == 1 ? " cursor" : " cursors") + (of > 0 ? " of " + of + " places" : "") + (cursors > 1 ? ". Esc returns to one." : "."));
        }

        private static bool SameSet(List<TextRange> a, List<TextRange> b) { return a.Count == b.Count && a.All(b.Contains); }

        // ------------------------------------------------------------ occurrences

        /// <summary>First press selects the word; every further press adds the next place where it is used.</summary>
        public static void AddNext(IWpfTextView view) { Next(view, false); }

        /// <summary>Leaves out the place added last and takes the next one instead.</summary>
        public static void SkipNext(IWpfTextView view) { Next(view, true); }

        private static void Next(IWpfTextView view, bool skip)
        {
            string text = view.TextSnapshot.GetText();
            var order = Order(view);
            var primary = Range(view.GetMultiSelectionBroker().PrimarySelection);
            if (order.Any(r => r.Length == 0))
            {
                var words = order.Select(r => MultiCursor.Target(text, r)).Where(r => r.HasValue).Select(r => r.Value).Distinct().ToList();
                if (words.Count == 0) { SsmsBridge.Status("SlateGate: put the cursor on a word first."); return; }
                var home = MultiCursor.Target(text, primary);
                Set(view, words, home ?? words[0], home ?? words[0]);
                Report(words.Count, words.Count == 1 ? MultiCursor.Occurrences(text, words[0]).Count : 0);
                return;
            }
            var all = MultiCursor.Occurrences(text, primary);
            var last = order[order.Count - 1];
            var next = MultiCursor.Next(all, order, last.End);
            if (!next.HasValue) { SsmsBridge.Status("SlateGate: all " + order.Count + " places are selected."); return; }
            if (skip)
            {
                order.RemoveAt(order.Count - 1);
                if (last.Equals(primary)) primary = order.Count > 0 ? order[0] : next.Value;
            }
            order.Add(next.Value);
            Set(view, order, primary, next.Value);
            Report(order.Count, all.Count);
        }

        public static void RemoveLast(IWpfTextView view)
        {
            var order = Order(view);
            if (order.Count < 2) { SsmsBridge.Status("SlateGate: there is only one cursor."); return; }
            var primary = Range(view.GetMultiSelectionBroker().PrimarySelection);
            order.RemoveAt(order.Count - 1);
            if (!order.Contains(primary)) primary = order[order.Count - 1];
            Set(view, order, primary, order[order.Count - 1]);
            Report(order.Count);
        }

        /// <summary>First press: everywhere in this statement. Second press: everywhere in the script.</summary>
        public static void AddAll(IWpfTextView view)
        {
            string text = view.TextSnapshot.GetText();
            var primary = Range(view.GetMultiSelectionBroker().PrimarySelection);
            var target = MultiCursor.Target(text, primary);
            if (!target.HasValue) { SsmsBridge.Status("SlateGate: put the cursor on a word first."); return; }
            var ranges = MultiCursor.InStatement(text, target.Value);
            bool whole = SameSet(ranges, Current(view));
            if (whole) ranges = MultiCursor.Occurrences(text, target.Value);
            if (ranges.Count == 0) return;
            var home = ranges.Contains(target.Value) ? target.Value : ranges[0];
            Set(view, ranges, home, home);
            SsmsBridge.Status("SlateGate: " + ranges.Count + (ranges.Count == 1 ? " place in " : " places in ") + (whole ? "the whole script." : "this statement. Press again for the whole script."));
        }

        // ------------------------------------------------------------ growing the selections

        public static void ExtendRight(IWpfTextView view) { Extend(view, true); }
        public static void ExtendLeft(IWpfTextView view) { Extend(view, false); }

        /// <summary>Grows or shrinks every selection by one whole SQL name. The editor's own command stops at each _ in a name.</summary>
        private static void Extend(IWpfTextView view, bool forward)
        {
            var broker = view.GetMultiSelectionBroker();
            var snapshot = view.TextSnapshot;
            if (broker.IsBoxSelection) broker.BreakBoxSelection();
            var old = broker.AllSelections.ToList();
            int primary = Math.Max(0, old.IndexOf(broker.PrimarySelection));
            var order = Order(view).Select(r => old.FindIndex(s => Range(s).Equals(r))).ToList();
            var moved = MultiCursor.Extend(snapshot.GetText(), old.Select(s => new KeyValuePair<int, int>(s.AnchorPoint.Position.Position, s.ActivePoint.Position.Position)).ToList(), forward);
            var selections = moved.Select(m => new Selection(new SnapshotSpan(snapshot, Span.FromBounds(Math.Min(m.Key, m.Value), Math.Max(m.Key, m.Value))), m.Value < m.Key)).ToList();
            broker.SetSelectionRange(selections, selections[primary]);
            broker.TryEnsureVisible(selections[primary], EnsureSpanVisibleOptions.None);
            // Skip and Remove Last still know which one was added last.
            if (!order.Contains(-1)) view.Properties[typeof(Added)] = new Added { Snapshot = snapshot, Order = order.Select(i => Range(selections[i])).ToList() };
        }

        // ------------------------------------------------------------ lists and lines

        /// <summary>First press: every item of the list. Second press, inside VALUES: the same column in every row.</summary>
        public static void ListItems(IWpfTextView view)
        {
            string text = view.TextSnapshot.GetText();
            int position = Range(view.GetMultiSelectionBroker().PrimarySelection).Start;
            int current;
            var items = MultiCursor.ListItems(text, position, out current);
            var column = MultiCursor.SameColumnInRows(text, position);
            if (column.Count > 1 && (items.Count == 0 || SameSet(items, Current(view))))
            {
                var home = column.LastOrDefault(r => r.Start <= position);
                if (!column.Contains(home)) home = column[0];
                Set(view, column, home, home);
                SsmsBridge.Status("SlateGate: the same column in " + column.Count + " rows.");
                return;
            }
            if (items.Count == 0) { SsmsBridge.Status("SlateGate: put the cursor in a list, such as SELECT columns, IN (...) or VALUES."); return; }
            Set(view, items, items[current], items[current]);
            SsmsBridge.Status("SlateGate: " + items.Count + " items." + (column.Count > 1 ? " Press again for this column in every row." : " Left or Right moves to the start or end of each."));
        }

        public static void Above(IWpfTextView view) { Vertical(view, true); }
        public static void Below(IWpfTextView view) { Vertical(view, false); }

        private static void Vertical(IWpfTextView view, bool up)
        {
            var broker = view.GetMultiSelectionBroker();
            var order = Order(view).Select(r => r.Length == 0 ? r : new TextRange(r.End, 0)).Distinct().ToList();
            var next = MultiCursor.Vertical(view.TextSnapshot.GetText(), order.Select(r => r.Start).ToList(), up, view.Options.GetOptionValue(DefaultOptions.TabSizeOptionId));
            if (!next.HasValue) return;
            var primary = new TextRange(Range(broker.PrimarySelection).End, 0);
            order.Add(next.Value);
            Set(view, order, primary, next.Value);
            Report(order.Count);
        }

        public static void LineEnds(IWpfTextView view)
        {
            var broker = view.GetMultiSelectionBroker();
            var ranges = MultiCursor.LineEnds(view.TextSnapshot.GetText(), TextRange.Between(broker.SelectionExtent.Start.Position.Position, broker.SelectionExtent.End.Position.Position));
            if (ranges.Count < 2) { SsmsBridge.Status("SlateGate: select several lines first."); return; }
            Set(view, ranges, ranges[0], ranges[0]);
            Report(ranges.Count);
        }

        public static void Numbers(IWpfTextView view)
        {
            var ranges = Current(view);
            if (ranges.Count < 2) { SsmsBridge.Status("SlateGate: add more cursors first, then number them."); return; }
            var snapshot = view.TextSnapshot;
            var numbers = MultiCursor.Sequence(ranges.Select(r => snapshot.GetText(r.Start, r.Length)).ToList());
            ReplaceAll(view, ranges, i => numbers[i], 0);
        }

        // ------------------------------------------------------------ editing

        /// <summary>Replaces every range in one undo step and leaves a cursor behind each new text.</summary>
        public static void ReplaceAll(IWpfTextView view, List<TextRange> ranges, Func<int, string> text, int caretBack)
        {
            var broker = view.GetMultiSelectionBroker();
            int home = broker.PrimarySelection.InsertionPoint.Position.Position;
            int primary = Math.Max(0, ranges.FindIndex(r => r.Start <= home && home <= r.End));
            var after = new List<TextRange>();
            int shift = 0;
            using (var edit = view.TextBuffer.CreateEdit())
            {
                for (int i = 0; i < ranges.Count; i++)
                {
                    string s = text(i);
                    if (!edit.Replace(new Span(ranges[i].Start, ranges[i].Length), s)) { SsmsBridge.Status("SlateGate: part of this script cannot be edited."); return; }
                    after.Add(new TextRange(ranges[i].Start + shift + s.Length - caretBack, 0));
                    shift += s.Length - ranges[i].Length;
                }
                edit.Apply();
                if (edit.Canceled) return;
            }
            Set(view, after, after[primary], after[primary]);
        }

        public static bool HasMany(ITextView view)
        {
            try { return view.GetMultiSelectionBroker().HasMultipleSelections; }
            catch (Exception ex) { Log.Warn("Multiple selections are not available", ex); return false; }
        }
    }
}
