using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core.Tools
{
    public enum OrthoElementKind { Line, LineString, ComplexChain }

    /// <summary>Tool 7 输入元素几何快照（Active Model 坐标系，米）。</summary>
    public sealed class OrthoInputItem
    {
        public string Id;
        public long ElementId;
        public OrthoElementKind Kind = OrthoElementKind.Line;
        public bool IsSupportedType = true;
        public bool IsRulerMember;
        public bool IsFailedDiagnosticCell;
        public bool IsReference;
        public bool IsCivil;
        public bool IsLocked;
        public List<List<double[]>> SubElements = new List<List<double[]>>();

        public bool MatchesSource(OrthoInputItem current)
        {
            if (current == null || Id != current.Id || ElementId != current.ElementId ||
                Kind != current.Kind || IsReference != current.IsReference ||
                !current.IsSupportedType || current.IsRulerMember || current.IsFailedDiagnosticCell ||
                SubElements == null || current.SubElements == null || SubElements.Count != current.SubElements.Count)
                return false;
            for (int i = 0; i < SubElements.Count; i++)
            {
                var a = SubElements[i];
                var b = current.SubElements[i];
                if (a == null || b == null || a.Count != b.Count) return false;
                for (int j = 0; j < a.Count; j++)
                {
                    var p = a[j];
                    var q = b[j];
                    if (p == null || q == null || p.Length < 3 || q.Length < 3 ||
                        p[0] != q[0] || p[1] != q[1] || p[2] != q[2]) return false;
                }
            }
            return true;
        }
    }

    /// <summary>13.8 Preview 方向箭头几何：位于结果预览线累计长度 50% 中点，指向生成方向。</summary>
    public sealed class OrthoArrowOverlay
    {
        public string ItemId;
        public double[] MidPoint;      // 世界坐标中点
        public Axis Axis;
        public int Sign;               // +1 / -1
        public double[] UnitDirection; // 指向起点→终点的单位向量
    }

    /// <summary>13.10 失败诊断 Cell 规格（OrthogonalConversion_Failed）。</summary>
    public sealed class FailedCellSpec
    {
        public const string CellName = "OrthogonalConversion_Failed";
        public const string LevelName = "OrthogonalConversion_Failed";
        public const uint ColorIndex = 4;
        public const uint LineWeight = 5;
        public const int LineStyle = 0;
        public const double Transparency = 0.0;

        public double[] Origin;                            // 全部失败几何 Range Center
        public List<OrthoInputItem> FailedInputs = new List<OrthoInputItem>();
    }

    public sealed class OrthoBatchSummary
    {
        public bool GlobalBlocked;
        public string GlobalBlockReason;
        public int InputCount, Succeeded, Failed, Skipped, Degraded;
        public int CountX, CountY, CountZ;
        public bool FailedCellCreated;
        public bool FailedCellCreationError;
        public FailedCellSpec FailedCell;
        public string StatusBarText;
        public string MessageWindowText;
    }

    /// <summary>Tool 7 宿主写操作回调，隔离 Bentley DGN 与自动化单测。</summary>
    public interface IOrthoExecutionHost
    {
        bool IsActiveModel3D { get; }
        bool IsActiveModelWritable { get; }
        double ActiveUorMeters { get; }
        bool TemplateExists(string templatePath);

        void BeginTransaction(string label);
        void Commit();
        void Rollback();

        /// <summary>执行前复核：返回最新快照，若元素已被删除或不可访问返回 null。</summary>
        OrthoInputItem ReReadCurrent(OrthoInputItem snapshotAtSelect);

        /// <summary>写入单个正交化结果图元（保留 Line / LineString / ComplexChain 结构；空模板采用当前活动样式，非空应用模板）。返回是否有非关键显示属性降级。</summary>
        bool WriteOrthoResult(OrthoInputItem src, OrthoResult ortho, string elementTemplate);

        /// <summary>删除 Active Model 非 Civil 原元素；锁定时抛异常或返回 false 计操作降级。</summary>
        bool TryDeleteSourceElement(OrthoInputItem src);

        /// <summary>13.10 创建每批至多 1 个 OrthogonalConversion_Failed 诊断 Cell。</summary>
        bool CreateFailedDiagnosticCell(FailedCellSpec spec);

        void Status(string text);
        void Prompt(string text);
        void Message(string text);
    }

    /// <summary>
    /// Tool 7 线元正交转换完整控制器（第 13 章全部规则：13.2～13.13）。
    /// </summary>
    public sealed class Tool7Controller
    {
        public static readonly Dictionary<string, (string CursorTip, string StatusText)> RejectMessages = new Dictionary<string, (string, string)>
        {
            ["V-21-1"] = ("不支持的元素类型", "请选择直线、共线线串或共线复杂链。"),
            ["V-21-2"] = ("非共线线元", "内部顶点至首尾基准线的垂距超过 5 mm。"),
            ["V-21-3"] = ("存在极短子段", "Line、Segment 或最小 Line 子图元长度必须大于 T_base。"),
            ["V-21-4"] = ("复杂链存在断口", "Complex Chain 相邻子图元端点 Gap 超过 T_base。"),
            ["V-21-5"] = ("线元存在折返", "子段沿整体方向的投影长度必须大于 T_base。"),
        };

        readonly IOrthoExecutionHost _host;
        readonly List<OrthoInputItem> _selected = new List<OrthoInputItem>();
        readonly HashSet<string> _selectedIds = new HashSet<string>(StringComparer.Ordinal);

        public string AxisMode { get; private set; } = FirstUseDefaults.Tool7Axis; // 自动 / X / Y / Z
        public Anchor AnchorMode { get; set; } = Anchor.Start;
        public bool SwitchDirection { get; set; }
        public bool KeepOriginal { get; set; } = true;
        public string ElementTemplate { get; set; } = FirstUseDefaults.ElementTemplate; // 默认空 = 当前活动样式

        public string Stage { get; private set; } = "S1"; // S1 Locate, S2 Preview, EXIT
        public IReadOnlyList<OrthoInputItem> Selected => _selected;

        public Tool7Controller(IOrthoExecutionHost host)
        {
            _host = host ?? throw new ArgumentNullException(nameof(host));
        }

        public string[] AvailableAxisOptions => _host.IsActiveModel3D
            ? new[] { "自动", "X", "Y", "Z" }
            : new[] { "自动", "X", "Y" };

        public void SetAxisMode(string axisMode)
        {
            string m = string.IsNullOrEmpty(axisMode) ? "自动" : axisMode;
            if (!_host.IsActiveModel3D && m == "Z") m = "自动";
            AxisMode = m;
        }

        public void Start(IEnumerable<OrthoInputItem> preselection = null)
        {
            _selected.Clear();
            _selectedIds.Clear();
            SetAxisMode(AxisMode);
            Stage = "S1";
            if (preselection != null)
            {
                foreach (var it in preselection)
                    TryAcceptCandidate(it, silentReject: true);
            }
            _host.Status("请选择直线、共线线串或共线复杂链。");
            _host.Prompt(SelectionPrompt);
        }

        public double CurrentTBase => Math.Max(_host.ActiveUorMeters, 0.001);

        public (bool Accepted, string ErrorCode) ValidateCandidate(OrthoInputItem item)
        {
            if (item == null || item.IsRulerMember || item.IsFailedDiagnosticCell || !item.IsSupportedType
                || item.SubElements == null || item.SubElements.Count == 0)
                return (false, "V-21-1");

            Axis? fixedAxis = AxisMode == "自动" ? (Axis?)null : (Axis)Enum.Parse(typeof(Axis), AxisMode);
            var res = OrthoConverter.Convert(
                item.SubElements.Cast<IList<double[]>>().ToList(),
                fixedAxis, AnchorMode, SwitchDirection, _host.IsActiveModel3D, CurrentTBase);
            return res.Error == null ? (true, null) : (false, res.Error);
        }

        public bool TryAcceptCandidate(OrthoInputItem item, bool silentReject = false)
        {
            var (ok, err) = ValidateCandidate(item);
            if (!ok)
            {
                if (!silentReject && RejectMessages.TryGetValue(err, out var msg))
                {
                    _host.Prompt(msg.CursorTip);
                    _host.Status(msg.StatusText);
                }
                return false;
            }
            if (!_selectedIds.Add(item.Id))
            {
                if (!silentReject) _host.Prompt($"已选择该线元，当前共 {_selected.Count} 个");
                return false;
            }
            _selected.Add(item);
            if (!silentReject)
            {
                _host.Prompt(SelectionPrompt);
                _host.Status($"已加入 1 个线元（当前共 {_selected.Count} 个）");
                _host.Message($"Locate 接受 1 个合法线元；当前共 {_selected.Count} 个。");
            }
            return true;
        }

        /// <summary>S1 手动点选：未选中的合法线元加入选择，已选中的线元移出选择。</summary>
        public bool ToggleCandidate(OrthoInputItem item)
        {
            if (item != null && _selectedIds.Remove(item.Id))
            {
                _selected.RemoveAll(x => x.Id == item.Id);
                _host.Prompt(SelectionPrompt);
                _host.Status($"已移除 1 个线元（当前共 {_selected.Count} 个）");
                return false;
            }
            return TryAcceptCandidate(item);
        }

        public (int Accepted, int Ignored) BoxSelect(IEnumerable<OrthoInputItem> items)
        {
            int acc = 0, ign = 0, total = 0;
            foreach (var it in items ?? Enumerable.Empty<OrthoInputItem>())
            {
                total++;
                if (TryAcceptCandidate(it, silentReject: true)) acc++;
                else ign++;
            }
            _host.Prompt(SelectionPrompt);
            _host.Status($"框选 {total} 个对象：接受 {acc} 个，忽略 {ign} 个。");
            _host.Message($"框选 {total} 个对象：接受 {acc} 个，忽略 {ign} 个。");
            return (acc, ign);
        }

        /// <summary>13.4.2 Reset 层级规则：S1 有选择进入 S2 Preview，无选择退出工具；S2 返回 S1 保留选择与参数。</summary>
        public bool HandleReset()
        {
            if (Stage == "S1")
            {
                if (_selected.Count == 0) { Stage = "EXIT"; return true; }
                Stage = "S2";
                _host.Prompt("左键确认，右键返回");
                _host.Status($"正在预览 {_selected.Count} 个结果；调整参数后确认。");
                CheckCoincidentWarning();
                return false;
            }
            if (Stage == "S2")
            {
                Stage = "S1";
                _host.Prompt(SelectionPrompt);
                _host.Status("请选择直线、共线线串或共线复杂链。");
                return false;
            }
            return false;
        }

        public string CurrentCursorPrompt() => Stage == "S2" ? "左键确认，右键返回" : SelectionPrompt;

        public string SelectionPrompt => "左键添加或移除线元，右键选择完成";

        public void OnUndoRedoDetectedInPreview()
        {
            if (Stage != "S2") return;
            _host.Prompt("预览已失效");
            _host.Status("检测到 Undo/Redo，正在重新验证选择并生成 Preview。");
            var keep = new List<OrthoInputItem>();
            foreach (var s in _selected)
            {
                var fresh = _host.ReReadCurrent(s);
                if (fresh != null && ValidateCandidate(fresh).Accepted) keep.Add(fresh);
            }
            _selected.Clear();
            _selected.AddRange(keep);
            _selectedIds.Clear();
            foreach (var item in keep) _selectedIds.Add(item.Id);
            if (_selected.Count == 0) Stage = "S1";
        }

        /// <summary>13.8 生成 Preview 图形及中点空心绿色方向箭头（仅对合法结果生成）。</summary>
        public List<(OrthoInputItem Source, OrthoResult Result, OrthoArrowOverlay Arrow)> BuildPreview()
        {
            var list = new List<(OrthoInputItem, OrthoResult, OrthoArrowOverlay)>();
            if (Stage != "S2") return list;
            Axis? fixedAxis = AxisMode == "自动" ? (Axis?)null : (Axis)Enum.Parse(typeof(Axis), AxisMode);

            foreach (var item in _selected)
            {
                var r = OrthoConverter.Convert(
                    item.SubElements.Cast<IList<double[]>>().ToList(),
                    fixedAxis, AnchorMode, SwitchDirection, _host.IsActiveModel3D, CurrentTBase);
                if (r.Error != null) continue;

                var start = r.SubElements.First().First();
                var dir = new double[3];
                dir[(int)r.Axis] = r.Sign;
                var mid = new[]
                {
                    start[0] + dir[0] * (r.Length * 0.5),
                    start[1] + dir[1] * (r.Length * 0.5),
                    start[2] + dir[2] * (r.Length * 0.5),
                };
                var arrow = new OrthoArrowOverlay
                {
                    ItemId = item.Id,
                    MidPoint = mid,
                    Axis = r.Axis,
                    Sign = r.Sign,
                    UnitDirection = dir,
                };
                list.Add((item, r, arrow));
            }
            return list;
        }

        void CheckCoincidentWarning()
        {
            foreach (var (src, res, _) in BuildPreview())
            {
                if (src.SubElements.Count == res.SubElements.Count)
                {
                    bool same = true;
                    for (int i = 0; i < src.SubElements.Count && same; i++)
                    {
                        if (src.SubElements[i].Count != res.SubElements[i].Count) { same = false; break; }
                        for (int j = 0; j < src.SubElements[i].Count; j++)
                            if (Dist3(src.SubElements[i][j], res.SubElements[i][j]) > 1e-6) { same = false; break; }
                    }
                    if (same)
                    {
                        _host.Status("预览中存在与源几何完全重合的结果，仍可确认执行。");
                        return;
                    }
                }
            }
        }

        /// <summary>13.8～13.12：在单个 Undo 事务中执行正交转换、原元素处理、失败诊断 Cell 创建与批次摘要输出。</summary>
        public OrthoBatchSummary Execute()
        {
            var summary = new OrthoBatchSummary { InputCount = _selected.Count };

            // 13.9 全局阻断检查（不写模型、不建失败 Cell，保留选择与参数）
            if (!_host.IsActiveModelWritable)
            {
                summary.GlobalBlocked = true;
                summary.GlobalBlockReason = "当前 Active Model 不可写，无法执行正交转换。";
                _host.Prompt("当前模型不可写");
                _host.Status(summary.GlobalBlockReason);
                return summary;
            }
            if (_host.ActiveUorMeters > 0.005 + 1e-12)
            {
                summary.GlobalBlocked = true;
                summary.GlobalBlockReason = "模型几何分辨率容差超过 5 mm，无法满足转换精度要求。";
                _host.Prompt("模型精度不足");
                _host.Status(summary.GlobalBlockReason);
                return summary;
            }
            if (!string.IsNullOrEmpty(ElementTemplate) && !_host.TemplateExists(ElementTemplate))
            {
                summary.GlobalBlocked = true;
                summary.GlobalBlockReason = $"所选 Element Template 已失效，请重新选择：{ElementTemplate}";
                _host.Prompt("元素模板不可用");
                _host.Status(summary.GlobalBlockReason);
                return summary;
            }

            Axis? fixedAxis = AxisMode == "自动" ? (Axis?)null : (Axis)Enum.Parse(typeof(Axis), AxisMode);
            var failedItems = new List<OrthoInputItem>();
            var reasons = new List<string>();

            _host.BeginTransaction("线元正交转换");
            try
            {
                foreach (var snap in _selected)
                {
                    // 执行前复核（失效或源几何已变化 → 计跳过，不入失败 Cell）
                    OrthoInputItem fresh;
                    try { fresh = _host.ReReadCurrent(snap); }
                    catch (Host.HostException ex)
                    {
                        summary.Skipped++;
                        reasons.Add($"元素 {snap.ElementId}：复核失败，已跳过（{ex.Message}）。");
                        continue;
                    }
                    if (fresh == null)
                    {
                        summary.Skipped++;
                        reasons.Add($"元素 {snap.ElementId}：元素已删除或不可访问，本次已跳过。");
                        continue;
                    }
                    if (!snap.MatchesSource(fresh))
                    {
                        summary.Skipped++;
                        reasons.Add($"元素 {snap.ElementId}：Preview 后源身份、几何或资格发生变化，本次已跳过。");
                        continue;
                    }

                    var conv = OrthoConverter.Convert(
                        fresh.SubElements.Cast<IList<double[]>>().ToList(),
                        fixedAxis, AnchorMode, SwitchDirection, _host.IsActiveModel3D, CurrentTBase);
                    if (conv.Error != null)
                    {
                        summary.Skipped++;
                        reasons.Add($"元素 {snap.ElementId}：复核容差不满足（{conv.Error}），本次已跳过。");
                        continue;
                    }

                    // 结构保持校验（ComplexChain 子段数、LineString 顶点数严格一致；切换方向时子段顺序反转）
                    if (conv.SubElements.Count != fresh.SubElements.Count ||
                        Enumerable.Range(0, conv.SubElements.Count).Any(i =>
                        {
                            int srcIdx = SwitchDirection ? fresh.SubElements.Count - 1 - i : i;
                            return conv.SubElements[i].Count != fresh.SubElements[srcIdx].Count;
                        }))
                    {
                        summary.Failed++;
                        failedItems.Add(fresh);
                        reasons.Add($"元素 {snap.ElementId}：无法保持 Complex Chain 原结构，该元素转换失败。");
                        continue;
                    }

                    bool attrDegraded;
                    _host.BeginTransaction("写入正交结果");
                    try
                    {
                        attrDegraded = _host.WriteOrthoResult(fresh, conv, ElementTemplate);
                        _host.Commit();
                    }
                    catch (Exception ex)
                    {
                        _host.Rollback();
                        summary.Failed++;
                        failedItems.Add(fresh);
                        reasons.Add($"元素 {snap.ElementId}：结果元素创建失败（{ex.Message}），原元素已保留。");
                        continue;
                    }

                    summary.Succeeded++;
                    if (conv.Axis == Axis.X) summary.CountX++;
                    else if (conv.Axis == Axis.Y) summary.CountY++;
                    else summary.CountZ++;

                    bool opDegraded = false;
                    // 13.7 原元素处理矩阵：仅 Active Model 非 Civil 原元素在未勾选保留时删除；Civil / Reference 永不删除
                    if (!KeepOriginal && !fresh.IsReference && !fresh.IsCivil)
                    {
                        if (fresh.IsLocked)
                        {
                            opDegraded = true;
                            reasons.Add($"元素 {snap.ElementId}：锁定原元素无法删除；结果创建成功，记为操作降级。");
                        }
                        else if (!TrySavedOperation("删除正交源元素", () => _host.TryDeleteSourceElement(fresh), out var error))
                        {
                            opDegraded = true;
                            reasons.Add($"元素 {snap.ElementId}：源元素删除失败（{error}），保留原元素和结果，记为操作降级。");
                        }
                    }
                    if (attrDegraded)
                        reasons.Add($"元素 {snap.ElementId}：非关键显示属性无法继承；结果已保留。");
                    if (attrDegraded || opDegraded)
                        summary.Degraded++; // 13.9：同一元素多个降级原因只计一次降级元素数
                }

                // 13.10 每批最多生成 1 个 OrthogonalConversion_Failed 诊断 Cell
                if (failedItems.Count > 0)
                {
                    var allPts = failedItems.SelectMany(f => f.SubElements.SelectMany(s => s)).ToList();
                    var low = new[] { allPts.Min(p => p[0]), allPts.Min(p => p[1]), allPts.Min(p => p[2]) };
                    var high = new[] { allPts.Max(p => p[0]), allPts.Max(p => p[1]), allPts.Max(p => p[2]) };
                    var spec = new FailedCellSpec
                    {
                        Origin = new[] { (low[0] + high[0]) * 0.5, (low[1] + high[1]) * 0.5, (low[2] + high[2]) * 0.5 },
                        FailedInputs = failedItems,
                    };
                    summary.FailedCell = spec;
                    summary.FailedCellCreated = TrySavedOperation("创建正交失败诊断 Cell",
                        () => _host.CreateFailedDiagnosticCell(spec), out var cellError);
                    summary.FailedCellCreationError = !summary.FailedCellCreated;
                    if (summary.FailedCellCreationError)
                        reasons.Add($"正常结果已保留；未能创建失败诊断 Cell（{cellError}）。");
                }

                _host.Commit();
            }
            catch
            {
                _host.Rollback();
                throw;
            }

            summary.StatusBarText = $"已处理 {summary.InputCount}：成功 {summary.Succeeded}，失败 {summary.Failed}，跳过 {summary.Skipped}。";
            string axisSummary = AxisMode == "自动"
                ? $"自动（X {summary.CountX} 条 / Y {summary.CountY} 条 / Z {summary.CountZ} 条）"
                : AxisMode;
            string anchorSummary = AnchorMode == Anchor.Start ? "线元起点" : AnchorMode == Anchor.End ? "线元终点" : "线元中点";
            string tplSummary = string.IsNullOrEmpty(ElementTemplate) ? TemplateCatalog.ActiveStyleText : ElementTemplate;
            string cellStatus = failedItems.Count == 0 ? "未创建失败诊断 Cell"
                              : summary.FailedCellCreated ? "已创建失败诊断 Cell（OrthogonalConversion_Failed）"
                              : "未能创建失败诊断 Cell（正常结果已保留）";

            var lines = new List<string>
            {
                $"线元正交转换完成：本轮输入 {summary.InputCount}，成功 {summary.Succeeded}，失败 {summary.Failed}，跳过 {summary.Skipped}；其中 {summary.Degraded} 个结果存在降级。{cellStatus}。",
                $"批次参数：旋转方向={axisSummary}，对齐方式={anchorSummary}，切换方向={(SwitchDirection ? "是" : "否")}，保留原始元素={(KeepOriginal ? "是" : "否")}，元素模板={tplSummary}",
            };
            lines.AddRange(reasons);
            summary.MessageWindowText = string.Join(Environment.NewLine, lines);

            _host.Prompt($"成功 {summary.Succeeded} / 失败 {summary.Failed}");
            _host.Status(summary.StatusBarText);
            _host.Message(summary.MessageWindowText);

            // 13.8：执行完成后清空本轮选择，保留参数，自动返回 S1 Locate
            _selected.Clear();
            _selectedIds.Clear();
            Stage = "S1";
            return summary;
        }

        bool TrySavedOperation(string label, Func<bool> operation, out string error)
        {
            _host.BeginTransaction(label);
            try
            {
                if (operation())
                {
                    _host.Commit();
                    error = null;
                    return true;
                }
                error = "宿主返回失败";
            }
            catch (Exception ex) { error = ex.Message; }
            _host.Rollback();
            return false;
        }

        static double Dist3(double[] a, double[] b) =>
            Math.Sqrt(Math.Pow(a[0] - b[0], 2) + Math.Pow(a[1] - b[1], 2) + Math.Pow(a[2] - b[2], 2));
    }
}
