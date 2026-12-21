using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Templates;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// Tool 7（第 13 章）几何提取、属性继承、结果创建与失败诊断 Cell（OrthogonalConversion_Failed）写入。
    /// </summary>
    internal static class OrthoGeometry
    {
        static List<DgnAttachment> AttachmentChain(DgnModelRef modelRef)
        {
            var chain = new List<DgnAttachment>();
            var cur = modelRef;
            var visited = new HashSet<IntPtr>();
            while (cur is DgnAttachment att)
            {
                if (!visited.Add(att.GetNative()) || att.IsMissingFile || att.IsMissingModel)
                    throw new Core.Host.HostException("参考附件路径循环或已失效");
                chain.Add(att);
                cur = att.GetParent();
            }
            chain.Reverse();
            return chain;
        }

        public static string AttachmentPath(DgnAttachment att) => string.Join("/", AttachmentChain(att)
            .Select(x => ElementIdUtil.ToLong(x.GetElementId()).ToString(CultureInfo.InvariantCulture)));

        public static DTransform3d GetAttachmentTransformToRoot(DgnModelRef modelRef, bool scaleZfor2d)
        {
            var chain = AttachmentChain(modelRef);
            var total = DTransform3d.Identity;
            foreach (var a in chain)
            {
                a.GetTransformToParent(out DTransform3d step, scaleZfor2d);
                total = DTransform3d.Multiply(total, step);
            }
            return total;
        }

        public static bool IsCivilElement(Element el)
        {
            if (el == null) return false;
#if HOST_ORD2026 || HOST_ORDCN2025
            try
            {
                var mr = (DgnModelRef)el.DgnModel ?? el.DgnModelRef;
                if (mr == null) throw new Core.Host.HostException("无法确定源 Model");
                using (var con = new Bentley.CifNET.SDK.ConsensusConnection(mr))
                {
                    return Bentley.CifNET.GeometryModel.SDK.FeaturizedModelEntity.CreateFromElement(con, el) != null;
                }
            }
            catch (Exception ex)
            {
                OrdHost.Instance.Message($"无法判断 Civil 属性，保留源元素 {el.ElementId}：{ex.Message}");
                return true;
            }
#else
            return false;
#endif
        }

        public static bool IsFailedDiagnosticCell(Element el)
        {
            for (var cur = el; cur != null; cur = cur.ParentElement)
            {
                if (cur is CellHeaderElement ch && string.Equals(ch.CellName, FailedCellSpec.CellName, StringComparison.Ordinal))
                    return true;
            }
            return false;
        }

        /// <summary>
        /// 13.2 / 13.6：提取 Line、LineString 或全部最小子图元均为 Line/LineString 的 ComplexChain 变换后顶点。
        /// 含圆弧、样条等非直线基元时 supported = false（V-21-1）。
        /// </summary>
        public static List<List<double[]>> TryExtractLinearSubElements(
            Element el,
            DgnModel targetRootModel,
            DTransform3d toRootUor,
            out bool supported)
        {
            supported = false;
            if (el == null || targetRootModel == null) return null;
            if (el.ElementType != MSElementType.Line &&
                el.ElementType != MSElementType.LineString &&
                el.ElementType != MSElementType.ComplexString)
            {
                return null;
            }

            var cv = CurvePathQuery.ElementToCurveVector(el);
            if (cv == null || cv.Count == 0) return null;
            var boundary = cv.GetBoundaryType();
            if (boundary != CurveVector.BoundaryType.Open && boundary != CurveVector.BoundaryType.None)
                return null;

            var subs = new List<List<double[]>>();
            if (!CollectLinearPrimitives(cv, targetRootModel, toRootUor, subs) || subs.Count == 0)
                return null;

            supported = true;
            return subs;
        }

        static bool CollectLinearPrimitives(CurveVector cv, DgnModel targetRootModel, DTransform3d toRootUor, List<List<double[]>> subs)
        {
            for (int i = 0; i < cv.Count; i++)
            {
                var prim = cv.GetPrimitive(i);
                if (prim == null) return false;
                var childCv = prim.GetChildCurveVector();
                if (childCv != null)
                {
                    if (!CollectLinearPrimitives(childCv, targetRootModel, toRootUor, subs)) return false;
                    continue;
                }
                var pts = new List<DPoint3d>();
                if (prim.TryGetLineString(pts) && pts.Count >= 2)
                {
                    subs.Add(pts.Select(p => TransformToMeters(targetRootModel, toRootUor, p)).ToList());
                }
                else if (prim.TryGetLine(out DSegment3d seg))
                {
                    subs.Add(new List<double[]>
                    {
                        TransformToMeters(targetRootModel, toRootUor, seg.StartPoint),
                        TransformToMeters(targetRootModel, toRootUor, seg.EndPoint),
                    });
                }
                else
                {
                    return false; // Arc / B-Spline / Spiral 一律不支持（13.2）
                }
            }
            return true;
        }

        static double[] TransformToMeters(DgnModel targetModel, DTransform3d toRootUor, DPoint3d p)
        {
            toRootUor.Multiply(out DPoint3d q, p);
            return RulerElementBuilder.Meters(targetModel, q);
        }

        public static OrthoInputItem ReadInputSnapshot(Element el, DgnModelRef rootModelRef, HashSet<long> members = null)
        {
            if (el == null) return null;
            var activeModel = Session.Instance.GetActiveDgnModel();
            if (activeModel == null) return null;

            bool isRef = rootModelRef is DgnAttachment || (el.DgnModelRef != null && el.DgnModelRef.IsDgnAttachment);
            var att = rootModelRef as DgnAttachment ?? el.DgnModelRef as DgnAttachment;
            if (isRef && att == null) return null;
            var tf = att != null
                ? GetAttachmentTransformToRoot(att, !activeModel.Is3d)
                : DTransform3d.Identity;

            string fileKey = el.DgnModel?.GetDgnFile()?.GetFileName() ?? "";
            long eid = ElementIdUtil.ToLong(el.ElementId);
            string id = (isRef ? "R:" + AttachmentPath(att) + "|" : "L|") +
                fileKey + "|" + el.DgnModel?.ModelName + "|" + eid.ToString(CultureInfo.InvariantCulture);

            var kind = el.ElementType == MSElementType.ComplexString ? OrthoElementKind.ComplexChain
                     : el.ElementType == MSElementType.LineString ? OrthoElementKind.LineString
                     : OrthoElementKind.Line;

            var subs = TryExtractLinearSubElements(el, activeModel, tf, out bool supported);
            return new OrthoInputItem
            {
                Id = id,
                ElementId = eid,
                Kind = kind,
                IsSupportedType = supported,
                IsRulerMember = RulerIndex.IsMember(el, members ?? RulerIndex.LocalMembers(el.DgnModel)),
                IsFailedDiagnosticCell = IsFailedDiagnosticCell(el),
                IsReference = isRef,
                IsCivil = IsCivilElement(el),
                IsLocked = el.IsEffectivelyLocked(true, true),
                SubElements = subs ?? new List<List<double[]>>(),
            };
        }

        /// <summary>13.6 / 13.7：保持原元素类型（Line / LineString / ComplexChain），应用元素模板或继承源元素属性并写入 Active Model。</summary>
        public static bool WriteResult(Element srcElement, OrthoInputItem srcSnap, OrthoResult ortho, string templatePath, out Element created)
        {
            var dm = Session.Instance.GetActiveDgnModel() ?? throw new Core.Host.HostException("无活动 Model");
            bool attrDegraded = false;

            if (srcSnap.Kind == OrthoElementKind.Line && ortho.SubElements.Count == 1 && ortho.SubElements[0].Count == 2)
            {
                created = new LineElement(dm, null, new DSegment3d(
                    RulerElementBuilder.Pt(dm, ortho.SubElements[0][0]),
                    RulerElementBuilder.Pt(dm, ortho.SubElements[0][1])));
            }
            else if (srcSnap.Kind == OrthoElementKind.LineString && ortho.SubElements.Count == 1)
            {
                created = new LineStringElement(dm, null, ortho.SubElements[0].Select(p => RulerElementBuilder.Pt(dm, p)).ToArray());
            }
            else
            {
                var chain = new ComplexStringElement(dm, null);
                foreach (var sub in ortho.SubElements)
                {
                    Element comp = sub.Count == 2
                        ? (Element)new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, sub[0]), RulerElementBuilder.Pt(dm, sub[1])))
                        : new LineStringElement(dm, null, sub.Select(p => RulerElementBuilder.Pt(dm, p)).ToArray());
                    if (chain.AddComponentElement(comp) != BentleyStatus.Success)
                        throw new Core.Host.HostException("无法保持 Complex Chain 子图元");
                }
                if (chain.AddComponentComplete() != BentleyStatus.Success)
                    throw new Core.Host.HostException("Complex Chain 组装失败");
                created = chain;
            }

            if (!string.IsNullOrEmpty(templatePath))
            {
                // TPL-02：仅在实际放置时查找、复制到目标 DGN 并应用，绝不静默回退
                ElementTemplateService.ApplyForPlacement(ref created, templatePath);
            }
            else
            {
                // TPL-01 / 13.7 Null 规则：继承源元素 Level、Color/Weight/LineStyle、Transparency、DisplayPriority(2D)、Class
                attrDegraded = InheritSourceSymbology(dm, srcElement, created);
            }

            if (created.AddToModel() != StatusInt.Success)
                throw new Core.Host.HostException("结果元素写入 Active Model 失败");
            return attrDegraded;
        }

        static bool InheritSourceSymbology(DgnModel activeModel, Element src, Element dst)
        {
            if (src == null || dst == null) throw new Core.Host.HostException("源元素或目标元素不可用");
            var srcLevel = src.DgnModel?.GetLevelCache().GetLevel(src.LevelId);
            if (srcLevel == null || !srcLevel.IsValid || string.IsNullOrEmpty(srcLevel.Name))
                throw new Core.Host.HostException("无法读取源元素图层");
            var targetLevelId = EnsureLevelByName(activeModel.GetDgnFile(), srcLevel.Name);
            using (var levelSetter = new ElementPropertiesSetter())
            {
                levelSetter.SetChangeEntireElement(true);
                levelSetter.SetLevel(targetLevelId);
                levelSetter.Apply(dst);
            }
            bool degraded = false;
            try
            {
                using (var getter = new ElementPropertiesGetter(src))
                using (var setter = new ElementPropertiesSetter())
                {
                    setter.SetChangeEntireElement(true);
                    setter.SetColor(getter.Color);
                    setter.SetWeight(getter.Weight);
                    try { setter.SetLinestyle(getter.LineStyleId, getter.LineStyle); }
                    catch (Exception) { degraded = true; }
                    setter.SetTransparency(getter.Transparency);
                    if (!activeModel.Is3d)
                        setter.SetDisplayPriority(getter.DisplayPriority);
                    var cls = getter.ElementClass == DgnElementClass.Primary || getter.ElementClass == DgnElementClass.Construction
                        ? getter.ElementClass
                        : DgnElementClass.Primary;
                    setter.SetElementClass(cls);
                    setter.Apply(dst);
                }
            }
            catch (Exception) { degraded = true; }
            return degraded;
        }

        public static LevelId EnsureLevelByName(DgnFile file, string levelName)
        {
            var cache = file.GetLevelCache();
            var existing = cache.GetLevelByName(levelName);
            if (existing != null && existing.IsValid) return existing.LevelId;
            var created = cache.CreateLevel(levelName);
            if (created == null || !created.IsValid) throw new Core.Host.HostException("无法创建图层：" + levelName);
            cache.Write();
            return created.LevelId;
        }

        /// <summary>13.10 创建每批最多 1 个失败诊断 Cell（OrthogonalConversion_Failed）。</summary>
        public static bool WriteFailedDiagnosticCell(FailedCellSpec spec)
        {
            var dm = Session.Instance.GetActiveDgnModel();
            if (dm == null || spec == null || spec.FailedInputs.Count == 0) return false;
            var lvlId = EnsureLevelByName(dm.GetDgnFile(), FailedCellSpec.LevelName);

            var children = new List<Element>();
            foreach (var item in spec.FailedInputs)
            {
                foreach (var sub in item.SubElements)
                {
                    if (sub.Count < 2) continue;
                    Element child = sub.Count == 2
                        ? (Element)new LineElement(dm, null, new DSegment3d(RulerElementBuilder.Pt(dm, sub[0]), RulerElementBuilder.Pt(dm, sub[1])))
                        : new LineStringElement(dm, null, sub.Select(p => RulerElementBuilder.Pt(dm, p)).ToArray());
                    using (var setter = new ElementPropertiesSetter())
                    {
                        setter.SetLevel(lvlId);
                        setter.SetColor(FailedCellSpec.ColorIndex);
                        setter.SetWeight(FailedCellSpec.LineWeight);
                        setter.SetLinestyle(FailedCellSpec.LineStyle, null);
                        setter.SetTransparency(FailedCellSpec.Transparency);
                        setter.SetElementClass(DgnElementClass.Primary);
                        setter.Apply(child);
                    }
                    children.Add(child);
                }
            }
            if (children.Count == 0) return false;

            var originUor = RulerElementBuilder.Pt(dm, spec.Origin);
            var cell = new CellHeaderElement(dm, FailedCellSpec.CellName, originUor, DMatrix3d.Identity, children);
            using (var setter = new ElementPropertiesSetter())
            {
                setter.SetLevel(lvlId);
                setter.Apply(cell);
            }
            return cell.AddToModel() == StatusInt.Success;
        }
    }
}
