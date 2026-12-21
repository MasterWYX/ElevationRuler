using System;

namespace ElevationScale.Core
{
    /// <summary>T3-AUTO-01/02 与 13.3：按投影长度绝对值取轴；与最大值之差 ≤ 1 mm 的轴为候选轴。</summary>
    public static class AutoAxis
    {
        /// <returns>零矢量返回 null（调用方沿用最后有效轴向，T3-AUTO-04）。</returns>
        public static Axis? Resolve(double dx, double dy, double dz, bool is3D, double tolerance = Formulas.AxisTieTolerance)
        {
            double px = Math.Abs(dx), py = Math.Abs(dy), pz = is3D ? Math.Abs(dz) : 0;
            double max = Math.Max(px, Math.Max(py, pz));
            if (max <= 1e-12) return null;
            const double e = 1e-12;
            bool cx = max - px <= tolerance + e, cy = max - py <= tolerance + e, cz = is3D && max - pz <= tolerance + e;
            int count = (cx ? 1 : 0) + (cy ? 1 : 0) + (cz ? 1 : 0);
            if (count == 1) return cx ? Axis.X : cy ? Axis.Y : Axis.Z;
            if (cx && cy) return Axis.Y;   // {X,Y} 或 {X,Y,Z}
            return Axis.Z;                 // {Y,Z} 或 {X,Z}
        }
    }
}
