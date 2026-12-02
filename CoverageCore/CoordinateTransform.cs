using System;

namespace SmartCad.Coverage
{
    internal readonly struct CoordinateTransform
    {
        private readonly double _a;
        private readonly double _b;
        internal double Angle { get; }
        internal double Scale { get; }
        internal double X { get; }
        internal double Y { get; }
        internal double Z { get; }

        internal CoordinateTransform(double angle, double scale, double x, double y, double z)
        {
            Angle = angle;
            Scale = scale;
            X = x;
            Y = y;
            Z = z;
            _a = Math.Cos(angle) * scale;
            _b = Math.Sin(angle) * scale;
        }

        internal (double X, double Y, double Z) Vector(double x, double y, double z) =>
            (_a * x - _b * y, _b * x + _a * y, Scale * z);

        internal (double X, double Y, double Z) Point(double x, double y, double z)
        {
            var vector = Vector(x, y, z);
            return (vector.X + X, vector.Y + Y, vector.Z + Z);
        }

        internal static CoordinateTransform FromAnchors(double angle, double scale,
            double oldX, double oldY, double oldZ, double newX, double newY, double newZ)
        {
            var basis = new CoordinateTransform(angle, scale, 0, 0, 0);
            var point = basis.Vector(oldX, oldY, oldZ);
            return new CoordinateTransform(angle, scale, newX - point.X, newY - point.Y, newZ - point.Z);
        }
    }
}
