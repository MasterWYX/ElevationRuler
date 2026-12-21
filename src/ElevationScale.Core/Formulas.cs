using System;
using System.Collections.Generic;
using System.Globalization;

namespace ElevationScale.Core
{
    public enum Axis { X = 0, Y = 1, Z = 2 }

    /// <summary>PRD 2.1 公式 F-01～F-27。全部为纯计算，不访问宿主。</summary>
    public static class Formulas
    {
        public const double MinLength = 0.1;            // F-13 / T4-GEN-07
        public const double AxisTieTolerance = 0.001;   // T3-AUTO-02 / 13.3
        public const double CollinearTolerance = 0.005; // 13.6 T_collinear
        const double Eps = 1e-9;

        /// <summary>F-01：E(c) = E0 + (c − c0) / K</summary>
        public static double Elevation(double c, double c0, double e0, double k)
        { if (k <= 0) throw new ArgumentOutOfRangeException(nameof(k), "V-43"); return e0 + (c - c0) / k; }

        /// <summary>F-18：c = c0 + (E − E0) × K</summary>
        public static double Coordinate(double e, double c0, double e0, double k)
        { if (k <= 0) throw new ArgumentOutOfRangeException(nameof(k), "V-43"); return c0 + (e - e0) * k; }

        /// <summary>F-19：按小数位数四舍五入，中点远离零；负零返回 0。</summary>
        public static double RoundAwayFromZero(double v, int decimals)
        {
            if (decimals < 0 || decimals > 3) throw new ArgumentOutOfRangeException(nameof(decimals));
            double f = Math.Pow(10, decimals);
            double r = Math.Floor(Math.Abs(v) * f + 0.5 + Eps) / f;
            r = v < 0 ? -r : r;
            return r == 0 ? 0.0 : r;
        }

        public static string FormatLabel(double v, int decimals)
        {
            double r = RoundAwayFromZero(v, decimals);
            string s = r.ToString("F" + decimals, CultureInfo.InvariantCulture);
            if (s.StartsWith("-", StringComparison.Ordinal) && double.Parse(s, CultureInfo.InvariantCulture) == 0) s = s.Substring(1);
            return s;
        }

        /// <summary>F-16 / F-17：E_n = n × step（从高程 0 起算），仅返回 [eMin, eMax] 内的位置（含端点）。</summary>
        public static List<double> GridElevations(double eMin, double eMax, double step)
        {
            if (step <= 0) throw new ArgumentOutOfRangeException(nameof(step));
            var r = new List<double>();
            long n0 = (long)Math.Ceiling(eMin / step - Eps), n1 = (long)Math.Floor(eMax / step + Eps);
            for (long n = n0; n <= n1; n++) r.Add(n * step);
            return r;
        }

        /// <summary>F-20：显示值为整数且为奇数（含负奇数）时保留。</summary>
        public static bool IsOddLabel(double v, int decimals)
        {
            double r = RoundAwayFromZero(v, decimals);
            double ri = Math.Round(r);
            return Math.Abs(r - ri) < Eps && ((long)ri) % 2 != 0;
        }

        /// <summary>F-21：s = Δh × m标注 为偶数整数时，尚未开启奇数标注的标尺跳过开启。</summary>
        public static bool AllLabelsEven(double dh, int labelMultiple)
        {
            double s = dh * labelMultiple, si = Math.Round(s);
            return Math.Abs(s - si) < Eps && ((long)si) % 2 == 0;
        }

        /// <summary>F-13：L ≥ 0.1 m − 1 UOR 视为满足。</summary>
        public static bool MeetsMinLength(double length, double uor) => length >= MinLength - uor;

        /// <summary>F-25 / F-26 / F-27</summary>
        public static double BlockAxialSize(double dh, double k) => dh * k;
        public static double TickSpacing(double dh, int m, double k) => dh * m * k;
        public static double LabelSpacing(double dh, int m, double k) => dh * m * k;
    }
}
