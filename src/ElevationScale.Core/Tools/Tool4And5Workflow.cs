using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;

namespace ElevationScale.Core.Tools
{
    public enum RangeScopeKind { Selection, SelectionStyle, AllRulers }

    /// <summary>
    /// Tool 4 编辑高程标尺（第 8 章全部 6 种模式：缩短/延长、打断、高程标尺入库、标尺构造参数调整、标尺非构造参数调整、仅标注奇数高程）
    /// 与 Tool 5 高程标尺同步/替代（第 9 章：同步/替代、V-126 组合警告、V-116 实时更新、T5-17 失效记忆、V-127/V-128 空集提示）。
    /// </summary>
    public sealed class Tool4Controller
    {
        public static readonly string[] EditModeNames =
        {
            "缩短/延长",
            "打断",
            "高程标尺入库",
            "标尺构造参数调整",
            "标尺非构造参数调整",
            "仅标注奇数高程",
        };

        readonly IDgnHost _host;
        readonly RulerService _service;

        public string Mode { get; private set; } = "se"; // se / br / in / cp / np / od
        public string Stage { get; private set; } = "S1";
        public bool BatchStyleScope { get; set; }
        public RangeScopeKind InboundScope { get; set; } = RangeScopeKind.Selection;
        public Tool4Ops.LengthMode LengthMode { get; set; } = Tool4Ops.LengthMode.Delta;
        public bool MovingEndIsMax { get; set; } = true;
        public double NumericValue { get; set; }
        public bool IsNumericLocked { get; set; }

        // CP 模式
        public bool ToLibrary { get; set; } = true;
        public string NewDefinitionName { get; set; } = "";

        // NP 模式
        public double NpBaseElevation { get; set; }
        public double NpVerticalScale { get; set; } = 1.0;
        public double NpOffset { get; set; }
        public bool NpFieldsEnabled => Mode == "np" && Stage == "S2" && ExampleRuler != null;

        // BR 模式
        public double? BreakPoint1 { get; private set; }
        public double? BreakPoint2 { get; private set; }

        public readonly ModelSelectionState ModelSelection = new ModelSelectionState();
        public readonly List<RulerRecord> SelectedRulers = new List<RulerRecord>();
        public RulerRecord ExampleRuler { get; private set; }

        public Tool4Controller(IDgnHost host, RulerService service = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _service = service ?? new RulerService(host);
        }

        /// <summary>MS-12-T4：判定当前模式与范围是否显示“模型选择”条目。</summary>
        public bool ShowsModelSelection =>
            ((Mode == "se" || Mode == "od") && BatchStyleScope) ||
            (Mode == "in" && InboundScope == RangeScopeKind.AllRulers);

        /// <summary>MARK-01：当前模式与范围是否会带入未手动选中的标尺。</summary>
        public bool ScopeExpandsSelection =>
            ((Mode == "se" || Mode == "od") && BatchStyleScope) ||
            (Mode == "in" && InboundScope != RangeScopeKind.Selection);

        /// <summary>
        /// T4-SE-12 / MARK-01：缩短/延长预览中某条参与标尺执行后的实例。
        /// 数值使该标尺被跳过（V-76）或无变化时返回原实例，与实际执行结果一致。
        /// </summary>
        public RulerInstance ResizePreview(RulerRecord r, double value) =>
            Tool4Ops.ShortenExtend(r.Instance, MovingEndIsMax, LengthMode, value, _host.UorMeters(r.Model)).Result ?? r.Instance;

        public void Start(string mode, IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib, IEnumerable<RulerRecord> preselection = null)
        {
            Mode = (mode ?? "se").Trim().ToLowerInvariant();
            SelectedRulers.Clear();
            ExampleRuler = null;
            BreakPoint1 = BreakPoint2 = null;

            var pre = (preselection ?? Enumerable.Empty<RulerRecord>()).ToList();

            if (Mode == "cp")
            {
                // T4-CP-01 / T4-CP-11 / T4-CP-12：预选择集直接忽略、不提示；只读/缺失/损坏库仅允许不入库修改，可写库保留上次入库勾选状态
                if (lib == null || lib.State != LibraryState.Writable)
                    ToLibrary = false;
                if (lib != null && (lib.State == LibraryState.Missing || lib.State == LibraryState.Corrupt))
                    _host.Status(Messages.Format(lib.StateMessageId));
                Stage = "S1";
                return;
            }

            if (Mode == "np")
            {
                // T4-NP-00：预选择集忽略不提示，S1 未拾取时三项灰显
                Stage = "S1";
                return;
            }

            if (Mode == "br")
            {
                // T4-BR-07：预选择集恰好 1 条可编辑本地标尺时直接采用并进入 S2；含多条时忽略不提示进入 S1
                var editables = pre.Where(r => r != null && r.Assessment.Editable && r.Model == _host.ActiveModel).ToList();
                if (pre.Count == 1 && editables.Count == 1)
                {
                    ExampleRuler = editables[0];
                    SelectedRulers.Add(editables[0]);
                    Stage = "S2";
                }
                else Stage = "S1";
                return;
            }

            if (Mode == "in")
            {
                if (InboundScope == RangeScopeKind.AllRulers)
                {
                    Stage = "RANGE";
                    RefreshInboundStatus(allModels);
                    return;
                }
                var ok = pre.Where(r => InboundScope == RangeScopeKind.SelectionStyle
                    ? CanExtractSnapshotForInbound(r) && r.Instance?.DefinitionId != null
                    : CanExtractSnapshotForInbound(r)).ToList();
                SelectedRulers.AddRange(ok);
                if (ok.Count > 0) ExampleRuler = ok.Last();
                Stage = "S1";
                return;
            }

            // se / od：预选择集按可编辑资格过滤后采用（T4-OD-09）
            var validPre = pre.Where(r => r != null && r.Assessment.Editable && r.Model == _host.ActiveModel).ToList();
            SelectedRulers.AddRange(validPre);
            if (validPre.Count > 0) ExampleRuler = validPre.Last();
            Stage = "S1";
        }

        public static bool CanExtractSnapshotForInbound(RulerRecord r) =>
            r != null && r.Assessment != null && r.Assessment.Status != RulerStatus.DataDamagedA &&
            (r.Facts?.Data?.Snapshot != null || r.Instance?.Snapshot != null);

        public static string NonEditableReason(RulerRecord r)
        {
            if (r == null) return "非本模块创建";
            if (r.Assessment.IsReference) return "参考文件";
            if (r.Assessment.Locked) return "已锁定";
            if (r.Assessment.Reason?.Contains("重复 InstanceID") == true) return "复制件与原标尺身份重复";
            if (r.Assessment.Status == RulerStatus.DataDamagedA || r.Assessment.Status == RulerStatus.DataDamagedB) return "实例数据损坏";
            return "不完整";
        }

        public List<RulerRecord> ResolveTargetRulers(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Mode == "in")
            {
                if (InboundScope == RangeScopeKind.AllRulers)
                    return ModelSelection.EffectiveModelNames(allModels).SelectMany(_host.EnumerateRulers).Where(CanExtractSnapshotForInbound).ToList();
                if (InboundScope == RangeScopeKind.SelectionStyle)
                {
                    // T4-IN-10：选择集对应样式仅处理活动 Model，按可靠 DefinitionID 汇总
                    var ids = new HashSet<string>(SelectedRulers.Where(s => s.Instance?.DefinitionId != null).Select(s => s.Instance.DefinitionId));
                    return _host.EnumerateRulers(_host.ActiveModel).Where(r => CanExtractSnapshotForInbound(r) && r.Instance != null && ids.Contains(r.Instance.DefinitionId)).ToList();
                }
                return SelectedRulers.ToList();
            }

            if ((Mode == "se" || Mode == "od") && BatchStyleScope)
            {
                var ids = new HashSet<string>(SelectedRulers.Where(s => s.Instance != null).Select(s => s.Instance.DefinitionId));
                return ModelSelection.EffectiveModelNames(allModels)
                    .SelectMany(_host.EnumerateRulers)
                    .Where(r => r.Assessment.Editable && ids.Contains(r.Instance.DefinitionId))
                    .ToList();
            }

            return SelectedRulers.ToList();
        }

        public void RefreshInboundStatus(IReadOnlyList<ModelDescriptor> allModels)
        {
            var targets = ResolveTargetRulers(allModels);
            if (targets.Count == 0)
            {
                _host.Status(Messages.Format("V-108"));
                return;
            }
            int defCount = targets.Select(t => DefinitionXml.BusinessKey(t.Facts.Data.Snapshot ?? t.Instance.Snapshot)).Distinct().Count();
            if (InboundScope == RangeScopeKind.AllRulers)
            {
                int modelCount = targets.Select(t => t.Model).Distinct().Count();
                _host.Status(Messages.Format("V-92-ALL", new Dictionary<string, object> { ["N"] = modelCount, ["M"] = targets.Count, ["K"] = defCount }));
            }
            else
            {
                _host.Status(Messages.Format("V-92", new Dictionary<string, object> { ["M"] = targets.Count, ["K"] = defCount }));
            }
        }

        public bool PickRulerInS1(RulerRecord hit, DefinitionLibrary lib = null)
        {
            if (Mode == "in")
            {
                bool ok = InboundScope == RangeScopeKind.SelectionStyle
                    ? hit != null && CanExtractSnapshotForInbound(hit) && hit.Instance?.DefinitionId != null
                    : CanExtractSnapshotForInbound(hit);
                if (!ok)
                {
                    _host.Status(Messages.Format("V-73", new Dictionary<string, object> { ["原因"] = NonEditableReason(hit) }));
                    return false;
                }
                if (InboundScope == RangeScopeKind.SelectionStyle)
                {
                    SelectedRulers.Clear();
                    SelectedRulers.Add(hit);
                    ExampleRuler = hit;
                }
                else
                {
                    if (SelectedRulers.RemoveAll(hit.SameLocalInstance) == 0) SelectedRulers.Add(hit);
                    ExampleRuler = SelectedRulers.LastOrDefault();
                }
                return true;
            }

            if (hit == null || !hit.Assessment.Editable || hit.Model != _host.ActiveModel)
            {
                _host.Status(Messages.Format("V-73", new Dictionary<string, object> { ["原因"] = NonEditableReason(hit) }));
                return false;
            }

            if (Mode == "br")
            {
                SelectedRulers.Clear();
                SelectedRulers.Add(hit);
                ExampleRuler = hit;
                BreakPoint1 = BreakPoint2 = null;
                Stage = "S2"; // T4-BR-10 点中即进入 S2
                return true;
            }

            if (Mode == "cp")
            {
                SelectedRulers.Clear();
                SelectedRulers.Add(hit);
                ExampleRuler = hit;
                string baseName = hit.Instance.Snapshot.IsSystemDerivedName && !string.IsNullOrEmpty(hit.Instance.Snapshot.OriginalBaseName)
                    ? hit.Instance.Snapshot.OriginalBaseName
                    : hit.Instance.Snapshot.Name;
                NewDefinitionName = lib != null && lib.State == LibraryState.Writable
                    ? (Naming.Derive(baseName, lib.NamesIn(hit.Instance.Snapshot.StyleNo)) ?? hit.Instance.Snapshot.Name)
                    : hit.Instance.Snapshot.Name;
                Stage = "S2";
                return true;
            }

            if (Mode == "np")
            {
                SelectedRulers.Clear();
                SelectedRulers.Add(hit);
                ExampleRuler = hit;
                NpBaseElevation = Tool4Ops.SmallEndElevation(hit.Instance);   // 显示并编辑小坐标端的实际高程
                NpVerticalScale = hit.Instance.K;
                NpOffset = hit.Instance.Offset;
                Stage = "S2";
                return true;
            }

            // se / od
            if (SelectedRulers.RemoveAll(hit.SameLocalInstance) == 0) SelectedRulers.Add(hit);
            ExampleRuler = SelectedRulers.LastOrDefault();
            return true;
        }

        /// <summary>框选改变已选集合后，示例标尺取最后加入的一条。</summary>
        public void SyncExampleToSelection() => ExampleRuler = SelectedRulers.LastOrDefault();

        public bool ConfirmSelectionToS2(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (SelectedRulers.Count == 0)
            {
                if (BatchStyleScope && Mode == "se") _host.Status(Messages.Format("V-87"));
                Stage = "EXIT";
                return false;
            }
            if ((Mode == "se" || Mode == "od") && BatchStyleScope)
            {
                var targets = ResolveTargetRulers(allModels);
                if (!ModelSelection.EffectiveModelNames(allModels).Contains(_host.ActiveModel) && Mode == "se")
                    _host.Status(Messages.Format("V-79"));
                if (targets.Count == 0)
                {
                    _host.Status(Messages.Format("V-165"));
                    Stage = "S2"; // FLOW-ALL-10：保留示例并进入 S2，允许调整 Model 选择或返回重选，左键不执行
                    return true;
                }
                int n = targets.Select(t => t.Model).Distinct().Count();
                _host.Status(Messages.Format(Mode == "se" ? "V-77" : "V-161", new Dictionary<string, object> { ["N"] = n, ["M"] = targets.Count }));
            }
            else if (Mode == "in")
            {
                RefreshInboundStatus(allModels);
            }
            Stage = "S2";
            return true;
        }

        public bool PickMovableEndInSeS2(RulerRecord hit, double projectedCoord)
        {
            if (Mode != "se" || BatchStyleScope || Stage != "S2") return false;
            if (hit == null || !SelectedRulers.Any(hit.SameLocalInstance))
            {
                _host.Status(Messages.Format("V-74"));
                return false;
            }
            double dMin = Math.Abs(projectedCoord - hit.Instance.CMin);
            double dMax = Math.Abs(projectedCoord - hit.Instance.CMax);
            if (Math.Abs(dMax - dMin) <= 1e-9)
            {
                _host.Status(Messages.Format("V-74")); // 等距不接受
                return false;
            }
            MovingEndIsMax = dMax < dMin;
            ExampleRuler = hit;
            Stage = "S3";
            return true;
        }

        public bool ExecuteBatchOrNormalSe(IReadOnlyList<ModelDescriptor> allModels, double? mouseProjectedCoord = null)
        {
            if (BatchStyleScope)
            {
                if (!IsNumericLocked)
                {
                    _host.Status(Messages.Format("V-75")); // T4-SE-14 / TC-T4-33：批量数值未锁定提交前禁止执行
                    return false;
                }
                var targets = ResolveTargetRulers(allModels);
                if (targets.Count == 0)
                {
                    _host.Status(Messages.Format("V-165"));
                    return false;
                }
                if (!ModelSelection.EffectiveModelNames(allModels).Contains(_host.ActiveModel))
                    _host.Status(Messages.Format("V-79"));
                _service.ShortenExtend(targets, MovingEndIsMax, LengthMode, NumericValue);
                SelectedRulers.Clear();
                ExampleRuler = null;
                Stage = "S1";
                return true;
            }

            double val = NumericValue;
            if (!IsNumericLocked && mouseProjectedCoord.HasValue && ExampleRuler != null)
            {
                var inst = ExampleRuler.Instance;
                double cMove = MovingEndIsMax ? inst.CMax : inst.CMin;
                double cFix = MovingEndIsMax ? inst.CMin : inst.CMax;
                val = LengthMode == Tool4Ops.LengthMode.Fixed
                    ? Math.Abs(mouseProjectedCoord.Value - cFix)
                    : (mouseProjectedCoord.Value - cMove) * (MovingEndIsMax ? 1 : -1);
            }
            if (LengthMode == Tool4Ops.LengthMode.Fixed && !Formulas.MeetsMinLength(val, _host.UorMeters(_host.ActiveModel)))
            {
                _host.Status(Messages.Format("V-75"));
                return false;
            }
            _service.ShortenExtend(SelectedRulers.ToList(), MovingEndIsMax, LengthMode, val);
            SelectedRulers.Clear();
            ExampleRuler = null;
            Stage = "S1";
            return true;
        }

        public bool PickBreakPoint(double projectedCoord)
        {
            if (Mode != "br" || ExampleRuler == null) return false;
            double uor = _host.UorMeters(ExampleRuler.Model);
            var inst = ExampleRuler.Instance;
            if (projectedCoord < inst.CMin - uor || projectedCoord > inst.CMax + uor)
            {
                _host.Status(Messages.Format("V-84"));
                return false;
            }
            if (Stage == "S2")
            {
                BreakPoint1 = projectedCoord;
                Stage = "S3";
                return true;
            }
            if (Stage == "S3" && BreakPoint1.HasValue)
            {
                var check = EditOps.Break(inst.CMin, inst.CMax, BreakPoint1.Value, projectedCoord, uor);
                if (check.Error != null)
                {
                    _host.Status(Messages.Format(check.Error));
                    return false;
                }
                BreakPoint2 = projectedCoord;
                Stage = "S4";
                return true;
            }
            return false;
        }

        public EditOutcome ExecuteBreak()
        {
            if (Mode != "br" || Stage != "S4" || ExampleRuler == null || !BreakPoint1.HasValue || !BreakPoint2.HasValue)
                return EditOutcome.Skipped;
            var outcome = _service.Break(ExampleRuler, BreakPoint1.Value, BreakPoint2.Value);
            SelectedRulers.Clear();
            ExampleRuler = null;
            BreakPoint1 = BreakPoint2 = null;
            Stage = "S1";
            return outcome;
        }

        public bool ValidateConstructS2ToDialog(DefinitionLibrary lib)
        {
            if (Mode != "cp" || Stage != "S2" || ExampleRuler == null) return false;
            if (ToLibrary)
            {
                if (!Naming.IsValidName(NewDefinitionName))
                {
                    _host.Status(Messages.Format("V-102", new Dictionary<string, object> { ["原因"] = "名称仅允许中文、英文字母、数字、下划线、短横杠，长度 1～64" }));
                    return false;
                }
                if (lib.FindByName(ExampleRuler.Instance.Snapshot.StyleNo, NewDefinitionName) != null)
                {
                    _host.Status(Messages.Format("V-101", new Dictionary<string, object>
                    {
                        ["名称"] = NewDefinitionName,
                        ["分类"] = DefinitionLibrary.CategoryNames[ExampleRuler.Instance.Snapshot.StyleNo - 1],
                    }));
                    return false;
                }
            }
            Stage = "S3";
            return true;
        }

        public void CancelConstructDialog()
        {
            // 8.9 构造参数 S3 例外：点击取消/Esc/× 关闭对话框后返回 S1，工具不退出
            SelectedRulers.Clear();
            ExampleRuler = null;
            Stage = "S1";
        }

        public EditOutcome ConfirmConstructDialog(RulerDefinition edited, DefinitionLibrary lib)
        {
            var r = _service.Construct(ExampleRuler, edited, ToLibrary, NewDefinitionName, lib);
            if (r == EditOutcome.Success || (lib.FindByName(ExampleRuler.Instance.Snapshot.StyleNo, NewDefinitionName) != null && ToLibrary))
            {
                // 完整成功或 TX-04-A（XML 已写入但 DGN 失败）后均结束本次调整返回 S1
                SelectedRulers.Clear();
                ExampleRuler = null;
                Stage = "S1";
            }
            return r;
        }

        public EditOutcome ConfirmNonConstruct()
        {
            if (Mode != "np" || Stage != "S2" || ExampleRuler == null) return EditOutcome.Skipped;
            var res = _service.NonConstruct(ExampleRuler, NpBaseElevation, NpVerticalScale, NpOffset);
            SelectedRulers.Clear();
            ExampleRuler = null;
            Stage = "S1";
            return res;
        }

        public bool ExecuteOddToggle(IReadOnlyList<ModelDescriptor> allModels)
        {
            var targets = ResolveTargetRulers(allModels);
            if (BatchStyleScope && targets.Count == 0)
            {
                _host.Status(Messages.Format("V-165"));
                return false;
            }
            _service.ToggleOdd(targets, out _, out _);
            SelectedRulers.Clear();
            ExampleRuler = null;
            Stage = "S1";
            return true;
        }

        public bool ExecuteInbound(IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib)
        {
            var targets = ResolveTargetRulers(allModels);
            if (targets.Count == 0)
            {
                _host.Status(Messages.Format("V-108"));
                return false;
            }
            _service.Inbound(targets, lib);
            SelectedRulers.Clear();
            ExampleRuler = null;
            if (InboundScope == RangeScopeKind.AllRulers)
            {
                Stage = "RANGE";
                RefreshInboundStatus(allModels);
            }
            else Stage = "S1";
            return true;
        }
    }

    /// <summary>
    /// Tool 5 高程标尺同步 / 替代完整控制器（第 9 章 T5-00～T5-22，含 V-126 组合警告、V-116 即时更新、T5-17 失效置空、V-127/V-128）。
    /// </summary>
    public sealed class Tool5Controller
    {
        readonly IDgnHost _host;
        readonly RulerService _service;

        public bool IsReplace { get; private set; }
        public RangeScopeKind Scope { get; set; } = RangeScopeKind.Selection;
        public RulerDefinition ReplaceTarget { get; private set; }
        public string Stage { get; private set; } = "S1";

        public readonly ModelSelectionState ModelSelection = new ModelSelectionState();
        public readonly List<RulerRecord> SelectedRulers = new List<RulerRecord>();

        public Tool5Controller(IDgnHost host, RulerService service = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _service = service ?? new RulerService(host);
        }

        public bool ShowsModelSelection => Scope != RangeScopeKind.Selection;
        public bool ShowsTargetDefinition => IsReplace;

        /// <summary>T5-17：恢复上次会话记忆的目标定义；若该定义已从库中删除则置空并提示 V-121，绝不自动改选其他定义。</summary>
        public void Start(
            bool replaceMode,
            IReadOnlyList<ModelDescriptor> allModels,
            DefinitionLibrary lib,
            string rememberedTargetDefinitionId = null,
            IEnumerable<RulerRecord> preselection = null)
        {
            IsReplace = replaceMode;
            if (IsReplace && Scope == RangeScopeKind.AllRulers)
                Scope = RangeScopeKind.Selection; // T5-08：替代不提供“所有高程标尺”

            SelectedRulers.Clear();
            ReplaceTarget = null;
            if (IsReplace && !string.IsNullOrEmpty(rememberedTargetDefinitionId))
            {
                ReplaceTarget = lib?.FindById(rememberedTargetDefinitionId);
                if (ReplaceTarget == null)
                    _host.Status(Messages.Format("V-121")); // T5-17 失效置空并提示 V-121
            }

            if (!IsReplace && Scope == RangeScopeKind.AllRulers)
            {
                Stage = "RANGE";
                EmitConfirmStatus(allModels, lib);
                return;
            }

            // T5-18 / T5-19：预选择集过滤排除参考、锁定、不完整与数据损坏（I-5-A 不计入剔除数 V-123）
            var pre = (preselection ?? Enumerable.Empty<RulerRecord>()).Where(r => r != null && r.Assessment?.Status != RulerStatus.DataDamagedA).ToList();
            var ok = pre.Where(r => r.Assessment.Editable && r.Model == _host.ActiveModel).ToList();
            int excludedCount = pre.Count - ok.Count;
            SelectedRulers.AddRange(ok);
            if (excludedCount > 0)
                _host.Status(Messages.Format("V-123", new Dictionary<string, object> { ["k"] = excludedCount }));

            if (IsReplace && ReplaceTarget == null)
                _host.Status(Messages.Format("V-121"));

            Stage = "S1";
        }

        public void SetReplaceTarget(RulerDefinition target, IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib)
        {
            ReplaceTarget = target;
            // T5-15：S2 阶段修改目标定义时即时刷新 V-116，不退回 S1
            if (Stage == "S2")
            {
                if (ReplaceTarget == null) _host.Status(Messages.Format("V-121"));
                else EmitConfirmStatus(allModels, lib);
            }
        }

        public string CurrentCursorPrompt()
        {
            if (Stage == "S1")
                return "添加高程标尺到选择集，右键完成选择";
            if (Stage == "RANGE") return "左键确认执行，右键退出";
            if (Stage == "S2") return "左键确认执行，右键返回";
            return "";
        }

        public List<RulerRecord> ResolveCandidates(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Scope == RangeScopeKind.AllRulers)
                return ModelSelection.EffectiveModelNames(allModels).SelectMany(_host.EnumerateRulers).ToList();
            if (Scope == RangeScopeKind.SelectionStyle)
            {
                // T5-22：仅按 DefinitionID 扩展，不按名称匹配
                var ids = new HashSet<string>(SelectedRulers.Where(s => s.Instance != null).Select(s => s.Instance.DefinitionId));
                return ModelSelection.EffectiveModelNames(allModels)
                    .SelectMany(_host.EnumerateRulers)
                    .Where(r => r.Instance != null && ids.Contains(r.Instance.DefinitionId))
                    .ToList();
            }
            return SelectedRulers.ToList();
        }

        public List<RulerRecord> EditableExecutionSet(IReadOnlyList<ModelDescriptor> allModels) =>
            ResolveCandidates(allModels).Where(r => r.Assessment.Editable && r.Instance != null).ToList();

        /// <summary>拼装 V-112 / V-113 / V-113-ALL / V-126（同步）或 V-116（替代）确认状态栏文案。</summary>
        public string BuildConfirmStatusText(IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib)
        {
            var exec = EditableExecutionSet(allModels);
            if (exec.Count == 0)
            {
                return Messages.Format(IsReplace ? "V-128" : "V-127");
            }
            int m = exec.Count;
            int n = exec.Select(r => r.Model).Distinct().Count();
            int dirtyCount = exec.Count(r => r.Instance.HasUnsavedEdits);

            if (IsReplace)
            {
                if (ReplaceTarget == null) return Messages.Format("V-121");
                string cat = DefinitionLibrary.CategoryNames[ReplaceTarget.StyleNo - 1];
                string dirtyClause = dirtyCount > 0 ? $"（其中 {dirtyCount} 条含未入库修改，执行后将被覆盖）" : "";
                return $"将 {m} 条标尺替代为“{cat}/{ReplaceTarget.Name}”{dirtyClause}，左键确认执行，右键返回";
            }

            // 同步：统计名称补救数量（T5-21）
            int nameRecoverCount = exec.Count(r =>
                lib.FindById(r.Instance.DefinitionId) == null &&
                lib.FindByName(r.Instance.Snapshot.StyleNo, r.Instance.Snapshot.Name) != null);

            string rightAct = Scope == RangeScopeKind.AllRulers ? "右键退出" : "右键返回";
            if (dirtyCount > 0 || nameRecoverCount > 0)
            {
                var parts = new List<string>();
                if (dirtyCount > 0) parts.Add($"含未入库修改 {dirtyCount} 条");
                if (nameRecoverCount > 0) parts.Add($"按分类及名称匹配定义 {nameRecoverCount} 条");
                return $"将同步 {n} 个 Model 中的 {m} 条标尺（{string.Join("，", parts)}），左键确认执行，{rightAct}";
            }

            if (Scope == RangeScopeKind.Selection)
                return Messages.Format("V-112", new Dictionary<string, object> { ["M"] = m });
            if (Scope == RangeScopeKind.SelectionStyle)
                return Messages.Format("V-113", new Dictionary<string, object> { ["N"] = n, ["M"] = m });
            return Messages.Format("V-113-ALL", new Dictionary<string, object> { ["N"] = n, ["M"] = m });
        }

        public void EmitConfirmStatus(IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib) =>
            _host.Status(BuildConfirmStatusText(allModels, lib));

        public bool FinishSelectionToS2(IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib)
        {
            if (SelectedRulers.Count == 0)
            {
                Stage = "EXIT";
                return false;
            }
            if (IsReplace && ReplaceTarget == null)
            {
                _host.Status(Messages.Format("V-121"));
                return false;
            }
            var exec = EditableExecutionSet(allModels);
            if (exec.Count == 0)
            {
                _host.Status(Messages.Format(IsReplace ? "V-128" : "V-127"));
                Stage = "S2";
                return true;
            }
            Stage = "S2";
            EmitConfirmStatus(allModels, lib);
            return true;
        }

        public bool Execute(IReadOnlyList<ModelDescriptor> allModels, DefinitionLibrary lib)
        {
            if (IsReplace && ReplaceTarget == null)
            {
                _host.Status(Messages.Format("V-121"));
                return false;
            }
            var allCands = ResolveCandidates(allModels);
            var editable = allCands.Where(r => r.Assessment.Editable).ToList();
            if (editable.Count == 0)
            {
                _host.Status(Messages.Format(IsReplace && Scope == RangeScopeKind.SelectionStyle ? "V-128" : "V-127"));
                return false;
            }

            _service.Sync(allCands, lib, IsReplace ? ReplaceTarget : null);
            SelectedRulers.Clear();
            if (!IsReplace && Scope == RangeScopeKind.AllRulers)
            {
                Stage = "RANGE";
                EmitConfirmStatus(allModels, lib);
            }
            else Stage = "S1";
            return true;
        }
    }
}
