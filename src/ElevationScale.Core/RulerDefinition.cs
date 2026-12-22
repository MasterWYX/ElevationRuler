using System;
using System.Collections.Generic;

namespace ElevationScale.Core
{
    public enum SideOption { None, Left, Right, Both }
    public enum TextJust { LeftTop, LeftMiddle, LeftBottom, CenterTop, CenterMiddle, CenterBottom, RightTop, RightMiddle, RightBottom }

    /// <summary>PRD 3.2 定义参数（T1-PAR）。长度单位：米；文字高度：毫米（模型单位）。</summary>
    public sealed class RulerDefinition
    {
        public string DefinitionId;          // 小写无花括号 GUID
        public int StyleNo = 1;              // 1～5，对应样式01～05（SG-00）
        public string Name = "1m";
        public double ElevationStep = 1.00;  // Δh
        public double LeftWidth = 0.05, RightWidth = 0.05;
        /// <summary>元素模板完整路径；空字符串 = 使用当前活动元素样式（T1-14 / TPL-01，首次打开默认空）。</summary>
        public string ElementTemplate = "";
        public SideOption Ticks = SideOption.Left;
        public int TickMultiple = 1;
        public double LeftTickLength = 0.01, RightTickLength = 0.01;
        public SideOption Labels = SideOption.Left;
        public int LabelMultiple = 1;
        public double LabelDistance = 0.25;
        public int Decimals = 0;
        public string TextStyle = DefaultTextStyle;
        /// <summary>首次使用的文字样式（3.2 表）。</summary>
        public const string DefaultTextStyle = "Arial 3.5 mm Ctr Bot";
        public double TextHeightMm = 600;
        public TextJust Justification = TextJust.RightMiddle;
        public bool IsSystemDerivedName;     // EL-03 定义快照：是否为系统自动派生命名
        public string OriginalBaseName;      // EL-03 定义快照：原始基础名称

        public RulerDefinition Clone() => (RulerDefinition)MemberwiseClone();
    }

    public sealed class ValidationIssue
    {
        public string Field, Code, Message;
        public ValidationIssue(string f, string c, string m) { Field = f; Code = c; Message = m; }
        public override string ToString() => $"{Code} {Field}: {Message}";
    }

    /// <summary>T1-PAR / T1-10 / T1-11 校验：灰显字段保留原值、不参与本次校验（T1-10）。元素模板可为空（T1-14）。</summary>
    public static class DefinitionValidator
    {
        static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        public static List<ValidationIssue> Validate(RulerDefinition d)
        {
            var r = new List<ValidationIssue>();
            if (!Naming.IsValidName(d.Name)) r.Add(new ValidationIssue("标尺名称", "V-102", "名称不合规"));
            if (d.StyleNo < 1 || d.StyleNo > 5) r.Add(new ValidationIssue("分类", "SG-00", "样式编号须为 1～5"));
            double q = d.ElevationStep / 0.5;
            if (!Finite(q) || q < 1 || Math.Abs(q - Math.Round(q)) > 1e-9)
                r.Add(new ValidationIssue("高程增量", "T1-PAR", "须为 0.5 的正整数倍"));
            if (!Finite(d.LeftWidth) || !Finite(d.RightWidth) || d.LeftWidth < 0 || d.RightWidth < 0) r.Add(new ValidationIssue("标尺宽度", "T1-PAR", "须为 ≥ 0 的有限数字"));
            if (d.StyleNo != 1 && d.LeftWidth == 0 && d.RightWidth == 0)
                r.Add(new ValidationIssue("标尺宽度", "V-160", "样式02～05 的左右标尺宽度不能同时为 0"));
            if (d.Ticks != SideOption.None)
            {
                if (d.TickMultiple < 1) r.Add(new ValidationIssue("按高程增量倍数创建", "T1-PAR", "须为正整数"));
                if (d.Ticks != SideOption.Right && (!Finite(d.LeftTickLength) || d.LeftTickLength <= 0)) r.Add(new ValidationIssue("左侧刻度线长度", "T1-PAR", "须 > 0"));
                if (d.Ticks != SideOption.Left && (!Finite(d.RightTickLength) || d.RightTickLength <= 0)) r.Add(new ValidationIssue("右侧刻度线长度", "T1-PAR", "须 > 0"));
            }
            if (d.Labels != SideOption.None)
            {
                if (d.LabelMultiple < 1) r.Add(new ValidationIssue("按高程增量倍数标注", "T1-PAR", "须为正整数"));
                if (!Finite(d.LabelDistance) || d.LabelDistance < 0) r.Add(new ValidationIssue("距标尺中线距离", "T1-PAR", "须 ≥ 0"));
                if (d.Decimals < 0 || d.Decimals > 3) r.Add(new ValidationIssue("小数位数", "T1-PAR", "须为 0～3 的整数"));
                if (!Finite(d.TextHeightMm) || d.TextHeightMm <= 0) r.Add(new ValidationIssue("文字高度", "T1-PAR", "须 > 0"));
            }
            return r;
        }

        /// <summary>T1-13：标注位置切换时对齐点默认值；“两侧”保持当前值（右侧按所选，左侧镜像，T1-09）。</summary>
        public static TextJust DefaultJustFor(SideOption labels, TextJust current) =>
            labels == SideOption.Right ? TextJust.LeftMiddle : labels == SideOption.Left ? TextJust.RightMiddle : current;

        /// <summary>T1-09：左侧对齐点 = 右侧对齐点左右镜像。</summary>
        public static TextJust Mirror(TextJust j)
        {
            switch (j)
            {
                case TextJust.LeftTop: return TextJust.RightTop;
                case TextJust.LeftMiddle: return TextJust.RightMiddle;
                case TextJust.LeftBottom: return TextJust.RightBottom;
                case TextJust.RightTop: return TextJust.LeftTop;
                case TextJust.RightMiddle: return TextJust.LeftMiddle;
                case TextJust.RightBottom: return TextJust.LeftBottom;
                default: return j;
            }
        }
    }
}
