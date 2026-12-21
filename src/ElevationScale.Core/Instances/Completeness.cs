using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core.Instances
{
    /// <summary>10.2 INC：结构不完整情形。I-2 V1 不检测。</summary>
    [Flags] public enum IncFlags { None = 0, I1_MissingMember = 1, I3_ForeignMember = 2, I4_EmptyGroup = 4, I6_ReferenceMember = 8, I7_LeftGroup = 16, I8_RoleMismatch = 32 }

    public enum RulerStatus { Complete, Incomplete, DataDamagedA, DataDamagedB }

    /// <summary>宿主收集的现场事实（只读），由 ORD 层从 Named Group 与 DGN 读取。</summary>
    public sealed class GroupFacts
    {
        public InstanceCodec.DecodeResult Data;
        public HashSet<long> CurrentGroupMembers = new HashSet<long>();      // 当前组内的元素
        public HashSet<long> ExistingElements = new HashSet<long>();         // DGN 中仍存在的元素（成员清单范围内）
        public HashSet<long> ReferenceMembers = new HashSet<long>();         // 组内来自参考文件的元素（I-6）
        public HashSet<long> LockedElements = new HashSet<long>();
        public bool InReferenceFile;                                         // 整条标尺位于参考文件
    }

    public sealed class Assessment
    {
        public RulerStatus Status; public IncFlags Flags; public bool Locked; public bool IsReference; public string Reason;
        /// <summary>I-3 安全交集：当前组成员 ∩ 有效成员清单 ∩ 本地。删除 / 打散只作用于此集合。</summary>
        public HashSet<long> SafeMembers = new HashSet<long>();
        public bool Editable => Status == RulerStatus.Complete && !Locked && !IsReference;          // Tool 4/5（T4-GEN-01）
        public bool DeleteEligible => (Status == RulerStatus.Complete || Status == RulerStatus.Incomplete) && !Locked && !IsReference;  // T6-04
    }

    public static class Completeness
    {
        public static Assessment Assess(GroupFacts f)
        {
            var a = new Assessment { IsReference = f.InReferenceFile };
            switch (f.Data.Status)
            {
                case InstanceCodec.DecodeStatus.IdentityUnreliable: a.Status = RulerStatus.DataDamagedA; a.Reason = f.Data.Reason; return a;
                case InstanceCodec.DecodeStatus.SnapshotOnly:
                case InstanceCodec.DecodeStatus.SnapshotBroken: a.Status = RulerStatus.DataDamagedB; a.Reason = f.Data.Reason; return a;
            }
            var inst = f.Data.Instance;
            var listed = new HashSet<long>(inst.Members.Select(m => m.ElementId));
            if (f.CurrentGroupMembers.Count == 0) a.Flags |= IncFlags.I4_EmptyGroup;
            if (listed.Any(id => !f.ExistingElements.Contains(id))) a.Flags |= IncFlags.I1_MissingMember;
            if (f.CurrentGroupMembers.Any(id => !listed.Contains(id))) a.Flags |= IncFlags.I3_ForeignMember;
            if (f.CurrentGroupMembers.Any(f.ReferenceMembers.Contains)) a.Flags |= IncFlags.I6_ReferenceMember;
            if (listed.Any(id => f.ExistingElements.Contains(id) && !f.CurrentGroupMembers.Contains(id))) a.Flags |= IncFlags.I7_LeftGroup;
            if (!RolesMatch(inst)) a.Flags |= IncFlags.I8_RoleMismatch;

            a.SafeMembers = new HashSet<long>(f.CurrentGroupMembers.Where(id => listed.Contains(id) && !f.ReferenceMembers.Contains(id)));
            a.Locked = a.SafeMembers.Any(f.LockedElements.Contains);                       // LOCK-01
            a.Status = a.Flags == IncFlags.None ? RulerStatus.Complete : RulerStatus.Incomplete;
            if (a.Flags != IncFlags.None) a.Reason = a.Flags.ToString();
            return a;
        }

        /// <summary>SG-31 / I-8：成员清单角色多重集合 与 按快照 + 构造参数重算的应有成员一致。奇数隐藏标注仍属应有成员（INC-NOT）。</summary>
        public static bool RolesMatch(RulerInstance inst)
        {
            List<Member> expect;
            try { expect = RulerGeometry.Build(inst.Snapshot, inst.Placement); } catch (Exception) { return false; }
            var e = expect.GroupBy(m => m.Role).ToDictionary(g => g.Key, g => g.Count());
            var h = inst.Members.GroupBy(m => m.Role).ToDictionary(g => g.Key, g => g.Count());
            return e.Count == h.Count && e.All(kv => h.TryGetValue(kv.Key, out var n) && n == kv.Value);
        }
    }

    /// <summary>VIS-01～06 &amp; F-29：标尺在单个已打开视口内的各成员可显示状态快照（与屏幕缩放/平移无关）。</summary>
    public sealed class ViewportMemberVisibility
    {
        /// <summary>当前视口中至少有一个非奇数隐藏成员满足“图层开启 + 未冻结 + 未被视口裁剪体/遮罩完全裁掉”。</summary>
        public bool HasAnyDisplayableMember;
    }

    public static class RulerVisibilityEvaluator
    {
        /// <summary>
        /// VIS-01 / VIS-04 / VIS-05 / VIS-06：
        /// - 目标 Model 未在任何视口打开 → 不可见（Vi = 0）；
        /// - I-4 空组无可显示成员 → 不可见（Vi = 0）；
        /// - 同一 Model 打开多个对应视口时，任一视口存在至少 1 个可显示成员即计为可见（Vi = 1）；全部视口均无才计不可见（Vi = 0）。
        /// </summary>
        public static bool IsVisible(Assessment assessment, IReadOnlyCollection<ViewportMemberVisibility> openModelViewports)
        {
            if (assessment == null) return false;
            if (assessment.SafeMembers.Count == 0 || (assessment.Flags & IncFlags.I4_EmptyGroup) != 0)
                return false; // VIS-06：空组计入 H
            if (openModelViewports == null || openModelViewports.Count == 0)
                return false; // VIS-04：未打开的目标 Model 全部计为不可见
            return openModelViewports.Any(v => v != null && v.HasAnyDisplayableMember); // VIS-05
        }
    }

    /// <summary>TECH-11 / TECH-13 / F-28 / B-03-A：原生整组平移识别与原生复制件身份自动修复。</summary>
    public static class NativeTransformReconciler
    {
        /// <summary>
        /// F-28 整组平移识别：输入各现存成员相对于创建时世界坐标的位移样本；
        /// 若全部样本在容差 tol 内一致且位移非零，则按 F-28 更新 Start、End、C0（E0 保持不变）。
        /// 返回 null 表示未平移；返回 true 表示已可靠识别并更新；返回 false 表示成员位移不一致（不可靠，不猜测）。
        /// </summary>
        public static bool? TryApplyUniformTranslation(RulerInstance inst, IReadOnlyList<double[]> memberDisplacements, double tol = 1e-4)
        {
            if (inst == null || memberDisplacements == null || memberDisplacements.Count == 0) return null;
            var t0 = memberDisplacements[0];
            foreach (var d in memberDisplacements)
            {
                double diff = Math.Sqrt(Math.Pow(d[0] - t0[0], 2) + Math.Pow(d[1] - t0[1], 2) + Math.Pow(d[2] - t0[2], 2));
                if (diff > tol) return false;
            }
            double mag = Math.Sqrt(t0[0] * t0[0] + t0[1] * t0[1] + t0[2] * t0[2]);
            if (mag <= tol) return null;

            for (int k = 0; k < 3; k++)
            {
                inst.Start[k] += t0[k];
                inst.End[k] += t0[k];
            }
            inst.C0 += t0[(int)inst.Axis]; // F-28：c0' = c0 + t_axis，E0' = E0
            var r = AxisFrame.Right(inst.Axis);
            inst.Offset += t0[0] * r[0] + t0[1] * r[1] + t0[2] * r[2];
            return true;
        }

        /// <summary>
        /// B-03-A 原生复制识别：当同一 Model 中发现重复 InstanceID，且副本组拥有与原件完全不重叠、角色与应有成员一一对应的可靠成员列表时，
        /// 为副本分配新 InstanceID、新序号组名并重建成员清单；否则返回 null（交由 I-5-B 异常判定）。
        /// </summary>
        public static RulerInstance TryAdoptCopiedInstance(
            RulerInstance sourceDecoded,
            IList<MemberRecord> detectedCopyMembers,
            ISet<long> originalMemberIds,
            string modelName,
            SequenceRegistry sequences,
            ISet<string> occupiedGroupNames,
            Func<string> newGuid = null)
        {
            if (sourceDecoded == null || detectedCopyMembers == null || detectedCopyMembers.Count == 0)
                return null;
            if (originalMemberIds != null && detectedCopyMembers.Any(m => originalMemberIds.Contains(m.ElementId)))
                return null; // 与原件共享成员，非独立复制件

            var copy = sourceDecoded.Clone();
            copy.Members = detectedCopyMembers.Select(m => new MemberRecord(m.ElementId, m.Role)).ToList();
            if (!Completeness.RolesMatch(copy))
                return null; // 成员角色与快照不匹配，不可靠，禁止猜测（B-03-A）

            var guidGen = newGuid ?? (() => Guid.NewGuid().ToString("D"));
            copy.InstanceId = Library.DefinitionXml.NormalizeGuid(guidGen());
            copy.GroupName = sequences.Allocate(modelName, copy.Snapshot.StyleNo, copy.Snapshot.Name, occupiedGroupNames);
            return copy;
        }
    }
}
