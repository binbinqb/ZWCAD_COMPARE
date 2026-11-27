using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    internal static class TableDifferences
    {
        private static readonly HashSet<string> KeyHeaders = new HashSet<string>(StringComparer.Ordinal)
        {
            "物料号", "物料编码", "物料编号", "零件号", "零件编号", "零件编码", "零部件号", "料号",
            "partno", "partnumber", "materialno", "materialnumber", "materialcode", "itemcode"
        };

        internal static IEnumerable<DiffItem> Compare(EntitySnapshot old, EntitySnapshot current, CancellationToken token)
        {
            var a = old.Table;
            var b = current.Table;
            if (a.Cells == null || b.Cells == null)
            {
                yield return Row(old, current, "Pending", "表格读取待复核",
                    a.Issue + " | " + b.Issue, DiffAspect.None);
                yield break;
            }
            if (SameCells(a, b)) yield break;

            (int Row, int Column) headerA = KeyHeader(a);
            (int Row, int Column) headerB = KeyHeader(b);
            var changes = new List<DiffItem>();
            if (headerA.Row >= 0 && headerB.Row >= 0)
                CompareBom(old, current, headerA, headerB, changes, token);
            else
                CompareByRows(old, current, changes, token);
            foreach (DiffItem change in changes) yield return change;
        }

        private static bool SameCells(NativeTableData before, NativeTableData after)
        {
            if (before.Rows != after.Rows || before.Columns != after.Columns) return false;
            for (int i = 0; i < before.Rows; i++)
                for (int j = 0; j < before.Columns; j++)
                    if (!before.Cells[i][j].EqualsValue(after.Cells[i][j])) return false;
            return true;
        }

        internal static (int Row, int Column) KeyHeader(NativeTableData data)
        {
            if (data?.Cells == null) return (-1, -1);
            for (int row = 0; row < Math.Min(data.Rows - 1, 8); row++)
            {
                var candidates = Enumerable.Range(0, data.Columns)
                    .Where(column => KeyHeaders.Contains(NormalizedHeader(data.Cells[row][column].Text))).Take(2).ToArray();
                if (candidates.Length == 1) return (row, candidates[0]);
            }
            return (-1, -1);
        }

        internal static bool HasCommonBomKeys(NativeTableData before, NativeTableData after)
        {
            var a = KeyHeader(before);
            var b = KeyHeader(after);
            if (a.Row < 0 || b.Row < 0) return false;
            var previous = IndexKeys(before, a);
            var current = IndexKeys(after, b);
            return previous.Keys.Count(key => previous[key].Count == 1 &&
                current.TryGetValue(key, out var rows) && rows.Count == 1) >= 2;
        }

        private static string NormalizedHeader(string title)
        {
            string plain = MTextContent.Parse(title, out _).ToLowerInvariant();
            return string.Concat(plain.Where(char.IsLetterOrDigit));
        }

        private static void CompareBom(EntitySnapshot old, EntitySnapshot current,
            (int Row, int Column) headerA, (int Row, int Column) headerB,
            List<DiffItem> result, CancellationToken token)
        {
            NativeTableData a = old.Table, b = current.Table;
            var columns = new List<(int Old, int New)> { (headerA.Column, headerB.Column) };
            var oldHeaders = UniqueHeaders(a, headerA.Row, headerA.Column);
            var newHeaders = UniqueHeaders(b, headerB.Row, headerB.Column);
            foreach (var h in newHeaders)
                if (oldHeaders.TryGetValue(h.Key, out int oldColumn)) columns.Add((oldColumn, h.Value));
            // Blank headings can only be compared at the same column index.
            for (int c = 0; c < Math.Min(a.Columns, b.Columns); c++)
                if (c != headerA.Column && c != headerB.Column
                    && NormalizedHeader(a.Cells[headerA.Row][c].Text).Length == 0
                    && NormalizedHeader(b.Cells[headerB.Row][c].Text).Length == 0) columns.Add((c, c));
            ReportUnpairedColumns(old, current, headerA.Row, headerB.Row, columns, result);
            if (!columns.OrderBy(c => c.Old).Select(c => c.New).SequenceEqual(columns.Select(c => c.New).OrderBy(i => i)))
                result.Add(Row(old, current, "Changed", "表格列顺序变化", "按表头匹配内容", DiffAspect.TableStructure));
            for (int i = 0; i < Math.Max(headerA.Row, headerB.Row); i++)
            {
                if (i >= headerA.Row) AddOrRemoveRow(old, current, -1, i, "", result);
                else if (i >= headerB.Row) AddOrRemoveRow(old, current, i, -1, "", result);
                else CompareCells(old, current, i, i, columns, headerB.Row, "标题区", result);
            }
            CompareCells(old, current, headerA.Row, headerB.Row, columns, headerB.Row, "表头", result);

            var oldRows = IndexKeys(a, headerA);
            var newRows = IndexKeys(b, headerB);
            var matchedOrder = new List<(int Old, int New)>();
            foreach (string key in oldRows.Keys.Concat(newRows.Keys).Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                oldRows.TryGetValue(key, out List<int> previous);
                newRows.TryGetValue(key, out List<int> next);
                int oldCount = previous?.Count ?? 0, newCount = next?.Count ?? 0;
                if (oldCount > 1 || newCount > 1)
                {
                    var row = Row(old, current, "Pending", "重复物料号 " + key,
                        $"同一物料号对应旧表 {oldCount} 行、新表 {newCount} 行", DiffAspect.TableStructure,
                        newCount == 0 ? -1 : next[0]);
                    row.OldSources = string.Join(" | ", (previous ?? new List<int>()).Select(i => Ref(old.Handle, i)));
                    row.NewSources = string.Join(" | ", (next ?? new List<int>()).Select(i => Ref(current.Handle, i)));
                    result.Add(row);
                }
                else if (oldCount == 1 && newCount == 1)
                {
                    matchedOrder.Add((previous[0], next[0]));
                    CompareCells(old, current, previous[0], next[0], columns, headerB.Row, key, result);
                }
                else
                    AddOrRemoveRow(old, current, oldCount == 0 ? -1 : previous[0],
                        newCount == 0 ? -1 : next[0], key, result);
            }
            if (!matchedOrder.OrderBy(pair => pair.Old).Select(pair => pair.New)
                .SequenceEqual(matchedOrder.Select(pair => pair.New).OrderBy(index => index)))
                result.Add(Row(old, current, "Changed", "表格行顺序变化", "按物料号匹配内容", DiffAspect.TableStructure));
            ReportBlankKeys(old, current, headerA, headerB, result);
        }

        private static Dictionary<string,int> UniqueHeaders(NativeTableData data, int row, int key) =>
            Enumerable.Range(0, data.Columns).Where(column => column != key)
                .GroupBy(column => NormalizedHeader(data.Cells[row][column].Text))
                .Where(group => group.Key.Length > 0 && group.Take(2).Count() == 1)
                .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        private static Dictionary<string,List<int>> IndexKeys(NativeTableData data, (int Row,int Column) header) =>
            Enumerable.Range(header.Row + 1, data.Rows - header.Row - 1)
                .Where(row => !string.IsNullOrWhiteSpace(data.Cells[row][header.Column].Text))
                .GroupBy(row => data.Cells[row][header.Column].Text, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);

        private static void ReportBlankKeys(EntitySnapshot old, EntitySnapshot current,
            (int Row, int Column) first, (int Row, int Column) second, List<DiffItem> result)
        {
            IEnumerable<int> Blank(NativeTableData data, (int Row,int Column) header) =>
                Enumerable.Range(header.Row + 1, data.Rows - header.Row - 1)
                    .Where(i => string.IsNullOrWhiteSpace(data.Cells[i][header.Column].Text)
                        && data.Cells[i].Any(cell => cell.Text.Length > 0));
            int[] a = Blank(old.Table, first).ToArray(), b = Blank(current.Table, second).ToArray();
            if (a.Length == 0 && b.Length == 0) return;
            if (a.Select(i => RowKey(old.Table.Cells[i])).SequenceEqual(b.Select(i => RowKey(current.Table.Cells[i])))) return;
            var row = Row(old, current, "Pending", "缺少物料号的行待复核",
                $"旧表 {a.Length} 行、新表 {b.Length} 行", DiffAspect.TableStructure, b.Length == 0 ? -1 : b[0]);
            row.OldSources = string.Join(" | ", a.Select(i => Ref(old.Handle, i)));
            row.NewSources = string.Join(" | ", b.Select(i => Ref(current.Handle, i)));
            result.Add(row);
        }

        private static void CompareByRows(EntitySnapshot old, EntitySnapshot current, List<DiffItem> result,
            CancellationToken token)
        {
            var a = old.Table;
            var b = current.Table;
            var cols = Enumerable.Range(0, Math.Min(a.Columns, b.Columns)).Select(i => (Old: i, New: i)).ToList();
            ReportUnpairedColumns(old, current, -1, -1, cols, result);
            int commonColumns = cols.Count;
            var previous = Enumerable.Range(0,a.Rows).GroupBy(i => RowKey(a.Cells[i].Take(commonColumns)))
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var next = Enumerable.Range(0,b.Rows).GroupBy(i => RowKey(b.Cells[i].Take(commonColumns)))
                .ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
            var left = new List<int>();
            var right = new List<int>();
            var exact = new List<(int Old, int New)>();
            foreach (string key in previous.Keys.Concat(next.Keys).Distinct(StringComparer.Ordinal))
            {
                token.ThrowIfCancellationRequested();
                previous.TryGetValue(key, out List<int> olds);
                next.TryGetValue(key, out List<int> news);
                int paired = Math.Min(olds?.Count ?? 0, news?.Count ?? 0);
                if (olds?.Count == 1 && news?.Count == 1) exact.Add((olds[0],news[0]));
                if (olds != null) left.AddRange(olds.Skip(paired));
                if (news != null) right.AddRange(news.Skip(paired));
            }
            if (!exact.OrderBy(pair => pair.Old).Select(pair => pair.New)
                .SequenceEqual(exact.Select(pair => pair.New).OrderBy(i => i)))
                result.Add(Row(old, current, "Changed", "表格行顺序变化", "依据内容唯一的相同行",
                    DiffAspect.TableStructure));
            if (left.Count == 1 && right.Count == 1 && left[0] == right[0] && a.Rows == b.Rows)
            {
                int before = result.Count;
                CompareCells(old, current, left[0], right[0], cols, -1, "", result);
                if (result.Count > before) return;
            }
            if (left.Count > 0 && right.Count > 0)
            {
                var row = Row(old, current, "Pending", "无可靠行键，剩余行待复核",
                    $"旧表 {left.Count} 行、新表 {right.Count} 行", DiffAspect.TableStructure, right[0]);
                row.OldSources = string.Join(" | ", left.OrderBy(i => i).Select(i => Ref(old.Handle,i)));
                row.NewSources = string.Join(" | ", right.OrderBy(i => i).Select(i => Ref(current.Handle,i)));
                result.Add(row);
                return;
            }
            foreach (int row in left.OrderBy(i => i)) AddOrRemoveRow(old, current, row, -1, "", result);
            foreach (int row in right.OrderBy(i => i)) AddOrRemoveRow(old, current, -1, row, "", result);
        }

        private static string RowKey(IEnumerable<TableCellValue> cells) => string.Concat(cells.Select(cell =>
            cell.Text.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + cell.Text +
            cell.Merge.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + cell.Merge));

        private static void CompareCells(EntitySnapshot old, EntitySnapshot current, int a, int b,
            List<(int Old,int New)> columns, int header, string key, List<DiffItem> result)
        {
            foreach (var column in columns)
            {
                var before = old.Table.Cells[a][column.Old];
                var after = current.Table.Cells[b][column.New];
                if (before.EqualsValue(after)) continue;
                DiffAspect aspect = before.Text != after.Text
                    ? DiffAspect.TableContent : DiffAspect.None;
                bool mergeChanged = before.Merge != after.Merge;
                if (mergeChanged) aspect |= DiffAspect.TableStructure;
                string label = header < 0 ? "第 " + (column.New + 1) + " 列" : current.Table.Cells[header][column.New].Text;
                var row = Row(old, current, "Changed",
                    (key.Length == 0 ? "" : key + " | ") + (label.Length == 0 ? "单元格" : label),
                    $"旧 R{a + 1}C{column.Old + 1} → 新 R{b + 1}C{column.New + 1}" +
                    (mergeChanged ? " | 合并范围 " + (before.Merge.Length == 0 ? "无" : before.Merge) +
                        " → " + (after.Merge.Length == 0 ? "无" : after.Merge) : ""), aspect, b, column.New);
                row.OldValue = before.Describe();
                row.NewValue = after.Describe();
                row.OldSources = Ref(old.Handle, a, column.Old);
                row.NewSources = Ref(current.Handle, b, column.New);
                result.Add(row);
            }
        }

        private static void ReportUnpairedColumns(EntitySnapshot old, EntitySnapshot current, int oldHeader, int newHeader,
            List<(int Old,int New)> columns, List<DiffItem> result)
        {
            var oldMapped = new HashSet<int>(columns.Select(pair => pair.Old));
            var newMapped = new HashSet<int>(columns.Select(pair => pair.New));
            for (int i = 0; i < old.Table.Columns; i++)
                if (!oldMapped.Contains(i))
                {
                    string header = oldHeader < 0 ? "" : NormalizedHeader(old.Table.Cells[oldHeader][i].Text);
                    bool ambiguous = header.Length > 0 && newHeader >= 0 &&
                        current.Table.Cells[newHeader].Any(cell => NormalizedHeader(cell.Text) == header);
                    var row = Row(old, current, ambiguous ? "Pending" : "Removed", ambiguous ? "旧列配对待复核" : "表格列移除",
                        "旧 C" + (i + 1), DiffAspect.TableStructure);
                    row.OldSources = old.Handle + ":C" + (i + 1);
                    if (oldHeader >= 0) row.OldValue = old.Table.Cells[oldHeader][i].Text;
                    result.Add(row);
                }
            for (int i = 0; i < current.Table.Columns; i++)
                if (!newMapped.Contains(i))
                {
                    string header = newHeader < 0 ? "" : NormalizedHeader(current.Table.Cells[newHeader][i].Text);
                    bool ambiguous = header.Length > 0 && oldHeader >= 0 &&
                        old.Table.Cells[oldHeader].Any(cell => NormalizedHeader(cell.Text) == header);
                    var row = Row(old, current, ambiguous ? "Pending" : "Added", ambiguous ? "新列配对待复核" : "表格列新增",
                        "新 C" + (i + 1), DiffAspect.TableStructure, newHeader, i);
                    row.NewSources = current.Handle + ":C" + (i + 1);
                    if (newHeader >= 0) row.NewValue = current.Table.Cells[newHeader][i].Text;
                    result.Add(row);
                }
        }

        private static void AddOrRemoveRow(EntitySnapshot old, EntitySnapshot current, int oldRow, int newRow,
            string key, List<DiffItem> result)
        {
            bool added = newRow >= 0;
            var row = Row(old, current, added ? "Added" : "Removed",
                (added ? "表格行新增" : "表格行删除") + (key.Length == 0 ? "" : " | " + key),
                added ? "新 R" + (newRow + 1) : "旧 R" + (oldRow + 1), DiffAspect.TableStructure, newRow);
            row.OldSources = added ? old.Handle : Ref(old.Handle, oldRow);
            row.NewSources = added ? Ref(current.Handle, newRow) : current.Handle;
            string data = string.Join(" | ", (added ? current.Table.Cells[newRow] : old.Table.Cells[oldRow])
                .Select(cell => cell.Describe()));
            if (added) row.NewValue = data;
            else row.OldValue = data;
            result.Add(row);
        }

        private static string Ref(string handle, int row, int column = -1) =>
            handle + ":R" + (row + 1) + (column < 0 ? "" : "C" + (column + 1));

        private static DiffItem Row(EntitySnapshot old, EntitySnapshot current, string type, string summary, string detail,
            DiffAspect aspect, int rowIndex = -1, int column = -1)
        {
            DiffItem row = DiffEngine.BuildDiffItem(current);
            row.IsRegion = true;
            row.ExistsInNew = type != "Removed";
            row.ChangeType = type;
            row.Kind = "TABLE";
            row.Summary = summary;
            row.Remark = detail;
            row.Aspects = aspect;
            row.OldSources = old.Handle;
            row.NewSources = current.Handle;
            if (rowIndex >= 0)
            {
                Extents3d? bounds = null;
                var cells = current.Table.Cells[rowIndex];
                foreach (TableCellValue cell in column < 0 ? cells : new[] { cells[column] })
                {
                    if (!cell.Bounds.HasValue) continue;
                    if (!bounds.HasValue) bounds = cell.Bounds;
                    else
                    {
                        Extents3d joined = bounds.Value;
                        joined.AddExtents(cell.Bounds.Value);
                        bounds = joined;
                    }
                }
                if (bounds.HasValue)
                {
                    row.MinX = bounds.Value.MinPoint.X;
                    row.MinY = bounds.Value.MinPoint.Y;
                    row.MaxX = bounds.Value.MaxPoint.X;
                    row.MaxY = bounds.Value.MaxPoint.Y;
                }
            }
            return row;
        }
    }
}
