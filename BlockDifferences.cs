using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace DxfDiffPlugin
{
    internal static class BlockDifferences
    {
        internal static IEnumerable<DiffItem> Compare(IEnumerable<(EntitySnapshot Before, EntitySnapshot After)> pairs,
            CancellationToken token)
        {
            foreach (var group in pairs.Where(pair => pair.Before.BlockContent != null && pair.After.BlockContent != null)
                .GroupBy(pair => (OldName: pair.Before.BlockName, NewName: pair.After.BlockName,
                    OldDigest: pair.Before.BlockContent.Digest, NewDigest: pair.After.BlockContent.Digest)))
            {
                token.ThrowIfCancellationRequested();
                var matches = group.ToList();
                BlockContent before = matches[0].Before.BlockContent;
                BlockContent after = matches[0].After.BlockContent;
                string[] issues = matches.SelectMany(pair => pair.Before.BlockContent.Diagnostics
                    .Concat(pair.After.BlockContent.Diagnostics)
                    .Concat(new[] { pair.Before.BlockIssue, pair.After.BlockIssue }))
                    .Where(issue => issue != null).Distinct(StringComparer.Ordinal).ToArray();
                bool changed = before.Digest != after.Digest;
                if (!changed && issues.Length == 0) continue;

                var details = new List<string>();
                if (changed) Explain(before, after, group.Key.NewName, details, token);
                if (issues.Length > 0) details.Add("覆盖待复核：" + string.Join("、", issues));

                DiffItem row = DiffEngine.BuildDiffItem(matches[0].After);
                row.IsRegion = true;
                row.ChangeType = changed ? "Changed" : "Pending";
                row.Kind = "BLOCK DEFINITION";
                row.Handle = "";
                row.Aspects = DiffAspect.BlockDefinition;
                row.Summary = group.Key.NewName + " | 影响实例 " + matches.Count;
                row.OldSources = string.Join(" | ", matches.Select(match => match.Before.Handle).OrderBy(handle => handle, StringComparer.Ordinal));
                row.NewSources = string.Join(" | ", matches.Select(match => match.After.Handle).OrderBy(handle => handle, StringComparer.Ordinal));
                row.Remark = "OLD 实例 " + row.OldSources + " | NEW 实例 " + row.NewSources +
                    (details.Count == 0 ? "" : Environment.NewLine + string.Join(Environment.NewLine, details));
                row.MinX = matches.Min(match => match.After.Extents.MinPoint.X);
                row.MinY = matches.Min(match => match.After.Extents.MinPoint.Y);
                row.MaxX = matches.Max(match => match.After.Extents.MaxPoint.X);
                row.MaxY = matches.Max(match => match.After.Extents.MaxPoint.Y);
                yield return row;
            }
        }

        private static void Explain(BlockContent before, BlockContent after, string path, List<string> details,
            CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (details.Count >= 12) return;
            if (before.Origin != after.Origin) details.Add(path + " 基点：" + before.Origin + " → " + after.Origin);
            var old = new HashSet<BlockPart>(before.Parts);
            var remaining = new List<BlockPart>();
            var exact = before.Parts.GroupBy(part => part.Signature).ToDictionary(group => group.Key,
                group => new Queue<BlockPart>(group));
            foreach (BlockPart part in after.Parts)
            {
                if (exact.TryGetValue(part.Signature, out var same) && same.Count > 0)
                    old.Remove(same.Dequeue());
                else
                    remaining.Add(part);
            }
            var nested = old.Where(part => part.Nested != null).GroupBy(part => part.Key)
                .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.First());
            foreach (var group in remaining.Where(part => part.Nested != null).GroupBy(part => part.Key)
                .Where(group => group.Count() == 1).ToList())
            {
                if (!nested.TryGetValue(group.Key, out var oldChild)) continue;
                BlockPart child = group.First();
                old.Remove(oldChild);
                remaining.Remove(child);
                Explain(oldChild.Nested, child.Nested, path + "/" + child.Label + "[OLD " + oldChild.Handle
                    + ", NEW " + child.Handle + "]", details, token);
            }
            if (old.Count == 0 && remaining.Count == 0 || details.Count >= 12) return;
            details.Add(path + " | 旧版不同对象 " + old.Count + "，新版不同对象 " + remaining.Count
                + " | OLD " + Describe(old) + " | NEW " + Describe(remaining));
        }

        private static string Describe(IEnumerable<BlockPart> parts) =>
            string.Join("；", parts.OrderBy(part => part.Handle, StringComparer.Ordinal).Take(4)
                .Select(part => part.Handle + " " + part.Label));
    }
}
