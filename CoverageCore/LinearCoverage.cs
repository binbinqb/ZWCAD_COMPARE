using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SmartCad.Coverage
{
    public static class LinearCoverage
    {
        private const double AngleBin = 0.000001;
        private const double DirectionTolerance = 1e-9;

        private sealed class Axis
        {
            internal double X, Y, Z, U, V, Angle;
            internal readonly List<Interval> Intervals = new List<Interval>();

            internal double Position(double x, double y) => (x - X) * U + (y - Y) * V;
            internal bool Fits(LinearSegment segment, double tolerance) =>
                Math.Abs(segment.Z - Z) <= tolerance &&
                Math.Abs((segment.X1 - X) * V - (segment.Y1 - Y) * U) <= tolerance &&
                Math.Abs((segment.X2 - X) * V - (segment.Y2 - Y) * U) <= tolerance;
        }

        private sealed class Interval
        {
            internal LinearSegment Segment;
            internal double Start, End;
        }

        public static CoverageResult Compare(CoverageSnapshot snapshot, CancellationToken token)
        {
            var result = new CoverageResult();
            var source = snapshot.Segments;
            var consumed = new Dictionary<(bool IsNew, int Entity), int>();
            var totals = source.GroupBy(segment => (segment.IsNew, segment.Entity))
                .ToDictionary(group => group.Key, group => group.Count());
            // Keep the grouping origin local to the drawing to limit subtraction error.
            double originX = source.Count > 0 ? source[0].X1 : 0;
            double originY = source.Count > 0 ? source[0].Y1 : 0;
            foreach (var layer in source.GroupBy(segment => (segment.PageScope, segment.Layer.ToUpperInvariant(), segment.Style)))
            {
                token.ThrowIfCancellationRequested();
                if (!layer.Any(segment => segment.Unmatched))
                    continue;
                foreach (Axis axis in Axes(layer, originX, originY, snapshot.Tolerance, token))
                {
                    List<Interval> intervals = axis.Intervals.OrderBy(item => item.Start).ThenBy(item => item.End)
                        .ThenBy(item => item.Segment.IsNew).ThenBy(item => item.Segment.Entity).ToList();
                    for (int start = 0; start < intervals.Count;)
                    {
                        token.ThrowIfCancellationRequested();
                        int end = start + 1;
                        double limit = intervals[start].End;
                        while (end < intervals.Count && intervals[end].Start <= limit + snapshot.Tolerance)
                        {
                            limit = Math.Max(limit, intervals[end].End);
                            end++;
                        }
                        CompareComponent(axis, intervals.GetRange(start, end - start), snapshot.Tolerance, result, consumed, token);
                        start = end;
                    }
                }
            }
            foreach (var pair in consumed.OrderBy(item => item.Key.Entity))
            {
                if (pair.Value == totals[pair.Key])
                    (pair.Key.IsNew ? result.CoveredNew : result.CoveredOld).Add(pair.Key.Entity);
            }
            return result;
        }

        private static IEnumerable<Axis> Axes(IEnumerable<LinearSegment> source, double originX, double originY,
            double tolerance, CancellationToken token)
        {
            var axes = new Dictionary<(double, double, double), List<Axis>>();
            var order = new List<Axis>();
            // Canonicalize the direction so reversing the source endpoints preserves the support line.
            foreach (var segment in source)
            {
                token.ThrowIfCancellationRequested();
                double dx = segment.X2 - segment.X1;
                double dy = segment.Y2 - segment.Y1;
                double length = Math.Sqrt(dx * dx + dy * dy);
                if (length <= tolerance)
                    continue;
                double sign = (Math.Abs(dx / length) > 1e-8 ? dx : dy) >= 0 ? 1 : -1;
                double u = sign * dx / length;
                double v = sign * dy / length;
                double angle = Math.Atan2(v, u);
                double offset = (segment.X1 - originX) * v - (segment.Y1 - originY) * u;
                double a = Math.Floor(angle / AngleBin);
                double d = Math.Floor(offset / tolerance);
                double z = Math.Floor(segment.Z / tolerance);
                Axis axis = null;
                // Angular sampling is only a lookup aid. Endpoint residuals verify collinearity.
                for (int da = -1; da <= 1 && axis == null; da++)
                    for (int dd = -1; dd <= 1 && axis == null; dd++)
                        for (int dz = -1; dz <= 1 && axis == null; dz++)
                            if (axes.TryGetValue((a + da, d + dd, z + dz), out List<Axis> bucket))
                                axis = bucket.FirstOrDefault(candidate => Math.Abs(candidate.Angle - angle) <= DirectionTolerance
                                    && candidate.Fits(segment, tolerance));
                if (axis == null)
                {
                    axis = new Axis { X = segment.X1, Y = segment.Y1, Z = segment.Z, U = u, V = v, Angle = angle };
                    if (!axes.TryGetValue((a, d, z), out List<Axis> bucket))
                        axes.Add((a, d, z), bucket = new List<Axis>());
                    bucket.Add(axis);
                    order.Add(axis);
                }
                double first = axis.Position(segment.X1, segment.Y1);
                double last = axis.Position(segment.X2, segment.Y2);
                axis.Intervals.Add(new Interval { Segment = segment, Start = Math.Min(first, last), End = Math.Max(first, last) });
            }
            return order;
        }

        private static void CompareComponent(Axis axis, List<Interval> intervals, double tolerance,
            CoverageResult result, Dictionary<(bool, int), int> consumed, CancellationToken token)
        {
            if (!intervals.Any(item => item.Segment.Unmatched && !item.Segment.PairedEdit) || !intervals.Any(item => item.Segment.IsNew) ||
                !intervals.Any(item => !item.Segment.IsNew))
                return;
            var startAndEnd = intervals.SelectMany(item => new[]
            {
                (At: item.Start, IsNew: item.Segment.IsNew, Delta: 1),
                (At: item.End, IsNew: item.Segment.IsNew, Delta: -1)
            }).OrderBy(item => item.At).ToArray();
            var spans = new List<(string Kind, double From, double To, int Old, int New)>();
            bool overlaps = false;
            int oldCount = 0, newCount = 0;
            for (int i = 0; i < startAndEnd.Length;)
            {
                token.ThrowIfCancellationRequested();
                double coordinate = startAndEnd[i].At;
                do
                {
                    var point = startAndEnd[i++];
                    if (point.IsNew) newCount += point.Delta;
                    else oldCount += point.Delta;
                } while (i < startAndEnd.Length && startAndEnd[i].At - coordinate <= tolerance);
                if (i == startAndEnd.Length || startAndEnd[i].At - coordinate <= tolerance)
                    continue;
                double next = startAndEnd[i].At;
                overlaps |= oldCount > 0 && newCount > 0;
                if (oldCount == newCount)
                    continue;
                string kind = oldCount == 0 ? "Coverage added" : newCount == 0 ? "Coverage missing" : "Multiplicity changed";
                if (spans.Count > 0)
                {
                    var last = spans[spans.Count - 1];
                    if (last.To == coordinate && last.Kind == kind && last.Old == oldCount && last.New == newCount)
                    {
                        spans[spans.Count - 1] = (kind, last.From, next, oldCount, newCount);
                        continue;
                    }
                }
                spans.Add((kind, coordinate, next, oldCount, newCount));
            }
            if (!overlaps)
                return;

            string[] oldHandles = Handles(intervals, isNew: false);
            string[] newHandles = Handles(intervals, isNew: true);
            if (spans.Count == 0)
                spans.Add(("Representation changed", intervals[0].Start, intervals.Max(item => item.End), 0, 0));
            foreach (var span in spans)
            {
                result.Changes.Add(new CoverageChange
                {
                    Kind = span.Kind, From = span.From, To = span.To, Z = axis.Z,
                    X1 = axis.X + axis.U * span.From, Y1 = axis.Y + axis.V * span.From,
                    X2 = axis.X + axis.U * span.To, Y2 = axis.Y + axis.V * span.To,
                    OldCopies = span.Old, NewCopies = span.New, Layer = intervals[0].Segment.Layer,
                    OldHandles = oldHandles, NewHandles = newHandles
                });
            }
            foreach (Interval interval in intervals.Where(item => item.Segment.Unmatched))
            {
                var key = (interval.Segment.IsNew, interval.Segment.Entity);
                consumed.TryGetValue(key, out int count);
                consumed[key] = count + 1;
            }
        }

        private static string[] Handles(List<Interval> intervals, bool isNew) =>
            intervals.Where(item => item.Segment.IsNew == isNew).Select(item => item.Segment.Handle)
                .Distinct(StringComparer.Ordinal).OrderBy(handle => handle, StringComparer.Ordinal).ToArray();
    }
}
