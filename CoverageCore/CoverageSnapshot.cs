using System.Collections.Generic;
using System.IO;
using System.Runtime.Serialization.Json;

namespace SmartCad.Coverage
{
    public sealed class CoverageSnapshot
    {
        public int SchemaVersion { get; set; } = 1;
        public string OldDrawing { get; set; }
        public string NewDrawing { get; set; }
        public string Scope { get; set; } = "Model";
        public int OldUnits { get; set; }
        public int NewUnits { get; set; }
        public string EngineVersion { get; set; }
        public string Registration { get; set; }
        public List<SourceEntity> OldEntities { get; set; }
        public List<SourceEntity> NewEntities { get; set; }
        public Dictionary<string, int> OldUnsupported { get; set; }
        public Dictionary<string, int> NewUnsupported { get; set; }
        public double Tolerance { get; set; } = 0.002;
        public List<LinearSegment> Segments { get; set; } = new List<LinearSegment>();
        public List<CircularSegment> Arcs { get; set; } = new List<CircularSegment>();

        public static void Write<T>(Stream stream, T value)
        {
            Serializer(typeof(T)).WriteObject(stream, value);
        }

        public static CoverageSnapshot Read(Stream stream)
        {
            var snapshot = (CoverageSnapshot)Serializer(typeof(CoverageSnapshot)).ReadObject(stream);
            if (snapshot == null || snapshot.SchemaVersion != 1 || snapshot.Segments == null ||
                double.IsNaN(snapshot.Tolerance) || double.IsInfinity(snapshot.Tolerance) || snapshot.Tolerance <= 0)
                throw new InvalidDataException("Unsupported or incomplete coverage snapshot.");
            return snapshot;
        }

        private static DataContractJsonSerializer Serializer(System.Type type) =>
            new DataContractJsonSerializer(type, new DataContractJsonSerializerSettings
            {
                UseSimpleDictionaryFormat = true,
                MaxItemsInObjectGraph = 8_000_000
            });
    }

    public sealed class SourceEntity
    {
        public string Handle { get; set; }
        public string Kind { get; set; }
        public string Layer { get; set; }
        public double[] BasePoint { get; set; }
        public double[] Direction { get; set; }
        public double[][] Vertices { get; set; }
        public bool Closed { get; set; }
        public string RawText { get; set; }
        public string VisibleText { get; set; }
        public string Font { get; set; }
        public double TextHeight { get; set; }
        public double Rotation { get; set; }
        public string Shape { get; set; }
        public double Radius { get; set; }
        public double StartAngle { get; set; }
        public double Sweep { get; set; }
        public string BlockDefinitionHash { get; set; }
        public string BlockDefinitionName { get; set; }
        public string[] BlockDiagnostics { get; set; }
        public string BlockAttributes { get; set; }
        public int BlockExpansionCount { get; set; }
        public string BlockExpansionIssue { get; set; }
        public double? DimensionMeasurement { get; set; }
        public string DimensionOverride { get; set; }
        public string DimensionStyle { get; set; }
        public string DimensionTolerance { get; set; }
        public string DimensionDisplay { get; set; }
        public string[][] TableText { get; set; }
        public string[][] TableMerges { get; set; }
        public string TableIssue { get; set; }
    }

    public sealed class CircularSegment
    {
        public bool IsNew { get; set; }
        public int Entity { get; set; }
        public string Handle { get; set; }
        public string Layer { get; set; }
        public string Style { get; set; }
        public bool Unmatched { get; set; }
        public string PageScope { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double Radius { get; set; }
        public double Start { get; set; }
        public double Sweep { get; set; }
    }

    public sealed class LinearSegment
    {
        public bool IsNew { get; set; }
        public int Entity { get; set; }
        public string Handle { get; set; }
        public string Layer { get; set; }
        public string Style { get; set; }
        public bool Unmatched { get; set; }
        public bool PairedEdit { get; set; }
        public string PageScope { get; set; }
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double Z { get; set; }
    }

    public sealed class CoverageChange
    {
        public string Kind { get; set; }
        public double From { get; set; }
        public double To { get; set; }
        public double X1 { get; set; }
        public double Y1 { get; set; }
        public double X2 { get; set; }
        public double Y2 { get; set; }
        public double Z { get; set; }
        public int OldCopies { get; set; }
        public int NewCopies { get; set; }
        public string Layer { get; set; }
        public string[] OldHandles { get; set; }
        public string[] NewHandles { get; set; }
        public double Radius { get; set; }
        public double StartAngle { get; set; }
        public double Sweep { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }
    }

    public sealed class CoverageResult
    {
        public List<CoverageChange> Changes { get; set; } = new List<CoverageChange>();
        public List<int> CoveredOld { get; set; } = new List<int>();
        public List<int> CoveredNew { get; set; } = new List<int>();
    }
}
