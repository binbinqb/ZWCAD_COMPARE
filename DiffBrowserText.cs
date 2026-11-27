using System;
using System.Collections.Generic;

namespace DxfDiffPlugin
{
    internal static class DiffBrowserText
    {
        private static readonly Dictionary<string, string> Changes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Added"] = "新增", ["Changed"] = "修改", ["Removed"] = "删除", ["Moved"] = "移动",
            ["AI Suggested"] = "智能建议", ["Pending"] = "待复核",
            ["Coverage added"] = "覆盖新增", ["Coverage missing"] = "覆盖缺失",
            ["Multiplicity changed"] = "重叠数量变化", ["Representation changed"] = "表达变化"
        };

        private static readonly Dictionary<string, string> Kinds = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["LINE"] = "直线", ["POLYLINE"] = "多段线", ["LWPOLYLINE"] = "轻量多段线",
            ["DBTEXT"] = "单行文字", ["MTEXT"] = "多行文字", ["CIRCLE"] = "圆", ["ARC"] = "圆弧",
            ["INSERT"] = "图块实例", ["BLOCK DEFINITION"] = "图块定义", ["BLOCK REPRESENTATION"] = "图块表达",
            ["ROTATEDDIMENSION"] = "旋转尺寸", ["ALIGNEDDIMENSION"] = "对齐尺寸", ["TABLE"] = "表格",
            ["DRAWING PAGE"] = "图框", ["LINE COVERAGE"] = "直线覆盖", ["ARC COVERAGE"] = "圆弧覆盖",
            ["Drawing alignment"] = "整图配准", ["Drawing transformed"] = "整图变换", ["Drawing moved"] = "整图移动",
            ["Frame moved"] = "图框移动", ["Region moved"] = "区域移动"
        };

        private static readonly (string Source, string Target)[] DetailLabels =
        {
            ("Possible OLD handles: ", "旧图候选句柄："),
            ("OLD candidate for a pending NEW entity", "旧图候选对象，新图配对待复核"),
            ("OLD 块路径 → NEW 图元", "旧图块路径 → 新图图元"),
            ("NEW 块路径 → OLD 图元", "新图块路径 → 旧图图元"),
            ("Outer frame aligned at lower-left corner", "以外框左下角对齐"),
            ("Drawing-wide alignment", "整图对齐"), ("After drawing alignment", "整图对齐后"),
            ("Matched entities: ", "匹配图元："), ("Line length: ", "线长："),
            ("Additional move ", "额外位移 "), ("Region move ", "区域位移 "),
            ("Added entity", "新增图元"), ("Removed entity", "删除图元"),
            ("Added text", "新增文字"), ("Removed text", "删除文字"), ("Changed text", "文字变化"),
            ("OLD handle ", "旧图句柄 "), ("OLD 实例 ", "旧图实例 "), ("NEW 实例 ", "新图实例 "),
            ("OLD ", "旧图 "), ("NEW ", "新图 "), ("AI: ", "智能建议：")
        };

        internal static string Change(string value) => Label(value, Changes);
        internal static string Kind(string value) => Label(value, Kinds);

        internal static string Summary(DiffItem item)
        {
            string value = item.Summary ?? "";
            if (value.Equals(item.Kind, StringComparison.Ordinal)) return Kind(item.Kind);
            if (item.Kind == "LINE" && value.StartsWith("Line ", StringComparison.Ordinal)) return "直线 " + value.Substring(5);
            if (item.Kind == "ARC" && value.StartsWith("ARC ", StringComparison.Ordinal)) return "圆弧 " + value.Substring(4);
            if (item.Kind == "CIRCLE" && value.StartsWith("CIRCLE ", StringComparison.Ordinal)) return "圆 " + value.Substring(7);
            if (item.Kind == "DBTEXT" && value.StartsWith("DBTEXT ", StringComparison.Ordinal)) return "单行文字 " + value.Substring(7);
            if (item.Kind == "MTEXT" && value.StartsWith("MTEXT ", StringComparison.Ordinal)) return "多行文字 " + value.Substring(6);
            if ((item.Kind == "POLYLINE" || item.Kind == "LWPOLYLINE")
                && value.StartsWith("Polyline vertices=", StringComparison.Ordinal))
                return "多段线顶点数 " + value.Substring("Polyline vertices=".Length)
                    .Replace(" closed=True", "（闭合）").Replace(" closed=False", "（开放）");
            return value;
        }

        internal static string Detail(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            string[] lines = value.Replace("\r\n", "\n").Split('\n');
            for (int index = 0; index < lines.Length; index++)
            {
                string line = lines[index];
                if (line.StartsWith("文字内容:", StringComparison.Ordinal) || line.StartsWith("AI: ", StringComparison.Ordinal))
                {
                    lines[index] = Prefix(line);
                    continue;
                }
                string[] parts = line.Split(new[] { " | " }, StringSplitOptions.None);
                for (int part = 0; part < parts.Length; part++)
                {
                    string current = parts[part];
                    parts[part] = Prefix(current);
                    if (current.StartsWith("文字内容:", StringComparison.Ordinal) || current.StartsWith("AI: ", StringComparison.Ordinal))
                        break;
                }
                lines[index] = string.Join(" | ", parts);
            }
            return string.Join(Environment.NewLine, lines);
        }

        private static string Prefix(string value)
        {
            foreach (var label in DetailLabels)
                if (value.StartsWith(label.Source, StringComparison.Ordinal))
                    return label.Target + value.Substring(label.Source.Length);
            return value;
        }

        private static string Label(string value, Dictionary<string, string> labels) =>
            value != null && labels.TryGetValue(value, out string result) ? result : value;
    }
}
