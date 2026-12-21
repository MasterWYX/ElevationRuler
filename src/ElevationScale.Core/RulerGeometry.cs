using System;
using System.Collections.Generic;

namespace ElevationScale.Core
{
    public enum MemberRole { Outline, Center, LeftBlock, RightBlock, LeftLine, RightLine, FullBlock, MidLine, LeftBox, RightBox, LeftTick, RightTick, LeftLabel, RightLabel }

    /// <summary>局部坐标成员：c 为轴向坐标，v 为横向坐标（右侧为正，F-24 / SG-02）。</summary>
    public sealed class Member
    {
        public MemberRole Role;
        public double C0, C1, V0, V1;   // 线/面：轴向 [C0,C1]，横向 [V0,V1]；文字：(C0, V0)
        public bool Filled;             // SG-25：Fill 随层
        public string Text; public TextJust Just;
        public double Elevation;        // 刻度/标注对应高程
        public bool OddHidden;          // T4-OD：被“仅标注奇数高程”隐藏
        public override string ToString() => $"{Role} c[{C0:0.###},{C1:0.###}] v[{V0:0.###},{V1:0.###}] {Text}";
    }

    /// <summary>实例构造参数中与几何相关的部分（EL-03）。</summary>
    public sealed class RulerPlacement
    {
        public double CMin, CMax;       // 逻辑中心线轴向范围（EL-08）
        public double C0, E0, K = 1;    // 基准坐标、基准高程、竖向放大倍数
        public bool OddOnly;            // “仅标注奇数高程”状态
    }

    /// <summary>SG-00～SG-31：按定义快照与实例参数计算应有成员（创建、重建、完整性判定 SG-31 共用）。</summary>
    public static class RulerGeometry
    {
        const double Eps = 1e-9;

        public static List<Member> Build(RulerDefinition d, RulerPlacement p)
        {
            if (p.CMax - p.CMin <= Eps) throw new ArgumentException("标尺长度须 > 0");
            if (d.StyleNo != 1 && d.LeftWidth == 0 && d.RightWidth == 0) throw new InvalidOperationException("V-160");
            double lw = d.LeftWidth, rw = d.RightWidth, dh = d.ElevationStep;
            double eA = Formulas.Elevation(p.CMin, p.C0, p.E0, p.K), eB = Formulas.Elevation(p.CMax, p.C0, p.E0, p.K);
            double eMin = Math.Min(eA, eB), eMax = Math.Max(eA, eB);
            Func<double, double> C = e => Formulas.Coordinate(e, p.C0, p.E0, p.K);
            var m = new List<Member>();
            if (!(lw == 0 && rw == 0)) m.Add(new Member { Role = MemberRole.Outline, C0 = p.CMin, C1 = p.CMax, V0 = -lw, V1 = rw });
            if (d.StyleNo == 1) m.Add(new Member { Role = MemberRole.Center, C0 = p.CMin, C1 = p.CMax });

            // SG-20/21：第 n 段覆盖 [nΔh,(n+1)Δh)，n = ⌊E/Δh⌋，两端按标尺范围裁剪
            for (long n = (long)Math.Floor(eMin / dh + Eps); n * dh < eMax - Eps; n++)
            {
                double a = Math.Max(n * dh, eMin), b = Math.Min((n + 1) * dh, eMax);
                if (b - a <= Eps) continue;
                double ca = Math.Min(C(a), C(b)), cb = Math.Max(C(a), C(b));
                bool even = n % 2 == 0;
                switch (d.StyleNo)
                {
                    case 1:
                        if (even && lw > 0) m.Add(Seg(MemberRole.LeftBlock, ca, cb, -lw, 0, true));
                        if (!even && rw > 0) m.Add(Seg(MemberRole.RightBlock, ca, cb, 0, rw, true));
                        break;
                    case 2:
                        if (even && lw > 0) m.Add(Seg(MemberRole.LeftLine, ca, cb, -lw / 2, -lw / 2, false));
                        if (!even && rw > 0) m.Add(Seg(MemberRole.RightLine, ca, cb, rw / 2, rw / 2, false));
                        break;
                    case 3:
                        if (!even) m.Add(Seg(MemberRole.FullBlock, ca, cb, -lw, rw, true));
                        break;
                    case 4:
                        if (even) m.Add(Seg(MemberRole.MidLine, ca, cb, 0, 0, false));
                        break;
                    case 5:
                        if (even && lw > 0) m.Add(Seg(MemberRole.LeftBox, ca, cb, -lw, 0, false));
                        if (even && rw > 0) m.Add(Seg(MemberRole.RightBox, ca, cb, 0, rw, false));
                        break;
                }
            }

            // F-16 刻度：从外轮廓边缘向外；该侧宽度为 0 时自 v=0 起画（SG-01 / SG-24）
            if (d.Ticks != SideOption.None)
                foreach (double e in Formulas.GridElevations(eMin, eMax, dh * d.TickMultiple))
                {
                    double c = C(e);
                    if (d.Ticks == SideOption.Left || d.Ticks == SideOption.Both)
                        m.Add(new Member { Role = MemberRole.LeftTick, C0 = c, C1 = c, V0 = -lw, V1 = -lw - d.LeftTickLength, Elevation = e });
                    if (d.Ticks == SideOption.Right || d.Ticks == SideOption.Both)
                        m.Add(new Member { Role = MemberRole.RightTick, C0 = c, C1 = c, V0 = rw, V1 = rw + d.RightTickLength, Elevation = e });
                }

            // F-17 标注：距逻辑中心线 LabelDistance；端点不额外标注（T1-07）；T1-09 两侧镜像
            if (d.Labels != SideOption.None)
                foreach (double e in Formulas.GridElevations(eMin, eMax, dh * d.LabelMultiple))
                {
                    double c = C(e); string t = Formulas.FormatLabel(e, d.Decimals);
                    bool hide = p.OddOnly && !Formulas.IsOddLabel(e, d.Decimals);
                    if (d.Labels == SideOption.Right || d.Labels == SideOption.Both)
                        m.Add(new Member { Role = MemberRole.RightLabel, C0 = c, V0 = d.LabelDistance, Text = t, Just = d.Justification, Elevation = e, OddHidden = hide });
                    if (d.Labels == SideOption.Left || d.Labels == SideOption.Both)
                        m.Add(new Member { Role = MemberRole.LeftLabel, C0 = c, V0 = -d.LabelDistance, Text = t,
                            Just = d.Labels == SideOption.Both ? DefinitionValidator.Mirror(d.Justification) : d.Justification, Elevation = e, OddHidden = hide });
                }
            return m;
        }

        static Member Seg(MemberRole r, double c0, double c1, double v0, double v1, bool fill) =>
            new Member { Role = r, C0 = c0, C1 = c1, V0 = v0, V1 = v1, Filled = fill };
    }

    /// <summary>F-24 / F-05 / TXT-01：局部 (c, v) → 世界坐标。X 轴右侧 −Y；Y 轴右侧 +X；Z 轴右侧 +X（XZ 平面）。</summary>
    public static class AxisFrame
    {
        public static double[] Right(Axis a) => a == Axis.X ? new[] { 0.0, -1, 0 } : new[] { 1.0, 0, 0 };

        public static double[] ToWorld(Axis a, double[] anchor, double c, double v, double offset = 0)
        {
            var p = (double[])anchor.Clone(); var r = Right(a);
            p[(int)a] = c;
            for (int i = 0; i < 3; i++) p[i] += (v + offset) * r[i];
            return p;
        }
    }
}
