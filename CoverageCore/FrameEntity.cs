using System.Collections.Generic;

namespace SmartCad.Coverage
{
    internal interface IFrameEntity
    {
        FrameBounds FrameBounds { get; }
        string Kind { get; }
        string Layer { get; }
        string Shape { get; }
        bool IsRectangularOutline { get; }
        string FrameText { get; }
        string BlockAttributes { get; }
        double X { get; }
        double Y { get; }
        IEnumerable<FrameLabel> EmbeddedFrameText();
    }

    internal readonly struct FrameBounds
    {
        internal FrameBounds(double minX, double minY, double minZ, double maxX, double maxY, double maxZ)
        {
            MinPoint = (minX, minY, minZ);
            MaxPoint = (maxX, maxY, maxZ);
        }

        internal (double X, double Y, double Z) MinPoint { get; }
        internal (double X, double Y, double Z) MaxPoint { get; }
    }

    public sealed class FrameLabel
    {
        public string Text { get; set; }
        public double[] Bounds { get; set; }

        internal FrameBounds FrameBounds =>
            new FrameBounds(Bounds[0], Bounds[1], Bounds[2], Bounds[3], Bounds[4], Bounds[5]);
    }
}
