using System;
using System.Collections.Generic;

namespace ElevationScale.Core
{
    /// <summary>
    /// 框选判定（视图平面坐标，与爆炸视图工具同一习惯）：
    /// 从左往右拖仅选完全在框内的对象；从右往左拖同时选与框相交的对象。
    /// </summary>
    public sealed class BoxSelector
    {
        public double X0 { get; }
        public double Y0 { get; }
        public double X1 { get; }
        public double Y1 { get; }
        public bool Crossing { get; }

        public BoxSelector(double startX, double startY, double endX, double endY)
        {
            Crossing = endX < startX;
            X0 = Math.Min(startX, endX); X1 = Math.Max(startX, endX);
            Y0 = Math.Min(startY, endY); Y1 = Math.Max(startY, endY);
        }

        bool Inside(double x, double y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;

        /// <summary>包围盒快速筛选：不相交的对象不可能被选中，可跳过几何提取。</summary>
        public bool MayAccept(double minX, double minY, double maxX, double maxY) => Crossing
            ? !(maxX < X0 || minX > X1 || maxY < Y0 || minY > Y1)
            : minX >= X0 && maxX <= X1 && minY >= Y0 && maxY <= Y1;

        /// <summary>按实际折线判定；相交模式逐段裁剪，避免斜线仅因包围盒重叠被误选。</summary>
        public bool AcceptsPolyline(IReadOnlyList<(double X, double Y)> pts)
        {
            if (pts == null || pts.Count == 0) return false;
            if (!Crossing)
            {
                foreach (var p in pts) if (!Inside(p.X, p.Y)) return false;
                return true;
            }
            if (pts.Count == 1) return Inside(pts[0].X, pts[0].Y);
            for (int i = 1; i < pts.Count; i++)
                if (SegmentHits(pts[i - 1], pts[i])) return true;
            return false;
        }

        bool SegmentHits((double X, double Y) a, (double X, double Y) b)
        {
            double t0 = 0, t1 = 1, dx = b.X - a.X, dy = b.Y - a.Y;
            return Clip(-dx, a.X - X0, ref t0, ref t1) && Clip(dx, X1 - a.X, ref t0, ref t1)
                && Clip(-dy, a.Y - Y0, ref t0, ref t1) && Clip(dy, Y1 - a.Y, ref t0, ref t1);
        }

        static bool Clip(double p, double q, ref double t0, ref double t1)
        {
            if (p == 0) return q >= 0;
            double r = q / p;
            if (p < 0) { if (r > t1) return false; if (r > t0) t0 = r; }
            else { if (r < t0) return false; if (r < t1) t1 = r; }
            return true;
        }
    }

    /// <summary>
    /// 方向键选项（Civil 习惯）：上下切换选项，左右切换参数；Enter 或左键采用，右键取消。
    /// 只有一个参数时左右与上下等效。
    /// </summary>
    public sealed class OptionGroup
    {
        public string Title;
        public IReadOnlyList<string> Labels;
        public int Current;
        public Action<int> Apply;
    }

    public sealed class OptionCursor
    {
        IReadOnlyList<OptionGroup> _groups = Array.Empty<OptionGroup>();
        public bool Pending { get; private set; }
        public int Group { get; private set; }
        public int Index { get; private set; }
        public OptionGroup Active => Pending && Group < _groups.Count ? _groups[Group] : null;

        /// <summary>处理方向键。返回 false 表示当前阶段没有可切换的选项。</summary>
        public bool Move(IReadOnlyList<OptionGroup> groups, bool horizontal, int delta)
        {
            if (groups == null || groups.Count == 0) { Cancel(); return false; }
            bool first = !Pending;
            _groups = groups;
            Pending = true;
            if (first || Group >= groups.Count) { Group = 0; Index = groups[0].Current; }
            if (horizontal && groups.Count > 1)
            {
                // 首次按左右键只显示当前参数，避免直接跳过第一项。
                if (!first) Group = Wrap(Group + delta, groups.Count);
                Index = groups[Group].Current;
            }
            else Index = Wrap(Index + delta, groups[Group].Labels.Count);
            return true;
        }

        public bool Accept()
        {
            var g = Active;
            if (g == null) return false;
            int i = Index;
            Cancel();
            if (i != g.Current) g.Apply?.Invoke(i);
            return true;
        }

        public void Cancel() => Pending = false;

        static int Wrap(int i, int n) => n <= 0 ? 0 : ((i % n) + n) % n;
    }
}