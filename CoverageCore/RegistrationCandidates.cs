using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;

namespace SmartCad.Coverage
{
    internal interface IRegistrationEntity
    {
        string Handle { get; }
        string Kind { get; }
        string Layer { get; }
        double X { get; }
        double Y { get; }
        double Z { get; }
        double LineDx { get; }
        double LineDy { get; }
        double LineDz { get; }
        (double X, double Y, double Z, double Bulge)[] Vertices { get; }
        string TextValue { get; }
        bool IsText { get; }
        double TextHeight { get; }
        double Rotation { get; }
        string BlockName { get; }
        double BlockScaleX { get; }
        bool CanAnchorRegistration { get; }
    }

    internal static class RegistrationCandidates
    {
        private static (double, double, double, double, double) Bucket(CoordinateTransform transform) =>
            (Math.Round(transform.Angle / 0.000001), Math.Round(Math.Log(transform.Scale) / 0.000001),
                Math.Round(transform.X / 0.01), Math.Round(transform.Y / 0.01), Math.Round(transform.Z / 0.01));

        internal static IEnumerable<(CoordinateTransform Transform, int Count)> Find(IReadOnlyList<IRegistrationEntity> before, IReadOnlyList<IRegistrationEntity> after,
            CancellationToken token)
        {
            var pairs = new HashSet<(IRegistrationEntity Old, IRegistrationEntity New)>();
            var oldHandles = before.Where(item => !string.IsNullOrEmpty(item.Handle))
                .GroupBy(item => item.Handle, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Take(2).Count() == 1)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            foreach (IRegistrationEntity item in after)
            {
                token.ThrowIfCancellationRequested();
                if (!string.IsNullOrEmpty(item.Handle) && oldHandles.TryGetValue(item.Handle, out IRegistrationEntity old)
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
                if (!oldKeys.TryGetValue(group.Key, out IRegistrationEntity[] previous) || previous.Length > 8)
                    continue;
                IRegistrationEntity[] current = group.Take(9).Select(pair => pair.Item).ToArray();
                if (current.Length > 8)
                    continue;
                // Small repeated patterns can support several plausible registrations. Bound this search on large drawings.
                int count = previous.Length * current.Length;
                if (count > 1)
                {
                    if (alternativePairs + count > 256) continue;
                    alternativePairs += count;
                }
                foreach (IRegistrationEntity old in previous)
                    foreach (IRegistrationEntity item in current)
                        pairs.Add((old, item));
            }

            var votes = new Dictionary<(double, double, double, double, double), (CoordinateTransform Transform, int Count)>();
            foreach (var pair in pairs)
            {
                token.ThrowIfCancellationRequested();
                foreach (CoordinateTransform candidate in FromPair(pair.Old, pair.New))
                {
                    votes.TryGetValue(Bucket(candidate), out var vote);
                    votes[Bucket(candidate)] = (vote.Count == 0 ? candidate : vote.Transform, vote.Count + 1);
                }
            }
            return votes.Values.Where(vote => vote.Count >= 2).OrderByDescending(vote => vote.Count)
                .Take(8);
        }

        private static string StableKey(IRegistrationEntity item)
        {
            string key;
            if (!item.CanAnchorRegistration) return null;
            if (item.IsText)
                key = string.IsNullOrWhiteSpace(item.TextValue) ? null : item.TextValue;
            else if (item.Kind == "LINE")
                key = (Math.Round(Math.Sqrt(item.LineDx * item.LineDx + item.LineDy * item.LineDy) / 0.001) * 0.001).ToString("0.###", CultureInfo.InvariantCulture);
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
            return key == null ? null : item.Kind + "|" + (item.Layer ?? "").ToUpperInvariant() + "|" + key;
        }

        private static (double X, double Y) Vector(IRegistrationEntity item)
        {
            if (item.Kind == "LINE") return (item.LineDx, item.LineDy);
            if (item.Vertices != null && item.Vertices.Length >= 2)
                return (item.Vertices[1].X - item.Vertices[0].X, item.Vertices[1].Y - item.Vertices[0].Y);
            double length = item.IsText ? item.TextHeight : Math.Abs(item.BlockScaleX);
            return (Math.Cos(item.Rotation) * length, Math.Sin(item.Rotation) * length);
        }

        private static IEnumerable<CoordinateTransform> FromPair(IRegistrationEntity old, IRegistrationEntity current)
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
                double rotation = Math.IEEERemainder(angle + reverse * Math.PI, 2 * Math.PI);
                if (Math.Abs(Math.Abs(rotation) - Math.PI) < 1e-8) rotation = Math.PI;
                if (Math.Abs(rotation) <= 1e-5 && Math.Abs(scale - 1) <= 1e-5)
                    continue;
                double x = old.Vertices?.Length > 0 ? old.Vertices[0].X : old.X;
                double y = old.Vertices?.Length > 0 ? old.Vertices[0].Y : old.Y;
                double z = old.Vertices?.Length > 0 ? old.Vertices[0].Z : old.Z;
                double targetX = current.Vertices?.Length > 0 ? current.Vertices[0].X : current.X;
                double targetY = current.Vertices?.Length > 0 ? current.Vertices[0].Y : current.Y;
                double targetZ = current.Vertices?.Length > 0 ? current.Vertices[0].Z : current.Z;
                yield return CoordinateTransform.FromAnchors(rotation, scale, x, y, z,
                    targetX + (reverse == 1 ? current.LineDx : 0),
                    targetY + (reverse == 1 ? current.LineDy : 0),
                    targetZ + (reverse == 1 ? current.LineDz : 0));
            }
        }

    }
}
