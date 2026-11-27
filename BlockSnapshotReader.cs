using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using ZwSoft.ZwCAD.DatabaseServices;
using ZwSoft.ZwCAD.Geometry;

namespace DxfDiffPlugin
{
    internal sealed class BlockContent
    {
        internal string Name;
        internal string Digest;
        internal string Origin;
        internal BlockPart[] Parts = new BlockPart[0];
        internal string[] Diagnostics = new string[0];
    }

    internal sealed class BlockPart
    {
        internal string Handle;
        internal string Kind;
        internal string Key;
        internal string Label;
        internal BlockContent Nested;
        internal string Signature => Key + (Nested == null ? "" : "|" + Nested.Digest);
    }

    internal sealed class BlockSnapshotReader
    {
        private const int MaxDepth = 16;
        private const int MaxEntities = 60_000;
        private const int MaxExpandedEntities = 20_000;
        private const int MaxPerExpansion = 2_000;
        private readonly Transaction _transaction;
        private readonly Dictionary<ObjectId, string> _styles;
        private readonly CancellationToken _token;
        private readonly Dictionary<ObjectId, BlockContent> _definitions = new Dictionary<ObjectId, BlockContent>();
        private readonly HashSet<ObjectId> _visiting = new HashSet<ObjectId>();
        private int _entities;
        private int _expandedEntities;

        internal BlockSnapshotReader(Transaction transaction, Dictionary<ObjectId, string> styles, CancellationToken token)
        {
            _transaction = transaction;
            _styles = styles;
            _token = token;
        }

        internal void Fill(EntitySnapshot snapshot, BlockReference reference)
        {
            try
            {
                snapshot.BlockContent = Read(reference.BlockTableRecord, 0);
                snapshot.BlockAttributes = Attributes(reference);
                snapshot.BlockNormal = Point(reference.Normal.X, reference.Normal.Y, reference.Normal.Z);
                if (reference.IsDynamicBlock && !reference.DynamicBlockTableRecord.IsNull
                    && _transaction.GetObject(reference.DynamicBlockTableRecord, OpenMode.ForRead) is BlockTableRecord logical)
                    snapshot.BlockName = logical.Name;
                snapshot.Shape = DiffEngine.BuildBlockShape(snapshot);
                if (!reference.IsDynamicBlock && snapshot.BlockContent.Diagnostics.Length == 0
                    && string.IsNullOrEmpty(snapshot.BlockAttributes) && reference.Visible && reference.ExtensionDictionary.IsNull)
                {
                    var pieces = new List<EntitySnapshot>();
                    snapshot.BlockExpansionIssue = Expand(reference.BlockTableRecord, reference.BlockTransform,
                        reference.Layer, reference.Handle.ToString(), 0, pieces);
                    if (snapshot.BlockExpansionIssue == null && pieces.Count > 0)
                        snapshot.ExpandedBlock = pieces.ToArray();
                }
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
                snapshot.BlockIssue = "块实例属性或动态状态读取失败";
                if (snapshot.BlockContent == null)
                    snapshot.BlockContent = Incomplete("块定义不可读取");
            }
        }

        private string Expand(ObjectId id, Matrix3d transform, string layer, string path,
            int depth, List<EntitySnapshot> output)
        {
            if (depth >= MaxDepth) return "图块展开深度超限";
            if (!(_transaction.GetObject(id, OpenMode.ForRead) is BlockTableRecord record)
                || record.IsFromExternalReference || record.IsFromOverlayReference)
                return "展开范围包含不可读取的块或外部参照";
            foreach (ObjectId member in record)
            {
                _token.ThrowIfCancellationRequested();
                if (++_expandedEntities > MaxExpandedEntities || output.Count >= MaxPerExpansion)
                    return "图块展开对象数超限";
                if (!(_transaction.GetObject(member, OpenMode.ForRead) is Entity entity) || !entity.Visible)
                    return "展开范围含不可见或不可读取对象";
                string effectiveLayer = entity.Layer == "0" ? layer : entity.Layer;
                if (entity is Table) return "展开范围含原生表格";
                if (entity is BlockReference nested)
                {
                    if (nested.IsDynamicBlock || !string.IsNullOrEmpty(Attributes(nested)) || !nested.ExtensionDictionary.IsNull)
                        return "展开范围含动态块、实例属性或扩展设置";
                    string issue = Expand(nested.BlockTableRecord, transform * nested.BlockTransform,
                        effectiveLayer, path + "/" + nested.Handle, depth + 1, output);
                    if (issue != null) return issue;
                    continue;
                }
                if (entity.Color.ColorMethod == ZwSoft.ZwCAD.Colors.ColorMethod.ByBlock
                    || string.Equals(entity.Linetype, "ByBlock", StringComparison.OrdinalIgnoreCase)
                    || entity.LineWeight == LineWeight.ByBlock)
                    return "展开范围含依赖图块的显示属性";

                try
                {
                    using (Entity copy = entity.GetTransformedCopy(transform))
                    {
                        EntitySnapshot snapshot = DiffEngine.ReadBlockMember(copy, _transaction, _styles);
                        if (snapshot == null || snapshot.CoverageStyle == null ||
                            (snapshot.Kind != "LINE" && snapshot.Kind != "ARC" && snapshot.Kind != "CIRCLE" && snapshot.Kind != "POLYLINE"))
                            return "展开范围包含未验证的图元或变换";
                        if (snapshot.Kind == "LINE" && Math.Abs(snapshot.LineDz) > 0.002 ||
                            snapshot.Vertices != null && snapshot.Vertices.Max(vertex => vertex.Z)
                                - snapshot.Vertices.Min(vertex => vertex.Z) > 0.002)
                            return "展开范围包含非平面几何";
                        snapshot.Layer = effectiveLayer;
                        snapshot.Handle = entity.Handle.ToString();
                        snapshot.BlockMemberPath = path + "/" + snapshot.Handle;
                        output.Add(snapshot);
                    }
                }
                catch (ZwSoft.ZwCAD.Runtime.Exception)
                {
                    return "无法在内存中变换块内图元";
                }
            }
            return null;
        }

        private BlockContent Read(ObjectId id, int depth)
        {
            _token.ThrowIfCancellationRequested();
            if (depth >= MaxDepth) return Incomplete("嵌套深度超限");
            if (_visiting.Contains(id)) return Incomplete("检测到循环块引用");
            if (_definitions.TryGetValue(id, out BlockContent content)) return content;
            _visiting.Add(id);
            try
            {
                if (id.IsNull || !(_transaction.GetObject(id, OpenMode.ForRead) is BlockTableRecord record))
                    return Incomplete("块定义不可读取");
                if (record.IsFromExternalReference || record.IsFromOverlayReference)
                    return Incomplete("外部参照定义未展开", record.Name);
                var parts = new List<BlockPart>();
                var diagnostics = new HashSet<string>(StringComparer.Ordinal);
                foreach (ObjectId childId in record)
                {
                    _token.ThrowIfCancellationRequested();
                    if (++_entities > MaxEntities)
                    {
                        diagnostics.Add("块定义提取预算已用完");
                        break;
                    }
                    try
                    {
                        if (!(_transaction.GetObject(childId, OpenMode.ForRead) is Entity child)) continue;
                        var part = ReadPart(child, depth);
                        parts.Add(part);
                        if (part.Nested != null)
                            foreach (string issue in part.Nested.Diagnostics)
                                diagnostics.Add(issue);
                        else if (part.Key == null)
                        {
                            diagnostics.Add("定义中未比较 " + part.Kind);
                            part.Key = "unsupported|" + part.Kind;
                        }
                    }
                    catch (ZwSoft.ZwCAD.Runtime.Exception)
                    {
                        diagnostics.Add("块内部对象读取失败");
                    }
                }
                string origin = Point(record.Origin);
                content = new BlockContent
                {
                    Name = record.Name, Origin = origin, Parts = parts.ToArray(),
                    Diagnostics = diagnostics.OrderBy(value => value, StringComparer.Ordinal).ToArray()
                };
                content.Digest = Hash(new[] { origin }.Concat(parts.Select(part => part.Signature)
                    .OrderBy(signature => signature, StringComparer.Ordinal)));
                // A depth-limited result depends on the path taken to reach it.
                if (!diagnostics.Contains("嵌套深度超限") && !diagnostics.Contains("检测到循环块引用"))
                    _definitions[id] = content;
                return content;
            }
            catch (ZwSoft.ZwCAD.Runtime.Exception)
            {
                return Incomplete("块定义读取失败");
            }
            finally
            {
                _visiting.Remove(id);
            }
        }

        private BlockPart ReadPart(Entity entity, int depth)
        {
            string kind = entity.GetType().Name.ToUpperInvariant();
            var part = new BlockPart { Handle = entity.Handle.ToString(), Kind = kind, Label = kind };
            if (entity is Table) return part;
            if (entity is BlockReference nested)
            {
                part.Nested = Read(nested.BlockTableRecord, depth + 1);
                string name = nested.IsDynamicBlock ? "动态块" : nested.Name;
                Scale3d scale = nested.ScaleFactors;
                part.Label = name;
                part.Key = Encode("INSERT", name, entity.Layer, Point(nested.Position),
                    Point(scale.X, scale.Y, scale.Z), Number(nested.Rotation),
                    Point(nested.Normal.X, nested.Normal.Y, nested.Normal.Z), Attributes(nested), DiffEngine.CoverageStyleFor(entity));
                return part;
            }
            var snapshot = DiffEngine.ReadBlockMember(entity, _transaction, _styles);
            if (snapshot == null) return part;
            string geometry = snapshot.Shape;
            if (snapshot.Vertices != null)
            {
                var widths = (Polyline)entity;
                geometry = Encode(snapshot.Closed.ToString(),
                    string.Join(";", snapshot.Vertices.Select((vertex, index) => Encode(Point(vertex.X, vertex.Y, vertex.Z),
                        Number(vertex.Bulge), Number(widths.GetStartWidthAt(index)), Number(widths.GetEndWidthAt(index))))));
            }
            part.Key = Encode(kind, entity.Layer, Point(snapshot.X, snapshot.Y, snapshot.Z), geometry,
                snapshot.RawText, snapshot.Font, Number(snapshot.TextHeight), Number(snapshot.Rotation),
                DiffEngine.CoverageStyleFor(entity));
            if (entity is AttributeDefinition definition)
                part.Key += Encode(definition.Tag, definition.Prompt, definition.Invisible.ToString(),
                    definition.Constant.ToString(), definition.Preset.ToString());
            part.Label = snapshot.Summary;
            return part;
        }

        private string Attributes(BlockReference reference)
        {
            var entries = new List<string>();
            foreach (ObjectId id in reference.AttributeCollection)
            {
                _token.ThrowIfCancellationRequested();
                if (_transaction.GetObject(id, OpenMode.ForRead) is AttributeReference attribute)
                    entries.Add(attribute.Tag + "=" + (attribute.TextString ?? ""));
            }
            if (reference.IsDynamicBlock)
                foreach (DynamicBlockReferenceProperty property in reference.DynamicBlockReferencePropertyCollection)
                    entries.Add(property.PropertyName + "=" + Convert.ToString(property.Value, CultureInfo.InvariantCulture));
            return string.Join("\n", entries.OrderBy(value => value, StringComparer.Ordinal));
        }

        private static BlockContent Incomplete(string issue, string name = "") => new BlockContent
        {
            Name = name, Digest = Hash(new[] { issue }), Diagnostics = new[] { issue }
        };

        private static string Hash(IEnumerable<string> records)
        {
            using (var sha = SHA256.Create())
                return Convert.ToBase64String(sha.ComputeHash(Encoding.UTF8.GetBytes(Encode(records.ToArray()))));
        }

        private static string Encode(params string[] values) => string.Concat(values.Select(value =>
        {
            string text = value ?? "";
            return text.Length.ToString(CultureInfo.InvariantCulture) + ":" + text;
        }));

        private static string Point(Point3d point) => Point(point.X, point.Y, point.Z);
        private static string Point(double x, double y, double z) => DiffEngine.FormatPoint(x, y, z);
        private static string Number(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
    }
}
