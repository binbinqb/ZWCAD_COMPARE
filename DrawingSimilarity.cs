using System;
using SmartCad.Coverage;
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
        private readonly CoordinateTransform _transform;
        internal double Angle => _transform.Angle;
        internal double Scale => _transform.Scale;
        private double X => _transform.X;
        private double Y => _transform.Y;
        private double Z => _transform.Z;

        private DrawingSimilarity(CoordinateTransform transform) => _transform = transform;

        internal static double PositiveAngle(double angle)
        {
            double normalized = (angle % Tau + Tau) % Tau;
            return Math.Abs(normalized - Tau) < 1e-8 ? 0 : normalized;
        }

        internal static double AngleDifference(double before, double after)
        {
            return Math.IEEERemainder(after - before, Tau);
        }

        private (double X, double Y, double Z) Point(double x, double y, double z) =>
            _transform.Point(x, y, z);

        internal static IEnumerable<DrawingSimilarity> Candidates(List<EntitySnapshot> before, List<EntitySnapshot> after,
            CancellationToken token) => RegistrationCandidates.Find(before, after, token)
                .Select(candidate => new DrawingSimilarity(candidate.Transform));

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
                var (dx, dy, dz) = _transform.Vector(item.LineDx, item.LineDy, item.LineDz);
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
                        DiffEngine.FormatDouble(vertex.Bulge, TolerancePolicy.BulgeSignatureStep)));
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

        internal bool MatchesUnits(int oldUnits, int newUnits) =>
            oldUnits != newUnits && TolerancePolicy.TryUnitRatio(oldUnits, newUnits, out double ratio) && MatchesScale(ratio);
    }
}
