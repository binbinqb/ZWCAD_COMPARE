using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace SmartCad.Coverage
{
    internal static class FramePairing<T> where T : class, IFrameEntity
    {
        private const double PairMargin = 0.075;

        internal sealed class Page
        {
            internal int Number;
            internal string DrawingNumber;
            internal string SheetSize;
            internal DrawingFrame Frame;
            internal readonly List<T> Items = new List<T>();
            internal Dictionary<string, int> Features;

            internal string Label => "图框 " + Number + (DrawingNumber == null ? "" : " [" + DrawingNumber + "]");
        }

        internal sealed class Candidate
        {
            internal Page Old;
            internal Page New;
            internal double Score;
            internal int Common;
            internal bool SameNumber;
            internal bool ConflictingNumber;
        }

        internal static (DrawingFrame Old, DrawingFrame New)? StableFramePair(Page before, Page after)
        {
            if (before.SheetSize == null || before.SheetSize != after.SheetSize
                || !before.Frame.HasSameSize(after.Frame)
                || (before.DrawingNumber != null && after.DrawingNumber != null && before.DrawingNumber != after.DrawingNumber))
                return null;
            return (before.Frame, after.Frame);
        }

        internal static List<Page> Assign(List<T> items, List<DrawingFrame> frames,
            CancellationToken token, out List<T> outside)
        {
            var pages = frames.Select((frame, index) => new Page { Frame = frame, Number = index + 1 }).ToList();
            outside = new List<T>();
            foreach (T item in items)
            {
                token.ThrowIfCancellationRequested();
                int owner = DrawingFrame.FindOwner(item, frames);
                if (owner >= 0) pages[owner].Items.Add(item);
                else outside.Add(item);
            }
            foreach (Page page in pages)
            {
                page.SheetSize = page.Frame.ReadSheetSize(page.Items, token);
                var numbers = page.Items.Where(item => item.FrameText != null)
                    .Select(item => InlineDrawingNumber(item.FrameText)).Where(number => number != null)
                    .Distinct(StringComparer.Ordinal).Take(2).ToArray();
                page.DrawingNumber = numbers.Length == 1 ? numbers[0] : null;
                page.Features = page.Items.Where(item => !page.Frame.IsBoundary(item)
                    && !string.IsNullOrWhiteSpace(item.Shape))
                    .GroupBy(item => FormattableString.Invariant(
                        $"{item.Kind}|{item.Layer}|{item.Shape}|{(item.X - page.Frame.Left) / page.Frame.Width:0.000}|{(item.Y - page.Frame.Bottom) / page.Frame.Height:0.000}"))
                    .ToDictionary(group => group.Key, group => Math.Min(2, group.Count()), StringComparer.Ordinal);
            }
            return pages;
        }

        internal static string InlineDrawingNumber(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return null;
            string line = text.Trim();
            int colon = line.IndexOfAny(new[] { ':', '：' });
            if (colon < 0) return null;
            string key = line.Substring(0, colon).Trim();
            if (key != "图号" && !key.Equals("Drawing No.", StringComparison.OrdinalIgnoreCase)
                && !key.Equals("Drawing Number", StringComparison.OrdinalIgnoreCase)) return null;
            string number = line.Substring(colon + 1).Trim();
            return number.Length == 0 || number.Length > 80 || number.IndexOfAny(new[] {'\r', '\n'}) >= 0 ? null : number;
        }

        internal static List<Candidate> FindCandidates(List<Page> before, List<Page> after, CancellationToken token)
        {
            var hits = before.Concat(after).SelectMany(page => page.Features.Keys)
                .GroupBy(key => key).ToDictionary(group => group.Key, group => group.Count(), StringComparer.Ordinal);
            double Weight(string key) => 1.0 / Math.Sqrt(hits[key]);
            var sums = before.Concat(after).ToDictionary(page => page,
                page => page.Features.Sum(feature => feature.Value * Weight(feature.Key)));
            var candidates = new List<Candidate>();
            foreach (Page a in before)
                foreach (Page b in after)
                {
                    token.ThrowIfCancellationRequested();
                    int common = 0;
                    double shared = 0;
                    foreach (var feature in a.Features)
                    {
                        if (!b.Features.TryGetValue(feature.Key, out int count)) continue;
                        common++;
                        shared += Math.Min(feature.Value, count) * Weight(feature.Key);
                    }
                    double score = sums[a] + sums[b] == 0 ? 0 : 2 * shared / (sums[a] + sums[b]);
                    bool sameNumber = a.DrawingNumber != null && a.DrawingNumber == b.DrawingNumber;
                    if (common >= 3 && score >= 0.50 || sameNumber)
                        candidates.Add(new Candidate { Old = a, New = b, Score = score + (sameNumber ? 0.35 : 0),
                            Common = common, SameNumber = sameNumber,
                            ConflictingNumber = a.DrawingNumber != null && b.DrawingNumber != null && !sameNumber });
                }
            return candidates;
        }

        internal static Candidate ClearBest(IEnumerable<Candidate> candidates)
        {
            Candidate[] ordered = candidates.OrderByDescending(candidate => candidate.Score).Take(2).ToArray();
            if (ordered.Length == 0 || ordered[0].ConflictingNumber) return null;
            return ordered.Length == 1 || ordered[0].Score - ordered[1].Score >= PairMargin ? ordered[0] : null;
        }

        internal static IEnumerable<Candidate> MutualMatches(List<Page> after, List<Candidate> candidates, CancellationToken token)
        {
            var byOld = candidates.ToLookup(candidate => candidate.Old);
            var byNew = candidates.ToLookup(candidate => candidate.New);
            foreach (Page page in after)
            {
                token.ThrowIfCancellationRequested();
                Candidate best = ClearBest(byNew[page]);
                if (best != null && ReferenceEquals(ClearBest(byOld[best.Old]), best))
                    yield return best;
            }
        }
    }
}
