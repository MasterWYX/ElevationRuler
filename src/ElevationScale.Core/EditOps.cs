using System;

namespace ElevationScale.Core
{
    public sealed class ResizeResult { public double NewMove, Length; public bool Flipped, MeetsMin; }
    public sealed class BreakResult { public string Error; public double L1, L2, Seg1Min, Seg1Max, Seg2Min, Seg2Max; }

    /// <summary>Tool 4 几何计算：F-10 / F-11 / F-12 / F-13。</summary>
    public static class EditOps
    {
        /// <summary>F-10：delta 为输入 ΔL；为 null 时使用鼠标轴向坐标 cMouse。固定端不变，s &lt; 0 翻转至固定端另一侧。</summary>
        public static ResizeResult ShortenExtend(double cFix, double cMove, double? delta, double cMouse, double uor)
        {
            int sigma = cMove > cFix ? 1 : -1;
            double x = Math.Abs(cMove - cFix);
            double dY = delta ?? (cMouse - cMove) * sigma;
            double s = x + dY, len = Math.Abs(s);
            return new ResizeResult { NewMove = cFix + sigma * s, Length = len, Flipped = s < 0, MeetsMin = Formulas.MeetsMinLength(len, uor) };
        }

        /// <summary>F-11：固定长度（鼠标）。</summary>
        public static double FixedLengthByMouse(double cFix, double cMouse) => Math.Abs(cMouse - cFix);

        /// <summary>F-12：打断；超出范围 V-84，任一段 &lt; 0.1 m V-85。</summary>
        public static BreakResult Break(double cMin, double cMax, double p1, double p2, double uor)
        {
            double cs = Math.Min(p1, p2), ce = Math.Max(p1, p2);
            if (cs < cMin - uor || ce > cMax + uor) return new BreakResult { Error = "V-84" };
            var r = new BreakResult { L1 = cs - cMin, L2 = cMax - ce, Seg1Min = cMin, Seg1Max = cs, Seg2Min = ce, Seg2Max = cMax };
            if (!Formulas.MeetsMinLength(r.L1, uor) || !Formulas.MeetsMinLength(r.L2, uor)) r.Error = "V-85";
            return r;
        }
    }
}
