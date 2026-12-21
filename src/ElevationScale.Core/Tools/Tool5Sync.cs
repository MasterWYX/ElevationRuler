using System;
using System.Collections.Generic;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;

namespace ElevationScale.Core.Tools
{
    public enum SyncKind { NoChange, DataOnly, Rebuild, Skipped }

    public sealed class SyncDecision
    {
        public SyncKind Kind; public RulerDefinition Target; public bool RecoveredByName; public bool OddCleared; public bool DirtyCleared;
        public string MessageId; public string Reason;
    }

    /// <summary>Tool 5 判定（T5-00～T5-22）。</summary>
    public static class Tool5Sync
    {
        /// <summary>T5-21：先按 ID（须同分类），再按快照分类 + 定义名称补救（忽略大小写）。</summary>
        public static SyncDecision PlanSync(RulerInstance r, DefinitionLibrary lib)
        {
            var byId = lib.FindById(r.DefinitionId); bool byName = false;
            if (byId != null && byId.StyleNo != r.Snapshot.StyleNo)
                return new SyncDecision { Kind = SyncKind.Skipped, Reason = "定义身份冲突：DefinitionID 对应定义的分类与快照不一致" };
            if (byId == null) { byId = lib.FindByName(r.Snapshot.StyleNo, r.Snapshot.Name); byName = byId != null; }
            if (byId == null) return new SyncDecision { Kind = SyncKind.Skipped, MessageId = "V-118", Reason = "定义不存在" };
            return Decide(r, byId, byName);
        }

        /// <summary>T5-10：同 ID 且同分类按同步处理；否则替代。target 为空 → V-121。</summary>
        public static SyncDecision PlanReplace(RulerInstance r, RulerDefinition target)
        {
            if (target == null) return new SyncDecision { Kind = SyncKind.Skipped, MessageId = "V-121" };
            if (target.DefinitionId == r.DefinitionId && target.StyleNo == r.Snapshot.StyleNo) return Decide(r, target, false);
            return new SyncDecision { Kind = SyncKind.Rebuild, Target = target, OddCleared = r.OddOnly, DirtyCleared = r.HasUnsavedEdits };
        }

        /// <summary>T5-03：参数、关联、名称/分类/派生来源一致，且无须恢复奇数、清除标记时才算无变化。</summary>
        static SyncDecision Decide(RulerInstance r, RulerDefinition def, bool byName)
        {
            bool paramsSame = DefinitionXml.ParamKey(def) == DefinitionXml.ParamKey(r.Snapshot);
            bool metaSame = def.DefinitionId == r.DefinitionId && def.Name == r.Snapshot.Name && def.StyleNo == r.Snapshot.StyleNo
                            && def.IsSystemDerivedName == r.Snapshot.IsSystemDerivedName && (def.OriginalBaseName ?? "") == (r.Snapshot.OriginalBaseName ?? "");
            var d = new SyncDecision { Target = def, RecoveredByName = byName, OddCleared = r.OddOnly, DirtyCleared = r.HasUnsavedEdits };
            if (paramsSame && metaSame && !r.OddOnly && !r.HasUnsavedEdits) d.Kind = SyncKind.NoChange;
            else d.Kind = paramsSame && !r.OddOnly ? SyncKind.DataOnly : SyncKind.Rebuild;   // 奇数状态已开启 → 恢复全部标注需重建文字显示
            if (byName) d.MessageId = "V-124";
            return d;
        }

        /// <summary>应用决定：同步保留原名称（T5-09）；替代改分类与定义、名称由调用方重新分配；清除奇数与未入库标记（T5-05 / T5-11）。</summary>
        public static RulerInstance Apply(RulerInstance r, SyncDecision d, bool replace)
        {
            var n = r.Clone();
            n.Snapshot = d.Target.Clone(); n.DefinitionId = d.Target.DefinitionId; n.OddOnly = false; n.HasUnsavedEdits = false;
            if (replace && d.Kind == SyncKind.Rebuild) n.GroupName = null;
            return n;
        }
    }

    /// <summary>Tool 6 / Tool 8 执行计划（T6-04～17、T8-00～07、F-29）。</summary>
    public sealed class RemovalPlan
    {
        public List<long> DeleteElements = new List<long>();        // Tool 6：安全交集；Tool 8：仅奇数隐藏标注
        public List<long> UngroupElements = new List<long>();       // Tool 8：解除本模块组关系
        public double[] KeepCenterStart, KeepCenterEnd;              // T6-16
        public bool Execute; public string SkipReason;
    }

    public static class RemovalPlanner
    {
        public static RemovalPlan Delete(Assessment a, RulerInstance inst, bool deleteIncomplete, bool keepCenterline)
        {
            var p = new RemovalPlan();
            if (!a.DeleteEligible) { p.SkipReason = a.IsReference ? "参考文件" : a.Locked ? "已锁定" : "数据损坏"; return p; }
            if (a.Status == RulerStatus.Incomplete && !deleteIncomplete) { p.SkipReason = "不完整（未勾选删除不完整的标尺）"; return p; }
            p.Execute = true; p.DeleteElements.AddRange(a.SafeMembers);
            if (keepCenterline) { p.KeepCenterStart = (double[])inst.Start.Clone(); p.KeepCenterEnd = (double[])inst.End.Clone(); }
            return p;
        }

        /// <param name="oddHiddenIds">本模块奇数状态主动隐藏的标注（T8-06）。</param>
        public static RemovalPlan Explode(Assessment a, bool explodeIncomplete, ICollection<long> oddHiddenIds)
        {
            var p = new RemovalPlan();
            if (!a.DeleteEligible) { p.SkipReason = a.IsReference ? "参考文件" : a.Locked ? "已锁定" : "数据损坏"; return p; }
            if (a.Status == RulerStatus.Incomplete && !explodeIncomplete) { p.SkipReason = "不完整（未勾选打散不完整的标尺）"; return p; }
            p.Execute = true;
            foreach (var id in a.SafeMembers) (oddHiddenIds.Contains(id) ? p.DeleteElements : p.UngroupElements).Add(id);
            return p;
        }

        /// <summary>F-29：N 为 Model 数，M = |S|，H = Σ(1 − Vi)。</summary>
        public static (int N, int M, int H) Counts(IEnumerable<(string Model, bool Visible)> s)
        {
            var models = new HashSet<string>(); int m = 0, h = 0;
            foreach (var x in s) { models.Add(x.Model); m++; if (!x.Visible) h++; }
            return (models.Count, m, h);
        }
    }

    /// <summary>TX-03 批量结果统计。</summary>
    public sealed class BatchReport
    {
        public bool Cancelled;
        public int Success, NoChange, Skipped, Failed, Degraded;
        public List<string> Details = new List<string>();
        public void Add(EditOutcome o, string detail = null)
        {
            switch (o) { case EditOutcome.Success: Success++; break; case EditOutcome.NoChange: NoChange++; break; case EditOutcome.Skipped: Skipped++; break; default: Failed++; break; }
            if (detail != null) Details.Add(detail);
        }
    }
}
