using System;
using System.Threading;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    internal sealed class NativeTableData
    {
        private const int MaxCells = 30_000;
        internal int Rows;
        internal int Columns;
        internal TableCellValue[][] Cells;
        internal string Issue;

        internal static void Read(EntitySnapshot item, Table table, CancellationToken token)
        {
            Point3d origin = table.Position;
            item.X = origin.X;
            item.Y = origin.Y;
            item.Z = origin.Z;
            item.Kind = "TABLE";
            item.Shape = "TABLE";
            item.Signature = "TABLE|" + item.Layer + "|" + DiffEngine.FormatPoint(item.X, item.Y, item.Z);
            var data = new NativeTableData();
            item.Table = data;
            try
            {
                data.Rows = table.Rows.Count;
                data.Columns = table.Columns.Count;
                item.Summary = $"原生表格 {data.Rows} 行 × {data.Columns} 列";
                if ((long)data.Rows * data.Columns > MaxCells)
                {
                    data.Issue = "表格超过读取预算（30,000 单元格）";
                    return;
                }
                var cells = new TableCellValue[data.Rows][];
                for (int i = 0; i < data.Rows; i++)
                {
                    token.ThrowIfCancellationRequested();
                    cells[i] = new TableCellValue[data.Columns];
                    for (int j = 0; j < data.Columns; j++)
                    {
                        Cell source = table.Cells[i, j];
                        var cell = new TableCellValue { Text = source.TextString ?? "" };
                        if (source.IsMerged == true)
                        {
                            CellRange merge = source.GetMergeRange();
                            if (merge.BottomRow > merge.TopRow || merge.RightColumn > merge.LeftColumn)
                                cell.Merge = $"{merge.BottomRow - merge.TopRow + 1}×{merge.RightColumn - merge.LeftColumn + 1} " +
                                    $"({i - merge.TopRow},{j - merge.LeftColumn})";
                        }
                        try
                        {
                            using (var points = new Point3dCollection())
                            {
                                table.GetCellExtents(i, j, true, points);
                                if (points.Count > 0)
                                {
                                    var bounds = new Extents3d(points[0], points[0]);
                                    foreach (Point3d point in points) bounds.AddPoint(point);
                                    cell.Bounds = bounds;
                                }
                            }
                        }
                        catch (ZwSoft.ZwCAD.Runtime.Exception)
                        {
                            // Some ZWCAD drawings have text but no usable cached table geometry.
                        }
                        cells[i][j] = cell;
                    }
                }
                data.Cells = cells;
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
                data.Issue = "表格单元格读取失败";
            }
        }
    }

    internal sealed class TableCellValue
    {
        internal string Text;
        internal string Merge = "";
        internal Extents3d? Bounds;

        internal bool EqualsValue(TableCellValue other) =>
            string.Equals(Text, other.Text, StringComparison.Ordinal)
            && string.Equals(Merge, other.Merge, StringComparison.Ordinal);

        internal string Describe() => Text;
    }
}
