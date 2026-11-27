using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DxfDiffPlugin
{
    internal static class BlockRepresentation
    {
        private sealed class Proposal
        {
            internal EntitySnapshot Block;
            internal bool Exploded;
            internal int[] OldIds;
            internal int[] NewIds;
            internal string[] Evidence;
        }

        internal static IEnumerable<DiffItem> Compare(List<EntitySnapshot> oldItems, List<EntitySnapshot> newItems,
            HashSet<int> usedOld, HashSet<int> usedNew, (double X, double Y, double Z) offset,
            double tolerance, CancellationToken token)
        {
            var proposals = new List<Proposal>();
            Propose(oldItems, newItems, usedOld, usedNew, offset, tolerance, true, proposals, token);
            Propose(newItems, oldItems, usedNew, usedOld, (-offset.X, -offset.Y, -offset.Z),
                tolerance, false, proposals, token);
            var oldClaims = Counts(proposals.SelectMany(item => item.OldIds));
            var newClaims = Counts(proposals.SelectMany(item => item.NewIds));
            foreach (Proposal match in proposals)
            {
                token.ThrowIfCancellationRequested();
                if (match.OldIds.Any(id => oldClaims[id] > 1) || match.NewIds.Any(id => newClaims[id] > 1))
                    continue;

                usedOld.UnionWith(match.OldIds);
                usedNew.UnionWith(match.NewIds);
                EntitySnapshot[] current = match.NewIds.Select(id => newItems[id]).ToArray();
                DiffItem row = DiffEngine.BuildDiffItem(current[0]);
                row.ChangeType = "Representation changed";
                row.Kind = "BLOCK REPRESENTATION";
                row.IsRegion = true;
                row.Aspects = DiffAspect.BlockDefinition;
                row.Handle = "";
                row.Summary = match.Block.BlockName + (match.Exploded ? " | 块 → 独立图元" : " | 独立图元 → 块");
                row.OldSources = string.Join(" | ", match.OldIds.Select(id => oldItems[id].Handle));
                row.NewSources = string.Join(" | ", match.NewIds.Select(id => newItems[id].Handle));
                row.Remark = $"验证 {match.Evidence.Length} 个展开图元，几何与比较范围内的显示属性一致"
                    + Environment.NewLine + (match.Exploded ? "OLD 块路径 → NEW 图元" : "NEW 块路径 → OLD 图元")
                    + Environment.NewLine + string.Join(Environment.NewLine, match.Evidence.Take(20));
                if (match.Evidence.Length > 20)
                    row.Remark += Environment.NewLine + "其余独立图元的句柄见来源列";
                row.MinX = current.Min(item => item.Extents.MinPoint.X);
                row.MinY = current.Min(item => item.Extents.MinPoint.Y);
                row.MaxX = current.Max(item => item.Extents.MaxPoint.X);
                row.MaxY = current.Max(item => item.Extents.MaxPoint.Y);
                yield return row;
            }
        }

        private static Dictionary<int, int> Counts(IEnumerable<int> ids) =>
            ids.GroupBy(id => id).ToDictionary(group => group.Key, group => group.Count());

        private static void Propose(List<EntitySnapshot> blocks, List<EntitySnapshot> standalone,
            HashSet<int> unavailableBlocks, HashSet<int> unavailableGeometry, (double X, double Y, double Z) offset,
            double tolerance, bool exploded, List<Proposal> proposals, CancellationToken token)
        {
            if (!blocks.Where((item, id) => !unavailableBlocks.Contains(id))
                .Any(item => item.ExpandedBlock != null))
                return;
            var index = new Dictionary<(string, double, double, double), List<int>>();
            for (int id = 0; id < standalone.Count; id++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot item = standalone[id];
                if (unavailableGeometry.Contains(id) || item.CoverageStyle == null || item.Kind == "INSERT") continue;
                var key = (ShapeKey(item), Cell(item.X, tolerance), Cell(item.Y, tolerance), Cell(item.Z, tolerance));
                if (!index.TryGetValue(key, out List<int> list))
                    index.Add(key, list = new List<int>());
                list.Add(id);
            }
            for (int blockId = 0; blockId < blocks.Count; blockId++)
            {
                token.ThrowIfCancellationRequested();
                EntitySnapshot block = blocks[blockId];
                if (unavailableBlocks.Contains(blockId) || block.ExpandedBlock == null) continue;
                var ids = new HashSet<int>();
                var evidence = new List<string>();
                foreach (EntitySnapshot member in block.ExpandedBlock)
                {
                    token.ThrowIfCancellationRequested();
                    double x = member.X + offset.X, y = member.Y + offset.Y, z = member.Z + offset.Z;
                    int[] candidates = FindCandidates(member, x, y, z, tolerance, index, standalone).Take(2).ToArray();
                    // Co-located repeated primitives give insufficient evidence to choose owners.
                    if (candidates.Length != 1 || !ids.Add(candidates[0])) break;
                    evidence.Add(member.BlockMemberPath + " → " + standalone[candidates[0]].Handle);
                }
                if (ids.Count != block.ExpandedBlock.Length) continue;
                int[] parts = ids.OrderBy(id => id).ToArray();
                int[] root = { blockId };
                proposals.Add(new Proposal
                {
                    Block = block, Exploded = exploded, OldIds = exploded ? root : parts,
                    NewIds = exploded ? parts : root, Evidence = evidence.ToArray()
                });
            }
        }

        private static IEnumerable<int> FindCandidates(EntitySnapshot member, double x, double y, double z,
            double tolerance, Dictionary<(string, double, double, double), List<int>> index,
            List<EntitySnapshot> standalone)
        {
            string shape = ShapeKey(member);
            double cx = Cell(x, tolerance), cy = Cell(y, tolerance), cz = Cell(z, tolerance);
            for (int a = -1; a <= 1; a++)
                for (int b = -1; b <= 1; b++)
                    for (int c = -1; c <= 1; c++)
                        if (index.TryGetValue((shape, cx + a, cy + b, cz + c), out List<int> list))
                            foreach (int id in list)
                            {
                                EntitySnapshot item = standalone[id];
                                if (SameGeometry(member, item, x, y, z, tolerance)) yield return id;
                            }
        }

        private static double Cell(double value, double tolerance) => Math.Floor(value / tolerance);

        private static string ShapeKey(EntitySnapshot item) =>
            item.Kind + "|" + item.Layer.ToUpperInvariant() + "|" + item.Shape + "|" + item.CoverageStyle;

        private static bool SameGeometry(EntitySnapshot member, EntitySnapshot item, double x, double y, double z,
            double tolerance)
        {
            double dx = item.X - x, dy = item.Y - y, dz = item.Z - z;
            if (Length(dx, dy, dz) > tolerance) return false;
            if (member.Kind == "LINE")
                return Length(dx + item.LineDx - member.LineDx, dy + item.LineDy - member.LineDy,
                    dz + item.LineDz - member.LineDz) <= tolerance;
            if (member.Radius > 0)
                return Length(dx, dy, dz) + Math.Abs(member.Radius - item.Radius) +
                    Math.Max(member.Radius, item.Radius) * Math.Max(Math.Abs(member.Sweep - item.Sweep),
                        Math.Abs(DrawingSimilarity.AngleDifference(member.StartAngle, item.StartAngle))) <= tolerance;
            var vertices = member.Vertices;
            if (vertices == null || item.Vertices == null || vertices.Length != item.Vertices.Length) return false;
            double sx = x - member.X, sy = y - member.Y, sz = z - member.Z;
            if (member.IsRectangularOutline && item.IsRectangularOutline)
                return Length(item.Extents.MaxPoint.X - member.Extents.MaxPoint.X - sx,
                    item.Extents.MaxPoint.Y - member.Extents.MaxPoint.Y - sy,
                    item.Extents.MaxPoint.Z - member.Extents.MaxPoint.Z - sz) <= tolerance;
            for (int i = 0; i < vertices.Length; i++)
            {
                var point = item.Vertices[i];
                if (Length(point.X - vertices[i].X - sx, point.Y - vertices[i].Y - sy,
                    point.Z - vertices[i].Z - sz) > tolerance) return false;
            }
            return true;
        }

        private static double Length(double x, double y, double z) => Math.Sqrt(x * x + y * y + z * z);
    }
}
