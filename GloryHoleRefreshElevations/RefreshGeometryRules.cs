using System;

namespace GloryHoleRefreshElevations
{
    internal static class RefreshGeometryRules
    {
        public const double MinIncrementMm = 0.01;
        public const double MaxIncrementMm = 100000.0;

        public static bool IsValidIncrementMm(double incrementMm)
            => !double.IsNaN(incrementMm)
               && !double.IsInfinity(incrementMm)
               && incrementMm >= MinIncrementMm
               && incrementMm <= MaxIncrementMm;

        public static bool TryRoundToIncrementMm(double valueFeet, double incrementMm, out double roundedFeet)
        {
            roundedFeet = valueFeet;
            if (double.IsNaN(valueFeet) || double.IsInfinity(valueFeet))
                return false;

            if (incrementMm == 0)
            {
                roundedFeet = Math.Round(valueFeet, 6);
                return !double.IsNaN(roundedFeet) && !double.IsInfinity(roundedFeet);
            }

            if (!IsValidIncrementMm(incrementMm))
                return false;

            double mm = Math.Round(valueFeet * 304.8, 2);
            double candidate = Math.Round(mm / incrementMm) * incrementMm / 304.8;
            if (double.IsNaN(candidate) || double.IsInfinity(candidate))
                return false;

            roundedFeet = candidate;
            return true;
        }

        public static ((double X, double Y) HandXY, (double X, double Y) FacingXY) ResolveHorizontalSlabAxes(
            double handX, double handY, double facingX, double facingY)
        {
            double handLen = Math.Sqrt(handX * handX + handY * handY);
            double hx = handLen > 1e-9 ? handX / handLen : 1.0;
            double hy = handLen > 1e-9 ? handY / handLen : 0.0;

            double facingLen = Math.Sqrt(facingX * facingX + facingY * facingY);
            if (facingLen > 1e-9)
            {
                double fx = facingX / facingLen;
                double fy = facingY / facingLen;
                // Only accept facingXY if it is not nearly parallel to handXY.
                if (Math.Abs(hx * fx + hy * fy) < 0.99)
                    return ((hx, hy), (fx, fy));
            }

            // When FacingOrientation is vertical (0, 0, +-1) on slabs, fall back to BasisZ x HandXY.
            return ((hx, hy), (-hy, hx));
        }

        public static bool AreGridDirectionsParallelOrSame(
            long? gridIdA, double dirAX, double dirAY,
            long? gridIdB, double dirBX, double dirBY,
            double parallelTolerance = 1e-3)
        {
            if (gridIdA.HasValue && gridIdB.HasValue && gridIdA.Value == gridIdB.Value)
                return true;

            double lenA = Math.Sqrt(dirAX * dirAX + dirAY * dirAY);
            double lenB = Math.Sqrt(dirBX * dirBX + dirBY * dirBY);
            if (lenA < 1e-9 || lenB < 1e-9)
                return false;

            double dot = Math.Abs((dirAX / lenA) * (dirBX / lenB) + (dirAY / lenA) * (dirBY / lenB));
            return dot >= 1.0 - parallelTolerance;
        }
    }
}
