using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    internal readonly struct DrawingSimilarity
    {
        private const double Tau = 2 * Math.PI;
        internal double Angle { get; }
        internal double Scale { get; }
        private double A { get; }
        private double B { get; }
        private double X { get; }
        private double Y { get; }
        private double Z { get; }

        private DrawingSimilarity(double angle, double scale, double x, double y, double z)
        {
            Angle = angle;
            Scale = scale;
            A = Math.Cos(angle) * scale;
            B = Math.Sin(angle) * scale;
            X = x;
            Y = y;
            Z = z;
        }

        internal static double PositiveAngle(double angle)
        {
            double normalized = (angle % Tau + Tau) % Tau;
            return Math.Abs(normalized - Tau) < 1e-8 ? 0 : normalized;
        }

        internal static double AngleDifference(double before, double after)
        {
            return Math.IEEERemainder(after - before, Tau);
        }

        private (double X, double Y, double Z) Point(double x, double y, double z)
        {
            return (A * x - B * y + X, B * x + A * y + Y, Scale * z + Z);
        }

        private (double, double, double, double, double) Bucket =>
            (Math.Round(Angle / 0.000001), Math.Round(Math.Log(Scale) / 0.000001),
                Math.Round(X / 0.01), Math.Round(Y / 0.01), Math.Round(Z / 0.01));

        internal static IEnumerable<DrawingSimilarity> Candidates(List<EntitySnapshot> before, List<EntitySnapshot> after,
            CancellationToken token)
        {
            var pairs = new HashSet<(EntitySnapshot Old, EntitySnapshot New)>();
            var oldHandles = before.Where(item => !string.IsNullOrEmpty(item.Handle))
                .GroupBy(item => item.Handle, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Take(2).Count() == 1)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (EntitySnapshot item in after)
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(item.Handle) && oldHandles.TryGetValue(item.Handle, out EntitySnapshot old)
                    && old.Kind == item.Kind && string.Equals(old.Layer, item.Layer, StringComparison.OrdinalIgnoreCase))
                {
                    pairs.Add((old, item));
                }
            }
            var oldKeys = before.Select(item => (Item: item, Key: StableKey(item))).Where(pair => pair.Key != null)
                .GroupBy(pair => pair.Key).ToDictionary(group => group.Key,
                    group => group.Take(9).Select(pair => pair.Item).ToArray());
            int alternativePairs = 0;
            foreach (var group in after.Select(item => (Item: item, Key: StableKey(item))).Where(pair => pair.Key != null)
                .GroupBy(pair => pair.Key))
            {
                token.ThrowIfCancellationRequested();
                if (!oldKeys.TryGetValue(group.Key, out EntitySnapshot[] previous) || previous.Length > 8)
                    continue;
                EntitySnapshot[] current = group.Take(9).Select(pair => pair.Item).ToArray();
                if (current.Length > 8)
                    continue;
                // Small repeated patterns can support several plausible registrations. Bound this search on large drawings.
                int count = previous.Length * current.Length;
                if (count > 1)
                {
                    if (alternativePairs + count > 256) continue;
                    alternativePairs += count;
                }
                foreach (EntitySnapshot old in previous)
                    foreach (EntitySnapshot item in current)
                        pairs.Add((old, item));
            }

            var votes = new Dictionary<(double, double, double, double, double), (DrawingSimilarity Value, int Count)>();
            foreach (var pair in pairs)
            {
                token.ThrowIfCancellationRequested();
                foreach (DrawingSimilarity candidate in FromPair(pair.Old, pair.New))
                {
                    votes.TryGetValue(candidate.Bucket, out var vote);
                    votes[candidate.Bucket] = (vote.Count == 0 ? candidate : vote.Value, vote.Count + 1);
                }
            }
            return votes.Values.Where(vote => vote.Count >= 2).OrderByDescending(vote => vote.Count)
                .Take(8).Select(vote => vote.Value);
        }

        private static string StableKey(EntitySnapshot item)
        {
            string key;
            if (!item.CanAnchorRegistration) return null;
            if (item.IsText)
                key = string.IsNullOrWhiteSpace(item.TextValue) ? null : item.TextValue;
            else if (item.Kind == "LINE")
                key = DiffEngine.FormatDouble(Math.Sqrt(item.LineDx * item.LineDx + item.LineDy * item.LineDy), 0.001);
            else if (item.Vertices != null && item.Vertices.Length >= 3)
            {
                var distances = item.Vertices.Skip(1).Select(vertex => Math.Sqrt(
                    Math.Pow(vertex.X - item.Vertices[0].X, 2) + Math.Pow(vertex.Y - item.Vertices[0].Y, 2))).ToArray();
                double longest = distances.Max();
                key = longest <= 0.002 ? null : string.Join(",", distances.Select(length =>
                    (length / longest).ToString("0.000", CultureInfo.InvariantCulture)));
            }
            else
                key = item.BlockName;
            return key == null ? null : item.Kind + "|" + item.Layer.ToUpperInvariant() + "|" + key;
        }

        private static (double X, double Y) Vector(EntitySnapshot item)
        {
            if (item.Kind == "LINE") return (item.LineDx, item.LineDy);
            if (item.Vertices != null && item.Vertices.Length >= 2)
                return (item.Vertices[1].X - item.Vertices[0].X, item.Vertices[1].Y - item.Vertices[0].Y);
            double length = item.IsText ? item.TextHeight : Math.Abs(item.BlockScale.X);
            return (Math.Cos(item.Rotation) * length, Math.Sin(item.Rotation) * length);
        }

        private static IEnumerable<DrawingSimilarity> FromPair(EntitySnapshot old, EntitySnapshot current)
        {
            if (old.IsText && old.TextValue != current.TextValue ||
                old.BlockName != null && old.BlockName != current.BlockName)
                yield break;
            var before = Vector(old);
            var after = Vector(current);
            double length = Math.Sqrt(before.X * before.X + before.Y * before.Y);
            double newLength = Math.Sqrt(after.X * after.X + after.Y * after.Y);
            if (length <= 0.002 || newLength <= 0.002)
                yield break;
            double scale = newLength / length;
            if (scale < 1e-7 || scale > 1e7)
                yield break;
            double angle = Math.Atan2(after.Y, after.X) - Math.Atan2(before.Y, before.X);
            bool isLine = old.Kind == "LINE";
            for (int reverse = 0; reverse <= (isLine ? 1 : 0); reverse++)
            {
                double rotation = AngleDifference(0, angle + reverse * Math.PI);
                if (Math.Abs(Math.Abs(rotation) - Math.PI) < 1e-8) rotation = Math.PI;
                if (Math.Abs(rotation) <= 1e-5 && Math.Abs(scale - 1) <= 1e-5)
                    continue;
                double x = old.Vertices?.Length > 0 ? old.Vertices[0].X : old.X;
                double y = old.Vertices?.Length > 0 ? old.Vertices[0].Y : old.Y;
                double z = old.Vertices?.Length > 0 ? old.Vertices[0].Z : old.Z;
                double targetX = current.Vertices?.Length > 0 ? current.Vertices[0].X : current.X;
                double targetY = current.Vertices?.Length > 0 ? current.Vertices[0].Y : current.Y;
                double targetZ = current.Vertices?.Length > 0 ? current.Vertices[0].Z : current.Z;
                double cosine = scale * Math.Cos(rotation);
                double sine = scale * Math.Sin(rotation);
                yield return new DrawingSimilarity(rotation, scale,
                    targetX + (reverse == 1 ? current.LineDx : 0) - cosine * x + sine * y,
                    targetY + (reverse == 1 ? current.LineDy : 0) - sine * x - cosine * y,
                    targetZ + (reverse == 1 ? current.LineDz : 0) - scale * z);
            }
        }

        internal EntitySnapshot Apply(EntitySnapshot source)
        {
            var item = source.Copy();
            var origin = Point(source.X, source.Y, source.Z);
            item.X = origin.X;
            item.Y = origin.Y;
            item.Z = origin.Z;
            if (item.Dimension != null)
                item.Dimension = item.Dimension.Project(Point, Angle, Scale);
            else if (item.IsText)
            {
                item.Rotation = PositiveAngle(item.Rotation + Angle);
                item.TextHeight *= Scale;
            }
            else if (item.Radius > 0)
            {
                item.Radius *= Scale;
                if (item.Kind == "ARC")
                    item.StartAngle = PositiveAngle(item.StartAngle + Angle);
                item.Shape = DiffEngine.BuildCircularShape(item);
            }
            else if (item.Kind == "LINE")
            {
                double dx = A * item.LineDx - B * item.LineDy;
                double dy = B * item.LineDx + A * item.LineDy;
                double dz = Scale * item.LineDz;
                if (Math.Abs(dx) < 1e-9) dx = 0;
                if (Math.Abs(dy) < 1e-9) dy = 0;
                if (dx < 0 || dx == 0 && (dy < 0 || dy == 0 && dz < 0))
                {
                    item.X += dx;
                    item.Y += dy;
                    item.Z += dz;
                    dx = -dx;
                    dy = -dy;
                    dz = -dz;
                }
                item.LineDx = dx;
                item.LineDy = dy;
                item.LineDz = dz;
                item.Shape = DiffEngine.FormatPoint(dx, dy, dz);
            }
            else if (item.Vertices != null && item.Vertices.Length > 0)
            {
                DrawingSimilarity transform = this;
                item.Vertices = source.Vertices.Select(vertex =>
                {
                    var point = transform.Point(vertex.X, vertex.Y, vertex.Z);
                    return (point.X, point.Y, point.Z, vertex.Bulge);
                }).ToArray();
                var start = item.Vertices[0];
                item.X = start.X;
                item.Y = start.Y;
                item.Z = start.Z;
                item.IsRectangularOutline = item.Closed && item.Vertices.Length == 4 &&
                    Enumerable.Range(0, 4).All(i =>
                    {
                        var a = item.Vertices[i];
                        var b = item.Vertices[(i + 1) % 4];
                        return Math.Abs(a.Bulge) <= 1e-8 && (Math.Abs(a.X - b.X) <= 1e-7 || Math.Abs(a.Y - b.Y) <= 1e-7);
                    });
                if (item.IsRectangularOutline)
                {
                    item.X = item.Vertices.Min(vertex => vertex.X);
                    item.Y = item.Vertices.Min(vertex => vertex.Y);
                    item.Z = item.Vertices.Min(vertex => vertex.Z);
                    item.Shape = "Rectangle:" + DiffEngine.FormatPoint(item.Vertices.Max(vertex => vertex.X) - item.X,
                        item.Vertices.Max(vertex => vertex.Y) - item.Y, item.Vertices.Max(vertex => vertex.Z) - item.Z);
                }
                else
                {
                    item.Shape = (item.Closed ? "C:" : "O:") + string.Join(";", item.Vertices.Select(vertex =>
                        DiffEngine.FormatPoint(vertex.X - start.X, vertex.Y - start.Y, vertex.Z - start.Z) + ":" +
                        DiffEngine.FormatDouble(vertex.Bulge, 0.01)));
                }
            }
            else if (item.BlockName != null)
            {
                item.Rotation = PositiveAngle(item.Rotation + Angle);
                item.BlockScale = (item.BlockScale.X * Scale, item.BlockScale.Y * Scale, item.BlockScale.Z * Scale);
                item.Shape = DiffEngine.BuildBlockShape(item);
                if (source.ExpandedBlock != null)
                {
                    DrawingSimilarity transform = this;
                    item.ExpandedBlock = source.ExpandedBlock.Select(transform.Apply).ToArray();
                }
            }

            var min = source.Extents.MinPoint;
            var max = source.Extents.MaxPoint;
            var box = new[] { Point(min.X, min.Y, min.Z), Point(max.X, min.Y, min.Z),
                Point(min.X, max.Y, max.Z), Point(max.X, max.Y, max.Z) };
            item.Extents = new Extents3d(
                new Point3d(box.Min(point => point.X), box.Min(point => point.Y), box.Min(point => point.Z)),
                new Point3d(box.Max(point => point.X), box.Max(point => point.Y), box.Max(point => point.Z)));
            return item;
        }

        internal string Describe(int oldUnits, int newUnits)
        {
            string values = FormattableString.Invariant($"旋转 {Angle * 180 / Math.PI:0.######}° | 缩放 ×{Scale:0.########} | dX={X:0.###}, dY={Y:0.###}, dZ={Z:0.###}");
            return MatchesUnits(oldUnits, newUnits) ? values + $" | 与图纸单位换算一致 ({oldUnits} → {newUnits})" : values;
        }

        internal bool HasScale => Math.Abs(Scale - 1) > 1e-5;
        internal bool MatchesScale(double value) => value > 0 && Math.Abs(Scale / value - 1) <= 1e-6;

        internal bool MatchesUnits(int oldUnits, int newUnits)
        {
            double oldSize = UnitsInMeters(oldUnits);
            double newSize = UnitsInMeters(newUnits);
            return oldUnits != newUnits && oldSize > 0 && newSize > 0 && MatchesScale(oldSize / newSize);
        }

        private static double UnitsInMeters(int units)
        {
            switch (units)
            {
                case 1: return 0.0254;
                case 2: return 0.3048;
                case 3: return 1609.344;
                case 4: return 0.001;
                case 5: return 0.01;
                case 6: return 1;
                case 7: return 1000;
                case 8: return 0.0000000254;
                case 9: return 0.0000254;
                case 10: return 0.9144;
                case 13: return 0.000001;
                case 14: return 0.1;
                default: return 0;
            }
        }
    }
}
