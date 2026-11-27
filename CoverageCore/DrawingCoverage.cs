using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SmartCad.Coverage
{
    public static class DrawingCoverage
    {
        private const double FullTurn = Math.PI * 2;

        public static CoverageResult Compare(CoverageSnapshot snapshot, CancellationToken token)
        {
            var result = LinearCoverage.Compare(snapshot, token);
            if (snapshot.Arcs == null || snapshot.Arcs.Count == 0) return result;

            foreach (var layer in snapshot.Arcs.GroupBy(arc => (arc.PageScope, arc.Layer.ToUpperInvariant(), arc.Style)))
            {
                token.ThrowIfCancellationRequested();
                if (!layer.Any(arc => arc.Unmatched)) continue;
                foreach (List<CircularSegment> circle in FindCircles(layer, snapshot.Tolerance, token))
                    CompareCircle(circle, snapshot.Tolerance, result, token);
            }
            return result;
        }

        // Bucket centers and radii only to find candidates; actual distances determine eligibility.
        private static IEnumerable<List<CircularSegment>> FindCircles(IEnumerable<CircularSegment> arcs,
            double tolerance, CancellationToken token)
        {
            var buckets = new Dictionary<(double, double, double, double), List<List<CircularSegment>>>();
            var circles = new List<List<CircularSegment>>();
            foreach (CircularSegment arc in arcs)
            {
                token.ThrowIfCancellationRequested();
                if (arc.Radius <= tolerance || arc.Sweep * arc.Radius <= tolerance) continue;
                double x = Math.Floor(arc.X / tolerance);
                double y = Math.Floor(arc.Y / tolerance);
                double z = Math.Floor(arc.Z / tolerance);
                double r = Math.Floor(arc.Radius / tolerance);
                List<CircularSegment> circle = null;
                for (int dx = -1; dx <= 1 && circle == null; dx++)
                    for (int dy = -1; dy <= 1 && circle == null; dy++)
                        for (int dz = -1; dz <= 1 && circle == null; dz++)
                            for (int dr = -1; dr <= 1 && circle == null; dr++)
                                if (buckets.TryGetValue((x + dx, y + dy, z + dz, r + dr), out var options))
                                    circle = options.FirstOrDefault(group => Coincides(group[0], arc, tolerance));
                if (circle == null)
                {
                    circle = new List<CircularSegment>();
                    if (!buckets.TryGetValue((x, y, z, r), out var groups))
                        buckets.Add((x, y, z, r), groups = new List<List<CircularSegment>>());
                    groups.Add(circle);
                    circles.Add(circle);
                }
                circle.Add(arc);
            }
            return circles;
        }

        private static bool Coincides(CircularSegment first, CircularSegment next, double tolerance)
        {
            double x = first.X - next.X;
            double y = first.Y - next.Y;
            return Math.Sqrt(x * x + y * y) + Math.Abs(first.Radius - next.Radius) <= tolerance
                && Math.Abs(first.Z - next.Z) <= tolerance;
        }

        private static void CompareCircle(List<CircularSegment> arcs, double tolerance, CoverageResult result,
            CancellationToken token)
        {
            if (!arcs.Any(arc => arc.Unmatched) || !arcs.Any(arc => arc.IsNew) || !arcs.Any(arc => !arc.IsNew))
                return;
            CircularSegment reference = arcs[0];
            double cut = FindCut(arcs, tolerance / reference.Radius);
            var unrolled = new CoverageSnapshot { Tolerance = tolerance };
            foreach (CircularSegment arc in arcs)
            {
                foreach (var part in Parts(arc, cut))
                {
                    double first = part.From * reference.Radius;
                    double last = part.To * reference.Radius;
                    if (last - first <= Math.Min(tolerance * 1e-6, reference.Radius * 1e-10)) continue;
                    unrolled.Segments.Add(new LinearSegment
                    {
                        IsNew = arc.IsNew, Entity = arc.Entity, Handle = arc.Handle, Layer = arc.Layer,
                        Style = arc.Style, Unmatched = arc.Unmatched, X1 = first, X2 = last
                    });
                }
            }

            CoverageResult compared = LinearCoverage.Compare(unrolled, token);
            JoinAcrossCut(compared.Changes, FullTurn * reference.Radius, tolerance);
            foreach (CoverageChange change in compared.Changes)
            {
                double start = Angle(change.X1 / reference.Radius + cut);
                double sweep = Math.Min(FullTurn, (change.X2 - change.X1) / reference.Radius);
                change.Radius = reference.Radius;
                change.StartAngle = start;
                change.Sweep = sweep;
                change.Z = reference.Z;
                change.X1 = reference.X + reference.Radius * Math.Cos(start);
                change.Y1 = reference.Y + reference.Radius * Math.Sin(start);
                change.X2 = reference.X + reference.Radius * Math.Cos(start + sweep);
                change.Y2 = reference.Y + reference.Radius * Math.Sin(start + sweep);
                SetBounds(change, reference);
                result.Changes.Add(change);
            }
            result.CoveredOld.AddRange(compared.CoveredOld);
            result.CoveredNew.AddRange(compared.CoveredNew);
        }

        private static void JoinAcrossCut(List<CoverageChange> changes, double circumference, double tolerance)
        {
            if (changes.Count < 2) return;
            CoverageChange first = changes[0];
            CoverageChange last = changes[changes.Count - 1];
            if (first.X1 > tolerance || circumference - last.X2 > tolerance
                || first.Kind != last.Kind || first.OldCopies != last.OldCopies || first.NewCopies != last.NewCopies
                || !first.OldHandles.SequenceEqual(last.OldHandles) || !first.NewHandles.SequenceEqual(last.NewHandles))
                return;
            last.X2 = circumference + first.X2;
            last.To = last.From + (last.X2 - last.X1);
            changes.RemoveAt(0);
        }

        private static double FindCut(List<CircularSegment> arcs, double angularTolerance)
        {
            var parts = arcs.SelectMany(arc => Parts(arc, 0)).OrderBy(part => part.From).ToList();
            double end = 0;
            foreach (var part in parts)
            {
                if (part.From - end > angularTolerance) return (end + part.From) / 2;
                end = Math.Max(end, part.To);
            }
            if (FullTurn - end > angularTolerance) return (end + FullTurn) / 2;

            // If the full circle is covered, cut at an actual boundary shared by the drawings.
            var old = arcs.Where(arc => !arc.IsNew).SelectMany(arc => Parts(arc, 0)).OrderBy(part => part.From).ToArray();
            var current = arcs.Where(arc => arc.IsNew).SelectMany(arc => Parts(arc, 0)).OrderBy(part => part.From).ToArray();
            for (int i = 0, j = 0; i < old.Length && j < current.Length;)
            {
                double start = Math.Max(old[i].From, current[j].From);
                if (Math.Min(old[i].To, current[j].To) - start > angularTolerance) return start;
                if (old[i].To <= current[j].To) i++;
                else j++;
            }
            return 0;
        }

        private static IEnumerable<(double From, double To)> Parts(CircularSegment arc, double cut)
        {
            if (arc.Sweep >= FullTurn - 1e-10)
            {
                yield return (0, FullTurn);
                yield break;
            }
            double start = Angle(arc.Start - cut);
            double end = start + arc.Sweep;
            yield return (start, Math.Min(end, FullTurn));
            if (end > FullTurn) yield return (0, end - FullTurn);
        }

        private static void SetBounds(CoverageChange change, CircularSegment circle)
        {
            change.MinX = Math.Min(change.X1, change.X2);
            change.MaxX = Math.Max(change.X1, change.X2);
            change.MinY = Math.Min(change.Y1, change.Y2);
            change.MaxY = Math.Max(change.Y1, change.Y2);
            for (int direction = 0; direction < 4; direction++)
            {
                double angle = direction * Math.PI / 2;
                if (Angle(angle - change.StartAngle) > change.Sweep + 1e-9) continue;
                double x = circle.X + circle.Radius * Math.Cos(angle);
                double y = circle.Y + circle.Radius * Math.Sin(angle);
                change.MinX = Math.Min(change.MinX, x);
                change.MaxX = Math.Max(change.MaxX, x);
                change.MinY = Math.Min(change.MinY, y);
                change.MaxY = Math.Max(change.MaxY, y);
            }
        }

        private static double Angle(double value)
        {
            double angle = value % FullTurn;
            return angle < 0 ? angle + FullTurn : angle;
        }
    }
}
