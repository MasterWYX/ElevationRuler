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
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;

namespace ElevationScale.Ord.Tools
{
    /// <summary>动态预览渲染器：TempDraw 瞬时绘制（标尺、引线、整组/逐线基准 5 号红十字、Tool 7 绿色空心方向箭头）。</summary>
    internal static class Preview
    {
        const uint LeaderColor = 4;
        const int LeaderStyle = 1;
        const uint LeaderWeight = 0;

        public static void Clear()
        {
            try
            {
                var vp = Session.GetActiveViewport();
                vp?.SetNeedsRefresh();
            }
            catch (Exception) { }
        }

        public static void Ruler(RulerDefinition d, Axis axis, double[] s, double[] e, double c0, double e0, double k)
        {
            if (d == null) return;
            var inst = RulerFactory.Create(d, axis, s, e, c0, e0, k, 0, SourceTool.Tool3, BaseMode.Draw, "preview");
            Instance(inst, null);
        }

        public static void Instance(RulerInstance inst, RulerInstance hideOriginal, bool append = false)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null || inst == null) return;
            var b = new RulerElementBuilder(dm, inst);
            var redraw = CreateRedraw();
            int drawn = 0;
            foreach (var m in RulerFactory.Members(inst))
            {
                if (m.OddHidden) continue;
                if (++drawn > 2500) break; // TECH-21 性能保护
                var el = b.Build(m);
                if (!string.IsNullOrEmpty(inst.Snapshot.ElementTemplate))
                {
                    try { Templates.ElementTemplateService.ApplyForPlacement(ref el, inst.Snapshot.ElementTemplate); }
                    catch (Exception) { ActiveSettingsApplier.Apply(el); }
                }
                else ActiveSettingsApplier.Apply(el);
                if (m.Filled) RulerElementBuilder.ApplyFill(el);
                redraw.DoRedraw(el);
            }
        }

        /// <summary>T2-39 / T2-PREV-03：5 号红色、10 号线宽、半臂长 15 px 屏幕固定尺寸十字标记。</summary>
        public static void BaseCrossMarkers(IEnumerable<double[]> worldPointsMeters)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            var vp = Session.GetActiveViewport();
            if (dm == null || vp == null || worldPointsMeters == null) return;
            var redraw = CreateRedraw();
            double dpiScale = System.Drawing.SystemFonts.MessageBoxFont.Height / 12.0;
            double halfArmPx = 15.0 * Math.Max(1.0, dpiScale);

            foreach (var pt in worldPointsMeters)
            {
                var centerUor = RulerElementBuilder.Pt(dm, pt);
                double uorPerPx = Math.Max(1.0, vp.GetPixelSizeAtPoint(centerUor, DgnCoordSystem.Root));
                double armUor = halfArmPx * uorPerPx;

                var hSeg = new LineElement(dm, null, new DSegment3d(
                    new DPoint3d(centerUor.X - armUor, centerUor.Y, centerUor.Z),
                    new DPoint3d(centerUor.X + armUor, centerUor.Y, centerUor.Z)));
                var vSeg = new LineElement(dm, null, new DSegment3d(
                    new DPoint3d(centerUor.X, centerUor.Y - armUor, centerUor.Z),
                    new DPoint3d(centerUor.X, centerUor.Y + armUor, centerUor.Z)));
                StyleElement(hSeg, color: 5, style: 0, weight: 10);
                StyleElement(vSeg, color: 5, style: 0, weight: 10);
                redraw.DoRedraw(hSeg);
                redraw.DoRedraw(vSeg);
            }
        }

        /// <summary>13.8 / INT-07：Tool 7 正交结果预览线 + 中点绿色空心方向箭头（屏幕像素尺寸固定，随 DPI 缩放）。</summary>
        public static void OrthoResultWithHollowArrow(OrthoResult r)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            var vp = Session.GetActiveViewport();
            if (dm == null || vp == null || r == null || r.Error != null) return;
            var redraw = CreateRedraw();

            // 1. 绘制正交结果预览线
            foreach (var sub in r.SubElements)
            {
                for (int i = 1; i < sub.Count; i++)
                {
                    var segEl = new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, sub[i - 1]), RulerElementBuilder.Pt(dm, sub[i])));
                    StyleElement(segEl, color: 2, style: 0, weight: 2);
                    redraw.DoRedraw(segEl);
                }
            }

            // 2. 在结果中点绘制空心绿色箭头（闭合三角形，不填充，指向生成方向）
            var s0 = r.SubElements.First().First();
            var dir = new double[3];
            dir[(int)r.Axis] = r.Sign;
            var mid = new[] { s0[0] + dir[0] * r.Length * 0.5, s0[1] + dir[1] * r.Length * 0.5, s0[2] + dir[2] * r.Length * 0.5 };
            var midUor = RulerElementBuilder.Pt(dm, mid);
            double dpiScale = System.Drawing.SystemFonts.MessageBoxFont.Height / 12.0;
            double uorPerPx = Math.Max(1.0, vp.GetPixelSizeAtPoint(midUor, DgnCoordSystem.Root));
            double lenUor = 14.0 * Math.Max(1.0, dpiScale) * uorPerPx;
            double halfWingUor = 6.0 * Math.Max(1.0, dpiScale) * uorPerPx;

            var fwd = new DVector3d(dir[0], dir[1], dir[2]);
            var perp = r.Axis == Axis.X ? new DVector3d(0, 1, 0) : new DVector3d(1, 0, 0);
            var tip = DPoint3d.Add(midUor, fwd, lenUor * 0.6);
            var tailCenter = DPoint3d.Add(midUor, fwd, -lenUor * 0.4);
            var wingA = DPoint3d.Add(tailCenter, perp, halfWingUor);
            var wingB = DPoint3d.Add(tailCenter, perp, -halfWingUor);

            var arrowOutline = new ShapeElement(dm, null, new[] { tip, wingA, wingB, tip });
            StyleElement(arrowOutline, color: 2, style: 0, weight: 2);
            redraw.DoRedraw(arrowOutline);
        }

        public static void Centerline(RulerInstance inst) => DrawLine(inst.Start, inst.End);

        public static void CenterlineShift(RulerInstance inst, double dL, bool movingIsMax)
        {
            var n = inst.Clone();
            if (movingIsMax) n.SetRange(inst.CMin, inst.CMax + dL);
            else n.SetRange(inst.CMin - dL, inst.CMax);
            if (n.Length > 0) DrawLine(n.Start, n.End);
        }

        public static void Leader(DgnButtonEvent ev, RulerInstance inst)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null || inst == null) return;
            var p = RulerElementBuilder.Meters(dm, ev.Point);
            var q = (double[])inst.Start.Clone();
            q[(int)inst.Axis] = p[(int)inst.Axis];
            DrawLine(p, q);
        }

        public static void Leader(double[] mouse, Axis axis, double[] first)
        {
            var q = (double[])first.Clone();
            q[(int)axis] = mouse[(int)axis];
            DrawLine(mouse, q);
        }

        public static void HighlightCandidates(IEnumerable<LineCandidate> candidates)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null || candidates == null) return;
            var redraw = CreateRedraw();
            foreach (var c in candidates)
            {
                if (!c.IsActiveCandidate || c.LayerOff) continue; // VIS-11 关闭图层不强制显示
                uint color = c.RejectCode == null ? 2u : 6u;     // T2-PREV-02：有效 2 号色，无效未排除 6 号色
                foreach (var sub in c.SubElements)
                {
                    for (int i = 1; i < sub.Count; i++)
                    {
                        var ln = new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, sub[i - 1]), RulerElementBuilder.Pt(dm, sub[i])));
                        StyleElement(ln, color, 0, 3);
                        redraw.DoRedraw(ln);
                    }
                }
            }
        }

        static void DrawLine(double[] a, double[] b)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null) return;
            var el = new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, a), RulerElementBuilder.Pt(dm, b)));
            StyleElement(el, LeaderColor, LeaderStyle, LeaderWeight);
            CreateRedraw().DoRedraw(el);
        }

        static void StyleElement(Element el, uint color, int style, uint weight)
        {
            using (var s = new ElementPropertiesSetter())
            {
                s.SetColor(color);
                s.SetLinestyle(style, null);
                s.SetWeight(weight);
                s.Apply(el);
            }
        }

        static RedrawElems CreateRedraw()
        {
            var redraw = new RedrawElems
            {
                DrawMode = DgnDrawMode.TempDraw,
                DrawPurpose = DrawPurpose.Dynamics,
            };
            var vp = Session.GetActiveViewport();
            if (vp != null) redraw.SetDynamicsViewsFromActiveViewSet(vp);
            return redraw;
        }

        public static void CursorText(string text) => OrdHost.Instance.Prompt(text);

        public static void Highlight(IEnumerable<RulerRecord> rulers)
        {
            try
            {
                SelectionSetManager.EmptyAll();
                var dm = Session.Instance.GetActiveDgnModel();
                if (dm == null || rulers == null) return;
                foreach (var r in rulers.Where(x => x != null && x.Model == dm.ModelName))
                {
                    foreach (var id in r.Facts.CurrentGroupMembers)
                    {
                        var el = dm.FindElementById(ElementIdUtil.FromLong(id));
                        if (el != null && !el.IsDeleted)
                            SelectionSetManager.AddElement(el, dm);
                    }
                }
            }
            catch (Exception) { }
        }
    }

    /// <summary>T2-INPUT-11：读取 TextElement、TextNodeElement 或 Cell（含嵌套 Cell）内的全部显示文字。</summary>
    internal static class TextReader
    {
        public static IEnumerable<string> Read(Element el)
        {
            if (el == null) yield break;
            var tq = TextQuery.GetAsTextQuery(el);
            if (tq != null)
            {
                var ids = tq.GetTextPartIds(new TextQueryOptions());
                if (ids != null)
                {
                    foreach (TextPartId partId in ids)
                    {
                        var block = tq.GetTextPart(partId);
                        if (block != null)
                        {
                            string s = block.ToString();
                            if (!string.IsNullOrEmpty(s)) yield return s;
                        }
                    }
                    yield break;
                }
            }
            foreach (Element child in el.GetChildren())
                foreach (var s in Read(child))
                    yield return s;
        }
    }

    internal static class SelectionSetReader
    {
        public static List<(Element Element, DgnModelRef ModelRef)> RawElements()
        {
            var list = new List<(Element, DgnModelRef)>();
            if (!SelectionSetManager.IsActive()) return list;
            uint n = SelectionSetManager.NumSelected();
            for (uint i = 0; i < n; i++)
            {
                Element el = null;
                DgnModelRef mr = null;
                if (SelectionSetManager.GetElement(i, ref el, ref mr) == StatusInt.Success && el != null)
                    list.Add((el, mr));
            }
            return list;
        }

        public static List<RulerRecord> Rulers(OrdHost host)
        {
            var list = new List<RulerRecord>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (el, _) in RawElements())
            {
                var r = RulerIndex.Find(host, el);
                if (r != null)
                {
                    string key = r.Instance?.InstanceId ?? (r.Model + "|" + r.GroupName);
                    if (seen.Add(key)) list.Add(r);
                }
            }
            return list;
        }
    }

    /// <summary>EL-02：读取配置变量 CIMROADS_ELEVATION_SCALEBAR_DEFFILE 指向的唯一 XML 定义库。</summary>
    internal static class LibraryProvider
    {
        public static DefinitionLibrary Current
        {
            get
            {
                string path = null;
                try
                {
                    if (ConfigurationManager.IsVariableDefined(DefinitionLibrary.ConfigVariable))
                        path = ConfigurationManager.GetVariable(DefinitionLibrary.ConfigVariable);
                }
                catch (Exception) { }
                return DefinitionLibrary.Open(path);
            }
        }
    }
}
