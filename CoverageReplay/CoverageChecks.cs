using System;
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
