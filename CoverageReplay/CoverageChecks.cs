using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using SmartCad.Coverage;

internal static class CoverageChecks
{
    internal static int Run()
    {
        try
        {
            CheckExtractionCoverage();
            CheckEntityProperties();
            CheckTolerancePolicy();
            CheckRawComparisonSnapshot();
            CheckCoordinateTransform();
            CheckRegistrationCandidates();
            CheckOfflineFrames();
            var result = Compare(Segment(0, 100, edit: true),
                Segment(0, 30, next: true, edit: true),
                Segment(30, 60, 1, true), Segment(60, 100, 2, true));
            Assert(result.Changes.Single().Kind == "Representation changed" && result.CoveredNew.Count == 3,
                "Split retaining the original handle");

            result = Compare(Segment(0, 100), Segment(0, 40, next: true), Segment(50, 100, 1, true));
            var gap = result.Changes.Single();
            Assert(gap.Kind == "Coverage missing" && gap.X1 == 40 && gap.X2 == 50,
                "Gap limits");

            result = Compare(Segment(0, 100, unmatched: false), Segment(100, 0, 1),
                Segment(0, 100, next: true, unmatched: false));
            Assert(result.Changes.Single().Kind == "Multiplicity changed" &&
                result.Changes[0].OldCopies == 2 && result.Changes[0].NewCopies == 1 &&
                result.CoveredOld.SequenceEqual(new[] { 1 }), "Remove overlapping duplicate");

            result = Compare(Segment(0, 100, edit: true), Segment(0, 92, next: true, edit: true));
            Assert(result.Changes.Count == 0, "Retain a paired line-length edit");

            result = Compare(Segment(0, 100), Segment(0, 40, next: true, y: 0.01), Segment(40, 100, 1, true, y: 0.01));
            Assert(result.Changes.Count == 0, "Keep parallel lines apart");
            result = Compare(Segment(0, 100), Segment(0, 100, next: true, style: "other"));
            Assert(result.Changes.Count == 0, "Keep different styles apart");
            result = Compare(Segment(0, 100), Segment(100, 200, next: true));
            Assert(result.Changes.Count == 0, "Touching is not overlapping");
            result = Compare(Segment(0, 100), Segment(0, 40, next: true), Segment(40.001, 100, 1, true));
            Assert(result.Changes.Single().Kind == "Representation changed", "Tolerance inside");
            result = Compare(Segment(0, 100), Segment(0, 40, next: true), Segment(40.003, 100, 1, true));
            Assert(result.Changes.Single().Kind == "Coverage missing", "Tolerance outside");

            var snapshot = new CoverageSnapshot { Segments = { Segment(0, 100), Segment(0, 50, next: true) } };
            using var stream = new MemoryStream();
            CoverageSnapshot.Write(stream, snapshot);
            stream.Position = 0;
            var replay = CoverageSnapshot.Read(stream);
            Assert(Encode(LinearCoverage.Compare(snapshot, CancellationToken.None))
                .SequenceEqual(Encode(LinearCoverage.Compare(replay, CancellationToken.None))),
                "Deterministic JSON replay");
            CheckCircular();
            var oldPage = Segment(0, 100);
            var newPage = Segment(0, 100, next: true);
            oldPage.PageScope = "page A";
            newPage.PageScope = "page B";
            Assert(Compare(oldPage, newPage).Changes.Count == 0, "Do not match coverage across page scopes");
            Console.WriteLine("11 line coverage/replay checks and 7 circular coverage checks passed.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static void CheckRegistrationCandidates()
    {
        SourceEntity Line(string handle, double x, double y, double dx, double dy) =>
            new SourceEntity { Handle = handle, Kind = "LINE", Layer = "0",
                BasePoint = new[] { x, y, 0.0 }, Direction = new[] { dx, dy, 0.0 } };
        var before = new[] { Line("1", 0, 0, 4, 0), Line("2", 5, 1, 3, 0) };
        var after = new[] { Line("1", 10, 20, 0, 8), Line("2", 8, 30, 0, 6) };
        var candidates = RegistrationCandidates.Find(before, after, CancellationToken.None).ToArray();
        Assert(candidates.Any(candidate => candidate.Count == 2
            && Math.Abs(candidate.Transform.Angle - Math.PI / 2) < 1e-12
            && candidate.Transform.Scale == 2 && candidate.Transform.X == 10 && candidate.Transform.Y == 20),
            "Two independent line anchors vote for the known similarity");
        Assert(!RegistrationCandidates.Find(before.Take(1).ToArray(), after.Take(1).ToArray(), CancellationToken.None).Any(),
            "One line does not meet the vote threshold");
        Assert(!RegistrationCandidates.Find(before, before, CancellationToken.None).Any(),
            "Identical input does not produce a scale or rotation candidate");
        Console.WriteLine("3 registration candidate checks passed.");
    }

    private static void CheckCoordinateTransform()
    {
        var transform = new CoordinateTransform(Math.PI / 2, 2, 10, 20, 30);
        var point = transform.Point(2, 3, 4);
        Assert(Math.Abs(point.X - 4) < 1e-12 && Math.Abs(point.Y - 24) < 1e-12 && point.Z == 38,
            "A point receives rotation, scale and translation");
        var vector = transform.Vector(2, 3, 4);
        Assert(Math.Abs(vector.X + 6) < 1e-12 && Math.Abs(vector.Y - 4) < 1e-12 && vector.Z == 8,
            "A direction receives rotation and scale");
        var anchored = CoordinateTransform.FromAnchors(Math.PI / 2, 2, 2, 3, 4, 4, 24, 38);
        Assert(Math.Abs(anchored.X - 10) < 1e-12 && Math.Abs(anchored.Y - 20) < 1e-12 && anchored.Z == 30,
            "Anchors recover the translation");
        Console.WriteLine("3 coordinate transform checks passed.");
    }

    private static void CheckOfflineFrames()
    {
        SourceEntity Entity(string handle, string kind, double left, double bottom, double right, double top) =>
            new SourceEntity
            {
                Handle = handle, Kind = kind, BasePoint = new[] { left, bottom, 0.0 },
                Bounds = new[] { left, bottom, 0.0, right, top, 0.0 }
            };
        var objects = new List<SourceEntity>();
        for (int page = 0; page < 2; page++)
        {
            double x = 150 * page;
            var outline = Entity("frame" + page, "LWPOLYLINE", x, 0, x + 100, 80);
            outline.IsRectangularOutline = true;
            objects.Add(outline);
            var label = Entity("label" + page, "TEXT", x + 70, 10, x + 76, 11);
            if (page == 0) label.VisibleText = "图幅：A3";
            else label.EmbeddedLabels = new List<FrameLabel>
            {
                new FrameLabel { Text = "SIZE:A4", Bounds = label.Bounds }
            };
            objects.Add(label);
            objects.Add(Entity("line" + page, "LINE", x + 40, 20, x + 55, 20));
            objects.Add(Entity("body" + page, "TEXT", x + 30, 40, x + 35, 41));
        }
        objects.Add(Entity("cross", "TEXT", 98, 30, 105, 31));
        objects.Add(Entity("outside", "LINE", 310, 35, 315, 35));

        using var stream = new MemoryStream();
        CoverageSnapshot.Write(stream, new RawComparisonSnapshot
        {
            Old = new RawDrawingSnapshot { Entities = objects, Extraction = new ExtractionCoverage { Total = objects.Count } },
            New = new RawDrawingSnapshot { Extraction = new ExtractionCoverage() }
        });
        stream.Position = 0;
        objects = RawComparisonSnapshot.Read(stream).Old.Entities;
        var frames = DrawingFrame.FindIndependent(objects, CancellationToken.None);
        Assert(frames.Count == 2 && frames[0].Left == 0 && frames[1].Left == 150, "Two frames are recognized in raw coordinates");
        Assert(objects.Count(item => DrawingFrame.FindOwner(item, frames) < 0) == 2
            && DrawingFrame.FindOwner(objects.Single(item => item.Handle == "cross"), frames) == -1,
            "Outside and cross-boundary entities are assigned to no frame");
        var sheets = frames.Select((frame, index) => frame.ReadSheetSize(
            objects.Where(item => DrawingFrame.FindOwner(item, frames) == index).ToList(),
            CancellationToken.None)).ToArray();
        Assert(sheets.SequenceEqual(new[] { "A3", "A4" }), "Direct and embedded title text both identify the sheet size");
        Assert(DrawingFrame.FindIndependent(new[] { objects[8], objects[9] }, CancellationToken.None).Count == 0,
            "Outside objects alone do not create a frame");
        var token = CancellationToken.None;
        objects.Single(item => item.Handle == "body0").VisibleText = "图号：P01";
        objects.Single(item => item.Handle == "body1").VisibleText = "Drawing No.: P02";
        var oldPages = FramePairing<SourceEntity>.Assign(objects, frames, token, out _);
        objects.Single(item => item.Handle == "body0").VisibleText = "图号：P02";
        objects.Single(item => item.Handle == "body1").VisibleText = "Drawing No.: P01";
        var newPages = FramePairing<SourceEntity>.Assign(objects, frames, token, out _);
        var candidates = FramePairing<SourceEntity>.FindCandidates(oldPages, newPages, token);
        var pairs = FramePairing<SourceEntity>.MutualMatches(newPages, candidates, token).ToArray();
        Assert(pairs.Length == 2 && pairs.All(pair => pair.Old.Number != pair.New.Number && pair.SameNumber),
            "Swapped pages pair by drawing number");
        Assert(pairs.All(pair => !FramePairing<SourceEntity>.StableFramePair(pair.Old, pair.New).HasValue),
            "Different sheet sizes do not authorize a frame-origin hint");
        foreach (var page in oldPages.Concat(newPages)) page.DrawingNumber = "DUPLICATE";
        candidates = FramePairing<SourceEntity>.FindCandidates(oldPages, newPages, token);
        Assert(!FramePairing<SourceEntity>.MutualMatches(newPages, candidates, token).Any(),
            "Tied duplicate drawing numbers remain unpaired");
        Console.WriteLine("7 offline frame and pairing checks passed.");
    }

    private static void CheckRawComparisonSnapshot()
    {
        var snapshot = new RawComparisonSnapshot
        {
            Old = new RawDrawingSnapshot { Name = "old.dwg", Units = 4, Extraction = new ExtractionCoverage { Total = 1 } },
            New = new RawDrawingSnapshot { Name = "new.dwg", Units = 1, Extraction = new ExtractionCoverage() }
        };
        snapshot.Old.Entities.Add(new SourceEntity
        {
            Handle = "2A", Kind = "LINE", Layer = "BASE",
            BasePoint = new[] { 25.4, 3.0, 0.0 }, Direction = new[] { 20.0, 0.0, 0.0 },
            Bounds = new[] { 25.4, 3.0, 0.0, 45.4, 3.0, 0.0 },
            Properties = new Dictionary<string, string> { ["原始颜色"] = "ByLayer" }
        });

        using var stream = new MemoryStream();
        CoverageSnapshot.Write(stream, snapshot);
        stream.Position = 0;
        var restored = RawComparisonSnapshot.Read(stream);
        var source = restored.Old.Entities.Single();
        Assert(source.BasePoint[0] == 25.4 && restored.Old.Units == 4 && restored.New.Units == 1,
            "Raw coordinates and per-document units round-trip without applying registration");
        Assert(source.Handle == "2A" && source.Bounds[3] == 45.4 && source.Properties["原始颜色"] == "ByLayer",
            "Bounds, handle and raw properties survive serialization");

        using var legacy = new MemoryStream();
        CoverageSnapshot.Write(legacy, new CoverageSnapshot());
        legacy.Position = 0;
        Assert(CoverageSnapshot.Read(legacy).SchemaVersion == 1, "The original coverage format remains readable");
        legacy.Position = 0;
        AssertInvalidRaw(legacy, "Coverage snapshots cannot be mistaken for raw snapshots");

        snapshot.SchemaVersion = 2;
        stream.SetLength(0);
        CoverageSnapshot.Write(stream, snapshot);
        stream.Position = 0;
        AssertInvalidRaw(stream, "Unsupported raw snapshot version is rejected");
        snapshot.SchemaVersion = 1;
        snapshot.Old.Entities[0].Bounds = new[] { 1.0 };
        stream.SetLength(0);
        CoverageSnapshot.Write(stream, snapshot);
        stream.Position = 0;
        AssertInvalidRaw(stream, "Malformed geometry coordinates are rejected");
        Console.WriteLine("6 raw snapshot checks passed.");
    }

    private static void AssertInvalidRaw(Stream stream, string message)
    {
        try
        {
            RawComparisonSnapshot.Read(stream);
        }
        catch (InvalidDataException)
        {
            return;
        }
        throw new InvalidOperationException(message);
    }

    private static void CheckTolerancePolicy()
    {
        double step = TolerancePolicy.CoordinateSignatureStep;
        double left = 10.00049, right = 10.00051;
        Assert(Math.Round(left / step) != Math.Round(right / step)
            && TolerancePolicy.SameLineVector(left, 0, 0, right, 0, 0), "Accept geometry across signature buckets");
        Assert(TolerancePolicy.WithinVector(0.002, 0, 0, TolerancePolicy.Position)
            && !TolerancePolicy.WithinVector(0.002001, 0, 0, TolerancePolicy.Position),
            "Exact boundary is inclusive; the next larger value is outside");
        Assert(!TolerancePolicy.SameLineVector(10, 0, 0, 10.0011, 0, 0), "Reject shape beyond length tolerance");
        Assert(!TolerancePolicy.SameLineVector(0, 0, 0, 0.0001, 0, 0), "A point and a short segment differ");
        Assert(!TolerancePolicy.WithinVector(double.MaxValue, 0, 0, TolerancePolicy.Position)
            && !TolerancePolicy.WithinVector(double.NaN, 0, 0, TolerancePolicy.Position), "Reject invalid or huge residuals");
        Assert(TolerancePolicy.TryUnitRatio(4, 1, out double ratio) && Math.Abs(ratio * 25.4 - 1) < 1e-12
            && !TolerancePolicy.TryUnitRatio(0, 1, out _), "Convert known millimeters to inches and leave unknown units unresolved");
        Console.WriteLine("6 tolerance policy checks passed.");
    }

    private static void CheckEntityProperties()
    {
        var before = new Dictionary<string, string>
        {
            ["原始颜色"] = "ByLayer", ["原始线型"] = "Continuous", ["原始线宽"] = "LineWeight025",
            ["可见"] = "True", ["线型比例"] = "1"
        };
        var after = new Dictionary<string, string>(before)
        {
            ["原始颜色"] = "ByBlock", ["原始线型"] = "Hidden", ["原始线宽"] = "LineWeight050", ["可见"] = "False"
        };
        string[] changes = PropertyComparer.Describe(before, after).ToArray();
        Assert(changes.Length == 4 && changes.Contains("原始颜色: ByLayer → ByBlock")
            && changes.Contains("原始线型: Continuous → Hidden")
            && changes.Contains("原始线宽: LineWeight025 → LineWeight050")
            && changes.Contains("可见: True → False"), "Property-only changes retain exact old and new values");
        Assert(!PropertyComparer.Describe(before, before).Any(), "Identical properties stay unchanged");
        after.Remove("线型比例");
        Assert(PropertyComparer.Describe(before, after).Contains("线型比例: 1 → 未知"), "An unread field stays unknown");
        Assert(!PropertyComparer.Describe(before, null).Any(), "A missing snapshot is handled by extraction diagnostics");
        Console.WriteLine("4 property comparison checks passed.");
    }

    private static void CheckExtractionCoverage()
    {
        var extraction = new ExtractionCoverage { Total = 4 };
        extraction.Add("Unsupported", "Hatch", "42", "Unsupported entity");
        extraction.Add("ReadFailed", "Unknown", "43", "Could not open entity");
        extraction.Add("Partial", "Table", "44", "Could not read cells");

        using (var stream = new MemoryStream())
        {
            CoverageSnapshot.Write(stream, new CoverageSnapshot { OldExtraction = extraction });
            stream.Position = 0;
            var restored = CoverageSnapshot.Read(stream).OldExtraction;
            Assert(restored.Describe("OLD").Contains("1/4") && restored.Describe("OLD").Contains("校对范围不完整"),
                "Incomplete extraction is explicit");
            Assert(restored.UnsupportedCounts().Single().Key == "Hatch", "Legacy unsupported count excludes failed reads");
            Assert(restored.Issues.Single(issue => issue.Status == "ReadFailed").Handle == "43",
                "Failed extraction retains the source handle in JSON");
        }
        Assert(!new ExtractionCoverage().Describe("NEW").Contains("校对范围不完整"),
            "An empty model space is fully extracted");
        Console.WriteLine("4 extraction coverage checks passed.");
    }

    private static void CheckCircular()
    {
        CoverageResult result = CompareArcs(Arc(0, 360), Arc(0, 180, true), Arc(180, 180, true, 1));
        CoverageChange change = result.Changes.Single();
        Assert(change.Kind == "Representation changed" && result.CoveredNew.Count == 2 &&
            Math.Abs(change.MaxY - 10) < 1e-8 && Math.Abs(change.MinY + 10) < 1e-8,
            "Circle split and full-circle bounds");
        change = CompareArcs(Arc(0, 360), Arc(30, 300, true)).Changes.Single();
        Assert(change.Kind == "Coverage missing" && NearDegrees(change.StartAngle, 330)
            && NearDegrees(change.Sweep, 60), "Circular gap that crosses zero");
        change = CompareArcs(Arc(345, 40), Arc(345, 15, true), Arc(0, 25, true, 1)).Changes.Single();
        Assert(change.Kind == "Representation changed" && NearDegrees(change.Sweep, 40), "Arc split at zero");
        change = CompareArcs(Arc(0, 360, unmatched: false), Arc(345, 40, index: 1),
            Arc(0, 360, true, unmatched: false)).Changes.Single();
        Assert(change.Kind == "Multiplicity changed" && change.OldCopies == 2 && change.NewCopies == 1
            && NearDegrees(change.Sweep, 40), "Overlap across the angular seam");
        Assert(CompareArcs(Arc(0, 180), Arc(180, 180, true)).Changes.Count == 0,
            "Opposite semicircles with the same endpoints");
        Assert(CompareArcs(Arc(0, 360), Arc(0, 360, true, radius: 10.01)).Changes.Count == 0,
            "Different radii must not match");
        Assert(CompareArcs(Arc(0, 360), Arc(0, 360, true, z: 0.01)).Changes.Count == 0,
            "Different planes must not match");
    }

    private static bool NearDegrees(double angle, double degrees) => Math.Abs(angle * 180 / Math.PI - degrees) < 1e-6;

    private static CoverageResult CompareArcs(params CircularSegment[] arcs) =>
        DrawingCoverage.Compare(new CoverageSnapshot { Arcs = arcs.ToList() }, CancellationToken.None);

    private static CircularSegment Arc(double start, double sweep, bool next = false, int index = 0,
        bool unmatched = true, double radius = 10, double z = 0) =>
        new CircularSegment
        {
            IsNew = next, Entity = index, Handle = (next ? "N" : "O") + index, Layer = "1",
            Style = "standard", Unmatched = unmatched, Radius = radius, Z = z,
            Start = start * Math.PI / 180, Sweep = sweep * Math.PI / 180
        };

    private static byte[] Encode(CoverageResult value)
    {
        using var stream = new MemoryStream();
        CoverageSnapshot.Write(stream, value);
        return stream.ToArray();
    }

    private static void Assert(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException("Failed: " + label);
    }

    private static CoverageResult Compare(params LinearSegment[] input) =>
        LinearCoverage.Compare(new CoverageSnapshot { Segments = input.ToList() }, CancellationToken.None);

    private static LinearSegment Segment(double x1, double x2, int entity = 0, bool next = false,
        bool edit = false, bool unmatched = true, double y = 0, string style = "standard") =>
        new LinearSegment
        {
            Entity = entity, X1 = x1, X2 = x2, Y1 = y, Y2 = y, IsNew = next,
            Unmatched = unmatched, PairedEdit = edit, Style = style, Layer = "1", Handle = entity.ToString()
        };
}
