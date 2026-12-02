#if PROPERTY_COMPARE_TEST
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using DxfDiffPlugin;
using ZwSoft.ZwCAD.ApplicationServices;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;
using ZwSoft.ZwCAD.Runtime;

[assembly: CommandClass(typeof(PropertyComparisonChecks))]

public static class PropertyComparisonChecks
{
    [CommandMethod("DXFTESTPROPERTIES")]
    public static void Run()
    {
        var before = new List<EntitySnapshot>();
        var after = new List<EntitySnapshot>();
        foreach (string kind in new[] { "LINE", "ARC", "CIRCLE" })
        {
            string handle = (before.Count + 1).ToString();
            before.Add(Item(kind, handle, before.Count * 40, "Base", "ByLayer"));
            after.Add(Item(kind, handle, after.Count * 40, kind == "LINE" ? "Relocated" : "Base", "ACI 1"));
        }

        var rows = AlignedDiff.Analyze(before, after, CancellationToken.None,
            new RegistrationOptions(true)).Result(CancellationToken.None).Items;
        if (rows.Count != 3 || rows.Any(row => row.ChangeType != "Changed"
            || row.Aspects != DiffAspect.Properties || row.OldSources != row.NewSources
            || !row.Remark.Contains("原始颜色: ByLayer → ACI 1"))
            || !rows.Single(row => row.Kind == "LINE").Remark.Contains("图层: Base → Relocated"))
            throw new InvalidOperationException("Property-only LINE/ARC/CIRCLE regression failed.");
        Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("Property-only LINE/ARC/CIRCLE checks passed.");
    }

    [CommandMethod("DXFTESTTOLERANCE")]
    public static void CheckTolerance()
    {
        var previous = Item("LINE", "1", 0, "Base", "ByLayer");
        var current = Item("LINE", "2", 0, "Base", "ByLayer");
        previous.LineDx = 10.00049;
        current.LineDx = 10.00051;
        previous.Shape = DiffEngine.FormatPoint(previous.LineDx, 0, 0);
        current.Shape = DiffEngine.FormatPoint(current.LineDx, 0, 0);
        var before = new List<EntitySnapshot> { previous };
        var after = new List<EntitySnapshot> { current };
        var options = new RegistrationOptions(true);
        if (previous.Shape == current.Shape || AlignedDiff.Analyze(before, after, CancellationToken.None, options)
            .Result(CancellationToken.None).Items.Count != 0)
            throw new InvalidOperationException("In-tolerance line across signature buckets was not matched.");
        current.LineDx = 10.002;
        if (AlignedDiff.Analyze(before, after, CancellationToken.None, options)
            .Result(CancellationToken.None).Items.Count == 0)
            throw new InvalidOperationException("Out-of-tolerance line was silently matched.");
        Application.DocumentManager.MdiActiveDocument.Editor.WriteMessage("Geometry tolerance integration checks passed.");
    }

    private static EntitySnapshot Item(string kind, string handle, double x, string layer, string color) =>
        new EntitySnapshot
        {
            Kind = kind, Layer = layer, Handle = handle, Shape = kind, X = x,
            Signature = kind, MatchKey = kind, LineDx = kind == "LINE" ? 10 : 0,
            Radius = kind == "LINE" ? 0 : 5, Sweep = kind == "ARC" ? Math.PI : Math.PI * 2,
            Extents = new Extents3d(new Point3d(x, 0, 0), new Point3d(x + 10, 10, 0)),
            Properties = new Dictionary<string, string> { ["图层"] = layer, ["原始颜色"] = color }
        };
}
#endif
