using System;
using ElevationScale.Core.Instances;

namespace ElevationScale.Core.Tools
{
    public enum EditOutcome { Success, NoChange, Skipped, Failed }

    public sealed class EditResult
    {
        public EditOutcome Outcome; public string MessageId; public RulerInstance Result; public RulerInstance Second;
        public static EditResult Skip(string id) => new EditResult { Outcome = EditOutcome.Skipped, MessageId = id };
    }

    /// <summary>Tool 4 纯数据变换：只计算新实例参数，图元重建由宿主按 RulerGeometry 执行（TX-01）。</summary>
    public static class Tool4Ops
    {
        public enum LengthMode { Delta, Fixed }

        /// <summary>T4-SE：movingIsMax = 移动端为大坐标端（σ=+1）。value：增量 ΔL 或固定长度。</summary>
        public static EditResult ShortenExtend(RulerInstance r, bool movingIsMax, LengthMode mode, double value, double uor)
        {
            if (!Formulas.MeetsMinLength(r.Length, uor)) return EditResult.Skip("V-76");           // T4-GEN-10
            double cFix = movingIsMax ? r.CMin : r.CMax, cMove = movingIsMax ? r.CMax : r.CMin;
            double newMove;
            if (mode == LengthMode.Delta)
            {
                if (value == 0) return new EditResult { Outcome = EditOutcome.NoChange };            // T4-SE-04
                var s = EditOps.ShortenExtend(cFix, cMove, value, 0, uor);
                if (!s.MeetsMin) return EditResult.Skip("V-76");
                newMove = s.NewMove;
            }
            else
            {
                if (value <= 0) return EditResult.Skip("V-76");
                if (Math.Abs(value - r.Length) <= uor) return new EditResult { Outcome = EditOutcome.NoChange };
                if (!Formulas.MeetsMinLength(value, uor)) return EditResult.Skip("V-76");
                newMove = cFix + (movingIsMax ? 1 : -1) * value;                                       // T4-SE-03 不翻转
            }
            var n = r.Clone();
            n.SetRange(Math.Min(cFix, newMove), Math.Max(cFix, newMove));                             // T4-GEN-08 按新几何记录
            return new EditResult { Outcome = EditOutcome.Success, Result = n };                       // ID / 名称 / 定义不变（T4-GEN-02）
        }

        /// <summary>T4-BR：小坐标端一段沿用原 InstanceID 与名称，另一段新 InstanceID（名称由调用方按 T2-EXEC-07 分配）。</summary>
        public static EditResult Break(RulerInstance r, double p1, double p2, double uor, string newInstanceId)
        {
            var b = EditOps.Break(r.CMin, r.CMax, p1, p2, uor);
            if (b.Error != null) return EditResult.Skip(b.Error);
            var a = r.Clone(); a.SetRange(b.Seg1Min, b.Seg1Max);
            var c = r.Clone(); c.SetRange(b.Seg2Min, b.Seg2Max); c.InstanceId = newInstanceId; c.GroupName = null;
            c.Members.Clear(); a.Members.Clear();                                                       // 成员由重建回填
            return new EditResult { Outcome = EditOutcome.Success, Result = a, Second = c };
        }

        /// <summary>T4-OD-03：已开启 → 恢复；无应有标注 → 跳过；s 为偶数整数 → V-88 跳过；否则开启。</summary>
        public static EditResult ToggleOdd(RulerInstance r, out bool turnedOn)
        {
            turnedOn = false;
            var n = r.Clone();
            if (r.OddOnly) { n.OddOnly = false; return new EditResult { Outcome = EditOutcome.Success, Result = n }; }
            if (r.Snapshot.Labels == SideOption.None || !RulerFactory.Members(r).Exists(m => m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel))
                return EditResult.Skip(null);
            if (Formulas.AllLabelsEven(r.Snapshot.ElevationStep, r.Snapshot.LabelMultiple)) return EditResult.Skip("V-88");
            n.OddOnly = true; turnedOn = true;
            return new EditResult { Outcome = EditOutcome.Success, Result = n };
        }

        /// <summary>
        /// T4-NP-02：以小坐标端为基准编辑。smallEndElevation 为标尺小坐标端的高程；参数有变化时基准坐标改记为小坐标端坐标，
        /// 因此修改 K 时小坐标端高程保持不变。偏移变化整条沿 F-05 平移 (d新 − d旧)，长度不变。
        /// </summary>
        public static EditResult NonConstruct(RulerInstance r, double smallEndElevation, double k, double offset)
        {
            if (k <= 0 || double.IsNaN(k)) return EditResult.Skip("V-42");
            if (smallEndElevation == SmallEndElevation(r) && k == r.K && offset == r.Offset) return new EditResult { Outcome = EditOutcome.NoChange, MessageId = "V-183" };
            var n = r.Clone(); n.C0 = r.CMin; n.E0 = smallEndElevation; n.K = k;
            var dn = AxisFrame.Right(r.Axis); double dd = offset - r.Offset;
            n.Start = RulerFactory.Add(r.Start, dn, dd); n.End = RulerFactory.Add(r.End, dn, dd); n.Offset = offset;
            return new EditResult { Outcome = EditOutcome.Success, Result = n, MessageId = "V-182" };
        }

        /// <summary>标尺小坐标端当前的高程（F-01）。</summary>
        public static double SmallEndElevation(RulerInstance r) => Formulas.Elevation(r.CMin, r.C0, r.E0, r.K);

        /// <summary>T4-CP-04 / 05 / 07：不入库 → 改快照并置“含未入库修改”；入库 → 指向新定义并清除标记（XML 由 TX-04 协调）。</summary>
        public static EditResult Construct(RulerInstance r, RulerDefinition edited, bool toLibrary, string newDefinitionId)
        {
            var issues = DefinitionValidator.Validate(edited);
            if (issues.Count > 0) return new EditResult { Outcome = EditOutcome.Failed, MessageId = issues[0].Code };
            edited = edited.Clone(); edited.StyleNo = r.Snapshot.StyleNo;                                 // T4-CP-00 分类不可改
            bool same = Library.DefinitionXml.ParamKey(edited) == Library.DefinitionXml.ParamKey(r.Snapshot);
            if (!toLibrary && same) return new EditResult { Outcome = EditOutcome.NoChange };
            var n = r.Clone();
            if (toLibrary) { edited.DefinitionId = newDefinitionId; n.DefinitionId = newDefinitionId; n.HasUnsavedEdits = false; n.GroupName = null; }
            else { edited.DefinitionId = r.DefinitionId; edited.Name = r.Snapshot.Name; n.HasUnsavedEdits = true; }
            n.Snapshot = edited;                                                                         // OddOnly 保留（T4-CP-06）
            return new EditResult { Outcome = EditOutcome.Success, Result = n };
        }
    }
}
