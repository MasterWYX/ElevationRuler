using System;
using System.Collections.Generic;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using ElevationScale.Core;
using ElevationScale.Core.Instances;

namespace ElevationScale.Ord.Host
{
    internal sealed class RulerElementBuilder
    {
        public const uint ColorByLevel = 0xFFFFFFFFu; // DgnPlatform.h COLOR_BYLEVEL

        readonly DgnModel _model;
        readonly RulerInstance _inst;
        readonly double[] _anchor;
        static DgnFont _fallbackUnicodeFont;

        readonly bool _preview;
        DgnTextStyle _style;
        bool _styleResolved, _usedFallback;
        // 同一标尺的标注字体、字高一致，文字属性可共用；含非 ASCII 字符时字体可能回退，单独构造。
        TextBlockProperties _tbProps;
        ParagraphProperties _paraProps;
        RunProperties _runProps;
        TextJust _paraJust;
        bool _propsNonAscii;

        public RulerElementBuilder(DgnModel model, RulerInstance inst, bool preview = false)
        {
            _preview = preview;
            _model = model ?? throw new ArgumentNullException(nameof(model));
            _inst = inst ?? throw new ArgumentNullException(nameof(inst));
            _anchor = inst.Start;
        }

        public static DPoint3d Pt(DgnModel model, double[] meters)
        {
            var info = model.GetModelInfo();
            double u = info.UorPerMeter;
            var go = info.GlobalOrigin;
            double z = model.Is3d ? meters[2] * u + go.Z : 0.0;
            return new DPoint3d(meters[0] * u + go.X, meters[1] * u + go.Y, z);
        }

        public static double[] Meters(DgnModel model, DPoint3d uorPt)
        {
            var info = model.GetModelInfo();
            double u = info.UorPerMeter;
            var go = info.GlobalOrigin;
            return new[]
            {
                (uorPt.X - go.X) / u,
                (uorPt.Y - go.Y) / u,
                model.Is3d ? (uorPt.Z - go.Z) / u : 0.0,
            };
        }

        DPoint3d W(double c, double v) => Pt(_model, AxisFrame.ToWorld(_inst.Axis, _anchor, c, v));

        public Element Build(Member m, IList<string> warnings = null)
        {
            switch (m.Role)
            {
                case MemberRole.Center:
                case MemberRole.LeftLine:
                case MemberRole.RightLine:
                case MemberRole.MidLine:
                    return new LineElement(_model, null, new DSegment3d(W(m.C0, m.V0), W(m.C1, m.V1)));
                case MemberRole.LeftTick:
                case MemberRole.RightTick:
                    return new LineElement(_model, null, new DSegment3d(W(m.C0, m.V0), W(m.C0, m.V1)));
                case MemberRole.LeftLabel:
                case MemberRole.RightLabel:
                    return BuildTextElement(m, warnings);
                default:
                    return new ShapeElement(_model, null, new[]
                    {
                        W(m.C0, m.V0), W(m.C1, m.V0), W(m.C1, m.V1), W(m.C0, m.V1), W(m.C0, m.V0)
                    });
            }
        }

        /// <summary>
        /// TXT-02 / TXT-03 / EL-04 / T1-13 / IE-20：
        /// - 文字从左向右读（局部 +X）；X/Y 轴在 XY 平面（上方 +Y），Z 轴在 XZ 平面（上方 +Z）；
        /// - 固定在模型中（IsViewIndependent = false），移除注释比例（RemoveAnnotationScale）；
        /// - 文字样式、字高、对齐点以定义参数为准（T1-13）。
        /// </summary>
        Element BuildTextElement(Member m, IList<string> warnings)
        {
            var just = ResolveLabelJustification(m);
            if (!_styleResolved)
            {
                _style = _preview
                    ? HostTextStyleCatalog.ResolveForPreview(_inst.Snapshot.TextStyle, _model.GetDgnFile())
                    : HostTextStyleCatalog.ResolveOrFallback(_inst.Snapshot.TextStyle, _model.GetDgnFile(), out _usedFallback, true);
                _styleResolved = true;
            }
            var style = _style;
            if (_usedFallback && warnings != null)
            {
                string msg = $"[{_model.ModelName}] 文字样式“{_inst.Snapshot.TextStyle}”缺失，已采用当前活动文字样式";
                if (!warnings.Contains(msg)) warnings.Add(msg);
            }

            double hUor = (_inst.Snapshot.TextHeightMm / 1000.0) * _model.GetModelInfo().UorPerMeter;
            if (style != null)
            {
                style.SetProperty(TextStyleProperty.Height, hUor);
                style.SetProperty(TextStyleProperty.Width, hUor);
            }

            bool nonAscii = HasNonAscii(m.Text);
            if (_tbProps == null || _paraJust != just || _propsNonAscii != nonAscii)
            {
                var tbProps = style != null ? new TextBlockProperties(style, _model) : new TextBlockProperties(_model);
                tbProps.ClearAnnotationScale();
                tbProps.IsViewIndependent = false;

                var paraProps = style != null ? new ParagraphProperties(style, _model) : new ParagraphProperties(_model);
                paraProps.Justification = MapJustification(just);

                var runProps = style != null
                    ? new RunProperties(style, _model)
                    : new RunProperties(DgnFontManager.GetDefaultTrueTypeFont(), new DPoint2d(hUor, hUor), _model);
                runProps.FontSize = new DPoint2d(hUor, hUor);
                runProps.ClearColorOverride();
                runProps.ClearHasColorOverride();
                EnsureUnicodeFont(runProps, m.Text);
                _tbProps = tbProps; _paraProps = paraProps; _runProps = runProps; _paraJust = just; _propsNonAscii = nonAscii;
            }

            using (var tb = new TextBlock(_tbProps, _paraProps, _runProps, _model))
            {
                tb.SetProperties(_tbProps);
                tb.SetParagraphPropertiesForAdd(_paraProps);
                tb.SetRunPropertiesForAdd(_runProps);
                tb.SetUserOrigin(W(m.C0, m.V0));
                tb.SetOrientation(_inst.Axis == Axis.Z
                    ? DMatrix3d.FromColumns(DVector3d.UnitX, DVector3d.UnitZ, new DVector3d(0, -1, 0))
                    : DMatrix3d.Identity);
                tb.AppendText(m.Text ?? "");
                if (tb.IsEmpty && !string.IsNullOrEmpty(m.Text))
                {
                    var ttf = GetFallbackUnicodeFont();
                    if (ttf != null)
                    {
                        _runProps.Font = ttf;
                        tb.SetRunPropertiesForAdd(_runProps);
                        tb.AppendText(m.Text);
                        _tbProps = null;
                    }
                }
                tb.PerformLayout();
                var textEl = TextHandlerBase.CreateElement(null, tb);
                AnnotationHandler.GetAsAnnotationHandler(textEl)?.RemoveAnnotationScale();
                return textEl;
            }
        }

        TextJust ResolveLabelJustification(Member m)
        {
            if (m == null) return TextJust.RightMiddle;
            if (_inst.Axis == Axis.X && (m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel) && m.Text != null)
            {
                // X 轴标尺专用：上方文字中下、下方文字中上。
                // AxisFrame.Right(X) = -Y，因此 v<0 视为“上方”，v>0 视为“下方”。
                if (m.V0 < 0) return TextJust.CenterBottom;
                if (m.V0 > 0) return TextJust.CenterTop;
            }
            return m.Just;
        }

        /// <summary>T1-13：对文字元素仅应用元素模板的图层/颜色/线宽/线型，避免模板中的文字设置或注释比例覆盖标尺定义参数。</summary>
        public static string ApplyTemplateSymbologyForLabel(
            DgnModel model,
            Element textElement,
            string templatePath,
            Action<Element> applyActiveStyle)
        {
            if (string.IsNullOrEmpty(templatePath))
            {
                applyActiveStyle?.Invoke(textElement);
                AnnotationHandler.GetAsAnnotationHandler(textElement)?.RemoveAnnotationScale();
                return null;
            }
            Element seed = new LineElement(model, null, new DSegment3d(DPoint3d.Zero, new DPoint3d(1, 0, 0)));
            string warn = Templates.ElementTemplateService.ApplyForRulerMember(ref seed, templatePath, model.ModelName, applyActiveStyle);
            using (var getter = new ElementPropertiesGetter(seed))
            using (var setter = new ElementPropertiesSetter())
            {
                setter.SetLevel(getter.Level);
                setter.SetColor(getter.Color);
                setter.SetWeight(getter.Weight);
                setter.SetLinestyle(getter.LineStyleId, getter.LineStyle);
                setter.SetTransparency(getter.Transparency);
                setter.Apply(textElement);
            }
            AnnotationHandler.GetAsAnnotationHandler(textElement)?.RemoveAnnotationScale();
            return warn;
        }

        static bool HasNonAscii(string text)
        {
            if (text == null) return false;
            for (int i = 0; i < text.Length; i++) if (text[i] > 127) return true;
            return false;
        }

        static void EnsureUnicodeFont(RunProperties run, string text)
        {
            if (!HasNonAscii(text)) return;
            try
            {
                var f = run.Font;
                if (f != null && (f.IsUnicode || f.FontType == DgnFontType.TrueType || run.BigFont != null)) return;
                var fb = GetFallbackUnicodeFont();
                if (fb != null) run.Font = fb;
            }
            catch (Exception) { }
        }

        static DgnFont GetFallbackUnicodeFont()
        {
            if (_fallbackUnicodeFont != null) return _fallbackUnicodeFont;
            foreach (var name in new[] { "Microsoft YaHei", "SimSun", "Microsoft YaHei UI", "Arial Unicode MS" })
            {
                var f = DgnFontManager.FindSystemFont(name, DgnFontFilterFlags.TrueType);
                if (f != null) return _fallbackUnicodeFont = f;
            }
            return _fallbackUnicodeFont = DgnFontManager.GetDefaultTrueTypeFont();
        }

        static TextElementJustification MapJustification(TextJust j)
        {
            switch (j)
            {
                case TextJust.LeftTop: return TextElementJustification.LeftTop;
                case TextJust.LeftMiddle: return TextElementJustification.LeftMiddle;
                case TextJust.LeftBottom: return TextElementJustification.LeftBaseline;
                case TextJust.CenterTop: return TextElementJustification.CenterTop;
                case TextJust.CenterMiddle: return TextElementJustification.CenterMiddle;
                case TextJust.CenterBottom: return TextElementJustification.CenterBaseline;
                case TextJust.RightTop: return TextElementJustification.RightTop;
                case TextJust.RightBottom: return TextElementJustification.RightBaseline;
                default: return TextElementJustification.RightMiddle;
            }
        }

        /// <summary>SG-25：Fill（实体填充），颜色随层（COLOR_BYLEVEL = 0xFFFFFFFF）。</summary>
        public static void ApplyFill(Element el, uint color = ColorByLevel)
        {
            if (el is ShapeElement sh)
            {
                sh.AddSolidFill(color, true);
                return;
            }
            AreaFillPropertiesEdit.GetAsAreaFillPropertiesEdit(el)?.AddSolidFill(color, true);
        }

        /// <summary>TECH-09 / T4-OD-04：利用 Element.IsInvisible 在 Named Group 中隐藏/恢复标注文字。</summary>
        public static void SetHidden(Element el, bool hidden)
        {
            if (el == null) return;
            el.IsInvisible = hidden;
            el.ReplaceInModel(el);
        }

        public static bool IsHidden(Element el) => el != null && el.IsInvisible;
    }
}
