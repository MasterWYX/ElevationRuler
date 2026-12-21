using System;
using System.Collections.Generic;
using ElevationScale.Core.Instances;

namespace ElevationScale.Core.Host
{
    /// <summary>
    /// 宿主抽象：工具控制器只通过本接口读写 DGN，ORD 侧由 OrdHost 实现（Bentley API），测试侧由 FakeHost 实现。
    /// 所有写操作须在 BeginTransaction / Commit 之间；Rollback 恢复本事务全部修改（TX-01 / TX-06）。
    /// </summary>
    public interface IDgnHost
    {
        string DgnKey { get; }                       // 当前 DGN 完整路径（会话记忆键，MS-04-B）
        string ActiveModel { get; }
        bool Is3D(string model);
        double UorMeters(string model);               // 1 UOR 对应米数（F-08 / F-13）
        bool CanWrite(string model, out string messageId);   // V-53 / V-54

        void BeginTransaction(string undoLabel);
        void Commit();
        void Rollback();

        /// <summary>按成员创建图元、Named Group（EL-05 标志）并写入实例数据；返回回填 Element ID 后的实例。失败抛出 HostException，由调用方回滚。</summary>
        RulerInstance CreateRuler(string model, RulerInstance instance, IList<Member> members, string groupName, IList<string> warnings);

        /// <summary>删除旧成员、按新成员重建并更新实例数据，InstanceID 与组名按 instance 指定（同步、缩短/延长、参数调整）。</summary>
        RulerInstance RebuildRuler(string model, RulerInstance instance, IList<Member> members, IList<string> warnings);

        /// <summary>仅更新实例数据，不改图元（T5-03 DataOnly、T4-IN-02 关联更新）。</summary>
        void UpdateInstanceData(string model, RulerInstance instance, string newGroupName = null);

        /// <summary>切换奇数状态：设置标注文字显示/隐藏（TECH-09），并更新实例数据。</summary>
        void SetLabelVisibility(string model, RulerInstance instance, ISet<long> hiddenLabelIds);

        void DeleteElements(string model, IEnumerable<long> elementIds);
        void RemoveFromModuleGroup(string model, RulerInstance instance, IEnumerable<long> elementIds);
        void DeleteGroupAndData(string model, RulerInstance instance);
        void DrawLine(string model, double[] start, double[] end, string elementTemplate);   // T6-16

        IEnumerable<RulerRecord> EnumerateRulers(string model);
        ISet<string> GroupNames(string model);
        SequenceRegistry LoadSequences();
        void SaveSequences(SequenceRegistry registry);        // 不随撤销回退（TECH-14）

        void Status(string text);
        void Prompt(string text);
        void Message(string text);
        bool CancelRequested();                               // Esc 中断（TX-06 / TX-07）
        void Progress(int done, int total);                   // > 500 条时（TX-07）
    }

    public sealed class RulerRecord
    {
        public string Model; public string GroupName; public GroupFacts Facts; public Assessment Assessment;
        public RulerInstance Instance => Facts.Data.Instance;
        public bool Visible = true;                           // F-29 Vi
        public ISet<long> OddHiddenLabels = new HashSet<long>();
        public string DisplayName => GroupName ?? "(未命名)";
        public bool SameLocalInstance(RulerRecord other) =>
            ReferenceEquals(this, other) || (other != null && Model == other.Model &&
            Assessment?.IsReference == false && other.Assessment?.IsReference == false &&
            !string.IsNullOrEmpty(Instance?.InstanceId) && Instance.InstanceId == other.Instance?.InstanceId);
    }

    public sealed class HostException : Exception
    {
        public HostException(string message, Exception inner = null) : base(message, inner) { }
    }
}
