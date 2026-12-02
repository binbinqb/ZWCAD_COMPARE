#if FRAME_SCOPE_TEST
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DxfDiffPlugin;
using SmartCad.Coverage;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;
using ZwSoft.ZwCAD.Runtime;
using ZwSoft.ZwCAD.ApplicationServices;

[assembly: CommandClass(typeof(FrameScopeChecks))]

public static class FrameScopeChecks
{
    private static EntitySnapshot Item(string handle, string kind, double x, double y, double right, double top, string text = null)
    {
        return new EntitySnapshot
        {
            Handle = handle, Kind = kind, Layer = "0", X = x, Y = y,
            Extents = new Extents3d(new Point3d(x, y, 0), new Point3d(right, top, 0)),
            IsRectangularOutline = kind == "LWPOLYLINE", IsText = text != null,
            TextValue = text, RawText = text, Shape = kind,
            Signature = text ?? kind, MatchKey = text ?? kind
        };
    }

    private static List<EntitySnapshot> Drawing(bool updated, bool multiple)
    {
        var items = new List<EntitySnapshot>();
        for (int page = 0; page < (multiple ? 2 : 1); page++)
        {
            double x = (multiple && updated ? 1 - page : page) * 150;
            items.Add(Item("frame" + page, "LWPOLYLINE", x, 0, x + 100, 80));
            items.Add(Item("size" + page, "TEXT", x + 70, 10, x + 75, 11, "SIZE:A3"));
            items.Add(Item("number" + page, "TEXT", x + 70, 14, x + 75, 15, "Drawing No.:" + page));
            items.Add(Item("label" + page, "TEXT", x + 20, 20, x + 25, 21, "Content " + page));
        }
        items.Add(Item(updated ? "added" : "removed", "TEXT", updated ? 350 : 310, 32,
            updated ? 355 : 315, 33, updated ? "Added outside" : "Removed outside"));
        items.Add(Item("changed", "TEXT", 320, 40, 325, 41, updated ? "New text" : "Old text"));
        items.Add(Item("fixed", "TEXT", 320, 50, 325, 51, "Fixed outside"));
        items.Add(Item("cross", "TEXT", 98, 30, 104, 31, updated ? "Cross new" : "Cross old"));
        return items;
    }

    [CommandMethod("DXFTESTFRAMESCOPE")]
    public static void Run()
    {
        bool success = true;
        foreach (bool multiple in new[] { false, true })
        {
            var before = Drawing(false, multiple);
            var after = Drawing(true, multiple);
            int frameCount = multiple ? 2 : 1;
            if (DrawingFrame.FindIndependent(before, CancellationToken.None).Count != frameCount ||
                DrawingFrame.FindIndependent(after, CancellationToken.None).Count != frameCount)
                throw new InvalidOperationException("Test input failed frame recognition.");

            var result = DrawingComparison.Analyze(before, after, CancellationToken.None).Result(CancellationToken.None);
            var rows = result.Items.Where(item => item.ScopeName == "图框外").ToList();
            bool passed = rows.Count == 4 && rows.Count(item => item.ChangeType == "Added" && item.NewValue == "Added outside") == 1
                && rows.Count(item => item.ChangeType == "Removed" && item.OldValue == "Removed outside") == 1
                && rows.Count(item => item.ChangeType == "Changed") == 2
                && rows.Any(item => item.OldValue == "Cross old" && item.NewValue == "Cross new")
                && result.Items.Count(item => item.OldValue == "Cross old" || item.NewValue == "Cross new") == 1;
            Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("\n" + "{0} frame outside comparison: {1} ({2} rows)", frameCount, passed ? "PASS" : "FAIL", rows.Count);
            success &= passed;
        }
        if (!success) throw new InvalidOperationException("Frame scope regression check failed.");
    }
}
#endif
