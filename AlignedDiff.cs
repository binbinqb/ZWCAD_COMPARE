using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using SmartCad.Coverage;

namespace DxfDiffPlugin
{
    internal readonly struct RegistrationOptions
    {
        internal RegistrationOptions(bool originalCoordinates, double? confirmedScale = null)
        {
            OriginalCoordinates = originalCoordinates;
            ConfirmedScale = confirmedScale;
        }

        internal bool OriginalCoordinates { get; }
        internal double? ConfirmedScale { get; }
    }

    internal sealed class AlignedDiff
    {
        private const double PositionTolerance = TolerancePolicy.Position;
        private const double OffsetResolution = TolerancePolicy.OffsetBucket;
        private readonly List<EntitySnapshot> _old;
        private readonly List<EntitySnapshot> _new;
        private readonly int[] _registrationIds;
        private readonly int _registrationOldCount;
        private readonly Dictionary<int, int> _pairs = new Dictionary<int, int>();
        private readonly HashSet<int> _usedOld = new HashSet<int>();
        private readonly HashSet<int> _fixedInWorld = new HashSet<int>();
        private readonly HashSet<int> _editedLines = new HashSet<int>();
        private readonly List<MoveGroup> _groups = new List<MoveGroup>();
        private readonly Dictionary<int, MoveGroup> _groupByNew = new Dictionary<int, MoveGroup>();
        private readonly Dictionary<int, string> _aiReasons = new Dictionary<int, string>();
        private readonly HashSet<int> _pendingDimensionsOld = new HashSet<int>();
        private readonly HashSet<int> _pendingDimensionsNew = new HashSet<int>();
        private readonly HashSet<int> _pendingTablesOld = new HashSet<int>();
        private readonly HashSet<int> _pendingTablesNew = new HashSet<int>();
        private readonly Dictionary<(double, double), List<int>> _oldCells;
        private readonly Dictionary<(double, double), List<MoveGroup>> _groupCells =
            new Dictionary<(double, double), List<MoveGroup>>();
        private readonly double _cellSize;
        private Shift _global;
        private int _globalSupport;
        private bool _alignedToFrame;
        private DrawingSimilarity? _similarity;
        private List<EntitySnapshot> _originalOld;
        private int _originSupport;
        private string _registrationEvidence;
        private string _registrationPending;
        private string _registrationSummary;
        private string _registrationAlternatives;

        private AlignedDiff(List<EntitySnapshot> oldItems, List<EntitySnapshot> newItems)
        {
            _old = oldItems;
            _new = newItems;
            _registrationIds = Enumerable.Range(0, newItems.Count).Where(id => newItems[id].CanAnchorRegistration).ToArray();
            _registrationOldCount = oldItems.Count(item => item.CanAnchorRegistration);
            double[] sizes = oldItems.Where(item => !item.IsText && item.CanAnchorRegistration)
                .Select(item => Math.Max(item.Extents.MaxPoint.X - item.Extents.MinPoint.X,
                    item.Extents.MaxPoint.Y - item.Extents.MinPoint.Y))
                .Where(size => size > PositionTolerance).OrderBy(size => size).ToArray();
            double[] heights = oldItems.Where(item => item.IsText && item.TextHeight > PositionTolerance)
                .Select(item => item.TextHeight).OrderBy(size => size).ToArray();
            double typicalSize = sizes.Length > 0 ? sizes[sizes.Length / 2] :
                heights.Length > 0 ? heights[heights.Length / 2] : 1;
            _cellSize = Math.Max(0.05, typicalSize * 3);
            _oldCells = Enumerable.Range(0, _old.Count)
                .GroupBy(i => Cell(_old[i].X, _old[i].Y))
                .ToDictionary(group => group.Key, group => group.ToList());
        }

        internal static AlignedDiff Analyze(List<EntitySnapshot> oldItems, List<EntitySnapshot> newItems,
            CancellationToken token, RegistrationOptions options = default,
            (DrawingFrame Old, DrawingFrame New)? framePair = null)
        {
            var diff = new AlignedDiff(oldItems, newItems);
            if (options.OriginalCoordinates || options.ConfirmedScale.HasValue) framePair = null;
            diff.Match(token, options.OriginalCoordinates, framePair);
            if (options.OriginalCoordinates || framePair.HasValue)
                return diff;
            int stride = Math.Max(1, (diff._registrationIds.Length + 499) / 500);
            int sample = (diff._registrationIds.Length + stride - 1) / stride;
            int baseline = Math.Max(diff._originSupport, diff._globalSupport);
            int oldUnits = oldItems.FirstOrDefault()?.Units ?? 0;
            int newUnits = newItems.FirstOrDefault()?.Units ?? 0;
            var qualified = new List<(DrawingSimilarity Hypothesis, int Score, string Evidence)>();
            foreach (var hypothesis in DrawingSimilarity.Candidates(oldItems, newItems, token))
            {
                token.ThrowIfCancellationRequested();
                var trial = new AlignedDiff(oldItems.Select(hypothesis.Apply).ToList(), newItems);
                int score = trial.AlignmentScore(default, stride, token, out int zones, out string evidence);
                if (zones >= 3 && score >= Math.Max(3, Math.Ceiling(sample * 0.60))
                    && score * stride >= Math.Ceiling(diff._registrationOldCount * 0.60))
                    qualified.Add((hypothesis, score, evidence));
            }
            if (qualified.Count == 0)
                return KeepOrReviewOrigin(diff, oldItems, newItems, token);

            var ordered = qualified.OrderByDescending(candidate => candidate.Score).ToList();
            var best = ordered[0];
            int margin = DecisionMargin(sample);
            if (best.Score < baseline + margin)
            {
                if (diff._globalSupport > 0 && best.Score > baseline - margin)
                {
                    diff._registrationPending = "平移和旋转/缩放候选的证据接近";
                    diff._registrationAlternatives = best.Hypothesis.Describe(oldUnits, newUnits) + " | " + best.Evidence
                        + " || 平移 " + diff._global.Describe() + " | " + diff._registrationEvidence;
                }
                return KeepOrReviewOrigin(diff, oldItems, newItems, token);
            }
            string description = best.Hypothesis.Describe(oldUnits, newUnits);
            string considered = description + " | " + best.Evidence + " | 原坐标/平移基准匹配 " + baseline;
            if (ordered.Count > 1 && best.Score - ordered[1].Score < margin)
            {
                var other = ordered[1];
                diff._registrationPending = "多个整体变换候选的证据接近";
                diff._registrationAlternatives = considered + " || " +
                    other.Hypothesis.Describe(oldUnits, newUnits) + " | " + other.Evidence;
                return KeepOrReviewOrigin(diff, oldItems, newItems, token);
            }
            bool confirmed = options.ConfirmedScale.HasValue && best.Hypothesis.MatchesScale(options.ConfirmedScale.Value);
            if (best.Hypothesis.HasScale && !best.Hypothesis.MatchesUnits(oldUnits, newUnits) && !confirmed)
            {
                diff._registrationPending = "缩放依据待确认，仍按原坐标比较";
                diff._registrationAlternatives = considered;
                return KeepOrReviewOrigin(diff, oldItems, newItems, token);
            }

            var aligned = new AlignedDiff(oldItems.Select(best.Hypothesis.Apply).ToList(), newItems)
            {
                _similarity = best.Hypothesis,
                _originalOld = oldItems
            };
            aligned.Match(token);
            aligned._registrationSummary = "已对齐 | " + description +
                (confirmed && !best.Hypothesis.MatchesUnits(oldUnits, newUnits) ? " | 用户确认视图比例" : "");
            aligned._registrationEvidence = best.Evidence + " | 原坐标/平移基准匹配 " + baseline;
            return aligned;
        }

        private static int DecisionMargin(int sample) => Math.Max(2, (int)Math.Ceiling(sample * 0.03));

        private static AlignedDiff KeepOrReviewOrigin(AlignedDiff diff, List<EntitySnapshot> oldItems,
            List<EntitySnapshot> newItems, CancellationToken token)
        {
            if (diff._registrationPending == null) return diff;
            var original = new AlignedDiff(oldItems, newItems);
            original.Match(token, originalCoordinates: true);
            original._registrationPending = diff._registrationPending;
            original._registrationAlternatives = diff._registrationAlternatives;
            original._registrationSummary = "待复核 | 原坐标";
            return original;
        }

        internal sealed class ReviewCase
        {
            internal int NewId { get; set; }
            internal List<int> OldIds { get; set; }
        }

        private sealed class MoveGroup
        {
            internal Shift Offset;
            internal List<int> Seeds;
            internal string Label = "Region moved";
        }

        private readonly struct Shift
        {
            internal Shift(double x, double y, double z)
            {
                X = x;
                Y = y;
                Z = z;
            }

            internal double X { get; }
            internal double Y { get; }
            internal double Z { get; }
            internal double Length => Math.Sqrt(X * X + Y * Y + Z * Z);
            internal (double, double, double) Bucket => (Math.Round(X / OffsetResolution),
                Math.Round(Y / OffsetResolution), Math.Round(Z / OffsetResolution));
            internal string Describe() => string.Format(CultureInfo.InvariantCulture,
                "dX={0:0.###}, dY={1:0.###}, dZ={2:0.###}", X, Y, Z);
        }

        private static Shift Offset(EntitySnapshot before, EntitySnapshot after)
        {
            return new Shift(after.X - before.X, after.Y - before.Y, after.Z - before.Z);
        }

        private static Shift Subtract(Shift a, Shift b)
        {
            return new Shift(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        }

        private static (string, string, string) ShapeKey(EntitySnapshot item)
        {
            return (item.Kind, item.Layer.ToUpperInvariant(), item.Shape);
        }

        private (double X, double Y) Cell(double x, double y)
        {
            return (Math.Floor(x / _cellSize), Math.Floor(y / _cellSize));
        }

        private IEnumerable<int> Nearby(double x, double y, double radius)
        {
            var lower = Cell(x - radius, y - radius);
            var upper = Cell(x + radius, y + radius);
            for (double cy = lower.Y; cy <= upper.Y; cy++)
            {
                for (double cx = lower.X; cx <= upper.X; cx++)
                {
                    if (_oldCells.TryGetValue((cx, cy), out List<int> ids))
                    {
                        foreach (int id in ids)
                        {
                            yield return id;
                        }
                    }
                }
            }
        }

        private void Match(CancellationToken token, bool originalCoordinates = false,
            (DrawingFrame Old, DrawingFrame New)? framePair = null)
        {
            var oldShapes = Enumerable.Range(0, _old.Count).Where(i => _old[i].CanAnchorRegistration).GroupBy(i => ShapeKey(_old[i]))
                .Where(group => group.Take(2).Count() == 1).ToDictionary(group => group.Key, group => group.First());
            var anchors = _registrationIds.GroupBy(i => ShapeKey(_new[i]))
                .Where(group => group.Take(2).Count() == 1 && oldShapes.ContainsKey(group.Key))
                .ToDictionary(group => group.First(), group => oldShapes[group.Key]);
            // Handles support repeated geometry when shape and layer also agree.
            var reserved = new HashSet<int>(anchors.Values);
            var oldHandles = Enumerable.Range(0, _old.Count).Where(i => !string.IsNullOrEmpty(_old[i].Handle))
                .GroupBy(i => _old[i].Handle, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Take(2).Count() == 1)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot item = _new[id];
                if (item.CanAnchorRegistration && !anchors.ContainsKey(id) && !string.IsNullOrEmpty(item.Handle)
                    && oldHandles.TryGetValue(item.Handle, out int oldId) && !reserved.Contains(oldId)
                    && ShapeKey(item).Equals(ShapeKey(_old[oldId])))
                {
                    anchors.Add(id, oldId);
                    reserved.Add(oldId);
                }
            }
            var votes = anchors
                .GroupBy(pair => Offset(_old[pair.Value], _new[pair.Key]).Bucket)
                .OrderByDescending(group => group.Count()).ToList();
            token.ThrowIfCancellationRequested();

            // Check how much of both drawings actually aligns before classifying a drawing-wide movement.
            int stride = Math.Max(1, (_registrationIds.Length + 499) / 500);
            int sampleCount = (_registrationIds.Length + stride - 1) / stride;
            int originScore = AlignmentScore(default, stride, token, out _, out string originEvidence);
            _originSupport = originScore;
            _registrationSummary = originalCoordinates ? "原坐标（未应用位移）" : "自动 | 原坐标";
            _registrationEvidence = originEvidence;
            DrawingFrame newFrame = null;
            Shift frameShift = default;
            if (framePair.HasValue)
            {
                var pair = framePair.Value;
                var shift = new Shift(pair.New.Left - pair.Old.Left, pair.New.Bottom - pair.Old.Bottom,
                    pair.New.Z - pair.Old.Z);
                _global = shift.Length > PositionTolerance ? shift : default;
                _alignedToFrame = true;
                _globalSupport = AlignmentScore(_global, stride, token, out _, out string evidence, pair.New);
                _registrationSummary = "已按图框左下角对齐 | " + _global.Describe();
                _registrationEvidence = "标题栏图幅及外框宽高一致 | " + evidence + " | 原坐标匹配 " + originScore;
            }
            else if (!originalCoordinates && !_similarity.HasValue)
            {
                bool hasFrames = DrawingFrame.TryFindPair(_old.Where(item => item.CanAnchorRegistration).ToList(),
                    _registrationIds.Select(id => _new[id]).ToList(), token, out DrawingFrame oldFrame, out newFrame);
                if (hasFrames)
                    frameShift = new Shift(newFrame.Left - oldFrame.Left, newFrame.Bottom - oldFrame.Bottom,
                        newFrame.Z - oldFrame.Z);
                else
                    newFrame = null;

                var hypotheses = votes.Take(5).Where(group => HasMovementEvidence(group.Select(pair => pair.Key)))
                    .Select(group => group.First()).Select(pair => Offset(_old[pair.Value], _new[pair.Key]));
                if (hasFrames)
                    hypotheses = new[] { frameShift }.Concat(hypotheses);
                // A stationary outer frame leaves interior moves relative to the original drawing origin.
                if (!hasFrames || frameShift.Length > PositionTolerance)
                {
                    var candidates = new List<(Shift Offset, int Score, bool IsFrame, string Evidence)>();
                    foreach (Shift shift in hypotheses.Where(offset => offset.Length > PositionTolerance)
                        .GroupBy(offset => offset.Bucket).Select(group => group.First()))
                    {
                        bool isFrame = hasFrames && Subtract(shift, frameShift).Length <= PositionTolerance;
                        int score = AlignmentScore(shift, stride, token, out int zones, out string evidence,
                            isFrame ? newFrame : null);
                        if (zones >= 2 && score >= Math.Max(2, Math.Floor(0.60 * sampleCount))
                            && score * stride >= Math.Floor(0.60 * _registrationOldCount)
                            && originScore <= 0.30 * sampleCount && score >= originScore + DecisionMargin(sampleCount))
                            candidates.Add((shift, score, isFrame, evidence));
                    }
                    var ordered = candidates.OrderByDescending(candidate => candidate.Score).ToList();
                    if (ordered.Count > 0)
                    {
                        var best = ordered[0];
                        if (ordered.Count > 1 && best.Score - ordered[1].Score < DecisionMargin(sampleCount))
                        {
                            _registrationPending = "多个平移候选的证据接近";
                            _registrationAlternatives = best.Offset.Describe() + " | " + best.Evidence +
                                " || " + ordered[1].Offset.Describe() + " | " + ordered[1].Evidence;
                        }
                        else
                        {
                            _global = best.Offset;
                            _globalSupport = best.Score;
                            _alignedToFrame = best.IsFrame;
                            _registrationSummary = "已对齐 | " + _global.Describe();
                            _registrationEvidence = best.Evidence + " | 原坐标匹配 " + originScore;
                        }
                    }
                }
            }

            foreach (bool unchangedOnly in new[] { true, false })
            {
                for (int id = 0; id < _new.Count; id++)
                {
                    token.ThrowIfCancellationRequested();
                    if (_pairs.ContainsKey(id)) continue;
                    int? exact = FindExact(id, _global, _usedOld, unchangedOnly);
                    if (exact.HasValue) Pair(id, exact.Value);
                }
            }

            if (newFrame != null && frameShift.Length > PositionTolerance
                && Subtract(frameShift, _global).Length > PositionTolerance)
            {
                var frame = new MoveGroup { Offset = frameShift, Seeds = new List<int>(), Label = "Frame moved" };
                for (int id = 0; id < _new.Count; id++)
                {
                    token.ThrowIfCancellationRequested();
                    if (_pairs.ContainsKey(id) || !newFrame.IsBoundary(_new[id])) continue;
                    int? match = FindExact(id, frameShift, _usedOld);
                    if (!match.HasValue) continue;
                    Pair(id, match.Value, frame);
                    frame.Seeds.Add(id);
                }
                if (frame.Seeds.Count > 0) _groups.Add(frame);
            }

            if (!framePair.HasValue && _global.Length > PositionTolerance)
            {
                foreach (var anchor in anchors)
                {
                    token.ThrowIfCancellationRequested();
                    if (!_pairs.ContainsKey(anchor.Key) && !_usedOld.Contains(anchor.Value)
                        && SameExactGeometry(_old[anchor.Value], _new[anchor.Key], default))
                    {
                        Pair(anchor.Key, anchor.Value);
                        _fixedInWorld.Add(anchor.Key);
                    }
                }
            }
            if (_originalOld != null)
            {
                for (int id = 0; id < _new.Count; id++)
                {
                    token.ThrowIfCancellationRequested();
                    EntitySnapshot item = _new[id];
                    if (!item.CanAnchorRegistration || _pairs.ContainsKey(id) || string.IsNullOrEmpty(item.Handle)
                        || !oldHandles.TryGetValue(item.Handle, out int oldId) || _usedOld.Contains(oldId))
                        continue;
                    EntitySnapshot original = _originalOld[oldId];
                    if (SameExactGeometry(original, item, default))
                    {
                        Pair(id, oldId);
                        _fixedInWorld.Add(id);
                    }
                }
            }

            var movedAnchors = anchors.Where(pair => !_pairs.ContainsKey(pair.Key) && !_usedOld.Contains(pair.Value))
                .Where(pair => Subtract(Offset(_old[pair.Value], _new[pair.Key]), _global).Length > PositionTolerance)
                .GroupBy(pair => Offset(_old[pair.Value], _new[pair.Key]).Bucket);
            foreach (var offsetGroup in originalCoordinates ? movedAnchors.Take(0) : movedAnchors)
            {
                token.ThrowIfCancellationRequested();
                AddMoveGroups(offsetGroup.Select(pair => pair.Key).ToArray(), anchors, token);
            }

            foreach (int id in Enumerable.Range(0, _new.Count))
            {
                token.ThrowIfCancellationRequested();
                if (_pairs.ContainsKey(id))
                {
                    continue;
                }
                var possible = LocalGroups(_new[id]).Select(group => (Group: group,
                    OldId: FindExact(id, group.Offset, _usedOld)))
                    .Where(candidate => candidate.OldId.HasValue).Take(2).ToArray();
                if (possible.Length == 1)
                {
                    Pair(id, possible[0].OldId.Value, possible[0].Group);
                }
            }

            MatchAcrossLayers(token);
            MatchEditedLines(oldHandles, token);
            MatchEditedBlocks(oldHandles, token);
            MatchDimensions(oldHandles, token);
            MatchTables(oldHandles, token);

            // Pair unambiguous small text edits. Leave competing matches for the model.
            var cases = ReviewCases(token);
            var claims = cases.SelectMany(entry => entry.OldIds).GroupBy(id => id)
                .ToDictionary(group => group.Key, group => group.Count());
            foreach (ReviewCase entry in cases.Where(entry => entry.OldIds.Count == 1))
            {
                int oldId = entry.OldIds[0];
                if (claims[oldId] == 1)
                {
                    Pair(entry.NewId, oldId, BestGroup(entry.NewId, oldId));
                }
            }
        }

        private void MatchAcrossLayers(CancellationToken token)
        {
            var candidates = new List<(int NewId, int OldId)>();
            var competingOld = new HashSet<int>();
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot current = _new[id];
                if (_pairs.ContainsKey(id) || current.Kind != "LINE" && current.Kind != "ARC" && current.Kind != "CIRCLE")
                    continue;

                int oldId = -1;
                bool ambiguous = false;
                foreach (int index in Nearby(current.X - _global.X, current.Y - _global.Y, PositionTolerance))
                {
                    EntitySnapshot previous = _old[index];
                    if (previous.Kind != current.Kind || !SameGeometryAcrossLayers(previous, current))
                        continue;
                    if (oldId >= 0)
                    {
                        competingOld.Add(oldId);
                        competingOld.Add(index);
                        ambiguous = true;
                    }
                    else oldId = index;
                }

                if (!ambiguous && oldId >= 0 && !_usedOld.Contains(oldId)
                    && !string.Equals(_old[oldId].Layer, current.Layer, StringComparison.OrdinalIgnoreCase))
                    candidates.Add((id, oldId));
            }

            foreach (var group in candidates.GroupBy(pair => pair.OldId))
                if (!competingOld.Contains(group.Key) && group.Count() == 1)
                    Pair(group.Single().NewId, group.Key);
        }

        private bool SameGeometryAcrossLayers(EntitySnapshot before, EntitySnapshot after)
        {
            Shift startResidual = Subtract(Offset(before, after), _global);
            if (startResidual.Length > PositionTolerance) return false;
            if (after.Kind != "LINE")
                return before.Radius > 0 && after.Radius > 0 && SameCircularGeometry(before, after);
            var beforeVector = new Shift(before.LineDx, before.LineDy, before.LineDz);
            var afterVector = new Shift(after.LineDx, after.LineDy, after.LineDz);
            return beforeVector.Length > PositionTolerance && afterVector.Length > PositionTolerance
                && TolerancePolicy.SameLineVector(before.LineDx, before.LineDy, before.LineDz,
                    after.LineDx, after.LineDy, after.LineDz)
                && Subtract(startResidual, Subtract(beforeVector, afterVector)).Length <= PositionTolerance;
        }

        private void MatchTables(Dictionary<string, int> oldHandles, CancellationToken token)
        {
            var proposals = new List<(int NewId, int OldId, MoveGroup Group)>();
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot current = _new[id];
                if (current.Table == null) continue;
                var near = new Dictionary<int, MoveGroup>();
                var bases = LocalGroups(current).Select(group => (Offset: group.Offset, Group: group))
                    .Concat(new[] { (Offset: _global, Group: (MoveGroup)null) });
                foreach (var basis in bases)
                {
                    foreach (int oldId in Nearby(current.X - basis.Offset.X, current.Y - basis.Offset.Y, PositionTolerance))
                    {
                        var old = _old[oldId];
                        if (!_usedOld.Contains(oldId) && old.Table != null && SameLayer(old, current)
                            && Subtract(Offset(old, current), basis.Offset).Length <= PositionTolerance
                            && !near.ContainsKey(oldId))
                            near.Add(oldId, basis.Group);
                    }
                }
                if (near.Count == 1)
                {
                    var matched = near.Single();
                    proposals.Add((id, matched.Key, matched.Value));
                }
                else if (near.Count > 1 && oldHandles.TryGetValue(current.Handle, out int same)
                    && near.TryGetValue(same, out MoveGroup region))
                    proposals.Add((id, same, region));
                else if (near.Count == 0 && oldHandles.TryGetValue(current.Handle, out int moved)
                    && !_usedOld.Contains(moved) && _old[moved].Table != null && SameLayer(_old[moved], current)
                    && TableDifferences.HasCommonBomKeys(_old[moved].Table, current.Table))
                    proposals.Add((id,moved,BestGroup(id,moved)));
                else if (near.Count > 1)
                {
                    _pendingTablesNew.Add(id);
                    _pendingTablesOld.UnionWith(near.Keys);
                }
            }
            foreach (var group in proposals.GroupBy(proposal => proposal.OldId))
            {
                if (group.Count() == 1 && !_pendingTablesOld.Contains(group.Key))
                {
                    var proposal = group.Single();
                    Pair(proposal.NewId, proposal.OldId, proposal.Group);
                }
                else
                {
                    _pendingTablesOld.Add(group.Key);
                    _pendingTablesNew.UnionWith(group.Select(proposal => proposal.NewId));
                }
            }
        }

        private static bool SameLayer(EntitySnapshot old, EntitySnapshot current) =>
            string.Equals(old.Layer, current.Layer, StringComparison.OrdinalIgnoreCase);

        private void MatchDimensions(Dictionary<string, int> oldHandles, CancellationToken token)
        {
            var proposals = new List<(int NewId, int OldId, MoveGroup Group)>();
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot item = _new[id];
                if (item.Dimension == null || _pairs.ContainsKey(id)) continue;
                var candidates = new Dictionary<int, (double Cost, MoveGroup Group)>();
                int sameHandle = !string.IsNullOrEmpty(item.Handle) && oldHandles.TryGetValue(item.Handle, out int handleId)
                    ? handleId : -1;
                var bases = LocalGroups(item).Select(group => (Offset: group.Offset, Group: group))
                    .Concat(new[] { (Offset: _global, Group: (MoveGroup)null) });
                foreach (var basis in bases)
                {
                    var data = item.Dimension;
                    var ids = Nearby(item.X - basis.Offset.X, item.Y - basis.Offset.Y, PositionTolerance)
                        .Concat(Nearby(data.EndX - basis.Offset.X, data.EndY - basis.Offset.Y, PositionTolerance));
                    if (sameHandle >= 0) ids = ids.Concat(new[] { sameHandle });
                    foreach (int oldId in ids.Distinct())
                    {
                        EntitySnapshot old = _old[oldId];
                        if (_usedOld.Contains(oldId) || old.Dimension == null || old.Kind != item.Kind
                            || !string.Equals(old.Layer, item.Layer, StringComparison.OrdinalIgnoreCase)) continue;
                        double cost = DimensionMatchCost(old, item, basis.Offset, oldId == sameHandle);
                        if (!double.IsInfinity(cost) && (!candidates.TryGetValue(oldId, out var best) || cost < best.Cost))
                            candidates[oldId] = (cost, basis.Group);
                    }
                }
                var ranked = candidates.OrderBy(pair => pair.Value.Cost).Take(2).ToArray();
                if (ranked.Length == 1 || ranked.Length == 2 &&
                    (ranked[1].Value.Cost - ranked[0].Value.Cost > PositionTolerance || ranked[0].Key == sameHandle))
                    proposals.Add((id, ranked[0].Key, ranked[0].Value.Group));
                else if (ranked.Length > 1)
                {
                    _pendingDimensionsNew.Add(id);
                    _pendingDimensionsOld.UnionWith(candidates.Keys);
                }
            }
            foreach (var group in proposals.GroupBy(proposal => proposal.OldId))
            {
                if (group.Count() == 1 && !_pendingDimensionsOld.Contains(group.Key))
                {
                    var pair = group.Single();
                    Pair(pair.NewId, pair.OldId, pair.Group);
                }
                else
                {
                    _pendingDimensionsOld.Add(group.Key);
                    _pendingDimensionsNew.UnionWith(group.Select(pair => pair.NewId));
                }
            }
        }

        private static double DimensionMatchCost(EntitySnapshot before, EntitySnapshot after, Shift offset, bool sameHandle)
        {
            var a = before.Dimension;
            var b = after.Dimension;
            double Dist(double x, double y, double z) => new Shift(x - offset.X, y - offset.Y, z - offset.Z).Length;
            double first = Dist(after.X - before.X, after.Y - before.Y, after.Z - before.Z);
            double last = Dist(b.EndX - a.EndX, b.EndY - a.EndY, b.EndZ - a.EndZ);
            double crossedFirst = Dist(b.EndX - before.X, b.EndY - before.Y, b.EndZ - before.Z);
            double crossedLast = Dist(after.X - a.EndX, after.Y - a.EndY, after.Z - a.EndZ);
            if (crossedFirst + crossedLast < first + last)
                (first, last) = (crossedFirst, crossedLast);
            double axisChange = Math.Abs(Math.IEEERemainder(b.Axis - a.Axis, Math.PI));
            if (Math.Max(first, last) <= PositionTolerance)
                return first + last + axisChange * PositionTolerance;
            double reach = Math.Max(PositionTolerance, Math.Min(5, (b.Measurement ?? 0) * 0.1));
            double endpointChange = Math.Max(5, Math.Max(a.Measurement ?? 0, b.Measurement ?? 0) * 0.25);
            if (axisChange < 0.02 && (Math.Min(first, last) <= PositionTolerance
                    && (sameHandle || Math.Max(first, last) <= endpointChange)
                || sameHandle && Math.Min(first, last) <= reach && first + last <= 2 * reach))
                return first + last + PositionTolerance * (sameHandle ? 1 : 2);
            return double.PositiveInfinity;
        }

        private void MatchEditedBlocks(Dictionary<string, int> oldHandles, CancellationToken token)
        {
            var proposals = new List<(int NewId, int OldId, MoveGroup Group)>();
            var oldMultiplicity = _old.Where(item => item.Kind == "INSERT").GroupBy(item => item.BlockName,
                StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(),
                    StringComparer.OrdinalIgnoreCase);
            var newMultiplicity = _new.Where(item => item.Kind == "INSERT").GroupBy(item => item.BlockName,
                StringComparer.OrdinalIgnoreCase).ToDictionary(group => group.Key, group => group.Count(),
                    StringComparer.OrdinalIgnoreCase);
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot item = _new[id];
                if (item.Kind != "INSERT" || _pairs.ContainsKey(id)) continue;
                var groupOffsets = LocalGroups(item).Select(group => (Offset: group.Offset, Group: group))
                    .Concat(new[] { (Offset: _global, Group: (MoveGroup)null) });
                var nearby = new Dictionary<int, MoveGroup>();
                foreach (var basis in groupOffsets)
                {
                    foreach (int oldId in Nearby(item.X - basis.Offset.X, item.Y - basis.Offset.Y, PositionTolerance))
                    {
                        EntitySnapshot before = _old[oldId];
                        if (_usedOld.Contains(oldId) || !SameBlockName(before, item) ||
                            Subtract(Offset(before, item), basis.Offset).Length > PositionTolerance) continue;
                        if (!nearby.ContainsKey(oldId)) nearby.Add(oldId, basis.Group);
                    }
                }
                if (nearby.Count == 1)
                {
                    var match = nearby.Single();
                    proposals.Add((id, match.Key, match.Value));
                    continue;
                }
                if (!string.IsNullOrEmpty(item.Handle) && oldHandles.TryGetValue(item.Handle, out int sameHandle)
                    && !_usedOld.Contains(sameHandle) && SameBlockName(_old[sameHandle], item))
                {
                    EntitySnapshot before = _old[sameHandle];
                    bool unique = oldMultiplicity[item.BlockName] == 1 && newMultiplicity[item.BlockName] == 1;
                    bool sameKnownDefinition = before.BlockContent != null && item.BlockContent != null &&
                        before.BlockContent.Diagnostics.Length == 0 && item.BlockContent.Diagnostics.Length == 0 &&
                        before.BlockContent.Digest == item.BlockContent.Digest;
                    if (nearby.TryGetValue(sameHandle, out MoveGroup region) || nearby.Count == 0 && unique && sameKnownDefinition)
                        proposals.Add((id, sameHandle, region));
                }
            }
            foreach (var group in proposals.GroupBy(proposal => proposal.OldId).Where(group => group.Count() == 1))
            {
                var proposal = group.Single();
                Pair(proposal.NewId, proposal.OldId, proposal.Group);
            }
        }

        private static bool SameBlockName(EntitySnapshot before, EntitySnapshot after) =>
            before.Kind == "INSERT" && string.Equals(before.BlockName, after.BlockName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(before.Layer, after.Layer, StringComparison.OrdinalIgnoreCase);

        private void MatchEditedLines(Dictionary<string, int> oldHandles, CancellationToken token)
        {
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot after = _new[id];
                if (after.Kind != "LINE" || _pairs.ContainsKey(id) || string.IsNullOrEmpty(after.Handle)
                    || !oldHandles.TryGetValue(after.Handle, out int oldId) || _usedOld.Contains(oldId))
                {
                    continue;
                }
                EntitySnapshot before = _old[oldId];
                if (before.Kind != "LINE" || TolerancePolicy.SameLineVector(before.LineDx, before.LineDy, before.LineDz,
                    after.LineDx, after.LineDy, after.LineDz) ||
                    !string.Equals(before.Layer, after.Layer, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                MoveGroup group = BestGroup(id, oldId);
                if (OverlappingLine(before, after, group == null ? _global : group.Offset))
                {
                    Pair(id, oldId, group);
                    _editedLines.Add(id);
                }
            }
        }

        private static bool OverlappingLine(EntitySnapshot before, EntitySnapshot after, Shift shift)
        {
            Shift original = new Shift(before.LineDx, before.LineDy, before.LineDz);
            Shift updated = new Shift(after.LineDx, after.LineDy, after.LineDz);
            double length = original.Length;
            double newLength = updated.Length;
            if (length <= PositionTolerance || newLength <= PositionTolerance)
            {
                return false;
            }
            var unit = new Shift(original.X / length, original.Y / length, original.Z / length);
            Shift start = Subtract(Offset(before, after), shift);
            var end = new Shift(start.X + updated.X, start.Y + updated.Y, start.Z + updated.Z);
            double startAlong = Dot(start, unit);
            double endAlong = Dot(end, unit);
            double overlap = Math.Min(length, Math.Max(startAlong, endAlong)) - Math.Max(0, Math.Min(startAlong, endAlong));
            return overlap >= 0.5 * Math.Min(length, newLength)
                && DistanceFromLine(start, unit, startAlong) <= PositionTolerance
                && DistanceFromLine(end, unit, endAlong) <= PositionTolerance;
        }

        private static double Dot(Shift a, Shift b)
        {
            return a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        }

        private static double DistanceFromLine(Shift point, Shift unit, double along)
        {
            return Subtract(point, new Shift(unit.X * along, unit.Y * along, unit.Z * along)).Length;
        }

        private int AlignmentScore(Shift shift, int stride, CancellationToken token, out int zones, out string evidence,
            DrawingFrame excludeBoundary = null)
        {
            var used = new HashSet<int>();
            var occupied = new HashSet<(int, int)>();
            var residuals = new List<double>();
            double minX = _registrationIds.Length == 0 ? 0 : _registrationIds.Min(id => _new[id].X);
            double minY = _registrationIds.Length == 0 ? 0 : _registrationIds.Min(id => _new[id].Y);
            double width = _registrationIds.Length == 0 ? 1 : Math.Max(PositionTolerance, _registrationIds.Max(id => _new[id].X) - minX);
            double height = _registrationIds.Length == 0 ? 1 : Math.Max(PositionTolerance, _registrationIds.Max(id => _new[id].Y) - minY);
            for (int index = 0; index < _registrationIds.Length; index += stride)
            {
                token.ThrowIfCancellationRequested();
                int id = _registrationIds[index];
                int? oldId = FindExact(id, shift, used);
                if (oldId.HasValue)
                {
                    used.Add(oldId.Value);
                    EntitySnapshot item = _new[id];
                    residuals.Add(Subtract(Offset(_old[oldId.Value], item), shift).Length);
                    if (excludeBoundary == null || !excludeBoundary.IsBoundary(item))
                    {
                        occupied.Add(excludeBoundary != null ? excludeBoundary.Zone(item.X, item.Y) :
                            (Math.Min(2, (int)(3 * (item.X - minX) / width)),
                            Math.Min(2, (int)(3 * (item.Y - minY) / height))));
                    }
                }
            }
            zones = occupied.Count;
            residuals.Sort();
            int sampled = (_registrationIds.Length + stride - 1) / stride;
            string residual = residuals.Count == 0 ? "" : FormattableString.Invariant(
                $" | 残差 P50={residuals[(residuals.Count - 1) / 2]:0.######}，P95={residuals[(int)Math.Ceiling(0.95 * residuals.Count) - 1]:0.######}");
            evidence = $"抽样匹配 {used.Count}/{sampled} | 区域 {zones}/9" + residual;
            return used.Count;
        }

        private int? FindExact(int id, Shift shift, HashSet<int> used, bool unchangedOnly = false)
        {
            EntitySnapshot item = _new[id];
            if (!item.CanAnchorRegistration) return null;
            return Nearby(item.X - shift.X, item.Y - shift.Y, PositionTolerance)
                .Where(oldId => !used.Contains(oldId) && SameExactGeometry(_old[oldId], item, shift))
                .Where(oldId => !unchangedOnly || !item.IsText || TextAttributesEqual(_old[oldId], item))
                .Select(oldId => (Id: oldId, Distance: Subtract(Offset(_old[oldId], item), shift).Length))
                .OrderBy(candidate => candidate.Distance)
                .ThenByDescending(candidate => _old[candidate.Id].Handle == item.Handle)
                .Select(candidate => (int?)candidate.Id).FirstOrDefault();
        }

        private static bool SameExactGeometry(EntitySnapshot before, EntitySnapshot after, Shift shift)
        {
            if (before.Kind != after.Kind || !string.Equals(before.Layer, after.Layer, StringComparison.OrdinalIgnoreCase))
                return false;
            Shift residual = Subtract(Offset(before, after), shift);
            if (!TolerancePolicy.WithinVector(residual.X, residual.Y, residual.Z, PositionTolerance))
                return false;

            if (after.Kind == "LINE")
                return TolerancePolicy.SameLineVector(before.LineDx, before.LineDy, before.LineDz,
                    after.LineDx, after.LineDy, after.LineDz);
            if (after.Kind == "ARC" || after.Kind == "CIRCLE")
                return before.Radius > 0 && after.Radius > 0 && SameCircularGeometry(before, after);

            if (before.Vertices == null || after.Vertices == null)
                return string.Equals(before.Shape, after.Shape, StringComparison.Ordinal);
            if (before.Closed != after.Closed || before.Vertices.Length != after.Vertices.Length)
                return false;
            if (before.IsRectangularOutline && after.IsRectangularOutline
                && before.Vertices.All(vertex => vertex.Bulge == 0) && after.Vertices.All(vertex => vertex.Bulge == 0))
            {
                return TolerancePolicy.WithinVector(
                    (after.Vertices.Max(v => v.X) - after.X) - (before.Vertices.Max(v => v.X) - before.X),
                    (after.Vertices.Max(v => v.Y) - after.Y) - (before.Vertices.Max(v => v.Y) - before.Y),
                    (after.Vertices.Max(v => v.Z) - after.Z) - (before.Vertices.Max(v => v.Z) - before.Z),
                    TolerancePolicy.ShapeLength);
            }

            for (int i = 0; i < before.Vertices.Length; i++)
            {
                var a = before.Vertices[i];
                var b = after.Vertices[i];
                if ((before.Closed || i < before.Vertices.Length - 1) && a.Bulge != b.Bulge)
                    return false;
                if (!TolerancePolicy.WithinVector((b.X - after.X) - (a.X - before.X),
                    (b.Y - after.Y) - (a.Y - before.Y), (b.Z - after.Z) - (a.Z - before.Z),
                    TolerancePolicy.ShapeLength))
                    return false;
            }
            return true;
        }

        private static bool SameCircularGeometry(EntitySnapshot before, EntitySnapshot after)
        {
            double angle = Math.Abs(DrawingSimilarity.AngleDifference(before.StartAngle, after.StartAngle));
            double sweep = Math.Abs(before.Sweep - after.Sweep);
            double radius = Math.Max(before.Radius, after.Radius);
            return Math.Abs(before.Radius - after.Radius) + radius * Math.Max(angle, sweep) <= TolerancePolicy.CircularGeometry;
        }

        private static bool TextAttributesEqual(EntitySnapshot before, EntitySnapshot after)
        {
            return before.Font == after.Font && before.TextFormat == after.TextFormat
                && Math.Abs(before.TextHeight - after.TextHeight) <= PositionTolerance
                && Math.Abs(DrawingSimilarity.AngleDifference(before.Rotation, after.Rotation)) <= 0.001;
        }

        private void AddMoveGroups(int[] ids, Dictionary<int, int> anchors, CancellationToken token)
        {
            if (ids.Length < 2)
            {
                return;
            }
            var cells = ids.GroupBy(id => Cell(_new[id].X, _new[id].Y))
                .ToDictionary(group => group.Key, group => group.ToList());
            while (cells.Count > 0)
            {
                token.ThrowIfCancellationRequested();
                var first = cells.First();
                var component = new List<int>();
                var queue = new Queue<(double X, double Y)>();
                var occupied = new List<(double X, double Y)>();
                queue.Enqueue(first.Key);
                component.AddRange(first.Value);
                cells.Remove(first.Key);
                while (queue.Count > 0)
                {
                    var cell = queue.Dequeue();
                    occupied.Add(cell);
                    for (int y = -1; y <= 1; y++)
                    {
                        for (int x = -1; x <= 1; x++)
                        {
                            var neighbor = (cell.X + x, cell.Y + y);
                            if (cells.TryGetValue(neighbor, out List<int> adjacent))
                            {
                                queue.Enqueue(neighbor);
                                component.AddRange(adjacent);
                                cells.Remove(neighbor);
                            }
                        }
                    }
                }
                if (!HasMovementEvidence(component))
                {
                    continue;
                }
                int representative = component[0];
                var group = new MoveGroup
                {
                    Offset = Offset(_old[anchors[representative]], _new[representative]),
                    Seeds = component
                };
                _groups.Add(group);
                foreach (var cell in occupied)
                {
                    if (!_groupCells.TryGetValue(cell, out List<MoveGroup> list))
                    {
                        list = new List<MoveGroup>();
                        _groupCells.Add(cell, list);
                    }
                    list.Add(group);
                }
                foreach (int id in component)
                {
                    Pair(id, anchors[id], group);
                }
            }
        }

        private bool HasMovementEvidence(IEnumerable<int> ids)
        {
            return ids.Take(3).Count() == 3
                || ids.Where(id => !_new[id].IsText).Take(2).Count() == 2
                || ids.Select(id => ShapeKey(_new[id])).Distinct().Take(2).Count() == 2;
        }

        private IEnumerable<MoveGroup> LocalGroups(EntitySnapshot item)
        {
            var cell = Cell(item.X, item.Y);
            var candidates = new HashSet<MoveGroup>();
            for (int y = -1; y <= 1; y++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    if (_groupCells.TryGetValue((cell.X + x, cell.Y + y), out List<MoveGroup> groups))
                    {
                        candidates.UnionWith(groups);
                    }
                }
            }
            return candidates.OrderByDescending(group => group.Seeds.Count)
                .ThenBy(group => group.Seeds[0]);
        }

        private MoveGroup BestGroup(int newId, int oldId)
        {
            Shift offset = Offset(_old[oldId], _new[newId]);
            double globalDistance = Subtract(offset, _global).Length;
            return LocalGroups(_new[newId]).Select(group => (Group: group, Error: Subtract(offset, group.Offset).Length))
                .Where(candidate => candidate.Error + PositionTolerance < globalDistance)
                .OrderBy(candidate => candidate.Error).Select(candidate => candidate.Group).FirstOrDefault();
        }

        internal List<ReviewCase> ReviewCases(CancellationToken token)
        {
            var cases = new List<ReviewCase>();
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot item = _new[id];
                if (!item.IsText || _pairs.ContainsKey(id))
                {
                    continue;
                }
                double radius = Math.Min(_cellSize * 2, Math.Max(0.02, item.TextHeight * 4));
                var offsets = LocalGroups(item).Select(group => group.Offset).Concat(new[] { _global }).ToArray();
                var candidates = offsets.SelectMany(shift => Nearby(item.X - shift.X, item.Y - shift.Y, radius))
                    .Distinct().Where(oldId => !_usedOld.Contains(oldId))
                    .Where(oldId => _old[oldId].IsText && _old[oldId].Kind == item.Kind
                        && string.Equals(_old[oldId].Layer, item.Layer, StringComparison.OrdinalIgnoreCase))
                    .Select(oldId =>
                    {
                        Shift delta = Offset(_old[oldId], item);
                        return (Id: oldId, Error: offsets.Min(shift => Subtract(delta, shift).Length));
                    })
                    .Where(candidate => candidate.Error <= radius &&
                        (_old[candidate.Id].TextValue == item.TextValue || candidate.Error <= PositionTolerance))
                    .OrderBy(candidate => candidate.Error).Select(candidate => candidate.Id).ToList();
                if (candidates.Count > 0)
                {
                    cases.Add(new ReviewCase { NewId = id, OldIds = candidates });
                }
            }
            return cases.OrderBy(entry => Cell(_new[entry.NewId].X, _new[entry.NewId].Y).Y)
                .ThenBy(entry => Cell(_new[entry.NewId].X, _new[entry.NewId].Y).X).ToList();
        }

        internal object Describe(ReviewCase entry)
        {
            EntitySnapshot item = _new[entry.NewId];
            MoveGroup[] nearbyGroups = LocalGroups(item).Take(3).ToArray();
            return new
            {
                new_id = entry.NewId,
                text = Brief(item.TextValue),
                layer = Brief(item.Layer),
                font = Brief(item.Font),
                height = item.TextHeight,
                x = item.X,
                y = item.Y,
                global_shift = _global.Describe(),
                local_shifts = nearbyGroups.Select(group => new
                {
                    shift = group.Offset.Describe(),
                    matched_geometry = group.Seeds.Count(id => !_new[id].IsText),
                    matched_text = group.Seeds.Count(id => _new[id].IsText)
                }).ToArray(),
                candidates = entry.OldIds.Take(5).Select(id =>
                {
                    Shift delta = Offset(_old[id], item);
                    return new
                    {
                        old_id = id,
                        text = Brief(_old[id].TextValue),
                        font = Brief(_old[id].Font),
                        height = _old[id].TextHeight,
                        same_handle = item.Handle == _old[id].Handle,
                        x = _old[id].X,
                        y = _old[id].Y,
                        shift = delta.Describe(),
                        error_after_global_shift = Math.Round(Subtract(delta, _global).Length, 4),
                        errors_after_local_shifts = nearbyGroups.Select(group =>
                            Math.Round(Subtract(delta, group.Offset).Length, 4)).ToArray()
                    };
                }).ToArray()
            };
        }

        private static string Brief(string value)
        {
            return value != null && value.Length > 100 ? value.Substring(0, 100) : value;
        }

        internal void ApplySuggestions(IEnumerable<OllamaReview.Suggestion> suggestions, IEnumerable<ReviewCase> cases)
        {
            var allowed = cases.ToDictionary(entry => entry.NewId, entry => entry.OldIds.Take(5).ToArray());
            var valid = suggestions.Where(item => item.NewId >= 0 && item.OldId >= 0
                && allowed.TryGetValue(item.NewId, out int[] ids) && ids.Contains(item.OldId)).ToList();
            var disputedOld = new HashSet<int>(valid.GroupBy(item => item.OldId)
                .Where(group => group.Count() > 1).Select(group => group.Key));
            foreach (var entry in valid.GroupBy(item => item.NewId).Where(group => group.Count() == 1))
            {
                var item = entry.Single();
                if (!disputedOld.Contains(item.OldId) && !_pairs.ContainsKey(item.NewId) && !_usedOld.Contains(item.OldId))
                {
                    Pair(item.NewId, item.OldId, BestGroup(item.NewId, item.OldId));
                    _aiReasons[item.NewId] = Brief(item.Reason);
                }
            }
        }

        private void Pair(int newId, int oldId, MoveGroup group = null)
        {
            _pairs.Add(newId, oldId);
            _usedOld.Add(oldId);
            if (group != null)
            {
                _groupByNew.Add(newId, group);
            }
        }

        internal CoverageSnapshot BuildCoverageSnapshot(CancellationToken token)
        {
            var snapshot = new CoverageSnapshot
            {
                Tolerance = TolerancePolicy.Coverage,
                OldUnits = (_originalOld ?? _old).FirstOrDefault()?.Units ?? 0,
                NewUnits = _new.FirstOrDefault()?.Units ?? 0,
                Registration = RegistrationDescription()
            };
            var oldToNew = _pairs.ToDictionary(pair => pair.Value, pair => pair.Key);
            for (int id = 0; id < _old.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                bool paired = oldToNew.TryGetValue(id, out int newId);
                bool edited = paired && _editedLines.Contains(newId);
                bool fixedInWorld = paired && _fixedInWorld.Contains(newId);
                Shift shift = fixedInWorld ? default :
                    paired && _groupByNew.TryGetValue(newId, out MoveGroup group) ? group.Offset : _global;
                EntitySnapshot item = fixedInWorld && _originalOld != null ? _originalOld[id] : _old[id];
                AddCoverageSegments(snapshot, item, id, false, !paired || edited, edited, shift);
            }
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                bool edited = _editedLines.Contains(id);
                AddCoverageSegments(snapshot, _new[id], id, true, !_pairs.ContainsKey(id) || edited, edited, default);
            }
            return snapshot;
        }

        private string RegistrationDescription()
        {
            string description = _registrationSummary + " | " + _registrationEvidence;
            if (_registrationPending != null)
                description += " | " + _registrationPending + " | " + _registrationAlternatives;
            return description;
        }

        private static void AddCoverageSegments(CoverageSnapshot snapshot, EntitySnapshot item,
            int id, bool isNew, bool unmatched, bool edited, Shift shift)
        {
            if (item.CoverageStyle == null) return;
            if (item.Radius > 0)
            {
                snapshot.Arcs.Add(new CircularSegment
                {
                    IsNew = isNew, Entity = id, Handle = item.Handle, Layer = item.Layer,
                    Style = item.CoverageStyle, Unmatched = unmatched, Radius = item.Radius,
                    Start = item.StartAngle, Sweep = item.Sweep,
                    X = item.X + shift.X, Y = item.Y + shift.Y, Z = item.Z + shift.Z
                });
                return;
            }
            var target = snapshot.Segments;
            if (item.Kind == "LINE")
            {
                if (Math.Abs(item.LineDz) <= PositionTolerance)
                    AddSegment(target, item, id, isNew, unmatched, edited, shift, item.X, item.Y,
                        item.X + item.LineDx, item.Y + item.LineDy, item.Z);
                return;
            }
            var vertices = item.Vertices;
            if (vertices == null || vertices.Length < 2 ||
                vertices.Max(vertex => vertex.Z) - vertices.Min(vertex => vertex.Z) > PositionTolerance)
                return;
            int count = item.Closed ? vertices.Length : vertices.Length - 1;
            for (int index = 0; index < count; index++)
            {
                var first = vertices[index];
                var last = vertices[(index + 1) % vertices.Length];
                AddSegment(target, item, id, isNew, unmatched, edited, shift, first.X, first.Y, last.X, last.Y, first.Z);
            }
        }

        private static void AddSegment(List<LinearSegment> target, EntitySnapshot item, int id,
            bool isNew, bool unmatched, bool edited, Shift shift, double x1, double y1, double x2, double y2, double z)
        {
            if (Math.Sqrt((x2 - x1) * (x2 - x1) + (y2 - y1) * (y2 - y1)) <= PositionTolerance)
                return;
            target.Add(new LinearSegment
            {
                IsNew = isNew, Entity = id, Handle = item.Handle, Layer = item.Layer,
                Style = item.CoverageStyle, Unmatched = unmatched, PairedEdit = edited, Z = z + shift.Z,
                X1 = x1 + shift.X, Y1 = y1 + shift.Y, X2 = x2 + shift.X, Y2 = y2 + shift.Y
            });
        }

        private static DiffItem CoverageRow(CoverageChange change)
        {
            bool circular = change.Radius > 0;
            string summary = change.Kind == "Representation changed" ? "几何覆盖一致，实体表达变化" :
                FormattableString.Invariant($"范围长度 {change.To - change.From:0.###}（新版图纸单位）");
            string coordinates = FormattableString.Invariant(
                $"({change.X1:0.###}, {change.Y1:0.###}, {change.Z:0.###}) → ({change.X2:0.###}, {change.Y2:0.###}, {change.Z:0.###})");
            if (circular)
                coordinates += FormattableString.Invariant(
                    $" | 半径 {change.Radius:0.###} | 起角 {change.StartAngle * 180 / Math.PI:0.###}° | 扫角 {change.Sweep * 180 / Math.PI:0.###}°");
            string handlesOld = string.Join(" | ", change.OldHandles);
            string handlesNew = string.Join(" | ", change.NewHandles);
            return new DiffItem
            {
                ChangeType = change.Kind, Kind = circular ? "ARC COVERAGE" : "LINE COVERAGE", Layer = change.Layer, IsRegion = true,
                ExistsInNew = change.Kind != "Coverage missing", Handle = string.Empty,
                OldSources = handlesOld, NewSources = handlesNew, Summary = summary,
                Remark = coordinates + (change.Kind == "Representation changed" ? "" :
                    $" | 覆盖重数 {change.OldCopies} → {change.NewCopies}")
                    + " | OLD " + handlesOld + " | NEW " + handlesNew,
                MinX = circular ? change.MinX : Math.Min(change.X1, change.X2),
                MaxX = circular ? change.MaxX : Math.Max(change.X1, change.X2),
                MinY = circular ? change.MinY : Math.Min(change.Y1, change.Y2),
                MaxY = circular ? change.MaxY : Math.Max(change.Y1, change.Y2)
            };
        }

        internal DiffResult Result(CancellationToken token)
        {
            var items = new List<DiffItem>();
            if (_registrationPending != null && _new.Count > 0)
            {
                AddMovement(items, Enumerable.Range(0, _new.Count), "Drawing alignment", default,
                    _registrationAlternatives + " | " + _registrationEvidence);
                DiffItem advisory = items[items.Count - 1];
                advisory.ChangeType = "Pending";
                advisory.Summary = _registrationPending;
            }
            if (_similarity.HasValue)
            {
                AddMovement(items, Enumerable.Range(0, _new.Count), "Drawing transformed", default,
                    _similarity.Value.Describe(_originalOld.First().Units, _new.First().Units)
                    + " | Matched entities: " + _pairs.Count + " | " + _registrationEvidence);
                items[items.Count - 1].Summary = _registrationSummary;
            }
            if (_global.Length > PositionTolerance)
            {
                AddMovement(items, Enumerable.Range(0, _new.Count), "Drawing moved", _global,
                    (_alignedToFrame ? "Outer frame aligned at lower-left corner" : "Drawing-wide alignment")
                    + " | Matched entities: " + _pairs.Count + " | " + _registrationEvidence);
            }
            var members = _groupByNew.ToLookup(pair => pair.Value, pair => pair.Key);
            foreach (MoveGroup group in _groups)
            {
                AddMovement(items, members[group], group.Label, Subtract(group.Offset, _global),
                    "After drawing alignment | Matched entities: " + members[group].Count());
            }

            CoverageResult coverage = DrawingCoverage.Compare(BuildCoverageSnapshot(token), token);
            var coveredRemoved = new HashSet<int>(coverage.CoveredOld);
            var coveredAdded = new HashSet<int>(coverage.CoveredNew);
            items.AddRange(coverage.Changes.Select(CoverageRow));
            var unavailableOld = new HashSet<int>(_usedOld);
            var unavailableNew = new HashSet<int>(_pairs.Keys);
            unavailableOld.UnionWith(coveredRemoved);
            unavailableNew.UnionWith(coveredAdded);
            items.AddRange(BlockRepresentation.Compare(_old, _new, unavailableOld, unavailableNew,
                (_global.X, _global.Y, _global.Z), PositionTolerance, token));
            items.AddRange(BlockDifferences.Compare(_pairs.Select(pair => (_old[pair.Value], _new[pair.Key])), token));
            foreach (var layer in _pairs.GroupBy(pair => _new[pair.Key].Layer, StringComparer.OrdinalIgnoreCase))
            {
                var membersOnLayer = layer.Where(pair => string.Equals(_old[pair.Value].Layer, layer.Key, StringComparison.OrdinalIgnoreCase))
                    .OrderBy(pair => _new[pair.Key].Handle, StringComparer.Ordinal).ToArray();
                var known = membersOnLayer.Where(pair =>
                    _old[pair.Value].LayerDisplay != null && _new[pair.Key].LayerDisplay != null).Take(1).ToArray();
                if (known.Length == 0) continue;
                var representative = known[0];
                var changes = PropertyComparer.Describe(_old[representative.Value].LayerDisplay,
                    _new[representative.Key].LayerDisplay).ToArray();
                if (changes.Length == 0) continue;

                var row = DiffEngine.BuildDiffItem(_new[representative.Key]);
                row.ChangeType = "Changed";
                row.Aspects = DiffAspect.Properties;
                row.Summary = "图层显示属性变化";
                row.Remark = string.Join(" | ", changes);
                row.OldSources = string.Join(";", membersOnLayer.Select(pair => _old[pair.Value].Handle));
                row.NewSources = string.Join(";", membersOnLayer.Select(pair => _new[pair.Key].Handle));
                items.Add(row);
            }
            var pending = ReviewCases(token).ToDictionary(entry => entry.NewId);
            var pendingOld = new HashSet<int>(pending.Values.SelectMany(entry => entry.OldIds));
            for (int id = 0; id < _new.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot after = _new[id];
                if (!_pairs.TryGetValue(id, out int oldId))
                {
                    if (unavailableNew.Contains(id)) continue;
                    DiffItem added = DiffEngine.BuildDiffItem(after);
                    added.NewValue = after.Dimension?.DescribeValue() ?? after.TextValue;
                    if (pending.TryGetValue(id, out ReviewCase entry))
                    {
                        added.ChangeType = "Pending";
                        added.Remark = "Possible OLD handles: " + string.Join(", ", entry.OldIds.Take(5)
                            .Select(candidate => _old[candidate].Handle));
                    }
                    else if (_pendingDimensionsNew.Contains(id))
                    {
                        added.ChangeType = "Pending";
                        added.Remark = "多个尺寸候选，配对待复核";
                    }
                    else if (_pendingTablesNew.Contains(id))
                    {
                        added.ChangeType = "Pending";
                        added.Remark = "多个表格候选，配对待复核";
                    }
                    else
                    {
                        string issue = after.BlockExpansionIssue ?? after.Table?.Issue;
                        added.Remark = issue == null ? "Added entity" : "Added entity | " + issue;
                    }
                    items.Add(added);
                    continue;
                }

                bool lengthHandledByCoverage = _editedLines.Contains(id)
                    && coveredAdded.Contains(id) && coveredRemoved.Contains(oldId);
                bool fixedInWorld = _fixedInWorld.Contains(id);
                EntitySnapshot before = fixedInWorld && _originalOld != null ? _originalOld[oldId] : _old[oldId];
                var differences = new List<string>();
                differences.AddRange(PropertyComparer.Describe(before.Properties, after.Properties));
                DiffAspect aspects = differences.Count == 0 ? DiffAspect.None : DiffAspect.Properties;
                bool inGroup = _groupByNew.TryGetValue(id, out MoveGroup group);
                Shift baseline = fixedInWorld ? default : inGroup ? group.Offset : _global;
                Shift residual = Subtract(Offset(before, after), baseline);
                if (after.Table != null)
                {
                    if (residual.Length > PositionTolerance)
                    {
                        var moved = DiffEngine.BuildDiffItem(after);
                        moved.IsRegion = true;
                        moved.ChangeType = "Moved";
                        moved.Aspects = DiffAspect.Position;
                        moved.Remark = "表格位置变化 " + residual.Describe();
                        moved.OldSources = before.Handle;
                        moved.NewSources = after.Handle;
                        items.Add(moved);
                    }
                    items.AddRange(TableDifferences.Compare(before, after, token));
                    if (differences.Count == 0) continue;
                }
                if (_editedLines.Contains(id) && !lengthHandledByCoverage)
                {
                    aspects |= DiffAspect.Length;
                    double oldLength = new Shift(before.LineDx, before.LineDy, before.LineDz).Length;
                    double newLength = new Shift(after.LineDx, after.LineDy, after.LineDz).Length;
                    differences.Add(FormattableString.Invariant($"Line length: {oldLength:0.###} -> {newLength:0.###}"));
                }
                else if (!lengthHandledByCoverage && after.Table == null && after.Dimension == null && residual.Length > (inGroup ? OffsetResolution : PositionTolerance))
                {
                    aspects |= DiffAspect.Position;
                    differences.Add("Additional move " + residual.Describe());
                }
                if (after.IsText)
                {
                    if (before.TextValue != after.TextValue)
                    {
                        aspects |= DiffAspect.Text;
                        differences.Add(DescribeTextChange(before.TextValue, after.TextValue));
                    }
                    if (before.Font != after.Font)
                    {
                        aspects |= DiffAspect.Font;
                        differences.Add("字体/样式: " + before.Font + " → " + after.Font);
                    }
                    if (Math.Abs(before.TextHeight - after.TextHeight) > PositionTolerance)
                    {
                        aspects |= DiffAspect.Height;
                        differences.Add(FormattableString.Invariant($"字高: {before.TextHeight:0.###} → {after.TextHeight:0.###}"));
                    }
                    if (Math.Abs(DrawingSimilarity.AngleDifference(before.Rotation, after.Rotation)) > 0.001)
                    {
                        aspects |= DiffAspect.Rotation;
                        differences.Add(FormattableString.Invariant($"旋转角: {before.Rotation * 180 / Math.PI:0.###}° → {after.Rotation * 180 / Math.PI:0.###}°"));
                    }
                    if (before.TextFormat != after.TextFormat && before.TextValue == after.TextValue)
                    {
                        aspects |= DiffAspect.Formatting;
                        differences.Add("行内格式变化");
                    }
                }
                if (after.Kind == "INSERT")
                    aspects |= DescribeBlockInstance(before, after, differences);
                if (after.Dimension != null)
                    aspects |= DescribeDimension(before, after, baseline, differences);
                bool suggested = _aiReasons.TryGetValue(id, out string reason);
                bool incompleteDimension = after.Dimension != null && (!before.Dimension.Measurement.HasValue || !after.Dimension.Measurement.HasValue);
                if (differences.Count == 0 && !suggested)
                {
                    continue;
                }

                DiffItem changed = DiffEngine.BuildDiffItem(after);
                changed.Aspects = aspects;
                changed.ChangeType = incompleteDimension && aspects == DiffAspect.None ? "Pending" : suggested ? "AI Suggested" : "Changed";
                changed.OldValue = before.Dimension?.DescribeValue() ?? before.TextValue;
                changed.NewValue = after.Dimension?.DescribeValue() ?? after.TextValue;
                differences.Add("OLD handle " + before.Handle);
                if (inGroup) differences.Add("Region move " + Subtract(group.Offset, _global).Describe());
                if (suggested && !string.IsNullOrWhiteSpace(reason)) differences.Add("AI: " + reason);
                changed.Remark = string.Join(" | ", differences);
                if (after.Kind == "INSERT" || after.Dimension != null || aspects.HasFlag(DiffAspect.Properties))
                {
                    changed.OldSources = before.Handle;
                    changed.NewSources = after.Handle;
                }
                items.Add(changed);
            }
            for (int id = 0; id < _old.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                if (unavailableOld.Contains(id))
                {
                    continue;
                }
                DiffItem removed = DiffEngine.BuildRemovedDiffItem(_old[id]);
                if (_old[id].Dimension != null) removed.OldValue = _old[id].Dimension.DescribeValue();
                if (_old[id].Table?.Issue != null) removed.Remark += " | " + _old[id].Table.Issue;
                if (_old[id].BlockExpansionIssue != null)
                    removed.Remark += " | " + _old[id].BlockExpansionIssue;
                removed.MinX += _global.X;
                removed.MaxX += _global.X;
                removed.MinY += _global.Y;
                removed.MaxY += _global.Y;
                if (pendingOld.Contains(id))
                {
                    removed.ChangeType = "Pending";
                    removed.Remark = "OLD candidate for a pending NEW entity";
                }
                else if (_pendingDimensionsOld.Contains(id))
                {
                    removed.ChangeType = "Pending";
                    removed.Remark = "旧图尺寸候选，配对待复核";
                }
                else if (_pendingTablesOld.Contains(id))
                {
                    removed.ChangeType = "Pending";
                    removed.Remark = "旧图表格候选，配对待复核";
                }
                items.Add(removed);
            }
            return new DiffResult(items, _old.Count, _new.Count, RegistrationDescription(), _registrationPending != null);
        }

        private static DiffAspect DescribeDimension(EntitySnapshot before, EntitySnapshot after, Shift baseline,
            List<string> differences)
        {
            LinearDimensionData old = before.Dimension;
            LinearDimensionData current = after.Dimension;
            DiffAspect result = DiffAspect.None;
            if (!old.Measurement.HasValue || !current.Measurement.HasValue)
                differences.Add("实测值待复核，未从显示文字推断尺寸");
            else if (Math.Abs(current.Measurement.Value - old.Measurement.Value) > PositionTolerance)
            {
                result |= DiffAspect.DimensionMeasure;
                differences.Add("实测: " + LinearDimensionData.Number(old.NativeMeasurement.Value)
                    + " → " + LinearDimensionData.Number(current.NativeMeasurement.Value));
                if (old.NativeMeasurement != old.Measurement)
                    differences.Add("旧图换算后实测 " + LinearDimensionData.Number(old.Measurement.Value));
                if (current.HasLiteralOverride)
                    differences.Add("实测已变，标注使用固定文字覆盖「" + current.Override + "」");
            }
            if (old.Override != current.Override)
            {
                result |= DiffAspect.DimensionOverride;
                differences.Add("覆盖文字: 「" + old.Override + "」 → 「" + current.Override + "」");
            }
            if (old.Tolerance != current.Tolerance)
            {
                result |= DiffAspect.DimensionTolerance;
                differences.Add("公差: " + old.Tolerance + " → " + current.Tolerance);
            }
            if (old.StyleName != current.StyleName || old.Format != current.Format)
            {
                result |= DiffAspect.DimensionStyle;
                differences.Add("样式: " + old.StyleName + " [" + old.Format + "] → " +
                    current.StyleName + " [" + current.Format + "]");
            }
            double Distance(double x, double y, double z) => Subtract(new Shift(x, y, z), baseline).Length;
            double direct = Math.Max(Distance(after.X - before.X, after.Y - before.Y, after.Z - before.Z),
                Distance(current.EndX - old.EndX, current.EndY - old.EndY, current.EndZ - old.EndZ));
            double crossed = Math.Max(Distance(after.X - old.EndX, after.Y - old.EndY, after.Z - old.EndZ),
                Distance(current.EndX - before.X, current.EndY - before.Y, current.EndZ - before.Z));
            if (Math.Min(direct, crossed) > PositionTolerance && (result & DiffAspect.DimensionMeasure) == 0)
            {
                result |= DiffAspect.DimensionPlacement;
                differences.Add("尺寸参照点位置变化");
            }
            bool textMoved = old.DefaultTextPosition != current.DefaultTextPosition ||
                !old.DefaultTextPosition && Subtract(new Shift(current.TextX - old.TextX, current.TextY - old.TextY,
                    current.TextZ - old.TextZ), baseline).Length > PositionTolerance;
            if (textMoved || Math.Abs(old.LineOffset - current.LineOffset) > PositionTolerance ||
                Math.Abs(Math.IEEERemainder(current.Axis - old.Axis, Math.PI)) > 0.001)
            {
                result |= DiffAspect.DimensionPlacement;
                differences.Add("标注线或文字位置变化");
            }
            return result;
        }

        private static DiffAspect DescribeBlockInstance(EntitySnapshot before, EntitySnapshot after, List<string> differences)
        {
            int count = differences.Count;
            if (Math.Abs(DrawingSimilarity.AngleDifference(before.Rotation, after.Rotation)) > 0.00001)
                differences.Add(FormattableString.Invariant($"实例旋转: {before.Rotation * 180 / Math.PI:0.###}° → {after.Rotation * 180 / Math.PI:0.###}°"));
            var a = before.BlockScale;
            var b = after.BlockScale;
            if (Math.Abs(a.X - b.X) > 0.00001 || Math.Abs(a.Y - b.Y) > 0.00001 || Math.Abs(a.Z - b.Z) > 0.00001)
                differences.Add("实例比例: " + DiffEngine.FormatPoint(a.X, a.Y, a.Z) + " → " + DiffEngine.FormatPoint(b.X, b.Y, b.Z));
            if (before.BlockNormal != after.BlockNormal)
                differences.Add("实例法向: " + before.BlockNormal + " → " + after.BlockNormal);
            if (before.BlockIssue == null && after.BlockIssue == null && before.BlockAttributes != after.BlockAttributes)
                differences.Add("实例属性/动态状态: " + before.BlockAttributes + " → " + after.BlockAttributes);
            return differences.Count == count ? DiffAspect.None : DiffAspect.BlockInstance;
        }

        private static string DescribeTextChange(string before, string after)
        {
            int prefix = 0;
            int length = Math.Min(before.Length, after.Length);
            while (prefix < length && before[prefix] == after[prefix]) prefix++;
            int suffix = 0;
            while (suffix < length - prefix &&
                before[before.Length - 1 - suffix] == after[after.Length - 1 - suffix]) suffix++;
            int from = Math.Max(0, prefix - 12);
            return "文字内容: " + TextExcerpt(before, from, suffix) + " → " + TextExcerpt(after, from, suffix);
        }

        private static string TextExcerpt(string text, int from, int suffix)
        {
            int to = Math.Min(text.Length - Math.Max(0, suffix - 12), from + 70);
            return (from > 0 ? "…" : "") + "「" +
                text.Substring(from, to - from).Replace("\n", " ↵ ").Replace("\r", "") + "」" +
                (to < text.Length ? "…" : "");
        }

        private void AddMovement(List<DiffItem> items, IEnumerable<int> ids, string kind, Shift shift, string context)
        {
            var entities = ids.Select(id => _new[id]).ToList();
            if (entities.Count == 0)
            {
                return;
            }
            DiffItem item = DiffEngine.BuildDiffItem(entities[0]);
            item.IsRegion = true;
            item.ChangeType = "Moved";
            item.Kind = kind;
            item.Layer = string.Empty;
            item.Handle = string.Empty;
            item.Signature = string.Empty;
            item.Summary = shift.Describe();
            item.Remark = context;
            item.MinX = entities.Min(entity => entity.Extents.MinPoint.X);
            item.MaxX = entities.Max(entity => entity.Extents.MaxPoint.X);
            item.MinY = entities.Min(entity => entity.Extents.MinPoint.Y);
            item.MaxY = entities.Max(entity => entity.Extents.MaxPoint.Y);
            items.Add(item);
        }
    }
}
