using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using SmartCad.Coverage;
using ZwSoft.ZwCAD.ApplicationServices;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.EditorInput;
using ZwSoft.ZwCAD.Geometry;
using Application = ZwSoft.ZwCAD.ApplicationServices.Application;

namespace DxfDiffPlugin
{
    internal sealed class OpenDocumentItem
    {
        public Document Document { get; set; }

        public override string ToString()
        {
            if (Document == null || string.IsNullOrWhiteSpace(Document.Name))
            {
                return "（未命名图纸）";
            }

            return System.IO.Path.GetFileName(Document.Name);
        }
    }

    internal static class DiffSession
    {
        private static readonly Dictionary<Document, HashSet<ObjectId>> HighlightedEntities =
            new Dictionary<Document, HashSet<ObjectId>>();
        private static readonly Dictionary<Document, ObjectId> FocusedEntities = new Dictionary<Document, ObjectId>();

        public static IList<OpenDocumentItem> GetOpenDocuments()
        {
            List<OpenDocumentItem> items = new List<OpenDocumentItem>();
            foreach (Document doc in Application.DocumentManager)
            {
                if (doc == null)
                {
                    continue;
                }

                items.Add(new OpenDocumentItem { Document = doc });
            }

            return items;
        }

        public static DiffResult Compare(Document oldDoc, Document newDoc)
        {
            var oldItems = ReadDrawing(oldDoc, CancellationToken.None, null, "Reading OLD...", 0, 25, out var oldExtraction);
            var newItems = ReadDrawing(newDoc, CancellationToken.None, null, "Reading NEW...", 25, 50, out var newExtraction);
            return DrawingComparison.Analyze(oldItems, newItems, CancellationToken.None).Result(CancellationToken.None)
                .WithExtraction(oldExtraction, newExtraction);
        }

        internal static List<EntitySnapshot> ReadDrawing(Document doc, CancellationToken token,
            IProgress<DiffProgressInfo> progress, string stage, int startPercent, int endPercent,
            out ExtractionCoverage extraction)
        {
            token.ThrowIfCancellationRequested();
            using (doc.LockDocument())
                return DiffEngine.CollectSnapshots(doc.Database, token, progress, stage, startPercent, endPercent, out extraction, true);
        }

        internal static void ExportCoverageSnapshot(string path, Document oldDoc, Document newDoc)
        {
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Coverage snapshots must use the .json extension.", nameof(path));
            var oldItems = ReadDrawing(oldDoc, CancellationToken.None, null, "Reading OLD...", 0, 25, out var oldExtraction);
            var newItems = ReadDrawing(newDoc, CancellationToken.None, null, "Reading NEW...", 25, 50, out var newExtraction);
            var analysis = DrawingComparison.Analyze(oldItems, newItems, CancellationToken.None);
            CoverageSnapshot snapshot = analysis.BuildCoverageSnapshot(CancellationToken.None);
            snapshot.OldDrawing = Path.GetFileName(oldDoc.Name);
            snapshot.NewDrawing = Path.GetFileName(newDoc.Name);
            snapshot.EngineVersion = Commands.PluginVersion;
            snapshot.OldExtraction = oldExtraction;
            snapshot.NewExtraction = newExtraction;
            snapshot.OldUnsupported = oldExtraction.UnsupportedCounts();
            snapshot.NewUnsupported = newExtraction.UnsupportedCounts();
            snapshot.OldEntities = oldItems.Select(RawSource).ToList();
            snapshot.NewEntities = newItems.Select(RawSource).ToList();
            using (var stream = File.Create(path))
                CoverageSnapshot.Write(stream, snapshot);
        }

        internal static void ExportRawComparisonSnapshot(string path, Document oldDoc, Document newDoc)
        {
            if (!string.Equals(Path.GetExtension(path), ".json", StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("Raw comparison snapshots must use the .json extension.", nameof(path));

            var oldItems = ReadDrawing(oldDoc, CancellationToken.None, null, "Reading OLD...", 0, 25, out var oldExtraction);
            var newItems = ReadDrawing(newDoc, CancellationToken.None, null, "Reading NEW...", 25, 50, out var newExtraction);
            var snapshot = new RawComparisonSnapshot
            {
                EngineVersion = Commands.PluginVersion,
                Old = RawDrawing(oldDoc, oldItems, oldExtraction),
                New = RawDrawing(newDoc, newItems, newExtraction)
            };
            using (var stream = File.Create(path))
                CoverageSnapshot.Write(stream, snapshot);
        }

        private static RawDrawingSnapshot RawDrawing(Document document, List<EntitySnapshot> items,
            ExtractionCoverage extraction) => new RawDrawingSnapshot
        {
            Name = Path.GetFileName(document.Name),
            Units = extraction.Units,
            Extraction = extraction,
            Entities = items.Select(item => RawSource(item, includeReplayFields: true)).ToList()
        };

        private static SourceEntity RawSource(EntitySnapshot item) => RawSource(item, includeReplayFields: false);

        private static SourceEntity RawSource(EntitySnapshot item, bool includeReplayFields)
        {
            var source = new SourceEntity
            {
                Handle = item.Handle, Kind = item.Kind, Layer = item.Layer,
                BasePoint = new[] { item.X, item.Y, item.Z },
                Direction = item.Kind == "LINE" ? new[] { item.LineDx, item.LineDy, item.LineDz } : null,
                Vertices = item.Vertices?.Select(point => new[] { point.X, point.Y, point.Z, point.Bulge }).ToArray(),
                Closed = item.Closed, RawText = item.RawText, VisibleText = item.TextValue,
                Font = item.Font, TextHeight = item.TextHeight, Rotation = item.Rotation, Shape = item.Shape,
                Radius = item.Radius, StartAngle = item.StartAngle, Sweep = item.Sweep,
                BlockDefinitionHash = item.BlockContent?.Digest, BlockDefinitionName = item.BlockName,
                BlockDiagnostics = item.BlockIssue == null ? item.BlockContent?.Diagnostics :
                    (item.BlockContent?.Diagnostics ?? new string[0]).Concat(new[] { item.BlockIssue }).ToArray(),
                BlockAttributes = item.BlockAttributes, BlockExpansionCount = item.ExpandedBlock?.Length ?? 0,
                BlockExpansionIssue = item.BlockExpansionIssue,
                DimensionMeasurement = item.Dimension?.NativeMeasurement,
                DimensionOverride = item.Dimension?.Override, DimensionStyle = item.Dimension?.StyleName,
                DimensionTolerance = item.Dimension?.Tolerance, DimensionDisplay = item.Dimension?.DisplayText,
                TableText = item.Table?.Cells?.Select(row => row.Select(cell => cell.Text).ToArray()).ToArray(),
                TableMerges = item.Table?.Cells?.Select(row => row.Select(cell => cell.Merge).ToArray()).ToArray(),
                TableIssue = item.Table?.Issue
            };
            if (includeReplayFields)
            {
                var min = item.Extents.MinPoint;
                var max = item.Extents.MaxPoint;
                source.Bounds = new[] { min.X, min.Y, min.Z, max.X, max.Y, max.Z };
                source.IsRectangularOutline = item.IsRectangularOutline;
                source.EmbeddedLabels = ((IFrameEntity)item).EmbeddedFrameText().ToList();
                source.CoverageStyle = item.CoverageStyle;
                source.BlockScaleX = item.BlockScale.X;
                source.TextFormat = item.TextFormat;
                source.Properties = item.Properties;
                source.LayerDisplay = item.LayerDisplay;
            }
            return source;
        }

        public static void Clear(Document doc)
        {
            if (doc == null)
            {
                return;
            }

            HighlightedEntities.TryGetValue(doc, out HashSet<ObjectId> ids);
            bool hasFocus = FocusedEntities.TryGetValue(doc, out ObjectId focusId);
            if (ids == null && !hasFocus)
            {
                return;
            }

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                if (ids != null)
                {
                    foreach (ObjectId id in ids)
                    {
                        SetHighlight(tr, id, false);
                    }
                }
                if (hasFocus && (ids == null || !ids.Contains(focusId)))
                {
                    SetHighlight(tr, focusId, false);
                }
                tr.Commit();
            }
            Forget(doc);
        }

        internal static void Forget(Document doc)
        {
            HighlightedEntities.Remove(doc);
            FocusedEntities.Remove(doc);
        }

        public static void ClearAll()
        {
            List<Document> docs = new List<Document>();
            foreach (Document doc in Application.DocumentManager)
            {
                if (doc != null)
                {
                    docs.Add(doc);
                }
            }

            foreach (Document doc in docs)
            {
                try
                {
                    Clear(doc);
                }
                catch
                {
                }
            }
        }

        public static void Focus(Document doc, DiffItem item)
        {
            if (doc == null || item == null)
            {
                return;
            }

            DocumentCollection docMgr = Application.DocumentManager;
            docMgr.MdiActiveDocument = doc;
            Extents3d targetExtents = BuildExtentsFromItem(item);

            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                if (FocusedEntities.TryGetValue(doc, out ObjectId previousId)
                    && (!HighlightedEntities.TryGetValue(doc, out HashSet<ObjectId> batch) || !batch.Contains(previousId)))
                {
                    SetHighlight(tr, previousId, false);
                }
                FocusedEntities.Remove(doc);

                Entity entity = item.IsRegion ? null : TryGetEntity(tr, item.EntityId, OpenMode.ForRead);
                if (entity != null)
                {
                    if (SetHighlight(tr, item.EntityId, true))
                    {
                        FocusedEntities[doc] = item.EntityId;
                    }

                    Extents3d actualExtents;
                    if (TryGetEntityExtents(entity, out actualExtents))
                    {
                        targetExtents = actualExtents;
                    }
                }

                tr.Commit();
            }

            if (!TryZoomToExtents(doc.Editor, targetExtents))
            {
                doc.SendStringToExecute(BuildZoomCommand(targetExtents), true, false, false);
            }
        }

        internal static int ApplyHighlight(Document doc, DiffResult result)
        {
            Clear(doc);
            if (result.RegistrationPending) return 0;
            // Native display highlighting is temporary and leaves DWG color and undo history untouched.
            Application.DocumentManager.MdiActiveDocument = doc;
            var ids = new HashSet<ObjectId>();
            HighlightedEntities[doc] = ids;
            using (doc.LockDocument())
            using (Transaction tr = doc.Database.TransactionManager.StartTransaction())
            {
                foreach (DiffItem item in result.Items)
                {
                    if (item != null && item.ExistsInNew && !item.IsRegion && !item.EntityId.IsNull
                        && (item.ChangeType == "Added" || item.ChangeType == "Changed")
                        && !ids.Contains(item.EntityId) && SetHighlight(tr, item.EntityId, true))
                    {
                        ids.Add(item.EntityId);
                    }
                }
                tr.Commit();
            }
            return ids.Count;
        }

        private static bool SetHighlight(Transaction tr, ObjectId id, bool highlighted)
        {
            Entity entity = TryGetEntity(tr, id, OpenMode.ForRead);
            if (entity == null)
            {
                return false;
            }
            try
            {
                if (highlighted)
                    entity.Highlight();
                else
                    entity.Unhighlight();
                return true;
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
                return false;
            }
        }

        private static Entity TryGetEntity(Transaction tr, ObjectId id, OpenMode mode)
        {
            try
            {
                return tr.GetObject(id, mode, false) as Entity;
            }
            catch
            {
                return null;
            }
        }

        private static Extents3d BuildExtentsFromItem(DiffItem item)
        {
            Point3d min = new Point3d(item.MinX, item.MinY, 0.0);
            Point3d max = new Point3d(item.MaxX, item.MaxY, 0.0);
            return new Extents3d(min, max);
        }

        private static bool TryGetEntityExtents(Entity entity, out Extents3d extents)
        {
            try
            {
                extents = entity.GeometricExtents;
                return true;
            }
            catch
            {
                if (entity is Line line)
                {
                    extents = CreateExtents(line.StartPoint, line.EndPoint);
                    return true;
                }

                if (entity is DBText text)
                {
                    extents = CreateExtents(text.Position, text.Position);
                    return true;
                }

                if (entity is MText mtext)
                {
                    extents = CreateExtents(mtext.Location, mtext.Location);
                    return true;
                }

                if (entity is Polyline polyline && polyline.NumberOfVertices > 0)
                {
                    Point2d first = polyline.GetPoint2dAt(0);
                    Point3d min = new Point3d(first.X, first.Y, 0.0);
                    Point3d max = min;
                    for (int i = 1; i < polyline.NumberOfVertices; i++)
                    {
                        Point2d pt = polyline.GetPoint2dAt(i);
                        min = new Point3d(Math.Min(min.X, pt.X), Math.Min(min.Y, pt.Y), 0.0);
                        max = new Point3d(Math.Max(max.X, pt.X), Math.Max(max.Y, pt.Y), 0.0);
                    }

                    extents = new Extents3d(min, max);
                    return true;
                }

                extents = CreateExtents(Point3d.Origin, Point3d.Origin);
                return false;
            }
        }

        private static Point3d[] ExpandForLocate(Extents3d extents)
        {
            Point3d min = extents.MinPoint;
            Point3d max = extents.MaxPoint;

            double width = Math.Abs(max.X - min.X);
            double height = Math.Abs(max.Y - min.Y);
            double baseSize = Math.Max(Math.Max(width, height), 10.0);
            double pad = baseSize * 0.6;

            Point3d expandedMin = new Point3d(min.X - pad, min.Y - pad, min.Z);
            Point3d expandedMax = new Point3d(max.X + pad, max.Y + pad, max.Z);
            return new[] { expandedMin, expandedMax };
        }

        private static bool TryZoomToExtents(Editor editor, Extents3d extents)
        {
            if (editor == null)
            {
                return false;
            }

            try
            {
                Point3d[] expanded = ExpandForLocate(extents);
                Point3d minWcs = expanded[0];
                Point3d maxWcs = expanded[1];

                using (ViewTableRecord view = editor.GetCurrentView())
                {
                    Matrix3d wcsToDcs = Matrix3d.PlaneToWorld(view.ViewDirection);
                    wcsToDcs = Matrix3d.Displacement(view.Target - Point3d.Origin) * wcsToDcs;
                    wcsToDcs = Matrix3d.Rotation(-view.ViewTwist, view.ViewDirection, view.Target) * wcsToDcs;
                    wcsToDcs = wcsToDcs.Inverse();

                    Point3d minDcs = minWcs.TransformBy(wcsToDcs);
                    Point3d maxDcs = maxWcs.TransformBy(wcsToDcs);

                    double windowWidth = Math.Abs(maxDcs.X - minDcs.X);
                    double windowHeight = Math.Abs(maxDcs.Y - minDcs.Y);
                    if (windowWidth < 1e-6)
                    {
                        windowWidth = 10.0;
                    }

                    if (windowHeight < 1e-6)
                    {
                        windowHeight = 10.0;
                    }

                    Point2d center = new Point2d(
                        (minDcs.X + maxDcs.X) * 0.5,
                        (minDcs.Y + maxDcs.Y) * 0.5
                    );

                    double aspect = view.Width / Math.Max(view.Height, 1e-6);
                    if (aspect <= 1e-6)
                    {
                        aspect = 1.0;
                    }

                    if (windowWidth / windowHeight > aspect)
                    {
                        view.Width = windowWidth;
                        view.Height = windowWidth / aspect;
                    }
                    else
                    {
                        view.Height = windowHeight;
                        view.Width = windowHeight * aspect;
                    }

                    view.CenterPoint = center;
                    editor.SetCurrentView(view);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private static Extents3d CreateExtents(Point3d a, Point3d b)
        {
            Point3d min = new Point3d(
                Math.Min(a.X, b.X),
                Math.Min(a.Y, b.Y),
                Math.Min(a.Z, b.Z)
            );
            Point3d max = new Point3d(
                Math.Max(a.X, b.X),
                Math.Max(a.Y, b.Y),
                Math.Max(a.Z, b.Z)
            );
            return new Extents3d(min, max);
        }

        private static string BuildZoomCommand(Extents3d extents)
        {
            Point3d[] expanded = ExpandForLocate(extents);
            Point3d min = expanded[0];
            Point3d max = expanded[1];

            return string.Format(
                CultureInfo.InvariantCulture,
                "_zoom _w {0},{1} {2},{3} ",
                min.X,
                min.Y,
                max.X,
                max.Y
            );
        }
    }
}
