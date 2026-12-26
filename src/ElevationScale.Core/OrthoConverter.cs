using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core
{
    public enum Anchor { Start, End, Middle }

    public sealed class OrthoResult
    {
        public string Error;                       // V-21-2 共线 / V-21-3 极短 / V-21-4 Gap / V-21-5 折返
        public Axis Axis; public int Sign;         // 生成方向：Sign × 轴单位向量
        public double Length;                      // 真实物理总长度（不含 Gap）
        public List<List<double[]>> SubElements;   // 与输入子图元一一对应，顶点数量与顺序不变
    }

    /// <summary>Tool 7（第 13 章）几何核心。输入为参考变换后的 Active Model 坐标（3 分量，2D 时 z=0）。</summary>
    public static class OrthoConverter
    {
        /// <param name="mode">null 表示“自动”；否则为固定轴。</param>
        public static OrthoResult Convert(IList<IList<double[]>> subs, Axis? mode, Anchor anchor, bool switchDirection, bool is3D, double tBase)
        {
            var S = subs[0][0]; var E = subs[subs.Count - 1].Last();
            foreach (var se in subs) for (int i = 1; i < se.Count; i++) if (Dist(se[i - 1], se[i]) <= tBase) return Err("V-21-3");
            for (int i = 1; i < subs.Count; i++) if (Dist(subs[i - 1].Last(), subs[i][0]) > tBase) return Err("V-21-4");
            var d = Sub(E, S); double ld = Norm(d);
            if (ld <= tBase) return Err("V-21-3");
            var u = d.Select(x => x / ld).ToArray();
            foreach (var se in subs) foreach (var pt in se)
            {
                var w = Sub(pt, S); double t = Dot(w, u);
                if (Norm(w.Select((x, k) => x - t * u[k]).ToArray()) > Formulas.CollinearTolerance + 1e-12) return Err("V-21-2");
            }
            foreach (var se in subs) for (int i = 1; i < se.Count; i++) if (Dot(Sub(se[i], se[i - 1]), u) <= tBase) return Err("V-21-5");

            Axis axis; int baseSign;
            if (mode == null) { axis = AutoAxis.Resolve(d[0], d[1], d[2], is3D).Value; baseSign = d[(int)axis] >= 0 ? 1 : -1; } // R-02：沿原走向
            else { axis = mode.Value; baseSign = 1; }

            var lens = subs.Select(se => Enumerable.Range(1, se.Count - 1).Select(i => Dist(se[i - 1], se[i])).ToList()).ToList();
            double total = lens.Sum(l => l.Sum());
            var dir = new double[3]; dir[(int)axis] = baseSign;
            double[] basePt; double off;
            if (anchor == Anchor.Start) { basePt = S; off = 0; }
            else if (anchor == Anchor.End) { basePt = E; off = total; }
            else { basePt = PointAt(subs, lens, total / 2); off = total / 2; }
            var org = basePt.Select((x, k) => x - dir[k] * off).ToArray();
            var outList = new List<List<double[]>>(); double acc = 0;
            for (int s = 0; s < subs.Count; s++)
            {
                var r = new List<double[]> { org.Select((x, k) => x + dir[k] * acc).ToArray() };
                foreach (double l in lens[s]) { acc += l; r.Add(org.Select((x, k) => x + dir[k] * acc).ToArray()); }
                outList.Add(r);
            }

            int finalSign = baseSign;
            if (switchDirection)
            {
                // “切换方向”：保持正交化后的空间位置不变，仅将新线元的矢量走向（起终点及子段顺序）反转
                finalSign = -baseSign;
                outList.Reverse();
                for (int i = 0; i < outList.Count; i++)
                    outList[i].Reverse();
            }
            return new OrthoResult { Axis = axis, Sign = finalSign, Length = total, SubElements = outList };
        }

        static double[] PointAt(IList<IList<double[]>> subs, List<List<double>> lens, double s)
        {
            double acc = 0;
            for (int i = 0; i < subs.Count; i++)
                for (int j = 1; j < subs[i].Count; j++)
                {
                    double l = lens[i][j - 1];
                    if (acc + l >= s - 1e-12) { double t = (s - acc) / l; return subs[i][j - 1].Select((x, k) => x + (subs[i][j][k] - x) * t).ToArray(); }
                    acc += l;
                }
            return subs.Last().Last();
        }
        static OrthoResult Err(string c) => new OrthoResult { Error = c };
        static double[] Sub(double[] a, double[] b) => a.Select((x, i) => x - b[i]).ToArray();
        static double Dot(double[] a, double[] b) => a.Select((x, i) => x * b[i]).Sum();
        static double Norm(double[] a) => Math.Sqrt(Dot(a, a));
        static double Dist(double[] a, double[] b) => Norm(Sub(a, b));
    }
}
