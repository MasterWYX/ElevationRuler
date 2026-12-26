using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;

namespace ElevationScale.Core.Tools
{
    public enum ConvertModeKind { BySelection, ByLayer, BySelectionLayers }

    /// <summary>Tool 2 候选线元（段）：在目标 Model 全局坐标系中表达（T2-MODEL-02/03/12）。</summary>
    public sealed class LineCandidate
    {
        public string TargetModel;
        public int TargetModelId;
        public string AttachmentPathKey = "";      // 本地为空；参考附件稳定路径标识（T2-MODEL-12）
        public string AttachmentDisplayName = "";
        public string SourceIdentityKey = "";      // 真实源图元唯一键（跨附件/分段共享，T2-EXEC-06-B）
        public long SourceElementId;
        public int ClipSegmentIndex;
        public string LayerName = "Default";

        public bool IsReference => !string.IsNullOrEmpty(AttachmentPathKey);
        public bool IsCivil;
        public bool IsLocked;
        public bool IsClipped;
        public bool IsRulerMember;
        public bool IsSupportedType = true;
        public bool GeometryCorrupt;
        public bool LayerOff;                      // 纳入后关闭图层（VIS-07/08：保留并参与整组基准与转换）
        public bool LayerFrozen;
        public bool RefHiddenOrDetached;
        public bool ClippedOut;

        /// <summary>变换与裁剪后的子图元顶点列表（米，3 分量；普通 Line/LineString 为 1 个子列表，Complex Chain 为多个子列表）。</summary>
        public List<List<double[]>> SubElements = new List<List<double[]>>();

        public double[] StartPt => SubElements.First().First();
        public double[] EndPt => SubElements.Last().Last();

        /// <summary>
        /// 是否有可读取的起终点。不支持的图元类型（共享单元、圆弧、文字等）会作为“无效未排除”候选留在集合中，
        /// 但没有直线几何；凡读取 StartPt、EndPt、RangeLow 之处必须先确认本属性为 true。
        /// </summary>
        public bool HasEndpoints =>
            SubElements != null && SubElements.Count > 0 &&
            SubElements[0] != null && SubElements[0].Count > 0 &&
            SubElements[SubElements.Count - 1] != null && SubElements[SubElements.Count - 1].Count > 0;

        public double[] RangeLow
        {
            get
            {
                var low = new[] { double.PositiveInfinity, double.PositiveInfinity, double.PositiveInfinity };
                if (SubElements == null) return low;
                foreach (var part in SubElements)
                {
                    if (part == null) continue;
                    foreach (var p in part)
                        for (int i = 0; i < 3; i++) low[i] = Math.Min(low[i], p[i]);
                }
                return low;
            }
        }

        // 运行时判定结果
        public string RejectCode;                  // null = 几何基础有效；否则为 V-21-1～8 / V-75
        public List<Axis> ValidAxes = new List<Axis>();
        public bool ManuallyExcluded;
        public bool ConservativelyExcluded;        // T2-MODEL-12-C 裁剪变化无法唯一匹配时暂时排除

        public bool IsActiveCandidate => !ManuallyExcluded && !ConservativelyExcluded;
        public string CandidateKey => $"{TargetModelId}|{AttachmentPathKey}|{SourceElementId}|{ClipSegmentIndex}";
        public bool SameIdentity(LineCandidate other) =>
            SourceElementId == other.SourceElementId && TargetModelId == other.TargetModelId &&
            ClipSegmentIndex == other.ClipSegmentIndex && (AttachmentPathKey ?? "") == (other.AttachmentPathKey ?? "");
    }

    /// <summary>T2-MODEL-12-A 人工排除记录（绑定目标 Model、参考路径、源 Element ID、原段序号与两端坐标）。</summary>
    public sealed class ManualExclusionRecord
    {
        public int TargetModelId;
        public string TargetModelName;
        public string AttachmentPathKey = "";
        public string AttachmentDisplayName = "";
        public long SourceElementId;
        public int OriginalClipIndex;
        public double[] EndA;
        public double[] EndB;
    }

    /// <summary>
    /// Tool 2 线转高程标尺完整控制器（第 5 章全部规则：3 种转换模式、LY-01～09、MS-01～15、VIS-07～11、
    /// T2-MODEL-12-A～G 裁剪匹配、F-04 整组基准、F-07 稳定排序、S4 十字标记、S5 预览、T2-EXEC-06-B～F 源依赖保护删除）。
    /// </summary>
    public sealed class Tool2Controller
    {
        readonly IDgnHost _host;
        readonly RulerService _service;

        public ConvertModeKind Mode { get; private set; } = ConvertModeKind.BySelection;
        public RulerDefinition Definition { get; set; }
        public BaseMode BaseMode { get; set; } = BaseMode.MinGroup;
        public double BaseElevation { get; set; } = FirstUseDefaults.BaseElevation;
        public double VerticalScale { get; set; } = FirstUseDefaults.VerticalScale;
        public double Offset { get; set; } = FirstUseDefaults.Offset;
        public bool KeepOriginal { get; set; } = FirstUseDefaults.Tool2KeepOriginal;
        /// <summary>用户明确选择的图层；空字符串表示采用当前活动图层（LY-08）。</summary>
        public string SelectedLayer { get; set; } = "";
        public string ActiveLayer { get; set; } = "";
        public string EffectiveLayer => string.IsNullOrEmpty(SelectedLayer) ? ActiveLayer ?? "" : SelectedLayer;

        public string Stage { get; private set; } = "SEL";
        public Axis? LockedAxis { get; private set; }
        public List<Axis> AxisOptions { get; } = new List<Axis>();
        public int AxisOptionIndex { get; private set; }
        public string SelectionTargetModel { get; private set; }

        public readonly ModelSelectionState ModelSelection = new ModelSelectionState();
        readonly List<LineCandidate> _candidates = new List<LineCandidate>();
        readonly List<ManualExclusionRecord> _manualExclusions = new List<ManualExclusionRecord>();
        readonly HashSet<string> _selectionModeLayers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, double> _lastGroupBaseByModel = new Dictionary<string, double>(StringComparer.Ordinal);

        public IReadOnlyList<LineCandidate> Candidates => _candidates;
        public IReadOnlyList<ManualExclusionRecord> ManualExclusions => _manualExclusions;
        public IReadOnlyCollection<string> SelectionModeLayers => _selectionModeLayers;

        /// <summary>选择集对应图层模式下，按目标 Model 集合与图层名集合补收可见线元的宿主回调。</summary>
        public Func<IReadOnlyList<ModelDescriptor>, IEnumerable<string>, IEnumerable<LineCandidate>> LayerLinesCollector { get; set; }

        public Tool2Controller(IDgnHost host, RulerService service = null)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
            _service = service ?? new RulerService(host);
        }

        /// <summary>LY-01～09：统计生效目标 Model（排除 UOR > 5mm 的非活动 Model，T2-SEL-07 R5）中具有图元的图层列表。</summary>
        public List<string> AvailableLayers(IReadOnlyList<ModelDescriptor> models, Func<string, IEnumerable<string>> layersInModelWithRefs)
        {
            var eff = EffectiveTargetModels(models).Where(m => m == _host.ActiveModel || _host.UorMeters(m) <= 0.005 + 1e-12);
            return eff.SelectMany(m => layersInModelWithRefs(m) ?? Enumerable.Empty<string>())
                         .Where(s => !string.IsNullOrEmpty(s))
                         .Distinct(StringComparer.OrdinalIgnoreCase)
                         .OrderBy(s => s, StringComparer.OrdinalIgnoreCase)
                         .ToList();
        }

        public List<string> EffectiveTargetModels(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Mode == ConvertModeKind.BySelection)
                return new List<string> { SelectionTargetModel ?? _host.ActiveModel };
            return ModelSelection.EffectiveModelNames(allModels);
        }

        /// <summary>T2-SEL-06～10 &amp; 13.11：完整校验单条候选线元并填充 RejectCode 与 ValidAxes。</summary>
        public void EvaluateCandidate(LineCandidate c)
        {
            c.ValidAxes.Clear();
            c.RejectCode = null;
            if (c.IsRulerMember) { c.RejectCode = "V-21-8"; return; }
            if (!c.IsSupportedType || c.SubElements == null || c.SubElements.Count == 0 || c.SubElements.Any(s => s == null || s.Count < 2))
            { c.RejectCode = "V-21-1"; return; }

            double uor = _host.UorMeters(c.TargetModel);
            double tBase = Math.Max(uor, 0.001);
            bool is3D = _host.Is3D(c.TargetModel);

            // F-09 / T2-MODEL-14：被裁剪后总弦长或子段长 ≤ T_base → V-21-6
            if (c.IsClipped)
            {
                double chord = Dist(c.StartPt, c.EndPt, is3D);
                if (chord <= tBase) { c.RejectCode = "V-21-6"; return; }
            }

            // 13.11 基础几何校验（极短子段 V-21-3、Gap 超限 V-21-4、非共线 V-21-2、折返 V-21-5）
            var orthoCheck = OrthoConverter.Convert(
                c.SubElements.Cast<IList<double[]>>().ToList(),
                null, Anchor.Start, false, is3D, tBase);
            if (orthoCheck.Error != null)
            {
                c.RejectCode = c.IsClipped && orthoCheck.Error == "V-21-3" ? "V-21-6" : orthoCheck.Error;
                return;
            }

            // T2-SEL-06 / F-06 平行判定（5 mm）+ F-13 投影长度（≥ 0.1 m − 1 UOR）
            var a = c.StartPt;
            var b = c.EndPt;
            var parallelButShort = false;
            foreach (var ax in new[] { Axis.X, Axis.Y, Axis.Z })
            {
                if (!is3D && ax == Axis.Z) continue;
                int idx = (int)ax;
                bool parallel = true;
                for (int k = 0; k < (is3D ? 3 : 2); k++)
                {
                    if (k != idx && Math.Abs(b[k] - a[k]) > LineToRuler.ParallelTol + 1e-12)
                    { parallel = false; break; }
                }
                if (!parallel) continue;
                if (Formulas.MeetsMinLength(Math.Abs(b[idx] - a[idx]), uor))
                    c.ValidAxes.Add(ax);
                else
                    parallelButShort = true;
            }

            if (c.ValidAxes.Count == 0)
                c.RejectCode = parallelButShort ? "V-75" : "V-21-7";
        }

        public void Start(
            ConvertModeKind mode,
            IReadOnlyList<ModelDescriptor> allModels,
            IEnumerable<LineCandidate> initialLines = null)
        {
            Mode = mode;
            Stage = "SEL";
            LockedAxis = null;
            AxisOptions.Clear();
            AxisOptionIndex = 0;
            _candidates.Clear();
            _manualExclusions.Clear();
            _lastGroupBaseByModel.Clear();
            SelectionTargetModel = _host.ActiveModel;

            if (initialLines == null) return;
            var incoming = initialLines.Where(x => x != null && !x.GeometryCorrupt && !x.LayerOff && !x.LayerFrozen && !x.RefHiddenOrDetached && !x.ClippedOut).ToList();

            if (mode == ConvertModeKind.BySelection)
            {
                // 预选择集过滤出有效线元（排除标尺成员等）
                foreach (var c in incoming.Where(x => x.TargetModel == SelectionTargetModel))
                {
                    EvaluateCandidate(c);
                    if (c.RejectCode == null) _candidates.Add(c);
                }
                var axes = DistinctValidAxes();
                if (axes.Count == 1) LockedAxis = axes[0];
            }
            else if (mode == ConvertModeKind.ByLayer)
            {
                if (string.IsNullOrEmpty(EffectiveLayer))
                {
                    _host.Status(Messages.Format("V-06"));
                    return;
                }
                var effSet = new HashSet<string>(EffectiveTargetModels(allModels), StringComparer.Ordinal);
                foreach (var c in incoming.Where(x => effSet.Contains(x.TargetModel) && !x.IsRulerMember && string.Equals(x.LayerName, EffectiveLayer, StringComparison.OrdinalIgnoreCase)))
                {
                    EvaluateCandidate(c);
                    _candidates.Add(c);
                }
                if (_candidates.Count == 0) _host.Status(Messages.Format("V-06"));
            }
            else if (mode == ConvertModeKind.BySelectionLayers)
            {
                _selectionModeLayers.Clear();
                foreach (var l in incoming.Where(x => !x.IsRulerMember).Select(x => x.LayerName))
                    if (!string.IsNullOrEmpty(l)) _selectionModeLayers.Add(l);
                var effSet = new HashSet<string>(EffectiveTargetModels(allModels), StringComparer.Ordinal);
                var seenKeys = new HashSet<string>(StringComparer.Ordinal);
                IEnumerable<LineCandidate> sourceLines = incoming;
                if (_selectionModeLayers.Count > 0 && LayerLinesCollector != null)
                {
                    var expanded = LayerLinesCollector(allModels, _selectionModeLayers) ?? Enumerable.Empty<LineCandidate>();
                    sourceLines = incoming.Concat(expanded.Where(x => x != null && !x.GeometryCorrupt && !x.LayerOff && !x.LayerFrozen && !x.RefHiddenOrDetached && !x.ClippedOut));
                }
                foreach (var c in sourceLines.Where(x => effSet.Contains(x.TargetModel) && !x.IsRulerMember && _selectionModeLayers.Contains(x.LayerName)))
                {
                    if (!seenKeys.Add(c.CandidateKey)) continue;
                    EvaluateCandidate(c);
                    _candidates.Add(c);
                }
            }
        }

        /// <summary>SEL 阶段点选单条线元（T2-SEL-04 / T2-AXIS-03 / T2-MODEL-00）。</summary>
        public string ClickLineInSelectionStage(LineCandidate hit, IReadOnlyList<ModelDescriptor> allModels)
        {
            if (hit == null) return null;
            var effModels = new HashSet<string>(EffectiveTargetModels(allModels), StringComparer.Ordinal);
            if (!effModels.Contains(hit.TargetModel))
            {
                string m = Messages.Format("V-23");
                _host.Status(m);
                return "V-23";
            }

            var existing = _candidates.FirstOrDefault(c => c.SameIdentity(hit));
            if (existing != null && existing.IsActiveCandidate)
            {
                // 再次点击 → 人工排除
                existing.ManuallyExcluded = true;
                RecordManualExclusion(existing);
                CheckUnlockAxisIfEmpty();
                string msg = Messages.Format("V-24b", new Dictionary<string, object> { ["M"] = ActiveCandidates().Count() });
                _host.Status(msg);
                return "V-24b";
            }

            EvaluateCandidate(hit);
            if (hit.RejectCode != null)
            {
                string msg = Messages.All.ContainsKey(hit.RejectCode) ? Messages.Format(hit.RejectCode) : hit.RejectCode;
                _host.Status(msg);
                return hit.RejectCode;
            }

            if (LockedAxis.HasValue && !hit.ValidAxes.Contains(LockedAxis.Value))
            {
                string msg = Messages.Format("V-20", new Dictionary<string, object> { ["轴"] = LockedAxis.Value });
                _host.Status(msg);
                return "V-20";
            }

            if (existing != null)
            {
                existing.ManuallyExcluded = false;
                existing.ConservativelyExcluded = false;
                RemoveManualExclusion(existing);
            }
            else
            {
                _candidates.Add(hit);
                if (Mode == ConvertModeKind.BySelectionLayers && !string.IsNullOrEmpty(hit.LayerName))
                {
                    _selectionModeLayers.Add(hit.LayerName);
                    ExpandSelectionModeLayers(allModels, effModels, new[] { hit.LayerName });
                }
            }

            if (Mode == ConvertModeKind.BySelection && !LockedAxis.HasValue && hit.ValidAxes.Count == 1)
                LockedAxis = hit.ValidAxes[0];

            string addedMsg = Messages.Format("V-24a", new Dictionary<string, object> { ["M"] = ActiveCandidates().Count() });
            _host.Status(addedMsg);
            return "V-24a";
        }

        void ExpandSelectionModeLayers(IReadOnlyList<ModelDescriptor> allModels, HashSet<string> effModels, IEnumerable<string> layers)
        {
            if (LayerLinesCollector == null) return;
            var layerSet = new HashSet<string>(layers.Where(l => !string.IsNullOrEmpty(l)), StringComparer.OrdinalIgnoreCase);
            if (layerSet.Count == 0) return;
            var existingKeys = new HashSet<string>(_candidates.Select(c => c.CandidateKey), StringComparer.Ordinal);
            foreach (var extra in LayerLinesCollector(allModels, layerSet) ?? Enumerable.Empty<LineCandidate>())
            {
                if (extra == null || extra.IsRulerMember || extra.GeometryCorrupt || extra.LayerOff || extra.LayerFrozen || extra.RefHiddenOrDetached || extra.ClippedOut)
                    continue;
                if (!effModels.Contains(extra.TargetModel) || !layerSet.Contains(extra.LayerName))
                    continue;
                if (!existingKeys.Add(extra.CandidateKey))
                    continue;
                EvaluateCandidate(extra);
                if (MatchesManualExclusion(extra)) extra.ManuallyExcluded = true;
                _candidates.Add(extra);
            }
        }

        /// <summary>SEL 阶段框选（T2-UI-04-T / TC-T2-03）：多有效轴向时自动进入 AXIS 确认阶段。</summary>
        public string BoxSelectInSelectionStage(IEnumerable<LineCandidate> items, IReadOnlyList<ModelDescriptor> allModels)
        {
            var effModels = new HashSet<string>(EffectiveTargetModels(allModels), StringComparer.Ordinal);
            var validInBox = new List<LineCandidate>();
            int before = ActiveCandidates().Count(), rejected = 0;
            foreach (var it in items ?? Enumerable.Empty<LineCandidate>())
            {
                if (it == null) continue;
                if (!effModels.Contains(it.TargetModel)) { rejected++; continue; }
                EvaluateCandidate(it);
                if (it.RejectCode == null) validInBox.Add(it); else rejected++;
            }
            var byKey = new Dictionary<string, LineCandidate>(_candidates.Count, StringComparer.Ordinal);
            foreach (var c in _candidates)
            {
                string key = c.CandidateKey;
                if (!byKey.ContainsKey(key)) byKey.Add(key, c);
            }
            if (!LockedAxis.HasValue)
            {
                var boxAxes = validInBox.SelectMany(x => x.ValidAxes).Distinct().OrderBy(a => a).ToList();
                if (boxAxes.Count == 1) LockedAxis = boxAxes[0];
                else if (boxAxes.Count > 1 && Mode == ConvertModeKind.BySelection)
                {
                    foreach (var v in validInBox)
                    {
                        string key = v.CandidateKey;
                        if (!byKey.ContainsKey(key)) { byKey.Add(key, v); _candidates.Add(v); }
                    }
                    _host.Status("框选含多个有效轴向，请用方向键选择，Enter 或左键锁定");
                    AxisOptions.Clear();
                    AxisOptions.AddRange(boxAxes);
                    AxisOptionIndex = 0;
                    Stage = "AXIS";
                    return "AXIS";
                }
            }
            foreach (var v in validInBox)
            {
                if (LockedAxis.HasValue && !v.ValidAxes.Contains(LockedAxis.Value)) { rejected++; continue; }
                string key = v.CandidateKey;
                if (byKey.TryGetValue(key, out var ex)) { ex.ManuallyExcluded = false; ex.ConservativelyExcluded = false; RemoveManualExclusion(ex); }
                else { byKey.Add(key, v); _candidates.Add(v); }
            }
            if (Mode == ConvertModeKind.BySelectionLayers && validInBox.Count > 0)
            {
                var boxLayers = validInBox.Select(x => x.LayerName).Where(l => !string.IsNullOrEmpty(l)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                foreach (var l in boxLayers) _selectionModeLayers.Add(l);
                ExpandSelectionModeLayers(allModels, effModels, boxLayers);
            }
            int after = ActiveCandidates().Count();
            _host.Status($"框选加入 {after - before} 条线元" +
                (rejected > 0 ? $"，{rejected} 条不符合条件未加入" : "") + $"（共 {after} 条）");
            return "SEL";
        }

        /// <summary>SEL 右键完成选择（T2-UI-04 / MS-05 / T2-SEL-07 R2）。返回是否退出工具。</summary>
        public bool FinishSelection(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (!ActiveCandidates().Any())
            {
                Stage = "EXIT";
                return true;
            }
            if (_host.UorMeters(_host.ActiveModel) > 0.005 + 1e-12)
            {
                _host.Status(Messages.Format("V-38a"));
                return false;
            }
            var effModels = EffectiveTargetModels(allModels);
            if (!effModels.Contains(_host.ActiveModel))
            {
                _host.Status(Messages.Format("V-30"));
                return false;
            }
            var validActiveModel = ValidCandidatesInModel(_host.ActiveModel, null).ToList();
            if (validActiveModel.Count == 0)
            {
                string code = ActiveCandidates().Any(c => c.RejectCode == null) ? "V-31" : "V-22";
                _host.Status(Messages.Format(code));
                return false;
            }

            if (LockedAxis.HasValue && ValidCandidates(effModels, LockedAxis.Value).Any())
            {
                if (!CommitAxisLock(LockedAxis.Value, allModels)) return false;
                Stage = "S4";
                RefreshGroupBases(effModels);
                return false;
            }

            var axes = DistinctValidAxes(effModels);
            if (axes.Count == 0)
            {
                _host.Status(Messages.Format("V-22"));
                return false;
            }
            if (axes.Count == 1)
            {
                if (!CommitAxisLock(axes[0], allModels)) return false;
                Stage = "S4";
                RefreshGroupBases(EffectiveTargetModels(allModels));
                return false;
            }

            AxisOptions.Clear();
            AxisOptions.AddRange(axes);
            AxisOptionIndex = 0;
            Stage = "AXIS";
            return false;
        }

        public void CycleAxisOption(int delta = 1)
        {
            if (Stage != "AXIS" || AxisOptions.Count == 0) return;
            AxisOptionIndex = ((AxisOptionIndex + delta) % AxisOptions.Count + AxisOptions.Count) % AxisOptions.Count;
        }

        public bool ConfirmAxisFromMenu(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Stage != "AXIS" || AxisOptions.Count == 0) return false;
            var chosen = AxisOptions[AxisOptionIndex];
            if (!CommitAxisLock(chosen, allModels)) return false;
            Stage = "S4";
            RefreshGroupBases(EffectiveTargetModels(allModels));
            return true;
        }

        bool CommitAxisLock(Axis axis, IReadOnlyList<ModelDescriptor> allModels)
        {
            if (axis == Axis.Z && Mode != ConvertModeKind.BySelection)
            {
                var excluded2D = ModelSelection.SetZAxisLock(allModels, true);
                if (ModelSelection.EffectiveModels(allModels).Count == 0)
                {
                    ModelSelection.SetZAxisLock(allModels, false);
                    _host.Status(Messages.Format("V-33"));
                    return false;
                }
                foreach (var m in excluded2D)
                    _host.Message(Messages.Format("V-36", new Dictionary<string, object> { ["Model"] = m }));
            }
            LockedAxis = axis;
            return true;
        }

        /// <summary>S4 左键点击空白请求进入 S5（T2-PREV-08B / T2-MODEL-05-A～E）。</summary>
        public bool ConfirmBaseElevationToPreview(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Stage != "S4") return false;
            if (Definition == null || DefinitionValidator.Validate(Definition).Count > 0)
            {
                _host.Status(Messages.Format("V-44", new Dictionary<string, object> { ["原因"] = "标尺定义无效" }));
                return false;
            }
            if (VerticalScale <= 0 || double.IsNaN(VerticalScale))
            {
                _host.Status(Messages.Format("V-43"));
                return false;
            }

            var effModels = EffectiveTargetModels(allModels);
            if (!effModels.Contains(_host.ActiveModel))
            {
                _host.Status(Messages.Format("V-34a"));
                return false;
            }
            if (!LockedAxis.HasValue || !ValidCandidates(effModels, LockedAxis.Value).Any())
            {
                _host.Status(Messages.Format("V-44", new Dictionary<string, object> { ["原因"] = "无有效线元" }));
                return false;
            }
            if (!ValidCandidatesInModel(_host.ActiveModel, LockedAxis.Value).Any())
            {
                _host.Status(Messages.Format("V-01"));
                return false;
            }
            if (!_host.CanWrite(_host.ActiveModel, out var writeErr))
            {
                _host.Status(Messages.Format(writeErr));
                return false;
            }

            Stage = "S5";
            EmitPreviewStatus(allModels);
            return true;
        }

        public void EmitPreviewStatus(IReadOnlyList<ModelDescriptor> allModels)
        {
            if (Stage != "S5" || !LockedAxis.HasValue) return;
            var effModels = EffectiveTargetModels(allModels).Where(m => m == _host.ActiveModel || _host.UorMeters(m) <= 0.005 + 1e-12).ToList();
            if (!effModels.Contains(_host.ActiveModel))
            {
                _host.Status(Messages.Format("V-34a"));
                return;
            }
            var activeValid = ValidCandidatesInModel(_host.ActiveModel, LockedAxis.Value).ToList();
            if (activeValid.Count == 0)
            {
                _host.Status(Messages.Format("V-34b"));
                return;
            }

            int modelsWithValid = 0, totalValid = 0, emptyOtherModels = 0;
            foreach (var m in effModels)
            {
                int cnt = ValidCandidatesInModel(m, LockedAxis.Value).Count();
                if (cnt > 0) { modelsWithValid++; totalValid += cnt; }
                else if (m != _host.ActiveModel) emptyOtherModels++;
            }
            if (Mode != ConvertModeKind.BySelection && emptyOtherModels > 0)
                _host.Status(Messages.Format("V-35", new Dictionary<string, object> { ["k"] = emptyOtherModels }));

            _host.Status(Messages.Format("V-04", new Dictionary<string, object>
            {
                ["Model名称"] = _host.ActiveModel,
                ["N"] = modelsWithValid,
                ["M"] = totalValid,
            }));
        }

        public void OnResultParameterChanged()
        {
            if (Stage == "S5")
                Stage = "S4"; // T2-PREV-10：S5 参数变化作废预览返回 S4，保留轴向锁定
        }

        public bool HandleRightReset(IReadOnlyList<ModelDescriptor> allModels)
        {
            switch (Stage)
            {
                case "SEL": return FinishSelection(allModels);
                case "AXIS": Stage = "SEL"; return false;
                case "S4":
                    var axes = DistinctValidAxes(EffectiveTargetModels(allModels));
                    if (axes.Count > 1 && Mode != ConvertModeKind.BySelection)
                    {
                        AxisOptions.Clear();
                        AxisOptions.AddRange(axes);
                        AxisOptionIndex = Math.Max(0, LockedAxis.HasValue ? axes.IndexOf(LockedAxis.Value) : 0);
                        Stage = "AXIS";
                    }
                    else Stage = "SEL";
                    return false;
                case "S5":
                    Stage = "S4";
                    return false;
                default:
                    return false;
            }
        }

        public string CurrentCursorPrompt()
        {
            switch (Stage)
            {
                case "SEL": return Messages.Format(Mode == ConvertModeKind.BySelection ? "V-10a" : "V-10b");
                case "AXIS": return "↑↓/←→ 切换轴向，Enter 或左键确认，右键返回";
                case "S4": return Messages.Format("V-12");
                case "S5": return Mode == ConvertModeKind.BySelection ? "左键确认执行转换，右键返回修改参数" : "左键确认转换，右键返回修改";
                default: return "";
            }
        }

        /// <summary>VIS-07～10 &amp; T2-MODEL-20：更新显示状态后重算候选集合，不因关闭图层移除已有线元。</summary>
        public void RefreshAfterDisplayChange(
            IReadOnlyList<ModelDescriptor> allModels,
            IEnumerable<LineCandidate> latestVisibleSnapshot = null)
        {
            var effSet = new HashSet<string>(EffectiveTargetModels(allModels), StringComparer.Ordinal);
            var removedReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = _candidates.Count - 1; i >= 0; i--)
            {
                var c = _candidates[i];
                if (Mode != ConvertModeKind.BySelection && !effSet.Contains(c.TargetModel))
                {
                    _candidates.RemoveAt(i);
                    continue;
                }
                string why = c.GeometryCorrupt ? "几何不可读取"
                           : c.LayerFrozen ? "图层冻结"
                           : c.RefHiddenOrDetached ? "参考附件关闭或分离"
                           : c.ClippedOut ? "完全被裁剪"
                           : null;
                if (why != null)
                {
                    _candidates.RemoveAt(i);
                    removedReasons[why] = (removedReasons.TryGetValue(why, out var n) ? n : 0) + 1;
                }
                // 注意：c.LayerOff == true 保留在候选集合中（VIS-07/08）！
            }

            if (removedReasons.Count > 0)
            {
                int totalRemoved = removedReasons.Values.Sum();
                string summaryReason = string.Join("、", removedReasons.Keys);
                _host.Status(Messages.Format("V-25", new Dictionary<string, object> { ["K"] = totalRemoved, ["原因"] = summaryReason }));
                foreach (var kv in removedReasons)
                    _host.Message($"[{_host.ActiveModel}] 已移出 {kv.Value} 条候选线元：{kv.Key}");
            }

            // VIS-09 / VIS-10：非手动模式在原范围内补收重新开启/解冻的线元，人工排除优先
            if (Mode != ConvertModeKind.BySelection && latestVisibleSnapshot != null)
            {
                var seen = new HashSet<string>(_candidates.Select(c => c.CandidateKey), StringComparer.Ordinal);
                foreach (var snap in latestVisibleSnapshot)
                {
                    if (snap == null || snap.IsRulerMember || !effSet.Contains(snap.TargetModel)) continue;
                    if (Mode == ConvertModeKind.ByLayer && !string.Equals(snap.LayerName, EffectiveLayer, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Mode == ConvertModeKind.BySelectionLayers && !_selectionModeLayers.Contains(snap.LayerName)) continue;
                    if (!seen.Add(snap.CandidateKey)) continue;
                    EvaluateCandidate(snap);
                    if (MatchesManualExclusion(snap)) snap.ManuallyExcluded = true;
                    _candidates.Add(snap);
                }
            }

            CheckUnlockAxisIfEmpty(EffectiveTargetModels(allModels));
            RefreshGroupBases(EffectiveTargetModels(allModels));
        }

        /// <summary>T2-MODEL-12-A～E：裁剪边界变化后对同源候选段执行容差内唯一端点匹配，无法唯一匹配时保守排除全部同源段并报 V-59a/b。</summary>
        public void ReconcileClippedSegments(
            int targetModelId,
            string targetModelName,
            string attachmentPathKey,
            string attachmentDisplayName,
            long sourceElementId,
            IList<LineCandidate> newClippedSegments,
            double tolMeters = 1e-4)
        {
            _candidates.RemoveAll(c => c.TargetModelId == targetModelId && c.AttachmentPathKey == (attachmentPathKey ?? "") && c.SourceElementId == sourceElementId);
            foreach (var seg in newClippedSegments) EvaluateCandidate(seg);

            var excl = _manualExclusions.Where(m => m.TargetModelId == targetModelId && m.AttachmentPathKey == (attachmentPathKey ?? "") && m.SourceElementId == sourceElementId).ToList();
            if (excl.Count > 0)
            {
                bool ambiguous = false;
                var matchedSegs = new HashSet<LineCandidate>();
                foreach (var rec in excl)
                {
                    var matches = newClippedSegments.Where(s => SameExcludedGeometry(rec, s, tolMeters)).ToList();
                    if (matches.Count != 1 || !matchedSegs.Add(matches[0]))
                    {
                        ambiguous = true;
                        break;
                    }
                }
                if (ambiguous)
                {
                    foreach (var s in newClippedSegments) s.ConservativelyExcluded = true;
                    _host.Status(Messages.Format("V-59a", new Dictionary<string, object> { ["N"] = 1 }));
                    _host.Message(Messages.Format("V-59b", new Dictionary<string, object>
                    {
                        ["Model"] = targetModelName,
                        ["附件名称"] = string.IsNullOrEmpty(attachmentDisplayName) ? "本地" : attachmentDisplayName,
                        ["ElementID"] = sourceElementId,
                    }));
                }
                else
                {
                    foreach (var s in matchedSegs) s.ManuallyExcluded = true;
                }
            }

            _candidates.AddRange(newClippedSegments);
            CheckUnlockAxisIfEmpty();
            RefreshGroupBases(new[] { targetModelName });
        }

        static bool SameSegmentEndpoints(double[] a0, double[] b0, double[] a1, double[] b1, double tol) =>
            (Dist(a0, a1, true) <= tol && Dist(b0, b1, true) <= tol) ||
            (Dist(a0, b1, true) <= tol && Dist(b0, a1, true) <= tol);

        /// <summary>F-07 确定性排序（1e-6 网格量化消除非传递浮点误差，TECH-04）。</summary>
        public static List<LineCandidate> SortByF07(IEnumerable<LineCandidate> list)
        {
            static long Q(double v) => double.IsPositiveInfinity(v) ? long.MaxValue : (long)Math.Round(v * 1e6);
            return list
                .OrderBy(c =>
                {
                    var low = c.RangeLow;
                    return (Q(low[0]), Q(low[1]), Q(low[2]));
                })
                .ThenBy(c => c.IsReference ? 1 : 0)
                .ThenBy(c => c.AttachmentPathKey ?? "", StringComparer.Ordinal)
                .ThenBy(c => c.SourceElementId)
                .ThenBy(c => c.ClipSegmentIndex)
                .ToList();
        }

        /// <summary>
        /// F-04：获取指定目标 Model 当前整组基准坐标（含无效未排除及关闭图层保留线元，不含人工排除与保守排除段）。
        /// 没有直线几何的候选（不支持的图元类型）提供不了端点坐标，不参与计算。
        /// </summary>
        public double? ComputeGroupBase(string model)
        {
            if (!LockedAxis.HasValue) return null;
            int ax = (int)LockedAxis.Value;
            bool useMax = BaseMode == BaseMode.MaxGroup || BaseMode == BaseMode.MaxPerLine;
            double? result = null;
            foreach (var c in GroupBasePool(model))
            {
                double value = LineToRuler.PerLineBase(c.StartPt[ax], c.EndPt[ax], useMax);
                result = result.HasValue ? LineToRuler.PerLineBase(result.Value, value, useMax) : value;
            }
            return result;
        }

        IEnumerable<LineCandidate> GroupBasePool(string model) =>
            _candidates.Where(c => c.TargetModel == model && c.IsActiveCandidate && c.HasEndpoints);

        /// <summary>T2-39 / T2-BASE-04：计算 S4 阶段基准十字（3 号色）的世界坐标点集（重合端点去重）。</summary>
        public List<double[]> GetBaseCrossMarkerPoints(string model, double dedupTol = 1e-5)
        {
            var pts = new List<double[]>();
            if (!LockedAxis.HasValue) return pts;
            int ax = (int)LockedAxis.Value;
            bool useMax = BaseMode == BaseMode.MaxGroup || BaseMode == BaseMode.MaxPerLine;
            bool isGroup = BaseMode == BaseMode.MinGroup || BaseMode == BaseMode.MaxGroup;

            double[] PickEnd(LineCandidate c)
            {
                var a = c.StartPt; var b = c.EndPt;
                return useMax ? (a[ax] >= b[ax] ? a : b) : (a[ax] <= b[ax] ? a : b);
            }

            if (isGroup)
            {
                var gb = ComputeGroupBase(model);
                if (!gb.HasValue) return pts;
                var owners = GroupBasePool(model).Where(c => Math.Abs(PickEnd(c)[ax] - gb.Value) <= 1e-6);
                var owner = SortByF07(owners).FirstOrDefault();
                if (owner != null) pts.Add((double[])PickEnd(owner).Clone());
            }
            else
            {
                var sorted = SortByF07(ValidCandidatesInModel(model, LockedAxis.Value));
                // 仅索引已接受的点。相邻网格仍用原三维距离判定，保留 F-07 首个代表点。
                var cells = sorted.Count >= 128 && dedupTol > 0 && !double.IsInfinity(dedupTol)
                    ? new Dictionary<(long, long, long), List<double[]>>() : null;
                foreach (var c in sorted)
                {
                    var ep = PickEnd(c);
                    if (cells == null)
                    {
                        if (!pts.Any(p => Dist(p, ep, true) <= dedupTol)) pts.Add((double[])ep.Clone());
                        continue;
                    }
                    long x = Cell(ep[0]), y = Cell(ep[1]), z = Cell(ep[2]);
                    if (Nearby(ep, x, y, z)) continue;
                    if (!cells.TryGetValue((x, y, z), out var bucket))
                        cells.Add((x, y, z), bucket = new List<double[]>(1));
                    bucket.Add(ep);
                    pts.Add((double[])ep.Clone());
                }

                long Cell(double coordinate) => (long)Math.Floor(coordinate / (2 * dedupTol));
                bool Nearby(double[] point, long x, long y, long z)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                    for (int dz = -1; dz <= 1; dz++)
                        if (cells.TryGetValue((x + dx, y + dy, z + dz), out var bucket))
                            foreach (var p in bucket)
                                if (Dist(p, point, true) <= dedupTol) return true;
                    return false;
                }
            }
            return pts;
        }

        /// <summary>T2-PREV-06：S5 实际参与图形预览的候选线元（整组模式仅首条 F-07 代表线元，逐线模式为全部有效线元）。</summary>
        public List<LineCandidate> GetPreviewCandidates(string model)
        {
            if (!LockedAxis.HasValue) return new List<LineCandidate>();
            var sorted = SortByF07(ValidCandidatesInModel(model, LockedAxis.Value));
            if (sorted.Count == 0) return sorted;
            bool isGroup = BaseMode == BaseMode.MinGroup || BaseMode == BaseMode.MaxGroup;
            return isGroup ? new List<LineCandidate> { sorted[0] } : sorted;
        }

        /// <summary>
        /// MARK-01 / T2-PREV-06：整组基准模式下不参与图形预览的其余有效线元（F-07 排序，代表线元除外），
        /// S5 在各自将生成标尺的位置显示逻辑中心线；逐线模式全部线元已有完整预览，返回空。
        /// </summary>
        public List<LineCandidate> GetGroupFollowerCandidates(string model)
        {
            bool isGroup = BaseMode == BaseMode.MinGroup || BaseMode == BaseMode.MaxGroup;
            if (!LockedAxis.HasValue || !isGroup) return new List<LineCandidate>();
            return SortByF07(ValidCandidatesInModel(model, LockedAxis.Value)).Skip(1).ToList();
        }

        /// <summary>T2-EXEC-01～09：执行全部生效目标 Model 转换并按源身份依赖矩阵处理原线元。</summary>
        public BatchReport Execute(IReadOnlyList<ModelDescriptor> allModels, Action<string, long> deleteOriginalLocalLine = null)
        {
            var rep = new BatchReport();
            if (Stage != "S5" || !LockedAxis.HasValue || Definition == null) return rep;

            var effModels = EffectiveTargetModels(allModels);
            if (!effModels.Contains(_host.ActiveModel) || !ValidCandidatesInModel(_host.ActiveModel, LockedAxis.Value).Any())
            {
                _host.Status(Messages.Format(!effModels.Contains(_host.ActiveModel) ? "V-34a" : "V-34b"));
                return rep;
            }
            if (!_host.CanWrite(_host.ActiveModel, out var activeWriteErr))
            {
                _host.Status(Messages.Format(activeWriteErr));
                return rep;
            }

            // T2-MODEL-05-E：目标图层关闭时仍允许执行，提示 V-59c
            if (ValidCandidatesInModel(_host.ActiveModel, LockedAxis.Value).Any(c => c.LayerOff))
                _host.Status(Messages.Format("V-59c"));

            Axis axis = LockedAxis.Value;
            int ax = (int)axis;
            bool useMax = BaseMode == BaseMode.MaxGroup || BaseMode == BaseMode.MaxPerLine;
            bool isGroup = BaseMode == BaseMode.MinGroup || BaseMode == BaseMode.MaxGroup;

            var validTargetModels = new List<string>();
            foreach (var m in effModels)
            {
                if (m != _host.ActiveModel && _host.UorMeters(m) > 0.005 + 1e-12)
                {
                    _host.Message(Messages.Format("V-38b", new Dictionary<string, object> { ["Model"] = m }));
                    continue; // T2-SEL-07 R3/R4：Model 级跳过不计入 V-52 对象跳过数
                }
                if (!_host.CanWrite(m, out var mErr))
                {
                    if (m == _host.ActiveModel) { _host.Status(Messages.Format(mErr)); return rep; }
                    _host.Message($"[{m}] 跳过：{Messages.Format(mErr)}");
                    continue;
                }
                validTargetModels.Add(m);
            }

            var planned = new List<(LineCandidate Cand, RulerService.CreateRequest Req)>();
            foreach (var m in validTargetModels)
            {
                var candsInModel = SortByF07(ValidCandidatesInModel(m, axis));
                if (candsInModel.Count == 0)
                {
                    _host.Message(Messages.Format("V-56", new Dictionary<string, object> { ["Model"] = m }));
                    continue;
                }
                double gBase = isGroup ? ComputeGroupBase(m).Value : 0;
                foreach (var c in candsInModel)
                {
                    var (s, e) = LineToRuler.Centerline(c.StartPt, c.EndPt, axis);
                    planned.Add((c, new RulerService.CreateRequest
                    {
                        Model = m,
                        Definition = Definition,
                        Axis = axis,
                        Start = s,
                        End = e,
                        C0 = isGroup ? gBase : LineToRuler.PerLineBase(c.StartPt[ax], c.EndPt[ax], useMax),
                        E0 = BaseElevation,
                        K = VerticalScale,
                        Offset = Offset,
                        Source = SourceTool.Tool2,
                        Mode = BaseMode,
                    }));
                }
            }

            // T2-EXEC-06-C/D：取消勾选保留原始图元且含参考线元时执行前提示一次 V-05
            if (!KeepOriginal && planned.Any(p => p.Cand.IsReference))
            {
                string v05 = Messages.Format("V-05");
                _host.Status(v05);
                _host.Message($"[{_host.ActiveModel}] {v05}");
            }

            _host.Status(Messages.Format("V-50"));
            var seq = _host.LoadSequences();
            var occupiedByModel = new Dictionary<string, ISet<string>>(StringComparer.Ordinal);
            var succeededCandKeys = new HashSet<string>(StringComparer.Ordinal);

            _host.BeginTransaction("线转高程标尺");
            try
            {
                for (int i = 0; i < planned.Count; i++)
                {
                    if (_host.CancelRequested())
                    {
                        _host.Rollback();
                        string v51 = Messages.Format("V-51");
                        _host.Status(v51);
                        Stage = "EXIT";
                        return new BatchReport();
                    }
                    if (planned.Count > 500) _host.Progress(i + 1, planned.Count);

                    var (cand, r) = planned[i];
                    _host.BeginTransaction("single");
                    try
                    {
                        var inst = RulerFactory.Create(r.Definition, r.Axis, r.Start, r.End, r.C0, r.E0, r.K, r.Offset, r.Source, r.Mode, _service.NewGuid());
                        if (!occupiedByModel.TryGetValue(r.Model, out var occ))
                            occupiedByModel[r.Model] = occ = new HashSet<string>(_host.GroupNames(r.Model));
                        string gname = seq.Allocate(r.Model, r.Definition.StyleNo, r.Definition.Name, occ);
                        var warns = new List<string>();
                        _host.CreateRuler(r.Model, inst, RulerFactory.Members(inst), gname, warns);
                        _host.Commit();
                        warns.ForEach(_host.Message);
                        succeededCandKeys.Add(cand.CandidateKey);
                        rep.Add(EditOutcome.Success);
                    }
                    catch (Exception ex)
                    {
                        _host.Rollback();
                        rep.Add(EditOutcome.Failed, $"[{r.Model}] 线元 {cand.SourceElementId} 转换失败：{ex.Message}");
                    }
                }

                // T2-EXEC-06-B～F：在同一个外层撤销单元中处理原线元删除（按源身份归并依赖）
                int degraded = 0;
                if (!KeepOriginal)
                {
                    string SrcKey(LineCandidate x) => !string.IsNullOrEmpty(x.SourceIdentityKey)
                        ? x.SourceIdentityKey
                        : $"{(x.IsReference ? x.AttachmentPathKey : "LOCAL")}|{x.TargetModel}|{x.SourceElementId}";

                    var allBySource = _candidates.GroupBy(SrcKey).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
                    var plannedSources = planned.Select(p => p.Cand).GroupBy(SrcKey);

                    var protectiveByModel = new Dictionary<string, int>(StringComparer.Ordinal);
                    var deleteFailByModel = new Dictionary<string, int>(StringComparer.Ordinal);

                    foreach (var sg in plannedSources)
                    {
                        var sample = sg.First();
                        var allKnownForSource = allBySource.TryGetValue(sg.Key, out var allSegs) ? allSegs : sg.ToList();
                        if (allKnownForSource.Any(x => x.IsReference || x.IsCivil || x.IsClipped)) continue; // 任一同源候选带有保护标记，均保留源元素。
                        bool hasExcludedSibling = allKnownForSource.Any(x => x.ManuallyExcluded || x.ConservativelyExcluded || x.IsClipped);
                        bool allDepsSucceeded = sg.All(x => succeededCandKeys.Contains(x.CandidateKey));

                        if (hasExcludedSibling || !allDepsSucceeded)
                        {
                            degraded++;
                            protectiveByModel[sample.TargetModel] = (protectiveByModel.TryGetValue(sample.TargetModel, out var c1) ? c1 : 0) + 1;
                            continue;
                        }

                        if (sample.IsLocked)
                        {
                            degraded++;
                            deleteFailByModel[sample.TargetModel] = (deleteFailByModel.TryGetValue(sample.TargetModel, out var c2) ? c2 : 0) + 1;
                            continue;
                        }

                        try
                        {
                            if (deleteOriginalLocalLine != null) deleteOriginalLocalLine(sample.TargetModel, sample.SourceElementId);
                            else _host.DeleteElements(sample.TargetModel, new[] { sample.SourceElementId });
                        }
                        catch (Exception ex)
                        {
                            degraded++;
                            deleteFailByModel[sample.TargetModel] = (deleteFailByModel.TryGetValue(sample.TargetModel, out var c3) ? c3 : 0) + 1;
                            rep.Details.Add($"[{sample.TargetModel}] 原线元 {sample.SourceElementId} 保留，删除失败：{ex.Message}");
                        }
                    }

                    foreach (var kv in protectiveByModel)
                        _host.Message(Messages.Format("V-55", new Dictionary<string, object> { ["Model"] = kv.Key, ["n"] = kv.Value, ["原因"] = "同源依赖转换未全部完成或存在已排除分段，保护性保留" }));
                    foreach (var kv in deleteFailByModel)
                        _host.Message(Messages.Format("V-55", new Dictionary<string, object> { ["Model"] = kv.Key, ["n"] = kv.Value, ["原因"] = "原线元已锁定或无法删除" }));
                }
                rep.Degraded = degraded;

                _host.Commit();
                _host.SaveSequences(seq);
            }
            catch
            {
                _host.Rollback();
                throw;
            }

            rep.Details.ForEach(_host.Message);
            _host.Status(Messages.Format("V-52", new Dictionary<string, object>
            {
                ["a"] = rep.Success,
                ["b"] = rep.Failed,
                ["c"] = rep.Skipped,
                ["d"] = rep.Degraded,
            }));

            // T2-EXEC-04：执行完成后清空候选集合、解除轴向锁定、清空本次人工排除记录，保留界面参数回到无线元选择阶段
            _candidates.Clear();
            _manualExclusions.Clear();
            _lastGroupBaseByModel.Clear();
            LockedAxis = null;
            Stage = "SEL";
            return rep;
        }

        void RefreshGroupBases(IEnumerable<string> models)
        {
            if (BaseMode != BaseMode.MinGroup && BaseMode != BaseMode.MaxGroup) return;
            foreach (var m in models)
            {
                var cur = ComputeGroupBase(m);
                if (!cur.HasValue) { _lastGroupBaseByModel.Remove(m); continue; }
                if (_lastGroupBaseByModel.TryGetValue(m, out var prev) && Math.Abs(prev - cur.Value) > 1e-9)
                    _host.Status(Messages.Format("V-02"));
                _lastGroupBaseByModel[m] = cur.Value;
            }
        }

        void CheckUnlockAxisIfEmpty(IEnumerable<string> effModels = null)
        {
            if (!LockedAxis.HasValue) return;
            var models = effModels?.ToList() ?? _candidates.Select(c => c.TargetModel).Distinct().ToList();
            if (!ValidCandidates(models, LockedAxis.Value).Any())
            {
                LockedAxis = null;
                ModelSelection.SetZAxisLock(null, false);
                if (Stage == "S4" || Stage == "S5") Stage = "SEL";
            }
        }

        void RecordManualExclusion(LineCandidate c)
        {
            if (_manualExclusions.Any(m => m.TargetModelId == c.TargetModelId && m.AttachmentPathKey == c.AttachmentPathKey && m.SourceElementId == c.SourceElementId && m.OriginalClipIndex == c.ClipSegmentIndex))
                return;
            _manualExclusions.Add(new ManualExclusionRecord
            {
                TargetModelId = c.TargetModelId,
                TargetModelName = c.TargetModel,
                AttachmentPathKey = c.AttachmentPathKey,
                AttachmentDisplayName = c.AttachmentDisplayName,
                SourceElementId = c.SourceElementId,
                OriginalClipIndex = c.ClipSegmentIndex,
                // 没有直线几何的候选（不支持的图元类型）不记录端点，之后只按来源标识匹配。
                EndA = c.HasEndpoints ? (double[])c.StartPt.Clone() : null,
                EndB = c.HasEndpoints ? (double[])c.EndPt.Clone() : null,
            });
        }

        void RemoveManualExclusion(LineCandidate c)
        {
            _manualExclusions.RemoveAll(m => m.TargetModelId == c.TargetModelId && m.AttachmentPathKey == c.AttachmentPathKey && m.SourceElementId == c.SourceElementId && m.OriginalClipIndex == c.ClipSegmentIndex);
        }

        bool MatchesManualExclusion(LineCandidate c) =>
            _manualExclusions.Any(m => m.TargetModelId == c.TargetModelId && m.AttachmentPathKey == c.AttachmentPathKey && m.SourceElementId == c.SourceElementId
                && SameExcludedGeometry(m, c, 1e-4));

        /// <summary>人工排除记录与候选是否指同一段：双方都有端点时按端点比较；双方都没有直线几何时来源相同即视为同一对象。</summary>
        static bool SameExcludedGeometry(ManualExclusionRecord m, LineCandidate c, double tol)
        {
            bool recorded = m.EndA != null && m.EndB != null;
            if (recorded != c.HasEndpoints) return false;
            return !recorded || SameSegmentEndpoints(m.EndA, m.EndB, c.StartPt, c.EndPt, tol);
        }

        IEnumerable<LineCandidate> ActiveCandidates() => _candidates.Where(c => c.IsActiveCandidate);

        List<Axis> DistinctValidAxes(IEnumerable<string> models = null)
        {
            var mset = models == null ? null : new HashSet<string>(models, StringComparer.Ordinal);
            return ActiveCandidates()
                .Where(c => c.RejectCode == null && (mset == null || mset.Contains(c.TargetModel)))
                .SelectMany(c => c.ValidAxes)
                .Distinct()
                .OrderBy(a => a)
                .ToList();
        }

        public IEnumerable<LineCandidate> ValidCandidatesInModel(string model, Axis? axis) =>
            ActiveCandidates().Where(c => c.TargetModel == model && c.RejectCode == null && (!axis.HasValue || c.ValidAxes.Contains(axis.Value)));

        public IEnumerable<LineCandidate> ValidCandidates(IEnumerable<string> models, Axis axis)
        {
            var set = new HashSet<string>(models, StringComparer.Ordinal);
            return ActiveCandidates().Where(c => set.Contains(c.TargetModel) && c.RejectCode == null && c.ValidAxes.Contains(axis));
        }

        static double Dist(double[] a, double[] b, bool is3D)
        {
            double dx = a[0] - b[0], dy = a[1] - b[1], dz = is3D ? a[2] - b[2] : 0;
            return Math.Sqrt(dx * dx + dy * dy + dz * dz);
        }
    }
}
