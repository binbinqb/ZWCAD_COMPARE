using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using SmartCad.Coverage;

namespace DxfDiffPlugin
{
    internal sealed class DrawingComparison
    {
        private const double PairMargin = 0.075;
        private const double CoordinateTolerance = 0.002;
        private readonly List<AreaComparison> _areas;
        private readonly List<DiffItem> _pageRows;
        private readonly int _beforeCount;
        private readonly int _afterCount;
        private readonly string _pageSummary;

        private DrawingComparison(List<AreaComparison> areas, List<DiffItem> pageRows,
            int beforeCount, int afterCount, string pageSummary)
        {
            _areas = areas;
            _pageRows = pageRows;
            _beforeCount = beforeCount;
            _afterCount = afterCount;
            _pageSummary = pageSummary;
        }

        private sealed class AreaComparison
        {
            internal string Name;
            internal AlignedDiff Diff;
            internal Page OldPage;
            internal Page NewPage;
            internal string Evidence;
            internal int OldCount;
            internal int NewCount;
        }

        private sealed class Page
        {
            internal int Number;
            internal string DrawingNumber;
            internal string SheetSize;
            internal DrawingFrame Frame;
            internal readonly List<EntitySnapshot> Items = new List<EntitySnapshot>();
            internal Dictionary<string, int> Features;

            internal string Label => "图框 " + Number + (DrawingNumber == null ? "" : " [" + DrawingNumber + "]");
        }

        private sealed class Candidate
        {
            internal Page Old;
            internal Page New;
            internal double Score;
            internal int Common;
            internal bool SameNumber;
            internal bool ConflictingNumber;
        }

        internal static DrawingComparison Analyze(List<EntitySnapshot> before, List<EntitySnapshot> after,
            CancellationToken token, RegistrationOptions options = default)
        {
            List<DrawingFrame> oldFrames = DrawingFrame.FindIndependent(before, token);
            List<DrawingFrame> newFrames = DrawingFrame.FindIndependent(after, token);
            if (oldFrames.Count == 1 && newFrames.Count == 1)
            {
                Page oldPage = Assign(before, oldFrames, token, out _).Single();
                Page newPage = Assign(after, newFrames, token, out _).Single();
                if (oldPage.SheetSize != null || newPage.SheetSize != null)
                {
                    bool scoped = oldPage.SheetSize != null && newPage.SheetSize != null;
                    AreaComparison area = CompareArea(scoped ? "图框内" : "整图", scoped ? oldPage.Items : before,
                        scoped ? newPage.Items : after, token, options, StableFramePair(oldPage, newPage));
                    var sheetRows = new List<DiffItem>();
                    AddSheetSizeRow(sheetRows, oldPage, newPage);
                    return new DrawingComparison(new List<AreaComparison> { area }, sheetRows, before.Count, after.Count,
                        "标题栏图幅 " + SheetSizeTransition(oldPage, newPage) + (scoped ? " | 按各自图框比对" : " | 整图比对"));
                }
            }

            if (oldFrames.Count < 2 && newFrames.Count < 2 || oldFrames.Count == 0 || newFrames.Count == 0)
            {
                string fallback = Math.Max(oldFrames.Count,newFrames.Count) >= 2
                    ? "一侧缺少可识别图框，保留整图对比" : null;
                return new DrawingComparison(new List<AreaComparison>
                {
                    CompareArea(null, before, after, token, options)
                }, new List<DiffItem>(), before.Count, after.Count, fallback);
            }

            List<Page> oldPages = Assign(before, oldFrames, token, out var oldOutside);
            List<Page> newPages = Assign(after, newFrames, token, out var newOutside);
            var areas = new List<AreaComparison>();
            var rows = new List<DiffItem>();
            var candidates = FindCandidates(oldPages, newPages, token);
            var byOld = candidates.ToLookup(candidate => candidate.Old);
            var byNew = candidates.ToLookup(candidate => candidate.New);
            var pairedOld = new HashSet<Page>();
            var pairedNew = new HashSet<Page>();
            foreach (Page page in newPages)
            {
                token.ThrowIfCancellationRequested();
                Candidate best = ClearBest(byNew[page]);
                if (best == null || !ReferenceEquals(ClearBest(byOld[best.Old]), best)) continue;
                pairedOld.Add(best.Old);
                pairedNew.Add(best.New);
                AddSheetSizeRow(rows, best.Old, best.New);
                string name = "旧" + best.Old.Label + " → 新" + best.New.Label;
                var area = CompareArea(name, best.Old.Items, best.New.Items, token, options,
                    StableFramePair(best.Old, best.New));
                area.OldPage = best.Old;
                area.NewPage = best.New;
                area.Evidence = "共有特征 " + best.Common + (best.SameNumber ? "，显式图号一致" : "");
                areas.Add(area);
            }
            foreach (Page page in newPages.Where(page => !pairedNew.Contains(page)))
            {
                var eligible = byNew[page].Where(candidate => !pairedOld.Contains(candidate.Old)).ToArray();
                rows.Add(PageRow(null, page, eligible.Length == 0 ? "Added" : "Pending",
                    eligible.Length == 0 ? "新增图框" : "新图框配对待复核",
                    eligible.Length == 0 ? "" : "旧图候选：" + string.Join("、", eligible.Select(candidate => candidate.Old.Label))));
            }
            foreach (Page page in oldPages.Where(page => !pairedOld.Contains(page)))
            {
                var eligible = byOld[page].Where(candidate => !pairedNew.Contains(candidate.New)).ToArray();
                rows.Add(PageRow(page, null, eligible.Length == 0 ? "Removed" : "Pending",
                    eligible.Length == 0 ? "删除图框" : "旧图框配对待复核",
                    eligible.Length == 0 ? "" : "新图候选：" + string.Join("、", eligible.Select(candidate => candidate.New.Label))));
            }
            if ((oldOutside.Count > 0 || newOutside.Count > 0)
                && (oldPages.Any(page => page.SheetSize == null) || newPages.Any(page => page.SheetSize == null)))
                // Background objects must not inherit the relocation of any individual page.
                areas.Add(CompareArea("图框外", oldOutside, newOutside, token, new RegistrationOptions(true)));
            string summary = $"多图框 | 旧 {oldPages.Count} 框，新 {newPages.Count} 框，配对 {pairedNew.Count} 框"
                + $" | 新增 {rows.Count(row => row.ChangeType == "Added")}，删除 {rows.Count(row => row.ChangeType == "Removed")}"
                + $"，待复核 {rows.Count(row => row.ChangeType == "Pending")}";
            return new DrawingComparison(areas, rows, before.Count, after.Count, summary);
        }

        private static (DrawingFrame Old, DrawingFrame New)? StableFramePair(Page before, Page after)
        {
            if (before.SheetSize == null || before.SheetSize != after.SheetSize
                || !before.Frame.HasSameSize(after.Frame)
                || (before.DrawingNumber != null && after.DrawingNumber != null && before.DrawingNumber != after.DrawingNumber))
                return null;
            return (before.Frame, after.Frame);
        }

        private static AreaComparison CompareArea(string name, List<EntitySnapshot> oldItems, List<EntitySnapshot> newItems,
            CancellationToken token, RegistrationOptions options, (DrawingFrame Old, DrawingFrame New)? framePair = null) => new AreaComparison
        {
            Name = name, OldCount = oldItems.Count, NewCount = newItems.Count,
            Diff = AlignedDiff.Analyze(oldItems, newItems, token, options, framePair)
        };

        private static List<Page> Assign(List<EntitySnapshot> items, List<DrawingFrame> frames,
            CancellationToken token, out List<EntitySnapshot> outside)
        {
            var pages = frames.Select((frame, index) => new Page { Frame = frame, Number = index + 1 }).ToList();
            outside = new List<EntitySnapshot>();
            foreach (EntitySnapshot item in items)
            {
                token.ThrowIfCancellationRequested();
                var containing = pages.Where(page => page.Frame.Contains(item)).Take(2).ToArray();
                if (containing.Length == 1) containing[0].Items.Add(item);
                else outside.Add(item);
            }
            foreach (Page page in pages)
            {
                page.SheetSize = page.Frame.ReadSheetSize(page.Items, token);
                var numbers = page.Items.Where(item => item.IsText)
                    .Select(item => InlineDrawingNumber(item.TextValue)).Where(number => number != null)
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

        private static string InlineDrawingNumber(string text)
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

        private static List<Candidate> FindCandidates(List<Page> before, List<Page> after, CancellationToken token)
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

        private static Candidate ClearBest(IEnumerable<Candidate> candidates)
        {
            Candidate[] ordered = candidates.OrderByDescending(candidate => candidate.Score).Take(2).ToArray();
            if (ordered.Length == 0 || ordered[0].ConflictingNumber) return null;
            return ordered.Length == 1 || ordered[0].Score - ordered[1].Score >= PairMargin ? ordered[0] : null;
        }

        private static string SheetSizeTransition(Page before, Page after) =>
            (before.SheetSize ?? "未确认") + " → " + (after.SheetSize ?? "未确认");

        private static void AddSheetSizeRow(List<DiffItem> rows, Page before, Page after)
        {
            if (before.SheetSize == after.SheetSize) return;
            bool confirmed = before.SheetSize != null && after.SheetSize != null;
            string bounds = FormattableString.Invariant(
                $"外框宽 × 高（各自图纸单位） {before.Frame.Width:0.###} × {before.Frame.Height:0.###} → {after.Frame.Width:0.###} × {after.Frame.Height:0.###}");
            DiffItem row = PageRow(before, after, confirmed ? "Changed" : "Pending",
                confirmed ? "标题栏图幅变化" : "标题栏图幅待复核", SheetSizeTransition(before, after) + " | " + bounds);
            row.OldValue = before.SheetSize ?? "未确认";
            row.NewValue = after.SheetSize ?? "未确认";
            rows.Add(row);
        }

        private static DiffItem PageRow(Page before, Page after, string change, string label, string evidence)
        {
            Page reference = after ?? before;
            return new DiffItem
            {
                IsRegion = true, ExistsInNew = after != null, ChangeType = change, Kind = "DRAWING PAGE", Summary = label,
                ScopeName = before == null ? "新" + after.Label : after == null ? "旧" + before.Label :
                    "旧" + before.Label + " → 新" + after.Label,
                Remark = evidence,
                OldSources = before == null ? "" : BoundaryHandles(before),
                NewSources = after == null ? "" : BoundaryHandles(after),
                MinX = reference.Frame.Left, MinY = reference.Frame.Bottom,
                MaxX = reference.Frame.Right, MaxY = reference.Frame.Top
            };
        }

        private static string BoundaryHandles(Page page) =>
            string.Join(" | ", page.Items.Where(page.Frame.IsBoundary).Select(item => item.Handle));

        internal DiffResult Result(CancellationToken token)
        {
            if (_pageSummary == null)
                return _areas[0].Diff.Result(token);
            var result = new List<DiffItem>(_pageRows);
            var registrations = new List<string>();
            bool pending = _pageRows.Any(row => row.ChangeType == "Pending");
            foreach (AreaComparison area in _areas)
            {
                token.ThrowIfCancellationRequested();
                DiffResult local = area.Diff.Result(token);
                registrations.Add((area.Name ?? "整图") + "：" + local.Registration);
                pending |= local.RegistrationPending;
                string pageShift = null;
                if (area.OldPage != null)
                {
                    DrawingFrame a = area.OldPage.Frame, b = area.NewPage.Frame;
                    double dx = b.Left-a.Left, dy=b.Bottom-a.Bottom, dz=b.Z-a.Z;
                    if (Math.Sqrt(dx*dx+dy*dy+dz*dz) > CoordinateTolerance)
                    {
                        pageShift = FormattableString.Invariant($"dX={dx:0.###}, dY={dy:0.###}, dZ={dz:0.###}");
                        var moved = PageRow(area.OldPage, area.NewPage, "Moved", "图框位置变化", pageShift + " | " + area.Evidence);
                        result.Add(moved);
                    }
                }
                foreach (DiffItem row in local.Items)
                {
                    if (pageShift != null && (row.Kind == "Drawing moved" || row.Kind == "Frame moved")
                        && row.Summary == pageShift) continue;
                    row.ScopeName = area.Name;
                    result.Add(row);
                }
            }
            return new DiffResult(result, _beforeCount, _afterCount,
                _pageSummary + " | " + string.Join(" || ", registrations), pending);
        }

        internal async Task<string> ReviewAsync(IProgress<DiffProgressInfo> progress, CancellationToken token)
        {
            var statuses = new List<string>();
            using (var budget = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                budget.CancelAfter(TimeSpan.FromSeconds(60));
                foreach (AreaComparison area in _areas)
                {
                    try
                    {
                        string status = await OllamaReview.ReviewAsync(area.Diff, progress, budget.Token).ConfigureAwait(false);
                        statuses.Add((area.Name == null ? "" : area.Name + "：") + status);
                    }
                    catch (OperationCanceledException) when (!token.IsCancellationRequested)
                    {
                        statuses.Add("多图框复核时间到，剩余候选保留待复核。");
                        break;
                    }
                }
            }
            return string.Join(" | ", statuses);
        }

        internal CoverageSnapshot BuildCoverageSnapshot(CancellationToken token)
        {
            if (_pageSummary == null) return _areas[0].Diff.BuildCoverageSnapshot(token);
            var snapshot = new CoverageSnapshot();
            int oldBase = 0, newBase = 0;
            var descriptions = new List<string>();
            foreach (AreaComparison area in _areas)
            {
                CoverageSnapshot local = area.Diff.BuildCoverageSnapshot(token);
                if (local.OldUnits != 0) snapshot.OldUnits = local.OldUnits;
                if (local.NewUnits != 0) snapshot.NewUnits = local.NewUnits;
                descriptions.Add((area.Name ?? "整图") + "：" + local.Registration);
                foreach (LinearSegment segment in local.Segments)
                {
                    segment.PageScope = area.Name;
                    segment.Entity += segment.IsNew ? newBase : oldBase;
                    snapshot.Segments.Add(segment);
                }
                foreach (CircularSegment arc in local.Arcs)
                {
                    arc.PageScope = area.Name;
                    arc.Entity += arc.IsNew ? newBase : oldBase;
                    snapshot.Arcs.Add(arc);
                }
                oldBase += area.OldCount;
                newBase += area.NewCount;
            }
            snapshot.Registration = (_pageSummary == null ? "" : _pageSummary + " | ") + string.Join(" || ", descriptions);
            return snapshot;
        }
    }
}
