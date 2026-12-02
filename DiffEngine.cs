using SmartCad.Coverage;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    [Flags]
    internal enum DiffAspect
    {
        None = 0,
        Position = 1,
        Text = 2,
        Font = 4,
        Height = 8,
        Rotation = 16,
        Formatting = 32,
        Length = 64,
        BlockDefinition = 128,
        BlockInstance = 256,
        DimensionMeasure = 512,
        DimensionOverride = 1024,
        DimensionTolerance = 2048,
        DimensionStyle = 4096,
        DimensionPlacement = 8192,
        TableContent = 16384,
        TableStructure = 32768,
        Properties = 65536
    }

    internal sealed class DiffItem
    {
        public ObjectId EntityId { get; set; }
        public bool ExistsInNew { get; set; }
        public bool IsRegion { get; set; }
        public DiffAspect Aspects { get; set; }
        public string ChangeType { get; set; }
        public string Handle { get; set; }
        public string Kind { get; set; }
        public string Layer { get; set; }
        public string Summary { get; set; }
        public string OldValue { get; set; }
        public string NewValue { get; set; }
        public string Remark { get; set; }
        public string Signature { get; set; }
        public string OldSources { get; set; }
        public string NewSources { get; set; }
        public string ScopeName { get; set; }
        public double MinX { get; set; }
        public double MinY { get; set; }
        public double MaxX { get; set; }
        public double MaxY { get; set; }

        public string AspectLabel
        {
            get
            {
                if (Aspects == DiffAspect.Position) return "仅位置";
                var fields = new List<string>();
                if (Aspects.HasFlag(DiffAspect.Text)) fields.Add("文字内容");
                if (Aspects.HasFlag(DiffAspect.Position)) fields.Add("位置");
                if (Aspects.HasFlag(DiffAspect.Font)) fields.Add("字体/样式");
                if (Aspects.HasFlag(DiffAspect.Height)) fields.Add("字高");
                if (Aspects.HasFlag(DiffAspect.Rotation)) fields.Add("旋转");
                if (Aspects.HasFlag(DiffAspect.Formatting)) fields.Add("行内格式");
                if (Aspects.HasFlag(DiffAspect.Length)) fields.Add("线长");
                if (Aspects.HasFlag(DiffAspect.BlockDefinition)) fields.Add("图块定义");
                if (Aspects.HasFlag(DiffAspect.BlockInstance)) fields.Add("图块实例");
                if (Aspects.HasFlag(DiffAspect.DimensionMeasure)) fields.Add("尺寸实测");
                if (Aspects.HasFlag(DiffAspect.DimensionOverride)) fields.Add("标注覆盖");
                if (Aspects.HasFlag(DiffAspect.DimensionTolerance)) fields.Add("尺寸公差");
                if (Aspects.HasFlag(DiffAspect.DimensionStyle)) fields.Add("尺寸样式");
                if (Aspects.HasFlag(DiffAspect.DimensionPlacement)) fields.Add("标注排版");
                if (Aspects.HasFlag(DiffAspect.TableContent)) fields.Add("单元格内容");
                if (Aspects.HasFlag(DiffAspect.TableStructure)) fields.Add("表格结构");
                if (Aspects.HasFlag(DiffAspect.Properties)) fields.Add("实体属性");
                return string.Join("、", fields);
            }
        }

        public double CenterX
        {
            get { return (MinX + MaxX) * 0.5; }
        }

        public double CenterY
        {
            get { return (MinY + MaxY) * 0.5; }
        }

        public double Width
        {
            get { return Math.Abs(MaxX - MinX); }
        }

        public double Height
        {
            get { return Math.Abs(MaxY - MinY); }
        }
    }

    internal sealed class EntitySnapshot : IFrameEntity, IRegistrationEntity
    {
        public ObjectId EntityId { get; set; }
        public string Handle { get; set; }
        public string Kind { get; set; }
        public string Layer { get; set; }
        public string Signature { get; set; }
        public string MatchKey { get; set; }
        public string TextValue { get; set; }
        public double TextHeight { get; set; }
        public string Summary { get; set; }
        public Extents3d Extents { get; set; }
        public bool IsText { get; set; }
        public bool IsRectangularOutline { get; set; }
        public string Shape { get; set; }
        public string CoverageStyle { get; set; }
        internal Dictionary<string, string> Properties { get; set; }
        internal Dictionary<string, string> LayerDisplay { get; set; }
        public double Radius { get; set; }
        public double StartAngle { get; set; }
        public double Sweep { get; set; }
        public string RawText { get; set; }
        public string Font { get; set; }
        public string TextFormat { get; set; }
        public double X { get; set; }
        public double Y { get; set; }
        public double Z { get; set; }
        public double Rotation { get; set; }
        public double LineDx { get; set; }
        public double LineDy { get; set; }
        public double LineDz { get; set; }
        public (double X, double Y, double Z, double Bulge)[] Vertices { get; set; }
        public bool Closed { get; set; }
        public string BlockName { get; set; }
        public string BlockAttributes { get; set; }
        public string BlockNormal { get; set; }
        public string BlockIssue { get; set; }
        public BlockContent BlockContent { get; set; }
        public EntitySnapshot[] ExpandedBlock { get; set; }
        public string BlockExpansionIssue { get; set; }
        public string BlockMemberPath { get; set; }
        public LinearDimensionData Dimension { get; set; }
        public NativeTableData Table { get; set; }
        internal bool CanAnchorRegistration => Dimension == null && Table == null;
        public (double X, double Y, double Z) BlockScale { get; set; }
        public int Units { get; set; }

        double IRegistrationEntity.BlockScaleX => BlockScale.X;
        bool IRegistrationEntity.CanAnchorRegistration => CanAnchorRegistration;

        FrameBounds IFrameEntity.FrameBounds
        {
            get
            {
                var min = Extents.MinPoint;
                var max = Extents.MaxPoint;
                return new FrameBounds(min.X, min.Y, min.Z, max.X, max.Y, max.Z);
            }
        }

        string IFrameEntity.FrameText => IsText ? TextValue : null;

        IEnumerable<FrameLabel> IFrameEntity.EmbeddedFrameText()
        {
            if (ExpandedBlock != null)
                foreach (var member in ExpandedBlock)
                    if (member.IsText) yield return MakeFrameLabel(member.TextValue, member.Extents);
            if (Table?.Cells != null)
                foreach (var cell in Table.Cells.SelectMany(row => row))
                    if (cell?.Bounds is Extents3d bounds) yield return MakeFrameLabel(cell.Text, bounds);
        }

        private static FrameLabel MakeFrameLabel(string text, Extents3d bounds)
        {
            var min = bounds.MinPoint;
            var max = bounds.MaxPoint;
            return new FrameLabel { Text = text, Bounds = new[] { min.X, min.Y, min.Z, max.X, max.Y, max.Z } };
        }

        internal EntitySnapshot Copy() => (EntitySnapshot)MemberwiseClone();
    }

    internal readonly struct DiffResult
    {
        public DiffResult(List<DiffItem> items, int oldSignatureCount, int newSignatureCount, string registration = null,
            bool registrationPending = false, ExtractionCoverage oldExtraction = null,
            ExtractionCoverage newExtraction = null)
        {
            Items = items ?? new List<DiffItem>();
            OldSignatureCount = oldSignatureCount;
            NewSignatureCount = newSignatureCount;
            Registration = registration;
            RegistrationPending = registrationPending;
            OldExtraction = oldExtraction;
            NewExtraction = newExtraction;
        }

        public List<DiffItem> Items { get; }
        public int OldSignatureCount { get; }
        public int NewSignatureCount { get; }
        public string Registration { get; }
        public bool RegistrationPending { get; }
        public ExtractionCoverage OldExtraction { get; }
        public ExtractionCoverage NewExtraction { get; }
        public string ExtractionSummary => OldExtraction?.Describe("旧图") + NewExtraction?.Describe("新图");

        internal DiffResult WithExtraction(ExtractionCoverage oldExtraction, ExtractionCoverage newExtraction) =>
            new DiffResult(Items, OldSignatureCount, NewSignatureCount, Registration, RegistrationPending, oldExtraction, newExtraction);
        public int HighlightedCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].ExistsInNew && !Items[i].IsRegion
                        && (Items[i].ChangeType == "Added" || Items[i].ChangeType == "Changed"))
                    {
                        count++;
                    }
                }

                return count;
            }
        }
        public int RemovedCount
        {
            get
            {
                int count = 0;
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].ChangeType == "Removed" || Items[i].ChangeType == "Coverage missing")
                    {
                        count++;
                    }
                }

                return count;
            }
        }
        public int TotalDiffCount
        {
            get { return Items.Count; }
        }
    }

    internal readonly struct UserLayerTextCheckResult
    {
        public UserLayerTextCheckResult(bool isOk, string message)
        {
            IsOk = isOk;
            Message = message ?? string.Empty;
        }

        public bool IsOk { get; }
        public string Message { get; }
    }

    internal readonly struct DiffProgressInfo
    {
        public DiffProgressInfo(string stage, int percent)
        {
            Stage = stage ?? string.Empty;
            Percent = percent;
        }

        public string Stage { get; }
        public int Percent { get; }
    }

    internal static class DiffEngine
    {
        private const double PointTolerance = TolerancePolicy.CoordinateSignatureStep;
        private const double AngleTolerance = TolerancePolicy.AngleSignatureStepRadians;

        public static DiffResult BuildDiff(Database oldDb, Database newDb)
        {
            return BuildDiff(oldDb, newDb, CancellationToken.None, null);
        }

        public static DiffResult BuildDiff(
            Database oldDb,
            Database newDb,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress)
        {
            cancellationToken.ThrowIfCancellationRequested();
            List<EntitySnapshot> oldSnapshots = CollectSnapshots(
                oldDb,
                cancellationToken,
                progress,
                "Collecting OLD snapshots...",
                0,
                35, out var oldExtraction
            );
            List<EntitySnapshot> newSnapshots = CollectSnapshots(
                newDb,
                cancellationToken,
                progress,
                "Collecting NEW snapshots...",
                35,
                70, out var newExtraction
            );
            cancellationToken.ThrowIfCancellationRequested();

            ReportProgress(progress, "Building signatures...", 70);
            Dictionary<string, int> oldCounts = BuildSignatureCounts(oldSnapshots);
            // Compare by signature multiplicity first, then refine text pairing.
            List<EntitySnapshot> unmatchedNew = CollectUnmatchedNew(
                newSnapshots,
                oldCounts,
                cancellationToken,
                progress,
                "Comparing NEW signatures...",
                70,
                78
            );
            List<EntitySnapshot> unmatchedOld = CollectUnmatchedOld(
                oldSnapshots,
                newSnapshots,
                cancellationToken,
                progress,
                "Comparing OLD signatures...",
                78,
                84
            );
            List<EntitySnapshot> unmatchedOldText = CollectTextSnapshots(
                unmatchedOld,
                cancellationToken,
                progress,
                "Preparing text buckets...",
                84,
                86
            );

            List<DiffItem> items = BuildDiffItems(
                unmatchedNew,
                unmatchedOld,
                unmatchedOldText,
                cancellationToken,
                progress,
                "Matching text and building result...",
                86,
                89
            );
            ReportProgress(progress, "Diff core finished.", 89);
            return new DiffResult(items, oldSnapshots.Count, newSnapshots.Count,
                oldExtraction: oldExtraction, newExtraction: newExtraction);
        }

        public static UserLayerTextCheckResult CheckUserLayerTwinText(Database db)
        {
            if (db == null)
            {
                return new UserLayerTextCheckResult(false, "当前没有可检查的图纸。");
            }

            List<string> texts = new List<string>();
            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);

                foreach (ObjectId id in modelSpace)
                {
                    Entity entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                    if (entity == null)
                    {
                        continue;
                    }

                    if (!string.Equals(SafeLayer(entity.Layer), "USER", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    string textValue = GetTextValue(entity);
                    if (textValue != null)
                    {
                        texts.Add(textValue);
                    }
                }

                tr.Commit();
            }

            if (texts.Count != 2)
            {
                return new UserLayerTextCheckResult(
                    false,
                    "USER 图层必须恰好有两条文字，当前有 " + texts.Count + " 条。"
                );
            }

            if (!string.Equals(texts[0], texts[1], StringComparison.Ordinal))
            {
                return new UserLayerTextCheckResult(
                    false,
                    "USER 图层的两条文字不同。\n文字一：" + texts[0] + "\n文字二：" + texts[1]
                );
            }

            return new UserLayerTextCheckResult(true, "OK");
        }

        internal static List<EntitySnapshot> CollectSnapshots(
            Database db,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent,
            out ExtractionCoverage extraction,
            bool includeAlignment = false)
        {
            List<EntitySnapshot> items = new List<EntitySnapshot>();
            extraction = new ExtractionCoverage { Units = includeAlignment ? (int)db.Insunits : 0 };

            using (Transaction tr = db.TransactionManager.StartTransaction())
            {
                BlockTable blockTable = (BlockTable)tr.GetObject(db.BlockTableId, OpenMode.ForRead);
                BlockTableRecord modelSpace = (BlockTableRecord)tr.GetObject(blockTable[BlockTableRecord.ModelSpace], OpenMode.ForRead);
                List<ObjectId> ids = new List<ObjectId>();
                foreach (ObjectId id in modelSpace)
                {
                    ids.Add(id);
                }

                var styles = new Dictionary<ObjectId, string>();
                var layerDisplay = new Dictionary<ObjectId, Dictionary<string, string>>();
                var blocks = includeAlignment ? new BlockSnapshotReader(tr, styles, cancellationToken) : null;
                int total = ids.Count;
                extraction.Total = total;
                if (total == 0)
                {
                    ReportProgress(progress, stage, phaseEndPercent);
                }

                for (int i = 0; i < total; i++)
                {
                    if ((i & 127) == 0)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, i, total);
                    }

                    ObjectId id = ids[i];
                    string kind = "Unknown";
                    string handle = null;
                    try
                    {
                        handle = id.Handle.ToString();
                        Entity entity = tr.GetObject(id, OpenMode.ForRead) as Entity;
                        if (entity == null)
                        {
                            extraction.Add("Unsupported", kind, handle, "对象不是 Entity。");
                            continue;
                        }
                        kind = entity.GetType().Name;
                        handle = entity.Handle.ToString();

                        string signature = BuildSignature(entity);
                        if (includeAlignment && entity is Table table)
                            signature = "TABLE|" + table.Handle;
                        else if (includeAlignment && entity is BlockReference block)
                        {
                            signature = "INSERT|" + SafeLayer(block.Layer) + "|" + block.Name + "|" + FormatPoint(block.Position);
                        }
                        else if (includeAlignment && entity is Arc arc && IsWorldXY(arc.Normal))
                            signature = "ARC|" + entity.Handle;
                        else if (includeAlignment && entity is Circle circle && IsWorldXY(circle.Normal))
                            signature = "CIRCLE|" + entity.Handle;
                        else if (includeAlignment && entity is Dimension dimension
                            && (dimension is AlignedDimension || dimension is RotatedDimension)
                            && dimension.Normal.Z > 0 && IsWorldXY(dimension.Normal))
                            signature = "DIMENSION|" + entity.Handle;
                        if (string.IsNullOrEmpty(signature))
                        {
                            extraction.Add("Unsupported", kind, handle, "当前提取器没有适用的比较规则。");
                            continue;
                        }

                        string propertyIssue = null;
                        EntitySnapshot snapshot = BuildSnapshot(entity, signature);
                        if (includeAlignment)
                        {
                            if (entity is Table nativeTable)
                                NativeTableData.Read(snapshot, nativeTable, cancellationToken);
                            else if (entity is Dimension linear)
                                LinearDimensionData.Read(snapshot, linear, tr);
                            else
                                PopulateAlignment(snapshot, entity, tr, styles);
                            if (entity is BlockReference reference && !(entity is Table))
                                blocks.Fill(snapshot, reference);
                            snapshot.Units = extraction.Units;
                            try
                            {
                                snapshot.Properties = ReadProperties(entity);
                                if (!layerDisplay.TryGetValue(entity.LayerId, out var display))
                                {
                                    var layer = (LayerTableRecord)tr.GetObject(entity.LayerId, OpenMode.ForRead);
                                    display = ReadLayerDisplay(layer, tr);
                                    layerDisplay.Add(entity.LayerId, display);
                                }
                                snapshot.LayerDisplay = display;
                            }
                            catch (ZwSoft.ZwCAD.Runtime.Exception ex)
                            {
                                cancellationToken.ThrowIfCancellationRequested();
                                propertyIssue = "实体或图层属性读取不完整：" + ex.Message;
                            }
                        }
                        string partial = snapshot.Table?.Issue ?? snapshot.BlockIssue ?? snapshot.BlockExpansionIssue;
                        if (partial == null && snapshot.BlockContent?.Diagnostics.Length > 0)
                            partial = string.Join("；", snapshot.BlockContent.Diagnostics);
                        if (partial == null && snapshot.Dimension != null && !snapshot.Dimension.NativeMeasurement.HasValue)
                            partial = "无法读取标注实测值。";
                        partial = partial ?? propertyIssue;
                        if (!string.IsNullOrEmpty(partial))
                            extraction.Add("Partial", kind, handle, partial);
                        items.Add(snapshot);
                    }
                    catch (ZwSoft.ZwCAD.Runtime.Exception ex)
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        extraction.Add("ReadFailed", kind, handle, ex.Message);
                    }
                }

                tr.Commit();
            }

            ReportProgress(progress, stage, phaseEndPercent);
            return items;
        }

        private static Dictionary<string, int> BuildSignatureCounts(List<EntitySnapshot> snapshots)
        {
            Dictionary<string, int> counts = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (EntitySnapshot snapshot in snapshots)
            {
                int count = 0;
                counts.TryGetValue(snapshot.Signature, out count);
                counts[snapshot.Signature] = count + 1;
            }

            return counts;
        }

        private static List<EntitySnapshot> CollectUnmatchedNew(
            List<EntitySnapshot> newSnapshots,
            Dictionary<string, int> oldCounts,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent)
        {
            List<EntitySnapshot> unmatchedNew = new List<EntitySnapshot>();
            Dictionary<string, int> newUsed = new Dictionary<string, int>(StringComparer.Ordinal);

            for (int i = 0; i < newSnapshots.Count; i++)
            {
                if ((i & 255) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, i, newSnapshots.Count);
                }

                EntitySnapshot snapshot = newSnapshots[i];
                int currentUsed = 0;
                newUsed.TryGetValue(snapshot.Signature, out currentUsed);
                newUsed[snapshot.Signature] = currentUsed + 1;

                int oldCount = 0;
                oldCounts.TryGetValue(snapshot.Signature, out oldCount);
                if (currentUsed >= oldCount)
                {
                    unmatchedNew.Add(snapshot);
                }
            }

            ReportProgress(progress, stage, phaseEndPercent);
            return unmatchedNew;
        }

        private static List<EntitySnapshot> CollectTextSnapshots(
            List<EntitySnapshot> snapshots,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent)
        {
            List<EntitySnapshot> texts = new List<EntitySnapshot>();
            for (int i = 0; i < snapshots.Count; i++)
            {
                if ((i & 255) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, i, snapshots.Count);
                }

                EntitySnapshot snapshot = snapshots[i];
                if (snapshot.IsText)
                {
                    texts.Add(snapshot);
                }
            }

            ReportProgress(progress, stage, phaseEndPercent);
            return texts;
        }

        private static List<EntitySnapshot> CollectUnmatchedOld(
            List<EntitySnapshot> oldSnapshots,
            List<EntitySnapshot> newSnapshots,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent)
        {
            Dictionary<string, int> newCounts = BuildSignatureCounts(newSnapshots);
            Dictionary<string, int> used = new Dictionary<string, int>(StringComparer.Ordinal);
            List<EntitySnapshot> items = new List<EntitySnapshot>();

            for (int i = 0; i < oldSnapshots.Count; i++)
            {
                if ((i & 255) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, i, oldSnapshots.Count);
                }

                EntitySnapshot snapshot = oldSnapshots[i];
                int currentUsed = 0;
                used.TryGetValue(snapshot.Signature, out currentUsed);
                used[snapshot.Signature] = currentUsed + 1;

                int newCount = 0;
                newCounts.TryGetValue(snapshot.Signature, out newCount);
                if (currentUsed >= newCount)
                {
                    items.Add(snapshot);
                }
            }

            ReportProgress(progress, stage, phaseEndPercent);
            return items;
        }

        private static List<DiffItem> BuildDiffItems(
            List<EntitySnapshot> unmatchedNew,
            List<EntitySnapshot> unmatchedOld,
            List<EntitySnapshot> unmatchedOldText,
            CancellationToken cancellationToken,
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent)
        {
            List<DiffItem> items = new List<DiffItem>();
            HashSet<EntitySnapshot> matchedOldSnapshots = new HashSet<EntitySnapshot>();
            Dictionary<string, List<EntitySnapshot>> oldTextByMatchKey = new Dictionary<string, List<EntitySnapshot>>(StringComparer.Ordinal);
            Dictionary<string, List<EntitySnapshot>> oldTextByKindLayer = new Dictionary<string, List<EntitySnapshot>>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, List<EntitySnapshot>> oldTextByLayer = new Dictionary<string, List<EntitySnapshot>>(StringComparer.OrdinalIgnoreCase);
            int totalWork = unmatchedNew.Count + unmatchedOld.Count;
            int completed = 0;

            foreach (EntitySnapshot oldSnapshot in unmatchedOldText)
            {
                List<EntitySnapshot> bucket;
                if (!oldTextByMatchKey.TryGetValue(oldSnapshot.MatchKey ?? string.Empty, out bucket))
                {
                    bucket = new List<EntitySnapshot>();
                    oldTextByMatchKey[oldSnapshot.MatchKey ?? string.Empty] = bucket;
                }
                bucket.Add(oldSnapshot);

                string kindLayerKey = BuildKindLayerKey(oldSnapshot);
                if (!oldTextByKindLayer.TryGetValue(kindLayerKey, out bucket))
                {
                    bucket = new List<EntitySnapshot>();
                    oldTextByKindLayer[kindLayerKey] = bucket;
                }
                bucket.Add(oldSnapshot);

                string layerKey = BuildLayerKey(oldSnapshot);
                if (!oldTextByLayer.TryGetValue(layerKey, out bucket))
                {
                    bucket = new List<EntitySnapshot>();
                    oldTextByLayer[layerKey] = bucket;
                }
                bucket.Add(oldSnapshot);
            }

            for (int i = 0; i < unmatchedNew.Count; i++)
            {
                if ((i & 127) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, completed, totalWork);
                }

                EntitySnapshot snapshot = unmatchedNew[i];
                DiffItem item = BuildDiffItem(snapshot);
                if (snapshot.IsText)
                {
                    EntitySnapshot oldMatch = TakeMatchingOldText(
                        snapshot,
                        oldTextByMatchKey,
                        oldTextByKindLayer,
                        oldTextByLayer
                    );
                    item.OldValue = oldMatch == null ? string.Empty : NormalizeDisplayText(oldMatch.TextValue);
                    item.NewValue = NormalizeDisplayText(snapshot.TextValue);
                    item.ChangeType = oldMatch == null ? "Added" : "Changed";
                    item.Remark = oldMatch == null ? "Added text" : "Changed text";
                    if (oldMatch != null)
                    {
                        matchedOldSnapshots.Add(oldMatch);
                    }
                }
                else
                {
                    item.OldValue = string.Empty;
                    item.NewValue = string.Empty;
                    item.ChangeType = "Added";
                    item.Remark = "Added entity";
                }

                items.Add(item);
                completed++;
            }

            for (int i = 0; i < unmatchedOld.Count; i++)
            {
                if ((i & 127) == 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    ReportPhaseProgress(progress, stage, phaseStartPercent, phaseEndPercent, completed, totalWork);
                }

                EntitySnapshot snapshot = unmatchedOld[i];
                if (snapshot.IsText && matchedOldSnapshots.Contains(snapshot))
                {
                    continue;
                }

                items.Add(BuildRemovedDiffItem(snapshot));
                completed++;
            }

            ReportProgress(progress, stage, phaseEndPercent);
            return items;
        }

        private static void ReportProgress(IProgress<DiffProgressInfo> progress, string stage, int percent)
        {
            if (progress != null)
            {
                progress.Report(new DiffProgressInfo(stage, percent));
            }
        }

        private static void ReportPhaseProgress(
            IProgress<DiffProgressInfo> progress,
            string stage,
            int phaseStartPercent,
            int phaseEndPercent,
            int current,
            int total)
        {
            int percent = phaseStartPercent;
            if (total > 0)
            {
                int span = Math.Max(0, phaseEndPercent - phaseStartPercent);
                percent = phaseStartPercent + (int)((long)span * Math.Max(0, current) / total);
            }

            ReportProgress(progress, stage, percent);
        }

        private static EntitySnapshot TakeMatchingOldText(
            EntitySnapshot newSnapshot,
            Dictionary<string, List<EntitySnapshot>> oldTextByMatchKey,
            Dictionary<string, List<EntitySnapshot>> oldTextByKindLayer,
            Dictionary<string, List<EntitySnapshot>> oldTextByLayer)
        {
            if (newSnapshot == null)
            {
                return null;
            }

            EntitySnapshot matched = TakeNearestFromBucket(
                oldTextByMatchKey,
                newSnapshot.MatchKey ?? string.Empty,
                newSnapshot,
                double.PositiveInfinity
            );
            if (matched == null)
            {
                matched = TakeNearestFromBucket(
                    oldTextByKindLayer,
                    BuildKindLayerKey(newSnapshot),
                    newSnapshot,
                    ComputeKindLayerTextMatchMaxDistance(newSnapshot)
                );
            }

            if (matched == null)
            {
                matched = TakeNearestFromBucket(
                    oldTextByLayer,
                    BuildLayerKey(newSnapshot),
                    newSnapshot,
                    ComputeLayerTextMatchMaxDistance(newSnapshot)
                );
            }

            if (matched == null)
            {
                return null;
            }

            RemoveFromBucket(oldTextByMatchKey, matched.MatchKey ?? string.Empty, matched);
            RemoveFromBucket(oldTextByKindLayer, BuildKindLayerKey(matched), matched);
            RemoveFromBucket(oldTextByLayer, BuildLayerKey(matched), matched);
            return matched;
        }

        private static EntitySnapshot TakeNearestFromBucket(
            Dictionary<string, List<EntitySnapshot>> buckets,
            string key,
            EntitySnapshot anchor,
            double maxDistance)
        {
            List<EntitySnapshot> bucket;
            if (!buckets.TryGetValue(key ?? string.Empty, out bucket) || bucket.Count == 0)
            {
                return null;
            }

            int bestIndex = 0;
            double bestDistance = double.MaxValue;
            for (int i = 0; i < bucket.Count; i++)
            {
                EntitySnapshot candidate = bucket[i];
                double dx = GetCenterX(candidate) - GetCenterX(anchor);
                double dy = GetCenterY(candidate) - GetCenterY(anchor);
                double distance = dx * dx + dy * dy;
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestIndex = i;
                }
            }

            if (!double.IsPositiveInfinity(maxDistance))
            {
                double maxDistanceSq = maxDistance * maxDistance;
                if (bestDistance > maxDistanceSq)
                {
                    return null;
                }
            }

            EntitySnapshot best = bucket[bestIndex];
            bucket.RemoveAt(bestIndex);
            return best;
        }

        private static void RemoveFromBucket(
            Dictionary<string, List<EntitySnapshot>> buckets,
            string key,
            EntitySnapshot snapshot)
        {
            List<EntitySnapshot> bucket;
            if (!buckets.TryGetValue(key ?? string.Empty, out bucket) || bucket.Count == 0)
            {
                return;
            }

            for (int i = 0; i < bucket.Count; i++)
            {
                if (ReferenceEquals(bucket[i], snapshot))
                {
                    bucket.RemoveAt(i);
                    return;
                }
            }
        }

        private static string BuildKindLayerKey(EntitySnapshot snapshot)
        {
            return SafeLayer(snapshot == null ? string.Empty : snapshot.Layer) + "|" + (snapshot == null ? string.Empty : (snapshot.Kind ?? string.Empty));
        }

        private static string BuildLayerKey(EntitySnapshot snapshot)
        {
            return SafeLayer(snapshot == null ? string.Empty : snapshot.Layer);
        }

        private static double GetCenterX(EntitySnapshot snapshot)
        {
            return (snapshot.Extents.MinPoint.X + snapshot.Extents.MaxPoint.X) * 0.5;
        }

        private static double GetCenterY(EntitySnapshot snapshot)
        {
            return (snapshot.Extents.MinPoint.Y + snapshot.Extents.MaxPoint.Y) * 0.5;
        }

        private static string NormalizeDisplayText(string value)
        {
            return value ?? string.Empty;
        }

        private static double ComputeKindLayerTextMatchMaxDistance(EntitySnapshot snapshot)
        {
            return Math.Max(GetTextScale(snapshot) * 4.0, 2.0);
        }

        private static double ComputeLayerTextMatchMaxDistance(EntitySnapshot snapshot)
        {
            return Math.Max(GetTextScale(snapshot) * 2.5, 1.5);
        }

        private static double GetTextScale(EntitySnapshot snapshot)
        {
            if (snapshot == null)
            {
                return 1.0;
            }

            double scale = Math.Abs(snapshot.TextHeight);
            if (scale <= 1e-6)
            {
                double width = Math.Abs(snapshot.Extents.MaxPoint.X - snapshot.Extents.MinPoint.X);
                double height = Math.Abs(snapshot.Extents.MaxPoint.Y - snapshot.Extents.MinPoint.Y);
                scale = Math.Max(width, height);
            }

            if (scale <= 1e-6)
            {
                scale = 1.0;
            }

            return scale;
        }

        private static EntitySnapshot BuildSnapshot(Entity entity, string signature)
        {
            Extents3d extents = GetEntityExtents(entity);
            string textValue = GetTextValue(entity);
            double textHeight = GetTextHeight(entity);
            bool isText = textValue != null;
            return new EntitySnapshot
            {
                EntityId = entity.ObjectId,
                Handle = entity.Handle.ToString(),
                Kind = entity.GetType().Name.ToUpperInvariant(),
                Layer = SafeLayer(entity.Layer),
                Signature = signature,
                MatchKey = BuildMatchKey(entity),
                TextValue = textValue,
                TextHeight = textHeight,
                Summary = BuildSummary(entity),
                Extents = extents,
                IsText = isText
            };
        }

        private static void PopulateAlignment(
            EntitySnapshot snapshot, Entity entity, Transaction tr, Dictionary<ObjectId, string> styles)
        {
            Point3d origin = snapshot.Extents.MinPoint;
            ObjectId styleId = ObjectId.Null;
            if (entity is Line line)
            {
                Point3d start = line.StartPoint;
                Point3d end = line.EndPoint;
                Vector3d vector = end - start;
                if (vector.X < 0 || (vector.X == 0 && (vector.Y < 0 || (vector.Y == 0 && vector.Z < 0))))
                {
                    origin = end;
                    vector = start - end;
                }
                else
                {
                    origin = start;
                }
                snapshot.Shape = FormatPoint(vector.X, vector.Y, vector.Z);
                snapshot.LineDx = vector.X;
                snapshot.LineDy = vector.Y;
                snapshot.LineDz = vector.Z;
                if (line.Thickness == 0) snapshot.CoverageStyle = CoverageStyleFor(line);
            }
            else if (entity is Arc arc)
            {
                origin = arc.Center;
                Point3d start = arc.Normal.Z > 0 ? arc.StartPoint : arc.EndPoint;
                snapshot.Radius = arc.Radius;
                snapshot.StartAngle = DrawingSimilarity.PositiveAngle(Math.Atan2(start.Y - origin.Y, start.X - origin.X));
                snapshot.Sweep = arc.TotalAngle;
                if (arc.Thickness == 0) snapshot.CoverageStyle = CoverageStyleFor(arc);
            }
            else if (entity is Circle circle)
            {
                origin = circle.Center;
                snapshot.Radius = circle.Radius;
                snapshot.Sweep = 2 * Math.PI;
                if (circle.Thickness == 0) snapshot.CoverageStyle = CoverageStyleFor(circle);
            }
            else if (entity is Polyline polyline)
            {
                if (polyline.NumberOfVertices > 0)
                {
                    origin = polyline.GetPoint3dAt(0);
                }
                var vertices = new List<string>();
                bool straight = polyline.Thickness == 0 && polyline.NumberOfVertices >= 2;
                snapshot.Closed = polyline.Closed;
                snapshot.Vertices = new (double, double, double, double)[polyline.NumberOfVertices];
                for (int i = 0; i < polyline.NumberOfVertices; i++)
                {
                    Point3d point = polyline.GetPoint3dAt(i);
                    double bulge = polyline.GetBulgeAt(i);
                    straight &= bulge == 0 && polyline.GetStartWidthAt(i) == 0 && polyline.GetEndWidthAt(i) == 0;
                    snapshot.Vertices[i] = (point.X, point.Y, point.Z, bulge);
                    Vector3d relative = point - origin;
                    vertices.Add(FormatPoint(relative.X, relative.Y, relative.Z) + ":" + FormatDouble(bulge, TolerancePolicy.BulgeSignatureStep));
                }
                if (straight) snapshot.CoverageStyle = CoverageStyleFor(polyline);
                snapshot.Shape = (polyline.Closed ? "C:" : "O:") + string.Join(";", vertices);
                snapshot.IsRectangularOutline = IsRectangularOutline(polyline, snapshot.Extents);
                if (snapshot.IsRectangularOutline)
                {
                    origin = snapshot.Extents.MinPoint;
                    Vector3d size = snapshot.Extents.MaxPoint - origin;
                    snapshot.Shape = "Rectangle:" + FormatPoint(size.X, size.Y, size.Z);
                }
            }
            else if (entity is BlockReference block)
            {
                snapshot.Kind = "INSERT";
                origin = block.Position;
                Scale3d scale = block.ScaleFactors;
                snapshot.BlockName = block.Name;
                snapshot.BlockScale = (scale.X, scale.Y, scale.Z);
                snapshot.Rotation = DrawingSimilarity.PositiveAngle(block.Rotation);
                snapshot.Shape = BuildBlockShape(snapshot);
            }
            else if (entity is DBText text)
            {
                origin = text.IsDefaultAlignment ? text.Position : text.AlignmentPoint;
                styleId = text.TextStyleId;
                snapshot.TextValue = text.TextString ?? string.Empty;
                snapshot.RawText = snapshot.TextValue;
                snapshot.Rotation = text.Rotation;
            }
            else if (entity is MText mtext)
            {
                origin = mtext.Location;
                styleId = mtext.TextStyleId;
                snapshot.RawText = mtext.Contents;
                snapshot.TextValue = MTextContent.Parse(snapshot.RawText, out string formatting);
                snapshot.TextFormat = formatting;
                snapshot.Rotation = mtext.Rotation;
            }

            if (snapshot.IsText)
            {
                snapshot.Shape = snapshot.TextValue;
                string preview = snapshot.TextValue.Replace("\n", " ").Replace("\r", "");
                if (preview.Length > 70) preview = preview.Substring(0, 70) + "…";
                snapshot.Summary = snapshot.Kind + " \"" + preview + "\" @" + FormatPoint(origin);
                if (!styleId.IsNull && !styles.TryGetValue(styleId, out _))
                {
                    var style = tr.GetObject(styleId, OpenMode.ForRead) as TextStyleTableRecord;
                    styles[styleId] = style == null ? string.Empty :
                        string.Join(" / ", new[] { style.Name, style.Font.TypeFace, style.FileName, style.BigFontFileName }
                            .Where(value => !string.IsNullOrWhiteSpace(value)).Distinct(StringComparer.OrdinalIgnoreCase))
                        + (style.Font.Bold ? " [bold]" : "") + (style.Font.Italic ? " [italic]" : "");
                }
                snapshot.Font = styleId.IsNull ? string.Empty : styles[styleId];
            }
            snapshot.X = origin.X;
            snapshot.Y = origin.Y;
            snapshot.Z = origin.Z;
            if (snapshot.Radius > 0)
            {
                snapshot.Shape = BuildCircularShape(snapshot);
                snapshot.Signature = snapshot.Kind + "|" + snapshot.Layer + "|" + FormatPoint(origin) + "|" + snapshot.Shape;
                snapshot.Summary = FormattableString.Invariant(
                    $"{snapshot.Kind} R={snapshot.Radius:0.####} @{FormatPoint(origin)}");
            }
        }

        private static bool IsWorldXY(Vector3d normal) => Math.Abs(normal.X) <= 1e-10
            && Math.Abs(normal.Y) <= 1e-10 && Math.Abs(Math.Abs(normal.Z) - 1) <= 1e-10;

        internal static string BuildCircularShape(EntitySnapshot item)
        {
            const double turn = 2 * Math.PI;
            double angle = turn - item.StartAngle < 1e-8 ? 0 : item.StartAngle;
            return FormattableString.Invariant($"{item.Radius:0.###}|{angle:0.########}|{item.Sweep:0.########}");
        }

        private static bool IsRectangularOutline(Polyline polyline, Extents3d bounds)
        {
            if (!polyline.Closed || polyline.NumberOfVertices != 4)
            {
                return false;
            }
            Point3d min = bounds.MinPoint;
            Point3d max = bounds.MaxPoint;
            if (max.X - min.X <= PointTolerance || max.Y - min.Y <= PointTolerance)
            {
                return false;
            }

            var corners = new HashSet<(bool, bool)>();
            for (int index = 0; index < 4; index++)
            {
                Point3d point = polyline.GetPoint3dAt(index);
                Point3d next = polyline.GetPoint3dAt((index + 1) % 4);
                bool left = Math.Abs(point.X - min.X) <= PointTolerance;
                bool bottom = Math.Abs(point.Y - min.Y) <= PointTolerance;
                if (Math.Abs(polyline.GetBulgeAt(index)) > 1e-8
                    || (!left && Math.Abs(point.X - max.X) > PointTolerance)
                    || (!bottom && Math.Abs(point.Y - max.Y) > PointTolerance)
                    || Math.Abs(point.Z - min.Z) > PointTolerance
                    || (Math.Abs(point.X - next.X) > PointTolerance && Math.Abs(point.Y - next.Y) > PointTolerance)
                    || !corners.Add((left, bottom)))
                {
                    return false;
                }
            }
            return true;
        }

        internal static DiffItem BuildDiffItem(EntitySnapshot snapshot)
        {
            return new DiffItem
            {
                EntityId = snapshot.EntityId,
                ExistsInNew = true,
                ChangeType = "Added",
                Handle = snapshot.Handle,
                Kind = snapshot.Kind,
                Layer = snapshot.Layer,
                Summary = snapshot.Summary,
                Signature = snapshot.Signature,
                MinX = snapshot.Extents.MinPoint.X,
                MinY = snapshot.Extents.MinPoint.Y,
                MaxX = snapshot.Extents.MaxPoint.X,
                MaxY = snapshot.Extents.MaxPoint.Y
            };
        }

        internal static DiffItem BuildRemovedDiffItem(EntitySnapshot snapshot)
        {
            return new DiffItem
            {
                EntityId = ObjectId.Null,
                ExistsInNew = false,
                ChangeType = "Removed",
                Handle = snapshot.Handle,
                Kind = snapshot.Kind,
                Layer = snapshot.Layer,
                Summary = snapshot.Summary,
                Signature = snapshot.Signature,
                MinX = snapshot.Extents.MinPoint.X,
                MinY = snapshot.Extents.MinPoint.Y,
                MaxX = snapshot.Extents.MaxPoint.X,
                MaxY = snapshot.Extents.MaxPoint.Y,
                OldValue = snapshot.IsText ? NormalizeDisplayText(snapshot.TextValue) : string.Empty,
                NewValue = string.Empty,
                Remark = snapshot.IsText ? "Removed text" : "Removed entity"
            };
        }

        private static Extents3d GetEntityExtents(Entity entity)
        {
            try
            {
                return entity.GeometricExtents;
            }
            catch
            {
                if (entity is Line line)
                {
                    return CreateExtents(line.StartPoint, line.EndPoint);
                }

                if (entity is DBText text)
                {
                    return CreateExtents(text.Position, text.Position);
                }

                if (entity is MText mtext)
                {
                    return CreateExtents(mtext.Location, mtext.Location);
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
                    return new Extents3d(min, max);
                }

                return CreateExtents(Point3d.Origin, Point3d.Origin);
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

        private static string BuildSummary(Entity entity)
        {
            if (entity is Line line)
            {
                return "Line " + FormatPoint(line.StartPoint) + " -> " + FormatPoint(line.EndPoint);
            }

            if (entity is Polyline polyline)
            {
                return "Polyline vertices=" + polyline.NumberOfVertices + " closed=" + polyline.Closed;
            }

            if (entity is DBText text)
            {
                return "Text \"" + NormalizeText(text.TextString) + "\" @" + FormatPoint(text.Position);
            }

            if (entity is MText mtext)
            {
                return "MText \"" + NormalizeText(mtext.Contents) + "\" @" + FormatPoint(mtext.Location);
            }

            return entity.GetType().Name;
        }

        private static string GetTextValue(Entity entity)
        {
            DBText text = entity as DBText;
            if (text != null)
            {
                return NormalizeText(text.TextString);
            }

            MText mtext = entity as MText;
            if (mtext != null)
            {
                return NormalizeText(mtext.Contents);
            }

            return null;
        }

        private static double GetTextHeight(Entity entity)
        {
            DBText text = entity as DBText;
            if (text != null)
            {
                return text.Height;
            }

            MText mtext = entity as MText;
            if (mtext != null)
            {
                return mtext.TextHeight;
            }

            return 0.0;
        }

        private static string BuildMatchKey(Entity entity)
        {
            DBText text = entity as DBText;
            if (text != null)
            {
                return "DBTEXT|"
                    + SafeLayer(entity.Layer) + "|"
                    + FormatPoint(text.Position) + "|"
                    + FormatDouble(text.Height, PointTolerance) + "|"
                    + FormatDouble(text.Rotation, AngleTolerance);
            }

            MText mtext = entity as MText;
            if (mtext != null)
            {
                return "MTEXT|"
                    + SafeLayer(entity.Layer) + "|"
                    + FormatPoint(mtext.Location) + "|"
                    + FormatDouble(mtext.TextHeight, PointTolerance) + "|"
                    + FormatDouble(mtext.Rotation, AngleTolerance);
            }

            return string.Empty;
        }

        private static string BuildSignature(Entity entity)
        {
            if (entity is Line line)
            {
                Point3d start = line.StartPoint;
                Point3d end = line.EndPoint;
                string a = FormatPoint(start);
                string b = FormatPoint(end);
                if (string.CompareOrdinal(a, b) > 0)
                {
                    string tmp = a;
                    a = b;
                    b = tmp;
                }
                return "LINE|" + SafeLayer(entity.Layer) + "|" + a + "|" + b;
            }

            if (entity is Polyline polyline)
            {
                List<string> vertices = new List<string>();
                int count = polyline.NumberOfVertices;
                for (int i = 0; i < count; i++)
                {
                    Point2d pt = polyline.GetPoint2dAt(i);
                    double bulge = polyline.GetBulgeAt(i);
                    vertices.Add(FormatPoint(pt.X, pt.Y, 0.0) + "|" + FormatDouble(bulge, TolerancePolicy.BulgeSignatureStep));
                }
                return "LWPOLYLINE|" + SafeLayer(entity.Layer) + "|" + (polyline.Closed ? "C" : "O") + "|" + string.Join(";", vertices);
            }

            if (entity is DBText text)
            {
                return "DBTEXT|"
                    + SafeLayer(entity.Layer) + "|"
                    + NormalizeText(text.TextString) + "|"
                    + FormatPoint(text.Position) + "|"
                    + FormatDouble(text.Height, PointTolerance) + "|"
                    + FormatDouble(text.Rotation, AngleTolerance);
            }

            if (entity is MText mtext)
            {
                return "MTEXT|"
                    + SafeLayer(entity.Layer) + "|"
                    + NormalizeText(mtext.Contents) + "|"
                    + FormatPoint(mtext.Location) + "|"
                    + FormatDouble(mtext.TextHeight, PointTolerance) + "|"
                    + FormatDouble(mtext.Rotation, AngleTolerance);
            }

            return string.Empty;
        }

        private static string SafeLayer(string layer)
        {
            return string.IsNullOrWhiteSpace(layer) ? "0" : layer.Trim();
        }

        private static string NormalizeText(string value)
        {
            return (value ?? string.Empty).Replace("\r", string.Empty).Replace("\n", "\\n").Trim();
        }

        private static string FormatPoint(Point3d point)
        {
            return FormatPoint(point.X, point.Y, point.Z);
        }

        internal static string BuildBlockShape(EntitySnapshot item)
        {
            var scale = item.BlockScale;
            return item.BlockName + "|" + FormatPoint(scale.X, scale.Y, scale.Z)
                + "|" + FormatDouble(item.Rotation, AngleTolerance);
        }

        internal static EntitySnapshot ReadBlockMember(Entity entity, Transaction transaction,
            Dictionary<ObjectId, string> styles)
        {
            string signature = BuildSignature(entity);
            if (entity is Arc arc && IsWorldXY(arc.Normal) || entity is Circle circle && IsWorldXY(circle.Normal))
                signature = entity.GetType().Name;
            if (string.IsNullOrEmpty(signature))
                return null;
            EntitySnapshot snapshot = BuildSnapshot(entity, signature);
            PopulateAlignment(snapshot, entity, transaction, styles);
            return snapshot;
        }

        private static Dictionary<string, string> ReadProperties(Entity entity)
        {
            var fields = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["图层"] = SafeLayer(entity.Layer),
                ["原始颜色"] = ColorValue(entity.Color),
                ["原始线型"] = entity.Linetype,
                ["线型比例"] = FormattableString.Invariant($"{entity.LinetypeScale:R}"),
                ["原始线宽"] = entity.LineWeight.ToString(),
                ["原始透明度"] = TransparencyValue(entity.Transparency),
                ["可见"] = entity.Visible.ToString()
            };
            double? thickness = entity is Line line ? line.Thickness
                : entity is Arc arc ? arc.Thickness
                : entity is Circle circle ? circle.Thickness
                : entity is Polyline polyline ? polyline.Thickness : (double?)null;
            if (thickness.HasValue)
                fields["厚度"] = FormattableString.Invariant($"{thickness.Value:R}");
            return fields;
        }

        private static Dictionary<string, string> ReadLayerDisplay(LayerTableRecord layer, Transaction transaction)
        {
            var linetype = (LinetypeTableRecord)transaction.GetObject(layer.LinetypeObjectId, OpenMode.ForRead);
            return new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["图层颜色"] = ColorValue(layer.Color),
                ["图层线型"] = linetype.Name,
                ["图层线宽"] = layer.LineWeight.ToString(),
                ["图层透明度"] = TransparencyValue(layer.Transparency),
                ["图层关闭"] = layer.IsOff.ToString(),
                ["图层冻结"] = layer.IsFrozen.ToString()
            };
        }

        private static string ColorValue(ZwSoft.ZwCAD.Colors.Color color) =>
            color.IsByLayer ? "ByLayer" : color.IsByBlock ? "ByBlock"
            : FormattableString.Invariant($"{color.ColorMethod} {color.ColorIndex} ({color.Red},{color.Green},{color.Blue})");

        private static string TransparencyValue(ZwSoft.ZwCAD.Colors.Transparency value) =>
            value.IsByLayer ? "ByLayer" : value.IsByBlock ? "ByBlock"
            : FormattableString.Invariant($"{value.Alpha}");

        internal static string CoverageStyleFor(Entity entity)
        {
            var color = entity.Color;
            return FormattableString.Invariant(
                $"{entity.Linetype}|{entity.LinetypeScale:R}|{entity.LineWeight}|{entity.Visible}|{color.ColorMethod}|{color.ColorIndex}|{color.Red},{color.Green},{color.Blue}|{entity.Transparency.Alpha}");
        }

        internal static string FormatPoint(double x, double y, double z)
        {
            return FormatDouble(x, PointTolerance) + "," + FormatDouble(y, PointTolerance) + "," + FormatDouble(z, PointTolerance);
        }

        internal static string FormatDouble(double value, double tolerance)
        {
            double rounded = tolerance > 0.0 ? Math.Round(value / tolerance) * tolerance : value;
            return rounded.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
