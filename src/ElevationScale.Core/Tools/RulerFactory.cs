using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using ElevationScale.Core.Instances;

namespace ElevationScale.Core.Tools
{
    /// <summary>Tool 2/3 创建标尺实例（EL-03）及应有成员；宿主负责按成员写入图元并回填 Element ID。</summary>
    public static class RulerFactory
    {
        public static RulerInstance Create(RulerDefinition def, Axis axis, double[] start, double[] end, double c0, double e0, double k,
                                           double offset, SourceTool src, BaseMode mode, string instanceId)
        {
            if (k <= 0) throw new ArgumentOutOfRangeException(nameof(k), "竖向放大倍数须 > 0");
            var n = AxisFrame.Right(axis);
            var i = new RulerInstance
            {
                InstanceId = instanceId, Source = src, Axis = axis, BaseMode = mode, C0 = c0, E0 = e0, K = k, Offset = offset,
                Start = Add(start, n, offset), End = Add(end, n, offset), DefinitionId = def.DefinitionId, Snapshot = def.Clone(),
            };
            if (!Formulas.MeetsMinLength(i.Length, 1e-5)) throw new InvalidOperationException("LEN-MIN");
            return i;
        }

        public static List<Member> Members(RulerInstance i) => RulerGeometry.Build(i.Snapshot, i.Placement);

        /// <summary>F-05：P′ = P + d·n。</summary>
        public static double[] Add(double[] p, double[] n, double d) => new[] { p[0] + d * n[0], p[1] + d * n[1], p[2] + d * n[2] };
    }

    /// <summary>Tool 2 线元判定与基准（T2-SEL-06 / F-03 / F-04 / F-06）。</summary>
    public static class LineToRuler
    {
        public const double ParallelTol = 0.005;

        /// <summary>F-06 + F-13：非轴向两分量首尾差均 ≤ 5 mm，且轴向投影 ≥ 0.1 m − 1 UOR。</summary>
        public static bool IsAxisParallel(double[] a, double[] b, Axis axis, double uor)
        {
            int ax = (int)axis;
            for (int i = 0; i < 3; i++) if (i != ax && Math.Abs(b[i] - a[i]) > ParallelTol + 1e-12) return false;
            return Formulas.MeetsMinLength(Math.Abs(b[ax] - a[ax]), uor);
        }

        /// <summary>候选可用轴（T2-AXIS-04）。</summary>
        public static List<Axis> ValidAxes(double[] a, double[] b, bool is3D, double uor) =>
            new[] { Axis.X, Axis.Y, Axis.Z }.Where(x => (is3D || x != Axis.Z) && IsAxisParallel(a, b, x, uor)).ToList();

        /// <summary>中心线：自轴向小坐标端起，沿轴到大坐标端；非轴向分量取小坐标端点（偏差 ≤ 5 mm）。</summary>
        public static (double[] Start, double[] End) Centerline(double[] a, double[] b, Axis axis)
        {
            int ax = (int)axis; var lo = a[ax] <= b[ax] ? a : b; var hi = a[ax] <= b[ax] ? b : a;
            var e = (double[])lo.Clone(); e[ax] = hi[ax]; return ((double[])lo.Clone(), e);
        }

        /// <summary>F-03 逐线基准。</summary>
        public static double PerLineBase(double ca, double cb, bool useMax) => useMax ? Math.Max(ca, cb) : Math.Min(ca, cb);

        /// <summary>F-04 整组基准（各目标 Model 独立调用）；S 含无效未排除线元。</summary>
        public static double GroupBase(IEnumerable<(double ca, double cb)> s, bool useMax) =>
            useMax ? s.Max(x => Math.Max(x.ca, x.cb)) : s.Min(x => Math.Min(x.ca, x.cb));
    }

    /// <summary>T2-INPUT-11 / Tool 3 / Tool 4-NP：从文字或 Cell 内全部文字拾取高程，须提取唯一有效数字。</summary>
    public static class ElevationPick
    {
        static readonly Regex Num = new Regex(@"(?<![\d.])[+\-−]?\d+(?:\.\d+)?(?![\d.])");

        /// <returns>成功返回数值（V-14）；无数字或多个不同数字返回 null（V-40）。</returns>
        public static double? Extract(IEnumerable<string> texts)
        {
            var vals = new List<double>();
            foreach (var t in texts ?? Enumerable.Empty<string>())
                foreach (Match m in Num.Matches(t ?? ""))
                    vals.Add(double.Parse(m.Value.Replace('−', '-'), System.Globalization.CultureInfo.InvariantCulture));
            var d = vals.Distinct().ToList();
            return d.Count == 1 ? d[0] : (double?)null;
        }
    }
}
