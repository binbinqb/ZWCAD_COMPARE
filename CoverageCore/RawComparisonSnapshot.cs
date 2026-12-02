using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SmartCad.Coverage
{
    public sealed class RawComparisonSnapshot
    {
        public const string FormatName = "zwcad.raw-comparison";
        public string Format { get; set; } = FormatName;
        public int SchemaVersion { get; set; } = 1;
        public string EngineVersion { get; set; }
        public string RegistrationMode { get; set; } = "Automatic";
        public double PositionTolerance { get; set; } = TolerancePolicy.Position;
        public double ShapeLengthTolerance { get; set; } = TolerancePolicy.ShapeLength;
        public double CoverageTolerance { get; set; } = TolerancePolicy.Coverage;
        public RawDrawingSnapshot Old { get; set; }
        public RawDrawingSnapshot New { get; set; }

        public static RawComparisonSnapshot Read(Stream stream)
        {
            var snapshot = CoverageSnapshot.ReadJson<RawComparisonSnapshot>(stream);
            if (snapshot == null || snapshot.Format != FormatName || snapshot.SchemaVersion != 1
                || snapshot.RegistrationMode != "Automatic" || !Positive(snapshot.PositionTolerance)
                || !Positive(snapshot.ShapeLengthTolerance) || !Positive(snapshot.CoverageTolerance))
                throw new InvalidDataException("Unsupported or incomplete raw comparison snapshot.");
            ValidateDrawing(snapshot.Old, "OLD");
            ValidateDrawing(snapshot.New, "NEW");
            return snapshot;
        }

        private static void ValidateDrawing(RawDrawingSnapshot drawing, string side)
        {
            if (drawing == null || drawing.Space != "Model" || drawing.Entities == null
                || drawing.Extraction?.Issues == null || drawing.Extraction.Total < drawing.Entities.Count
                || drawing.Extraction.Total < drawing.Extraction.Issues.Count
                || drawing.Extraction.Issues.Any(issue => issue == null)
                || drawing.Entities.Any(entity => entity == null || string.IsNullOrWhiteSpace(entity.Handle)
                    || string.IsNullOrWhiteSpace(entity.Kind) || !Vector(entity.BasePoint, 3)
                    || !Vector(entity.Bounds, 6) || (entity.Direction != null && !Vector(entity.Direction, 3))
                    || (entity.EmbeddedLabels != null && entity.EmbeddedLabels.Any(label => label == null || !Vector(label.Bounds, 6)))
                    || (entity.Vertices != null && entity.Vertices.Any(vertex => !Vector(vertex, 4)))))
                throw new InvalidDataException(side + " drawing has invalid raw snapshot data.");
        }

        private static bool Vector(double[] values, int length) =>
            values != null && values.Length == length && values.All(Finite);

        private static bool Positive(double value) => value > 0 && Finite(value);
        private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);
    }

    public sealed class RawDrawingSnapshot
    {
        public string Name { get; set; }
        public string Space { get; set; } = "Model";
        public int Units { get; set; }
        public ExtractionCoverage Extraction { get; set; }
        public List<SourceEntity> Entities { get; set; } = new List<SourceEntity>();
    }
}
