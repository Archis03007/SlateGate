using System;
using System.Collections.Generic;
using System.Globalization;

namespace SlateGate.Core.Grid
{
    /// <summary>Accumulates results-grid cell texts and produces Sum / Avg / Min / Max / Count / Distinct.</summary>
    public sealed class Aggregator
    {
        private const int DistinctCap = 200000;
        private readonly HashSet<string> _distinct = new HashSet<string>(StringComparer.Ordinal);
        private decimal _sum;
        private double _sumDouble;
        private bool _overflow;
        private decimal _min = decimal.MaxValue, _max = decimal.MinValue;
        private DateTime _minDate = DateTime.MaxValue, _maxDate = DateTime.MinValue;
        private string _minText, _maxText;

        public long Count { get; private set; }
        public long Nulls { get; private set; }
        public long NumericCount { get; private set; }
        public long DateCount { get; private set; }
        public bool DistinctCapped { get; private set; }
        public long Distinct { get { return _distinct.Count; } }
        public long NonNull { get { return Count - Nulls; } }

        public void Add(string cell)
        {
            Count++;
            if (cell == null || cell == "NULL") { Nulls++; return; }
            if (_distinct.Count < DistinctCap) _distinct.Add(cell); else DistinctCapped = true;

            decimal d;
            string trimmed = cell.Trim();
            if (trimmed.Length > 0 && trimmed.Length < 40 &&
                (decimal.TryParse(trimmed, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out d) ||
                 decimal.TryParse(trimmed, NumberStyles.Number | NumberStyles.AllowCurrencySymbol, CultureInfo.CurrentCulture, out d)))
            {
                NumericCount++;
                if (d < _min) _min = d;
                if (d > _max) _max = d;
                _sumDouble += (double)d;
                if (!_overflow)
                {
                    try { _sum += d; } catch (OverflowException) { _overflow = true; }
                }
                return;
            }
            DateTime dt;
            if (trimmed.Length >= 8 && trimmed.Length <= 35 && char.IsDigit(trimmed[0]) &&
                DateTime.TryParse(trimmed, CultureInfo.InvariantCulture, DateTimeStyles.None, out dt))
            {
                DateCount++;
                if (dt < _minDate) { _minDate = dt; _minText = trimmed; }
                if (dt > _maxDate) { _maxDate = dt; _maxText = trimmed; }
            }
        }

        public bool AllNumeric { get { return NumericCount > 0 && NumericCount == NonNull; } }

        public string SumText { get { return NumericCount == 0 ? "" : _overflow ? _sumDouble.ToString("N2", CultureInfo.CurrentCulture) : Fmt(_sum); } }
        public string AvgText { get { return NumericCount == 0 ? "" : _overflow ? (_sumDouble / NumericCount).ToString("N4", CultureInfo.CurrentCulture) : Fmt(Math.Round(_sum / NumericCount, 4)); } }
        public string MinText { get { return NumericCount > 0 ? Fmt(_min) : DateCount > 0 ? _minText : ""; } }
        public string MaxText { get { return NumericCount > 0 ? Fmt(_max) : DateCount > 0 ? _maxText : ""; } }

        private static string Fmt(decimal d)
        {
            // Thousands separators, no trailing zeros.
            return d.ToString("#,##0.############", CultureInfo.CurrentCulture);
        }

        public string Summary()
        {
            if (Count <= 1) return "";
            var parts = new List<string>();
            if (NumericCount > 0)
            {
                parts.Add("Sum: " + SumText);
                parts.Add("Avg: " + AvgText);
                parts.Add("Min: " + MinText);
                parts.Add("Max: " + MaxText);
            }
            else if (DateCount > 0)
            {
                parts.Add("Min: " + MinText);
                parts.Add("Max: " + MaxText);
            }
            parts.Add("Count: " + Count.ToString("N0"));
            parts.Add("Distinct: " + Distinct.ToString("N0") + (DistinctCapped ? "+" : ""));
            if (Nulls > 0) parts.Add("Nulls: " + Nulls.ToString("N0"));
            return string.Join("   ", parts);
        }
    }
}
