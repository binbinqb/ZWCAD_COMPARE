using System;
using System.Collections.Generic;
using System.IO;
using System.Globalization;
using System.Threading;
using SmartCad.Coverage;
using Pairing = SmartCad.Coverage.FramePairing<SmartCad.Coverage.SourceEntity>;

internal static class Program
{
    public static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "--self-test")
            return CoverageChecks.Run();
        if (args.Length > 0 && args[0] == "--project-old")
            return ProjectOld(args);
        if (args.Length > 0 && args[0] == "--inspect-raw")
            return InspectRaw(args);
        if (args.Length < 1 || args.Length > 2)
        {
            Console.Error.WriteLine("Usage: CoverageReplay <snapshot.json> [result.json]");
            Console.Error.WriteLine("       CoverageReplay --inspect-raw <raw-snapshot.json>");
            return 2;
        }

        try
        {
            CoverageSnapshot snapshot;
            using (Stream source = File.OpenRead(args[0]))
                snapshot = CoverageSnapshot.Read(source);
            if (args.Length == 2 &&
                string.Equals(Path.GetFullPath(args[0]), Path.GetFullPath(args[1]), StringComparison.OrdinalIgnoreCase))
                throw new IOException("Output must differ from the input snapshot.");
            CoverageResult result = DrawingCoverage.Compare(snapshot, CancellationToken.None);
            using Stream output = args.Length == 2 ? File.Create(args[1]) : Console.OpenStandardOutput();
            CoverageSnapshot.Write(output, result);
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int ProjectOld(string[] args)
    {
        if (args.Length != 7)
        {
            Console.Error.WriteLine("Usage: CoverageReplay --project-old pair.json angle-degrees scale dx dy dz");
            return 2;
        }

        var values = new double[5];
        for (int i = 0; i < values.Length; i++)
        {
            if (!double.TryParse(args[i + 2], NumberStyles.Float, CultureInfo.InvariantCulture, out values[i])
                || double.IsNaN(values[i]) || double.IsInfinity(values[i]))
            {
                Console.Error.WriteLine("Transform parameters must be finite numbers.");
                return 2;
            }
        }
        if (values[1] <= 0)
        {
            Console.Error.WriteLine("Scale must be positive.");
            return 2;
        }
        try
        {
            using var stream = File.OpenRead(args[1]);
            var snapshot = RawComparisonSnapshot.Read(stream);
            var transform = new CoordinateTransform((values[0] % 360) * (Math.PI / 180),
                values[1], values[2], values[3], values[4]);
            Console.WriteLine("OLD projected entity base points (explicit transform)");
            foreach (var entity in snapshot.Old.Entities)
            {
                var p = entity.BasePoint;
                var projected = transform.Point(p[0], p[1], p[2]);
                Console.WriteLine(FormattableString.Invariant(
                    $"{entity.Handle} {entity.Kind} ({projected.X:R},{projected.Y:R},{projected.Z:R})"));
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int InspectRaw(string[] args)
    {
        if (args.Length != 2)
        {
            Console.Error.WriteLine("Usage: CoverageReplay --inspect-raw <raw-snapshot.json>");
            return 2;
        }

        try
        {
            using var stream = File.OpenRead(args[1]);
            var snapshot = RawComparisonSnapshot.Read(stream);
            Console.WriteLine($"{snapshot.Format} v{snapshot.SchemaVersion}, registration requested: {snapshot.RegistrationMode}");
            var candidatesForDrawing = RegistrationCandidates.Find(snapshot.Old.Entities, snapshot.New.Entities, CancellationToken.None);
            foreach (var candidate in candidatesForDrawing)
            {
                var t = candidate.Transform;
                bool unitsAgree = TolerancePolicy.TryUnitRatio(snapshot.Old.Units, snapshot.New.Units, out double ratio)
                    && Math.Abs(t.Scale / ratio - 1) <= 1e-6;
                Console.WriteLine(FormattableString.Invariant(
                    $"Rotation/scale candidate: angle={t.Angle * 180 / Math.PI:R} scale={t.Scale:R} offset=({t.X:R},{t.Y:R},{t.Z:R}) votes={candidate.Count} units-agree={unitsAgree}"));
            }
            var oldPages = DescribeDrawing("OLD", snapshot.Old);
            var newPages = DescribeDrawing("NEW", snapshot.New);
            var token = CancellationToken.None;
            if (oldPages.Count > 0 && newPages.Count > 0 && Math.Max(oldPages.Count, newPages.Count) > 1)
            {
                var candidates = Pairing.FindCandidates(oldPages, newPages, token);
                foreach (var pair in Pairing.MutualMatches(newPages, candidates, token))
                {
                    Console.WriteLine($"OLD frame {pair.Old.Number} -> NEW frame {pair.New.Number}, shared features={pair.Common}");
                    var stable = Pairing.StableFramePair(pair.Old, pair.New);
                    if (stable.HasValue)
                        Console.WriteLine(FormattableString.Invariant(
                            $"  frame-origin offset candidate: ({pair.New.Frame.Left - pair.Old.Frame.Left:R},{pair.New.Frame.Bottom - pair.Old.Frame.Bottom:R},{pair.New.Frame.Z - pair.Old.Frame.Z:R})"));
                }
            }
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static List<Pairing.Page> DescribeDrawing(string side, RawDrawingSnapshot drawing)
    {
        Console.WriteLine($"{side} [{drawing.Space}] units={drawing.Units}, captured={drawing.Entities.Count}");
        Console.WriteLine(drawing.Extraction.Describe(side));
        var token = CancellationToken.None;
        var frames = DrawingFrame.FindIndependent(drawing.Entities, token);
        var pages = Pairing.Assign(drawing.Entities, frames, token, out var outside);
        Console.WriteLine($"{side} frames={pages.Count}, outside-or-unassigned={outside.Count}");
        foreach (var page in pages)
        {
            var frame = page.Frame;
            Console.WriteLine(FormattableString.Invariant(
                $"  frame {page.Number}: ({frame.Left:R},{frame.Bottom:R})–({frame.Right:R},{frame.Top:R}), sheet={page.SheetSize ?? "unknown"}, objects={page.Items.Count}"));
        }
        return pages;
    }
}
