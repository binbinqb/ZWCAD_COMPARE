using System;
using System.Globalization;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    internal sealed class LinearDimensionData
    {
        internal double EndX, EndY, EndZ;
        internal double TextX, TextY, TextZ;
        internal double Axis;
        internal double LineOffset;
        internal bool DefaultTextPosition;
        internal double? Measurement;
        internal double? NativeMeasurement;
        internal string Override;
        internal string DisplayText;
        internal string StyleName;
        internal string Format;
        internal string Tolerance;

        internal bool HasLiteralOverride => Override.Length != 0 && Override.IndexOf("<>", StringComparison.Ordinal) < 0;

        internal string DescribeValue()
        {
            string value = NativeMeasurement.HasValue ? Number(NativeMeasurement.Value) : "未知";
            string display = HasLiteralOverride
                ? (string.IsNullOrWhiteSpace(Override) ? "隐藏文字" : MTextContent.Parse(Override, out _))
                : DisplayText ?? "自动生成";
            return "实测 " + value + " | 显示 " + display;
        }

        internal LinearDimensionData Project(Func<double, double, double, (double X, double Y, double Z)> project,
            double angle, double scale)
        {
            var result = (LinearDimensionData)MemberwiseClone();
            (result.EndX, result.EndY, result.EndZ) = project(EndX, EndY, EndZ);
            (result.TextX, result.TextY, result.TextZ) = project(TextX, TextY, TextZ);
            double axis = DrawingSimilarity.PositiveAngle(Axis + angle);
            result.Axis = axis >= Math.PI ? axis - Math.PI : axis;
            result.LineOffset *= axis >= Math.PI ? -scale : scale;
            result.Measurement *= scale;
            return result;
        }

        internal static void Read(EntitySnapshot item, Dimension dimension, Transaction tr)
        {
            var data = new LinearDimensionData
            {
                Override = dimension.DimensionText ?? "",
                StyleName = ""
            };
            item.Dimension = data;
            Point3d first, second, line;
            if (dimension is RotatedDimension rotated)
            {
                first = rotated.XLine1Point;
                second = rotated.XLine2Point;
                line = rotated.DimLinePoint;
                data.Axis = rotated.Rotation;
            }
            else
            {
                var aligned = (AlignedDimension)dimension;
                first = aligned.XLine1Point;
                second = aligned.XLine2Point;
                line = aligned.DimLinePoint;
                data.Axis = Math.Atan2(second.Y - first.Y, second.X - first.X);
            }
            if (first.X > second.X || first.X == second.X && first.Y > second.Y)
                (first, second) = (second, first);
            // Use an unoriented dimension-line axis so swapping the defining points preserves the same annotation.
            double normalized = DrawingSimilarity.PositiveAngle(data.Axis);
            data.Axis = normalized >= Math.PI ? normalized - Math.PI : normalized;
            data.LineOffset = -(line.X - first.X) * Math.Sin(data.Axis) + (line.Y - first.Y) * Math.Cos(data.Axis);

            item.X = first.X;
            item.Y = first.Y;
            item.Z = first.Z;
            data.EndX = second.X;
            data.EndY = second.Y;
            data.EndZ = second.Z;
            item.Shape = "LINEAR DIMENSION";
            Point3d text = dimension.TextPosition;
            data.TextX = text.X;
            data.TextY = text.Y;
            data.TextZ = text.Z;
            data.DefaultTextPosition = dimension.UsingDefaultTextPosition;
            try
            {
                double measurement = dimension.Measurement;
                if (!double.IsNaN(measurement) && !double.IsInfinity(measurement) && measurement >= 0)
                    data.NativeMeasurement = data.Measurement = measurement;
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
            }

            if (!dimension.DimensionStyle.IsNull
                && tr.GetObject(dimension.DimensionStyle, OpenMode.ForRead) is DimStyleTableRecord style)
                data.StyleName = style.Name;
            data.Format = FormattableString.Invariant(
                $"单位格式 {dimension.Dimlunit}，显示精度 {dimension.Dimdec}，单位因子 {dimension.Dimlfac:R}，前后缀「{dimension.Dimpost}」，零抑制 {dimension.Dimzin}，字高 {dimension.Dimtxt:R}，样式比例 {dimension.Dimscale:R}");
            data.Tolerance = dimension.Dimtol || dimension.Dimlim
                ? FormattableString.Invariant($"{(dimension.Dimlim ? "极限" : "公差")} +{dimension.Dimtp:R}/-{dimension.Dimtm:R}，精度 {dimension.Dimtdec}")
                : "关闭";
            data.DisplayText = ReadCachedText(dimension, tr);
            item.Signature = item.Kind + "|" + item.Layer + "|" + DiffEngine.FormatPoint(item.X,item.Y,item.Z) + "|" +
                DiffEngine.FormatPoint(data.EndX,data.EndY,data.EndZ);
            item.Summary = data.DescribeValue();
        }

        private static string ReadCachedText(Dimension dimension, Transaction tr)
        {
            try
            {
                ObjectId id = dimension.DimBlockId;
                if (id.IsNull) return null;
                var block = tr.GetObject(id, OpenMode.ForRead) as BlockTableRecord;
                if (block == null) return null;
                foreach (ObjectId member in block)
                    if (tr.GetObject(member, OpenMode.ForRead) is MText text)
                        return MTextContent.Parse(text.Contents, out _);
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
            }
            return null;
        }

        internal static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
    }
}
