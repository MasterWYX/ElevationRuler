using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;

namespace ElevationScale.Core.Tools
{
    /// <summary>
    /// Tool 6 删除高程标尺（第 10 章 T6-01～T6-17、V-130～V-137）与 Tool 8 打散高程标尺（第 11 章 T8-00～T8-08、V-140～V-146）：
    /// - 严格区分 Tool 6（含保留标尺中心线、元素模板）与 Tool 8（无此两项，T8-02）；
    /// - 所有高程标尺范围启动时先进入 RANGE 确认阶段，绝不启动直弹确认框（FLOW-ALL-09）；
    /// - 仅有结构不完整标尺且未勾选复选框时仍允许左键弹出确认框，确认按钮灰显，用户可勾选后即时生效（FLOW-ALL-10）。
    /// </summary>
    public sealed class Tool6And8Controller
    {
        readonly IDgnHost _host;
        readonly RulerService _service;
        string _dialogFile;
        readonly Dictionary<(string Model, string Id), (bool Complete, HashSet<long> Safe)> _confirmed =
            new Dictionary<(string, string), (bool, HashSet<long>)>();

        public bool IsDelete { get; }
        public RangeScopeKind Scope { get; set; } = RangeScopeKind.Selection;
        public bool IncludeIncomplete { get; set; } = FirstUseDefaults.DeleteIncomplete;

        // 仅 Tool 6 拥有以下三项（T6-13～16，T8-02 明确不设）
        public bool KeepCenterline { get; set; } = FirstUseDefaults.Tool6KeepCenterline;
        public string CenterlineTemplate { get; set; } = FirstUseDefaults.ElementTemplate;

        public bool ShowsModelSelection => Scope != RangeScopeKind.Selection;
        public bool ShowsCenterlineOptions => IsDelete;
        public bool CenterlineTemplateEnabled => IsDelete && KeepCenterline;

        public string Stage { get; private set; } = "S1";
        public readonly ModelSelectionState ModelSelection = new ModelSelectionState();
        public readonly List<RulerRecord> SelectedRulers = new List<RulerRecord>();

        public Tool6And8Controller(bool isDelete, IDgnHost host, RulerService service = null)
        {
            IsDelete = isDelete;
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _service = service ?? new RulerService(host);
        }

        public void Start(IReadOnlyList<ModelDescriptor> allModels, IEnumerable<RulerRecord> preselection = null)
        {
            SelectedRulers.Clear();
            if (Scope == RangeScopeKind.AllRulers)
            {
                Stage = "RANGE";
                EmitRangeStatus(allModels);
                return;
            }

            // T6-06 / T8-02：预选择集排除参考、锁定及 I-5-A/B 数据损坏；保留完整与 I-1/3/4/6/7/8 结构不完整标尺；I-5-A 不计入剔除数 V-123
            var pre = (preselection ?? Enumerable.Empty<RulerRecord>()).Where(r => r != null && r.Assessment?.Status != RulerStatus.DataDamagedA).ToList();
            var ok = pre.Where(r => r.Assessment.DeleteEligible && r.Model == _host.ActiveModel).ToList();
            int excluded = pre.Count - ok.Count;
            SelectedRulers.AddRange(ok);
            if (excluded > 0)
                _host.Status(Messages.Format("V-123", new Dictionary<string, object> { ["k"] = excluded }));
            Stage = "S1";
        }

        public string CurrentCursorPrompt() => Stage == "RANGE"
            ? "左键确认范围，右键退出"
            : Messages.Format(IsDelete ? "V-130" : "V-140");

        public List<RulerRecord> ResolveScopeCandidates(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Scope == RangeScopeKind.AllRulers)
                return ModelSelection.EffectiveModelNames(allModels).SelectMany(_host.EnumerateRulers).ToList();
            if (Scope == RangeScopeKind.SelectionStyle)
            {
                var ids = new HashSet<string>(SelectedRulers.Where(s => s.Instance != null).Select(s => s.Instance.DefinitionId));
                return ModelSelection.EffectiveModelNames(allModels)
                    .SelectMany(_host.EnumerateRulers)
                    .Where(r => r.Instance != null && ids.Contains(r.Instance.DefinitionId))
                    .ToList();
            }
            // 选择集范围同时收集同 Model 下不可删除记录供中间列统计（V-131-C）
            return SelectedRulers.ToList();
        }

        /// <summary>按当前范围与“包含不完整标尺”设置实际会被处理的标尺（V-137 / V-146 的统计口径，MARK-01 的标记范围）。</summary>
        public List<RulerRecord> ExecutionCandidates(IReadOnlyList<ModelDescriptor> allModels) =>
            ResolveScopeCandidates(allModels)
                .Where(r => r.Assessment.DeleteEligible && (r.Assessment.Status == RulerStatus.Complete || IncludeIncomplete))
                .ToList();

        public void EmitRangeStatus(IReadOnlyList<ModelDescriptor> allModels)
        {
            var cands = ResolveScopeCandidates(allModels);
            var baseEligible = cands.Where(r => r.Assessment.DeleteEligible).ToList();
            if (baseEligible.Count == 0)
            {
                _host.Status(Messages.Format(IsDelete ? "V-134" : "V-144"));
                return;
            }
            var finalSet = baseEligible.Where(r => r.Assessment.Status == RulerStatus.Complete || IncludeIncomplete).ToList();
            var (n, m, _) = RemovalPlanner.Counts(finalSet.Select(r => (r.Model, r.Visible)));
            _host.Status(Messages.Format(IsDelete ? "V-137" : "V-146", new Dictionary<string, object> { ["N"] = n, ["M"] = m }));
        }

        /// <summary>请求打开确认框（S1 右键 或 AllRulers 左键）。返回 true 表示允许弹出确认框。</summary>
        public bool RequestOpenConfirmDialog(IReadOnlyList<ModelDescriptor> allModels, out List<RulerRecord> dialogCandidates)
        {
            _confirmed.Clear();
            _dialogFile = _host.DgnKey;
            dialogCandidates = new List<RulerRecord>();
            if (Scope != RangeScopeKind.AllRulers && SelectedRulers.Count == 0)
            {
                Stage = "EXIT";
                return false;
            }
            var cands = ResolveScopeCandidates(allModels);
            var baseEligible = cands.Where(r => r.Assessment.DeleteEligible).ToList();
            if (baseEligible.Count == 0)
            {
                // FLOW-ALL-10：无任何基础资格对象时不弹窗，提示 V-134 / V-144，保持激活
                _host.Status(Messages.Format(IsDelete ? "V-134" : "V-144"));
                return false;
            }
            // FLOW-ALL-10：即使仅有结构不完整标尺且 IncludeIncomplete == false，仍允许打开确认框（框内确认按钮灰显）
            dialogCandidates = cands;
            foreach (var r in baseEligible)
                _confirmed[(r.Model, r.Instance.InstanceId)] =
                    (r.Assessment.Status == RulerStatus.Complete, new HashSet<long>(r.Assessment.SafeMembers));
            Stage = "DLG";
            return true;
        }

        public BatchReport ConfirmAndExecute(IReadOnlyList<ModelDescriptor> allModels)
        {
            // T6-07：确认后复核资格，只跳过失效对象，不扩大范围、不二次弹窗
            if (Stage != "DLG" || _dialogFile != _host.DgnKey)
                throw new HostException("确认范围已失效，请重新选择标尺。");
            var cands = new List<RulerRecord>();
            var models = _confirmed.Keys.Select(k => k.Model).Distinct().ToList();
            foreach (var model in models)
            foreach (var r in _host.EnumerateRulers(model))
            {
                if (r.Instance == null || !r.Assessment.DeleteEligible) continue;
                var key = (r.Model, r.Instance.InstanceId);
                if (!_confirmed.TryGetValue(key, out var original)) continue;
                if (!IncludeIncomplete && (!original.Complete || r.Assessment.Status != RulerStatus.Complete)) continue;
                if (!r.Assessment.SafeMembers.IsSubsetOf(original.Safe)) continue;
                cands.Add(r);
                _confirmed.Remove(key);
            }
            int skipped = _confirmed.Values.Count(v => v.Complete || IncludeIncomplete);
            _confirmed.Clear();
            Stage = "S1";
            BatchReport rep;
            if (IsDelete)
                rep = _service.Delete(cands, IncludeIncomplete, KeepCenterline, KeepCenterline ? CenterlineTemplate : "", out _);
            else
                rep = _service.Explode(cands, IncludeIncomplete);

            if (skipped > 0 && !rep.Cancelled)
            {
                rep.Skipped += skipped;
                _host.Message($"确认后资格或成员变化，另跳过 {skipped} 条标尺。");
            }
            SelectedRulers.Clear();
            if (Scope == RangeScopeKind.AllRulers)
            {
                Stage = "RANGE";
                if (!rep.Cancelled) EmitRangeStatus(allModels);
            }
            else Stage = "S1";
            return rep;
        }

        public void CancelConfirmDialog()
        {
            _confirmed.Clear();
            // FLOW-ALL-04 / T6-07 / T8-05：确认框取消/Esc/× 清空并退出工具
            SelectedRulers.Clear();
            Stage = "EXIT";
        }
    }
}
