using System;

namespace SmartCad.Coverage
{
    internal static class TolerancePolicy
    {
        internal const double CoordinateSignatureStep = 0.001;
        internal const double AngleSignatureStepRadians = 0.01;
        internal const double BulgeSignatureStep = 0.01;
        internal const double Position = 0.002;
        internal const double ShapeLength = 0.001;
        internal const double OffsetBucket = 0.01;
        internal const double CircularGeometry = 0.002;
        internal const double Coverage = 0.002;

        internal static bool WithinVector(double x, double y, double z, double limit)
        {
            // Normalize first to avoid overflow on large coordinate differences.
            x = Math.Abs(x / limit);
            y = Math.Abs(y / limit);
            z = Math.Abs(z / limit);
            return x * x + y * y + z * z <= 1;
        }

        internal static bool SameLineVector(double ax, double ay, double az, double bx, double by, double bz)
        {
            bool aIsPoint = ax == 0 && ay == 0 && az == 0;
            bool bIsPoint = bx == 0 && by == 0 && bz == 0;
            return aIsPoint == bIsPoint && WithinVector(ax - bx, ay - by, az - bz, ShapeLength);
        }

        internal static bool TryUnitRatio(int oldUnits, int newUnits, out double ratio)
        {
            double oldSize = UnitsInMeters(oldUnits);
            double newSize = UnitsInMeters(newUnits);
            ratio = oldSize > 0 && newSize > 0 ? oldSize / newSize : 0;
            return ratio > 0;
        }

        private static double UnitsInMeters(int units)
        {
            switch (units)
            {
                case 1: return 0.0254;
                case 2: return 0.3048;
                case 3: return 1609.344;
                case 4: return 0.001;
                case 5: return 0.01;
                case 6: return 1;
                case 7: return 1000;
                case 8: return 0.0000000254;
                case 9: return 0.0000254;
                case 10: return 0.9144;
                case 13: return 0.000001;
                case 14: return 0.1;
                default: return 0;
            }
        }
    }
}
