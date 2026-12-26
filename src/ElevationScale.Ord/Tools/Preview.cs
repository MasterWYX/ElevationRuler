using System;
using System.Collections.Generic;
using System.Linq;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// 一层临时图形。内容键不变时直接重绘已建图元，缩放与平移不再重建几何、文字和样式。
    /// </summary>
    internal sealed class PreviewLayer
    {
        string _key;
        Element _merged;
        bool _built;

        public void Draw(string key, Func<IEnumerable<Element>> build)
        {
            if (!_built || _key != key)
            {
                _merged = Preview.Merge(build().Where(e => e != null).ToList());
                _key = key;
                _built = true;
            }
            Preview.Submit(_merged);
        }

        public void Invalidate() { _merged = null; _built = false; }
    }

    /// <summary>动态预览图元构造与瞬时绘制。</summary>
    internal static class Preview
    {
        // LEAD-01：鼠标投影引线
        public const uint LeaderColor = 4;
        public const int LeaderStyle = 2;
        public const uint LeaderWeight = 2;
        // CL-01：临时显示的逻辑中心线（范围带入的参与标尺、缩短/延长跟随、非构造参数高亮）
        public const uint CenterlineColor = 5;
        public const int CenterlineStyle = 2;
        public const uint CenterlineWeight = 3;
        // T2-BASE-01：Tool 2 基准十字
        public const uint BaseCrossColor = 3;
        const int MemberLimit = RulerMarks.Limit;     // TECH-21：单次预览图元上限
        const double MinTextPx = 3;       // 小于此像素高度的文字无法辨认，不绘制
        const double MinGapPx = 2;

        public static void Clear()
        {
            try { Session.GetActiveViewport()?.SetNeedsRefresh(); }
            catch (Exception) { }
        }

        /// <summary>
        /// 宿主每次提交临时图形约耗时 1 ms，与图元复杂度几乎无关；合并为一个单元后只提交一次。
        /// </summary>
        public static Element Merge(IList<Element> elements)
        {
            if (elements.Count <= 1) return elements.FirstOrDefault();
            return new CellHeaderElement(Model, "ES_PREVIEW", DPoint3d.Zero, DMatrix3d.Identity, elements);
        }

        public static void Submit(Element el)
        {
            if (el == null) return;
            var redraw = new RedrawElems { DrawMode = DgnDrawMode.TempDraw, DrawPurpose = DrawPurpose.Dynamics };
            var vp = Session.GetActiveViewport();
            if (vp != null) redraw.SetDynamicsViewsFromActiveViewSet(vp);
            redraw.DoRedraw(el);
        }

        public static void Redraw(IList<Element> elements) => Submit(Merge(elements));

        static DgnModel Model => Session.Instance.GetActiveDgnModel();

        /// <summary>视图中一像素对应的米数。</summary>
        public static double MetersPerPixel(double[] at)
        {
            var dm = Model;
            var vp = Session.GetActiveViewport();
            if (dm == null || vp == null) return 0;
            return vp.GetPixelSizeAtPoint(RulerElementBuilder.Pt(dm, at), DgnCoordSystem.Root) / dm.GetModelInfo().UorPerMeter;
        }

        /// <summary>显示精度档位：同档内缩放复用已建图元，跨档才重建。</summary>
        public static string DetailKey(RulerInstance inst)
        {
            double mpp = MetersPerPixel(inst.Start);
            return $"{ShowsText(inst, mpp)}{ShowsDivisions(inst, mpp)}";
        }

        /// <summary>屏幕固定尺寸标记的缩放档位，变化约 10% 才重建。</summary>
        public static string ScaleKey(double[] at)
        {
            double mpp = MetersPerPixel(at);
            return mpp > 0 ? Math.Round(Math.Log(mpp, 1.1)).ToString() : "0";
        }

        static bool ShowsText(RulerInstance i, double mpp) => mpp <= 0 || i.Snapshot.TextHeightMm / 1000 >= MinTextPx * mpp;
        static bool ShowsDivisions(RulerInstance i, double mpp) => mpp <= 0 || i.Snapshot.ElevationStep * i.K >= MinGapPx * mpp;

        public const string SimplifiedNotice = "标尺较多，预览已抽稀显示；创建结果完整";

        public static List<Element> RulerElements(params RulerInstance[] instances) => RulerElements(instances, out _);

        public static List<Element> RulerElements(IReadOnlyList<RulerInstance> instances, out bool simplified)
        {
            simplified = false;
            var list = new List<Element>();
            var dm = Model;
            if (dm == null) return list;
            var members = new List<List<Member>>();
            foreach (var inst in instances)
            {
                double mpp = MetersPerPixel(inst.Start);
                bool text = ShowsText(inst, mpp), parts = ShowsDivisions(inst, mpp);
                members.Add(RulerFactory.Members(inst).Where(m => !m.OddHidden &&
                    (m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel ? text
                        : parts || m.Role == MemberRole.Outline || m.Role == MemberRole.Center)).Take(MemberLimit).ToList());
            }
            // 单条标尺始终完整显示；多条时按预算取舍。
            if (instances.Count > 1) members = PreviewBudget.Select(members, out simplified);
            using (var active = new ActiveSettingsApplier.Batch())
                for (int i = 0; i < instances.Count; i++)
                {
                    var b = new RulerElementBuilder(dm, instances[i], preview: true);
                    foreach (var m in members[i])
                    {
                        var el = b.Build(m);
                        if (string.IsNullOrEmpty(instances[i].Snapshot.ElementTemplate)) active.Apply(el);
                        if (m.Filled) RulerElementBuilder.ApplyFill(el);
                        list.Add(el);
                    }
                }
            return list;
        }
        const uint BackgroundColor = 255;

        /// <summary>
        /// T4-SE-12：调整预览时临时隐藏原标尺。以背景色覆盖绘制，不修改图元的可见性，因此不产生任何 DGN 写入。
        /// </summary>
        public static IEnumerable<Element> Conceal(RulerInstance original)
        {
            var dm = Model;
            if (dm == null) yield break;
            var b = new RulerElementBuilder(dm, original, preview: true);
            foreach (var m in RulerFactory.Members(original).Where(x => !x.OddHidden).Take(MemberLimit))
            {
                var el = b.Build(m);
                Style(el, BackgroundColor, 0, 3);
                if (m.Filled) RulerElementBuilder.ApplyFill(el, BackgroundColor);
                yield return el;
            }
        }

        /// <summary>T2-39 / T2-PREV-03：3 号色、10 号线宽、半臂 15 px 的屏幕固定尺寸十字。</summary>
        public static IEnumerable<Element> CrossMarkers(IEnumerable<double[]> points, uint color = BaseCrossColor, uint weight = 10, double armPx = 15)
        {
            var dm = Model;
            foreach (var p in points)
            {
                double arm = armPx * MetersPerPixel(p);
                yield return Line(dm, new[] { p[0] - arm, p[1], p[2] }, new[] { p[0] + arm, p[1], p[2] }, color, 0, weight);
                yield return Line(dm, new[] { p[0], p[1] - arm, p[2] }, new[] { p[0], p[1] + arm, p[2] }, color, 0, weight);
            }
        }

        /// <summary>13.8 / INT-07：正交结果线与中点空心方向箭头（屏幕固定尺寸）。</summary>
        public static IEnumerable<Element> OrthoResult(OrthoResult r)
        {
            var dm = Model;
            if (dm == null || r == null || r.Error != null) yield break;
            foreach (var sub in r.SubElements) yield return Polyline(dm, sub, 2, 0, 2);

            var s0 = r.SubElements.First().First();
            var dir = new double[3];
            dir[(int)r.Axis] = r.Sign;
            double[] At(double along, double side)
            {
                var p = new[] { s0[0] + dir[0] * along, s0[1] + dir[1] * along, s0[2] + dir[2] * along };
                p[r.Axis == Axis.X ? 1 : 0] += side;
                return p;
            }
            double mid = r.Length * 0.5, px = MetersPerPixel(At(mid, 0));
            var tip = At(mid + 8.4 * px, 0);
            yield return Polyline(dm, new[] { tip, At(mid - 5.6 * px, 6 * px), At(mid - 5.6 * px, -6 * px), tip }, 2, 0, 2);
        }

        /// <summary>CL-01：标尺逻辑中心线，5 号色、2 号线型、3 号线宽。</summary>
        public static Element Centerline(RulerInstance inst) => Line(Model, inst.Start, inst.End, CenterlineColor, CenterlineStyle, CenterlineWeight);

        public static IEnumerable<Element> Centerlines(IEnumerable<RulerInstance> instances)
        {
            if (Model == null) yield break;
            foreach (var i in instances) yield return Centerline(i);
        }

        public static Element Leader(double[] mouse, Axis axis, double[] first)
        {
            var q = (double[])first.Clone();
            q[(int)axis] = mouse[(int)axis];
            return Line(Model, mouse, q, LeaderColor, LeaderStyle, LeaderWeight);
        }

        public static IEnumerable<Element> Candidates(IEnumerable<LineCandidate> candidates)
        {
            var dm = Model;
            if (dm == null) yield break;
            foreach (var c in candidates)
            {
                if (!c.IsActiveCandidate || c.LayerOff) continue;  // VIS-11 关闭图层不强制显示
                uint color = c.RejectCode == null ? 2u : 6u;       // T2-PREV-02：有效 2 号色，无效未排除 6 号色
                foreach (var sub in c.SubElements) yield return Polyline(dm, sub, color, 0, 3);
            }
        }

        public static IEnumerable<Element> Polylines(IEnumerable<IReadOnlyList<double[]>> lines, uint color, uint weight)
        {
            var dm = Model;
            foreach (var l in lines) yield return Polyline(dm, l, color, 0, weight);
        }

        /// <summary>已选标尺用外框虚线标出（与原型一致）；每条只画一个图元，不改动原生选择集。</summary>
        public static IEnumerable<Element> RulerFrames(IEnumerable<RulerRecord> rulers)
        {
            var dm = Model;
            if (dm == null) yield break;
            foreach (var r in rulers.Where(x => x?.Instance != null && x.Model == dm.ModelName))
                yield return Polyline(dm, RulerFrame.Corners(r.Instance, 3 * MetersPerPixel(r.Instance.Start), close: true), 7, 2, 2);
        }

        /// <summary>框选矩形：窗选为实线，从右往左的交叉选为虚线。</summary>
        public static IEnumerable<Element> Box(DPoint3d start, DPoint3d end, Viewport vp)
        {
            var v = vp.ActiveToView(new[] { start, end });
            double z = v[0].Z;
            var c = vp.ViewToActive(new[]
            {
                new DPoint3d(v[0].X, v[0].Y, z), new DPoint3d(v[1].X, v[0].Y, z),
                new DPoint3d(v[1].X, v[1].Y, z), new DPoint3d(v[0].X, v[1].Y, z),
            });
            bool crossing = v[1].X < v[0].X;
            for (int i = 0; i < 4; i++)
            {
                var edge = new LineElement(Model, null, new DSegment3d(c[i], c[(i + 1) % 4]));
                Style(edge, 7, crossing ? 2 : 0, 1);
                yield return edge;
            }
        }

        static Element Line(DgnModel dm, double[] a, double[] b, uint color, int style, uint weight)
        {
            var el = new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, a), RulerElementBuilder.Pt(dm, b)));
            Style(el, color, style, weight);
            return el;
        }

        static Element Polyline(DgnModel dm, IReadOnlyList<double[]> pts, uint color, int style, uint weight)
        {
            if (pts.Count == 2) return Line(dm, pts[0], pts[1], color, style, weight);
            var el = new LineStringElement(dm, null, pts.Select(p => RulerElementBuilder.Pt(dm, p)).ToArray());
            Style(el, color, style, weight);
            return el;
        }

        static void Style(Element el, uint color, int style, uint weight)
        {
            using (var s = new ElementPropertiesSetter())
            {
                s.SetColor(color);
                s.SetLinestyle(style, null);
                s.SetWeight(weight);
                s.Apply(el);
            }
        }
    }

    /// <summary>已选标尺外框高亮层。</summary>
    internal sealed class SelectionFrames
    {
        readonly PreviewLayer _layer = new PreviewLayer();

        public void Draw(IReadOnlyList<RulerRecord> rulers)
        {
            var first = rulers.FirstOrDefault(r => r?.Instance != null)?.Instance;
            if (first == null) { _layer.Invalidate(); return; }
            _layer.Draw(string.Join(",", rulers.Select(r => r.Instance?.InstanceId)) + "|" + OrdHost.ContentVersion + "|" + Preview.ScaleKey(first.Start),
                () => Preview.RulerFrames(rulers));
        }
    }

    /// <summary>
    /// MARK-01：所有范围参与标尺的逻辑中心线层。内容键不变时不重新解析范围，也不重建图元。
    /// </summary>
    internal sealed class ScopeCenterlines
    {
        readonly PreviewLayer _layer = new PreviewLayer();
        string _key;

        /// <summary>最近一次解析出的中心线实例（已按上限截断）。</summary>
        public IReadOnlyList<RulerInstance> Instances { get; private set; } = new List<RulerInstance>();

        /// <param name="resolve">返回活动 Model 内需画中心线的实例（已按上限截断）及被截断的条数。</param>
        public void Draw(string key, Func<(IReadOnlyList<RulerInstance> Instances, int Omitted)> resolve)
        {
            if (_key != key)
            {
                var (instances, omitted) = resolve();
                Instances = instances;
                _key = key;
                if (omitted > 0)
                    OrdHost.Instance.Message($"参与运算的标尺共 {instances.Count + omitted} 条，超过预览上限，仅显示其中 {instances.Count} 条的逻辑中心线；执行范围不受影响。");
            }
            if (Instances.Count == 0) { _layer.Invalidate(); return; }
            _layer.Draw(_key, () => Preview.Centerlines(Instances));
        }

        public void Clear()
        {
            _key = null;
            Instances = new List<RulerInstance>();
            _layer.Invalidate();
        }
    }

    /// <summary>标尺主体（不含标注）的矩形范围，供高亮、框选与内部点选共用。</summary>
    internal static class RulerFrame
    {
        public static List<double[]> Corners(RulerInstance i, double pad = 0, bool close = false)
        {
            var d = i.Snapshot;
            double left = d.LeftWidth + pad, right = d.RightWidth + pad;
            if (d.Ticks == SideOption.Left || d.Ticks == SideOption.Both) left += d.LeftTickLength;
            if (d.Ticks == SideOption.Right || d.Ticks == SideOption.Both) right += d.RightTickLength;
            double[] P(double c, double v) => AxisFrame.ToWorld(i.Axis, i.Start, c, v);
            var list = new List<double[]>
            {
                P(i.CMin - pad, -left), P(i.CMax + pad, -left), P(i.CMax + pad, right), P(i.CMin - pad, right),
            };
            if (close) list.Add(list[0]);
            return list;
        }

        public static List<(double X, double Y)> ToView(IEnumerable<double[]> pts, Viewport vp, DgnModel dm) =>
            vp.ActiveToView(pts.Select(p => RulerElementBuilder.Pt(dm, p)).ToArray()).Select(p => (p.X, p.Y)).ToList();
    }
}