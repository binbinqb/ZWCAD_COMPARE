using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;

namespace SmartCad.Coverage
{
    internal sealed class DrawingFrame
    {
        private const double Tolerance = 0.002;
        private const int SideSearchLimit = 64;
        private const int FrameSearchLimit = 32;

        private DrawingFrame(double left, double bottom, double right, double top, double z, string block)
        {
            Left = left;
            Bottom = bottom;
            Right = right;
            Top = top;
            Z = z;
            Block = block;
        }

        internal double Left { get; }
        internal double Bottom { get; }
        internal double Z { get; }
        internal double Right { get; }
        internal double Top { get; }
        private string Block { get; }
        internal double Width => Right - Left;
        internal double Height => Top - Bottom;
        private double Area => Width * Height;
        internal (int, int) Zone(double x, double y) => (ZoneAxis(x, Left, Width), ZoneAxis(y, Bottom, Height));

        private static int ZoneAxis(double value, double min, double span) =>
            Math.Max(0, Math.Min(2, (int)Math.Floor(3 * (value - min) / span)));

        internal bool IsBoundary(IFrameEntity item)
        {
            var min = item.FrameBounds.MinPoint;
            var max = item.FrameBounds.MaxPoint;
            if (item.IsRectangularOutline || item.Kind == "INSERT")
            {
                return OnEdge(min.X, Left) && OnEdge(min.Y, Bottom) && OnEdge(max.X, Right) && OnEdge(max.Y, Top);
            }
            if (item.Kind != "LINE" || Math.Abs(min.Z - Z) > Tolerance)
            {
                return false;
            }
            bool horizontal = max.Y - min.Y <= Tolerance
                && (OnEdge(min.Y, Bottom) || OnEdge(min.Y, Top))
                && min.X >= Left - Tolerance && max.X <= Right + Tolerance;
            bool vertical = max.X - min.X <= Tolerance
                && (OnEdge(min.X, Left) || OnEdge(min.X, Right))
                && min.Y >= Bottom - Tolerance && max.Y <= Top + Tolerance;
            return horizontal || vertical;
        }

        private static bool OnEdge(double value, double boundary) => Math.Abs(value - boundary) <= Tolerance;

        internal bool HasSameSize(DrawingFrame other) =>
            IsClose(Width, other.Width) && IsClose(Height, other.Height);

        internal static bool TryFindPair(IReadOnlyList<IFrameEntity> oldItems, IReadOnlyList<IFrameEntity> newItems,
            CancellationToken token, out DrawingFrame before, out DrawingFrame after)
        {
            var oldFrames = Find(oldItems, token, true);
            var newFrames = Find(newItems, token, true);
            before = oldFrames.FirstOrDefault();
            after = newFrames.FirstOrDefault();
            return before != null && after != null
                && before.HasSameSize(after)
                && string.Equals(before.Block, after.Block, StringComparison.OrdinalIgnoreCase);
        }

        internal static List<DrawingFrame> FindIndependent(IReadOnlyList<IFrameEntity> items, CancellationToken token)
        {
            var result = new List<DrawingFrame>();
            var outlines = Find(items, token, false);
            if (outlines.Count == 0) return result;
            double minimumArea = outlines[0].Area * 0.15;
            var eligible = new List<(DrawingFrame Frame, int Members)>();
            foreach (DrawingFrame frame in outlines.Where(frame => frame.Area >= minimumArea))
            {
                token.ThrowIfCancellationRequested();
                eligible.Add((frame, items.Count(item => frame.Contains(item) && !frame.IsBoundary(item))));
            }
            foreach (var candidate in eligible)
            {
                DrawingFrame frame = candidate.Frame;
                if (result.Any(previous => frame.Intersects(previous))) continue;
                bool knownSize = eligible.Any(previous => previous.Members >= 3 &&
                    IsClose(previous.Frame.Width, frame.Width) && IsClose(previous.Frame.Height, frame.Height));
                if (candidate.Members >= 3 || knownSize) result.Add(frame);
            }
            return result.OrderBy(frame => frame.Left).ThenByDescending(frame => frame.Top).ToList();
        }

        internal bool Contains(IFrameEntity item)
        {
            double margin = Math.Max(Tolerance, Math.Max(Width, Height) * 0.0001);
            var min = item.FrameBounds.MinPoint;
            var max = item.FrameBounds.MaxPoint;
            return min.X >= Left - margin && max.X <= Right + margin &&
                min.Y >= Bottom - margin && max.Y <= Top + margin &&
                Math.Abs(min.Z - Z) <= Tolerance && Math.Abs(max.Z - Z) <= Tolerance;
        }

        internal static int FindOwner(IFrameEntity item, IReadOnlyList<DrawingFrame> frames)
        {
            int owner = -1;
            for (int index = 0; index < frames.Count; index++)
            {
                if (!frames[index].Contains(item)) continue;
                if (owner >= 0) return -1;
                owner = index;
            }
            return owner;
        }

        private static readonly Regex SizeValue = new Regex(@"^A[0-4]$", RegexOptions.CultureInvariant);
        private static readonly Regex SizeField = new Regex(@"^(?:图幅(?:SIZE)?|SHEETSIZE|PAPERSIZE|SIZE)[:=]?(A[0-4])?$",
            RegexOptions.CultureInvariant);

        internal string ReadSheetSize(IReadOnlyList<IFrameEntity> items, CancellationToken token)
        {
            var text = new List<(string Value, double X, double Y)>();
            var sizes = new HashSet<string>(StringComparer.Ordinal);

            bool InTitleArea(double x, double y) => x >= Left + Width * 0.55 && x <= Right + Tolerance
                && y >= Bottom - Tolerance && y <= Bottom + Height * 0.35;

            void ReadText(string value, FrameBounds bounds)
            {
                double x = (bounds.MinPoint.X + bounds.MaxPoint.X) / 2;
                double y = (bounds.MinPoint.Y + bounds.MaxPoint.Y) / 2;
                if (string.IsNullOrWhiteSpace(value) || !InTitleArea(x, y)) return;
                string key = string.Concat(value.Normalize(NormalizationForm.FormKC)
                    .Where(character => !char.IsWhiteSpace(character))).ToUpperInvariant();
                if (SizeValue.IsMatch(key) || SizeField.IsMatch(key)) text.Add((key, x, y));
            }

            foreach (IFrameEntity item in items)
            {
                token.ThrowIfCancellationRequested();
                if (item.FrameText != null) ReadText(item.FrameText, item.FrameBounds);
                foreach (var label in item.EmbeddedFrameText())
                    ReadText(label.Text, label.FrameBounds);
                if (item.BlockAttributes == null) continue;
                foreach (string attribute in item.BlockAttributes.Split('\n'))
                {
                    int separator = attribute.IndexOf('=');
                    if (separator < 0) continue;
                    string tag = attribute.Substring(0, separator).Replace("_", "").Replace("-", "").ToUpperInvariant();
                    if (tag != "SHEETSIZE" && tag != "PAPERSIZE" && tag != "图幅"
                        && (tag != "SIZE" || !InTitleArea(item.X, item.Y))) continue;
                    string value = attribute.Substring(separator + 1).Trim().Normalize(NormalizationForm.FormKC).ToUpperInvariant();
                    if (SizeValue.IsMatch(value)) sizes.Add(value);
                }
            }

            foreach (var label in text)
            {
                Match field = SizeField.Match(label.Value);
                if (!field.Success) continue;
                if (field.Groups[1].Success)
                {
                    sizes.Add(field.Groups[1].Value);
                    continue;
                }
                foreach (var value in text.Where(entry => SizeValue.IsMatch(entry.Value)))
                {
                    double dx = (value.X - label.X) / Width;
                    double dy = (value.Y - label.Y) / Height;
                    bool below = dy < 0 && dy >= -0.08 && Math.Abs(dx) <= 0.04;
                    bool right = dx > 0 && dx <= 0.09 && Math.Abs(dy) <= 0.012;
                    if (below || right) sizes.Add(value.Value);
                }
            }
            return sizes.Count == 1 ? sizes.Single() : null;
        }

        private bool Intersects(DrawingFrame other) =>
            Right - other.Left > Tolerance && other.Right - Left > Tolerance
            && Top - other.Bottom > Tolerance && other.Top - Bottom > Tolerance && Math.Abs(Z - other.Z) <= Tolerance;

        private static List<DrawingFrame> Find(IReadOnlyList<IFrameEntity> items, CancellationToken token, bool singleSheet)
        {
            var candidates = new List<DrawingFrame>();
            var horizontal = new List<Side>();
            var vertical = new List<Side>();
            foreach (IFrameEntity item in items)
            {
                token.ThrowIfCancellationRequested();
                var min = item.FrameBounds.MinPoint;
                var max = item.FrameBounds.MaxPoint;
                double width = max.X - min.X;
                double height = max.Y - min.Y;
                // An INSERT can be a complete sheet or frame. Require the same block signature in both drawings.
                if ((item.IsRectangularOutline || item.Kind == "INSERT") && width > Tolerance && height > Tolerance)
                {
                    candidates.Add(new DrawingFrame(min.X, min.Y, max.X, max.Y, min.Z,
                        item.IsRectangularOutline ? null : item.Shape));
                }
                if (item.Kind == "LINE" && Math.Abs(max.Z - min.Z) <= Tolerance)
                {
                    if (width > Tolerance && height <= Tolerance)
                        horizontal.Add(new Side(min.Y, min.X, max.X, min.Z));
                    if (height > Tolerance && width <= Tolerance)
                        vertical.Add(new Side(min.X, min.Y, max.Y, min.Z));
                }
            }

            var rows = MergeSides(horizontal);
            var columns = MergeSides(vertical);
            for (int index = 0; index < rows.Count; index++)
            {
                token.ThrowIfCancellationRequested();
                Side first = rows[index];
                foreach (Side second in rows.Skip(index + 1))
                {
                    double bottom = Math.Min(first.Axis, second.Axis);
                    double top = Math.Max(first.Axis, second.Axis);
                    if (top - bottom <= Tolerance || Math.Abs(first.Z - second.Z) > Tolerance
                        || Math.Abs(first.Start - second.Start) > Tolerance || Math.Abs(first.End - second.End) > Tolerance)
                    {
                        continue;
                    }
                    if (HasSide(columns, first.Start, bottom, top, first.Z)
                        && HasSide(columns, first.End, bottom, top, first.Z))
                    {
                        candidates.Add(new DrawingFrame(first.Start, bottom, first.End, top, first.Z, null));
                    }
                }
            }

            // A sheet reference encloses most of the drawing. Prefer real outlines to block bounds.
            return candidates.Where(candidate => candidate.Area > Tolerance && (singleSheet || candidate.Block == null))
                .OrderBy(candidate => candidate.Block != null).ThenByDescending(candidate => candidate.Area)
                .Take(FrameSearchLimit).Where(candidate => !singleSheet || CoversSheet(candidate, items, token)).ToList();
        }

        private static bool CoversSheet(DrawingFrame candidate, IReadOnlyList<IFrameEntity> items, CancellationToken token)
        {
            int inside = 0;
            int required = (int)Math.Ceiling(items.Count * 0.70);
            double margin = Math.Max(Tolerance, Math.Max(candidate.Width, candidate.Height) * 0.002);
            for (int index = 0; index < items.Count; index++)
            {
                if ((index & 127) == 0) token.ThrowIfCancellationRequested();
                var min = items[index].FrameBounds.MinPoint;
                var max = items[index].FrameBounds.MaxPoint;
                double x = (min.X + max.X) * 0.5;
                double y = (min.Y + max.Y) * 0.5;
                if (x >= candidate.Left - margin && x <= candidate.Right + margin
                    && y >= candidate.Bottom - margin && y <= candidate.Top + margin && ++inside >= required)
                {
                    return true;
                }
                if (inside + items.Count - index - 1 < required)
                {
                    break;
                }
            }
            return false;
        }

        private static bool IsClose(double first, double second)
        {
            return Math.Abs(first - second) <= Math.Max(Tolerance, Math.Max(first, second) * 0.00001);
        }

        private static bool HasSide(List<Side> sides, double axis, double start, double end, double z)
        {
            return sides.Any(side => Math.Abs(side.Axis - axis) <= Tolerance && Math.Abs(side.Z - z) <= Tolerance
                && side.Start <= start + Tolerance && side.End >= end - Tolerance);
        }

        private static List<Side> MergeSides(List<Side> sides)
        {
            var merged = new List<Side>();
            foreach (var group in sides.GroupBy(side => (Math.Round(side.Axis / Tolerance), Math.Round(side.Z / Tolerance))))
            {
                Side? current = null;
                foreach (Side side in group.OrderBy(side => side.Start))
                {
                    if (current.HasValue && side.Start <= current.Value.End + Tolerance)
                    {
                        Side run = current.Value;
                        current = new Side(run.Axis, run.Start, Math.Max(side.End, run.End), run.Z);
                    }
                    else
                    {
                        if (current.HasValue) merged.Add(current.Value);
                        current = side;
                    }
                }
                if (current.HasValue) merged.Add(current.Value);
            }
            return merged.OrderByDescending(side => side.End - side.Start).Take(SideSearchLimit).ToList();
        }

        private readonly struct Side
        {
            internal Side(double axis, double start, double end, double z)
            {
                Axis = axis;
                Start = start;
                End = end;
                Z = z;
            }

            internal double Axis { get; }
            internal double Start { get; }
            internal double End { get; }
            internal double Z { get; }
        }
    }
}
