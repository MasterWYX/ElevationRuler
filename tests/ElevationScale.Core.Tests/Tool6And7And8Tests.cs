using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;
using Xunit;

public class Tool6And7And8Tests
{
    static RulerDefinition Def1() => new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" };

    static List<ModelDescriptor> Models() => new List<ModelDescriptor>
    {
        new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true },
        new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Model2", Kind = DgnModelKind.Design, Is3D = true },
    };

    [Fact]
    public void TC_INC_02_And_VIS_01_To_06_UniformMoveF28_CopyAdoptionB03A_AndMultiViewportVisibility()
    {
        var h = new FakeHost();
        var svc = new RulerService(h);
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 5, 0 }, C0 = 0, E0 = 100, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var orig = h.EnumerateRulers("Default").Single().Instance;

        // 1) F-28 整组刚体平移 (+2, +3, 0) → Start/End 平移，C0 += 3，E0 保持 100 不变
        var moved = orig.Clone();
        Assert.Equal(true, NativeTransformReconciler.TryApplyUniformTranslation(moved, new[] { new[] { 2.0, 3.0, 0 }, new[] { 2.0, 3.0, 0 } }));
        Assert.Equal(new[] { 2.0, 3.0, 0 }, moved.Start);
        Assert.Equal(new[] { 2.0, 8.0, 0 }, moved.End);
        Assert.Equal(3.0, moved.C0, 9);
        Assert.Equal(100.0, moved.E0, 9);

        // 非一致位移（单成员被拖动）→ 返回 false，不盲目猜测
        Assert.Equal(false, NativeTransformReconciler.TryApplyUniformTranslation(orig.Clone(), new[] { new[] { 2.0, 0, 0 }, new[] { 0.0, 5.0, 0 } }));

        // 2) B-03-A 原生复制：角色一一对应且成员 ID 与原件完全不重叠 → 分配新 InstanceID 与 AA01 新名称
        long baseId = 9000;
        var copyMembers = orig.Members.Select(m => new MemberRecord(baseId++, m.Role)).ToList();
        var origIds = new HashSet<long>(orig.Members.Select(m => m.ElementId));
        var seq = new SequenceRegistry();
        seq.Allocate("Default", 1, "1m", new HashSet<string>()); // AA00 已被原件占用
        var occupied = new HashSet<string> { "T1_1m_AA00" };

        var adopted = NativeTransformReconciler.TryAdoptCopiedInstance(orig, copyMembers, origIds, "Default", seq, occupied, () => "77777777-0000-0000-0000-000000000777");
        Assert.NotNull(adopted);
        Assert.Equal("77777777-0000-0000-0000-000000000777", adopted.InstanceId);
        Assert.Equal("T1_1m_AA01", adopted.GroupName);
        Assert.True(Completeness.RolesMatch(adopted));

        // 3) VIS-01～06 多视口与空组可见性判定
        var completeAssess = h.EnumerateRulers("Default").Single().Assessment;
        // 未打开任何对应视口 → 不可见（VIS-04）
        Assert.False(RulerVisibilityEvaluator.IsVisible(completeAssess, Array.Empty<ViewportMemberVisibility>()));
        // 两个已打开视口，一个全关闭、一个存在可显示成员 → 计为可见（VIS-05）
        Assert.True(RulerVisibilityEvaluator.IsVisible(completeAssess, new[]
        {
            new ViewportMemberVisibility { HasAnyDisplayableMember = false },
            new ViewportMemberVisibility { HasAnyDisplayableMember = true },
        }));
        // I-4 空组 → 即使视口已打开也计为不可见（VIS-06）
        var emptyGroupAssess = new Assessment { Status = RulerStatus.Incomplete, Flags = IncFlags.I4_EmptyGroup };
        Assert.False(RulerVisibilityEvaluator.IsVisible(emptyGroupAssess, new[] { new ViewportMemberVisibility { HasAnyDisplayableMember = true } }));
    }

    // MARK-01：删除 / 打散的范围带入标尺；结构不完整标尺是否计入随“包含不完整标尺”而定
    [Fact]
    public void MARK_01_T6_ScopeMarks_FollowExecutionSet()
    {
        var h = new FakeHost();
        var svc = new RulerService(h);
        var other = new RulerDefinition { DefinitionId = "20000000-0000-0000-0000-000000000002", StyleNo = 2, Name = "2m" };
        RulerService.CreateRequest Req(RulerDefinition def, double x) => new RulerService.CreateRequest
        {
            Model = "Default", Definition = def, Axis = Axis.Y, Start = new[] { x, 0, 0 }, End = new[] { x, 4, 0 },
            C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw,
        };
        svc.Create(new[] { Req(Def1(), 1), Req(Def1(), 5), Req(Def1(), 9), Req(other, 13) }, out _);

        // x = 9 的标尺混入外部图元，成为结构不完整标尺
        var broken = h.GroupsIn("Default").Values.Single(g => g.Inst.Start[0] == 9);
        broken.Members.Add(88888);

        var models = Models();
        var t6 = new Tool6And8Controller(isDelete: true, h, svc) { Scope = RangeScopeKind.SelectionStyle, IncludeIncomplete = false };
        t6.ModelSelection.Initialize(models, "Default");
        t6.Start(models);
        var picked = h.EnumerateRulers("Default").Single(r => r.Instance.Start[0] == 1);
        t6.SelectedRulers.Add(picked);

        var marked = RulerMarks.ScopeIncluded(t6.ExecutionCandidates(models), null, "Default", out _);
        Assert.Equal(new[] { 1.0, 5.0 }, marked.Select(r => r.Instance.Start[0]).OrderBy(x => x).ToArray());

        t6.IncludeIncomplete = true;
        marked = RulerMarks.ScopeIncluded(t6.ExecutionCandidates(models), null, "Default", out _);
        Assert.Equal(new[] { 1.0, 5.0, 9.0 }, marked.Select(r => r.Instance.Start[0]).OrderBy(x => x).ToArray());

        t6.Scope = RangeScopeKind.Selection;
        Assert.Single(RulerMarks.ScopeIncluded(t6.ExecutionCandidates(models), null, "Default", out _));
    }

    [Fact]
    public void TC_T6_03_09_18_20_And_T8_02_SafeIntersection_CenterlineOmission_IncompleteOnlyFlow_AndExplodeOddHidden()
    {
        var h = new FakeHost();
        var svc = new RulerService(h);
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 1.0, 0, 0 }, End = new[] { 1.0, 4, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 5.0, 0, 0 }, End = new[] { 5.0, 4, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var groups = h.GroupsIn("Default").Values.ToList();
        // 对第 1 条混入外部图元 88888（I-3）并使 1 个原成员退出组（I-7）
        long exitedMemberId = groups[0].Inst.Members[0].ElementId;
        groups[0].Members.Remove(exitedMemberId);
        groups[0].Members.Add(88888);

        // 对第 2 条开启仅标注奇数高程，供 Tool 8 打散验证 T8-06（仅删除奇数隐藏标注，保留其余成员为普通图元）
        var rSecond = h.EnumerateRulers("Default").Single(r => r.Instance.InstanceId == groups[1].Inst.InstanceId);
        svc.ToggleOdd(new[] { rSecond }, out int oddOn, out _);
        Assert.Equal(1, oddOn);

        // Tool 6 删除第 1 条（不勾选保留中心线 → 状态栏省略“保留中心线 e 条”；已退出成员 exitedMemberId 不被误删）
        var t6 = new Tool6And8Controller(isDelete: true, h, svc) { KeepCenterline = false, IncludeIncomplete = true };
        Assert.True(t6.ShowsCenterlineOptions);
        Assert.False(t6.CenterlineTemplateEnabled);
        var rFirst = h.EnumerateRulers("Default").Single(r => r.Instance.InstanceId == groups[0].Inst.InstanceId);
        t6.SelectedRulers.Add(rFirst);
        Assert.True(t6.RequestOpenConfirmDialog(Models(), out _));
        t6.ConfirmAndExecute(Models());
        Assert.DoesNotContain("保留中心线", h.StatusLog.Last());
        Assert.Empty(h.Lines);

        // Tool 8 打散第 2 条：无中心线字段，删除奇数隐藏标注，其余成员全部保留，组移除
        var t8 = new Tool6And8Controller(isDelete: false, h, svc) { Scope = RangeScopeKind.AllRulers };
        Assert.False(t8.ShowsCenterlineOptions);
        t8.ModelSelection.Initialize(Models(), "Default");
        t8.Start(Models());
        Assert.Equal("RANGE", t8.Stage); // FLOW-ALL-09：启动不直弹确认框，先显示 V-146
        Assert.Contains(h.StatusLog, s => s.StartsWith("将打散 1 个 Model 中的 1 条高程标尺"));

        int hiddenCount = h.EnumerateRulers("Default").Single().OddHiddenLabels.Count;
        int elemsBeforeExplode = h.ElementCount;
        Assert.True(t8.RequestOpenConfirmDialog(Models(), out _));
        t8.ConfirmAndExecute(Models());
        Assert.Empty(h.GroupsIn("Default"));
        Assert.Equal(elemsBeforeExplode - hiddenCount, h.ElementCount); // T8-06：仅奇数隐藏标注被删除
    }

    sealed class FakeOrthoHost : IOrthoExecutionHost
    {
        public bool IsActiveModel3D { get; set; } = true;
        public bool IsActiveModelWritable { get; set; } = true;
        public double ActiveUorMeters { get; set; } = 1e-4;
        public HashSet<string> ValidTemplates = new HashSet<string>(StringComparer.Ordinal) { "TC_Water" };
        public Dictionary<string, OrthoInputItem> LiveItems = new Dictionary<string, OrthoInputItem>(StringComparer.Ordinal);
        public HashSet<string> FailWriteIds = new HashSet<string>(StringComparer.Ordinal);
        public List<(OrthoInputItem Src, OrthoResult Res, string Tpl)> Written = new List<(OrthoInputItem, OrthoResult, string)>();
        public HashSet<string> DeletedIds = new HashSet<string>(StringComparer.Ordinal);
        public List<FailedCellSpec> CreatedCells = new List<FailedCellSpec>();
        public List<string> Statuses = new List<string>(), Prompts = new List<string>(), Messages = new List<string>();
        readonly Stack<(int Written, int Cells, HashSet<string> Deleted)> _marks =
            new Stack<(int, int, HashSet<string>)>();
        public int TxDepth => _marks.Count;
        public bool FailCell, FailDelete;

        public bool TemplateExists(string path) => ValidTemplates.Contains(path);
        public void BeginTransaction(string label) => _marks.Push((Written.Count, CreatedCells.Count, new HashSet<string>(DeletedIds)));
        public void Commit() => _marks.Pop();
        public void Rollback()
        {
            var mark = _marks.Pop();
            Written.RemoveRange(mark.Written, Written.Count - mark.Written);
            CreatedCells.RemoveRange(mark.Cells, CreatedCells.Count - mark.Cells);
            DeletedIds = mark.Deleted;
        }
        public OrthoInputItem ReReadCurrent(OrthoInputItem s) => LiveItems.TryGetValue(s.Id, out var cur) ? cur : null;
        public bool WriteOrthoResult(OrthoInputItem src, OrthoResult ortho, string tpl)
        {
            Written.Add((src, ortho, tpl));
            if (FailWriteIds.Contains(src.Id)) throw new InvalidOperationException("模拟部分写入后失败");
            return false;
        }
        public bool TryDeleteSourceElement(OrthoInputItem src)
        {
            DeletedIds.Add(src.Id);
            if (FailDelete) throw new InvalidOperationException("源删除故障");
            return true;
        }
        public bool CreateFailedDiagnosticCell(FailedCellSpec spec) { CreatedCells.Add(spec); return !FailCell; }
        public void Status(string t) => Statuses.Add(t);
        public void Prompt(string t) => Prompts.Add(t);
        public void Message(string t) => Messages.Add(t);
    }

    static OrthoInputItem Line(long id) => new OrthoInputItem
    {
        Id = id.ToString(), ElementId = id,
        SubElements = new List<List<double[]>> { new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 2.0, 0, 0 } } },
    };

    [Fact]
    public void TC_T7_07_ChangedInputsAreSkippedAndDuplicateSelectionIsNotCounted()
    {
        var host = new FakeOrthoHost();
        var tool = new Tool7Controller(host) { KeepOriginal = false };
        tool.Start();
        var items = Enumerable.Range(1, 6).Select(i => Line(i)).ToArray();
        Assert.Equal((6, 6), tool.BoxSelect(items.Concat(items)));
        tool.HandleReset();
        foreach (var item in items) host.LiveItems[item.Id] = Line(item.ElementId);
        host.LiveItems["1"].SubElements[0][1][0] += 0.0000001;
        host.LiveItems["2"].IsRulerMember = true;
        host.LiveItems["3"].IsFailedDiagnosticCell = true;
        host.LiveItems["4"].Kind = OrthoElementKind.LineString;
        host.LiveItems["5"].IsReference = true;
        host.LiveItems["6"].IsSupportedType = false;
        var result = tool.Execute();
        Assert.Equal(6, result.Skipped);
        Assert.Empty(host.Written);
        Assert.Empty(host.CreatedCells);
        Assert.Empty(host.DeletedIds);
        Assert.Equal(0, host.TxDepth);
        Assert.True(tool.TryAcceptCandidate(items[0]));
    }

    [Fact]
    public void TC_T7_07_FailedOperationsRestoreOnlyTheirOwnChanges()
    {
        var host = new FakeOrthoHost { FailCell = true, FailDelete = true };
        var tool = new Tool7Controller(host) { KeepOriginal = false };
        host.LiveItems["1"] = Line(1);
        host.LiveItems["2"] = Line(2);
        host.FailWriteIds.Add("1");
        tool.Start(host.LiveItems.Values);
        tool.HandleReset();
        var result = tool.Execute();
        Assert.Equal(1, result.Succeeded);
        Assert.Equal(1, result.Failed);
        Assert.Equal(1, result.Degraded);
        Assert.True(result.FailedCellCreationError);
        Assert.Equal("2", Assert.Single(host.Written).Src.Id);
        Assert.Empty(host.CreatedCells);
        Assert.Empty(host.DeletedIds);
        Assert.Equal(0, host.TxDepth);
        Assert.Contains("源删除故障", result.MessageWindowText);
    }

    [Fact]
    public void TC_T7_01_To_13_AutoAxisR01R02_DirectionArrow_GlobalBlock_SkipVsFailedCell_AndBatchSummary()
    {
        var host = new FakeOrthoHost();
        var t7 = new Tool7Controller(host) { KeepOriginal = false };
        Assert.Equal("", t7.ElementTemplate); // TPL-01：首次打开为空
        Assert.Equal("自动", t7.AxisMode);
        Assert.False(t7.SwitchDirection);

        // 构造 5 个测试线元：
        // 1) 朝 -X 的斜线 → 自动模式保持 -X 方向（R-02）
        var iNegX = new OrthoInputItem { Id = "1", ElementId = 101, SubElements = new List<List<double[]>> { new List<double[]> { new[] { 10.0, 0, 0 }, new[] { 2.0, 1.0, 0 } } } };
        // 2) 投影 (5, 5.0008, 5.0016) → 与最大值 5.0016 差 ≤1mm 的候选轴为 {Y, Z} → 取 Z（TC-T7-12 R-01）
        var iTieYZ = new OrthoInputItem { Id = "2", ElementId = 102, IsCivil = true, SubElements = new List<List<double[]>> { new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 5.0, 5.0008, 5.0016 } } } };
        // 3) 锁定原元素 → 创建成功但无法删除计操作降级（TC-T7-06）
        var iLocked = new OrthoInputItem { Id = "3", ElementId = 103, IsLocked = true, SubElements = new List<List<double[]>> { new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 0.0, 6.0, 0 } } } };
        // 4) Preview 后被删除 → 执行前复核计跳过，不进失败 Cell（TC-T7-07）
        var iDeletedLater = new OrthoInputItem { Id = "4", ElementId = 104, SubElements = new List<List<double[]>> { new List<double[]> { new[] { 0.0, 0, 0 }, new[] { 0.0, 4.0, 0 } } } };
        // 5) 写入失败 → 单元素失败并写入唯一 OrthogonalConversion_Failed 诊断 Cell（TC-T7-07）
        var iWriteFail = new OrthoInputItem { Id = "5", ElementId = 105, SubElements = new List<List<double[]>> { new List<double[]> { new[] { 2.0, 4.0, 0 }, new[] { 2.0, 8.0, 0 } } } };

        foreach (var it in new[] { iNegX, iTieYZ, iLocked, iDeletedLater, iWriteFail })
            host.LiveItems[it.Id] = it;

        t7.Start();
        Assert.Equal("左键添加或移除线元，右键选择完成", t7.CurrentCursorPrompt());
        foreach (var it in new[] { iNegX, iTieYZ, iLocked, iDeletedLater, iWriteFail })
            Assert.True(t7.TryAcceptCandidate(it));

        // 验证 S1 ToggleCandidate 支持点击移除与再次加入
        Assert.False(t7.ToggleCandidate(iNegX));
        Assert.Equal(4, t7.Selected.Count);
        Assert.True(t7.ToggleCandidate(iNegX));
        Assert.Equal(5, t7.Selected.Count);

        // 标尺成员与失败诊断 Cell 一律拒绝（13.2）
        Assert.False(t7.TryAcceptCandidate(new OrthoInputItem { Id = "bad", IsRulerMember = true, SubElements = iNegX.SubElements }));
        Assert.False(t7.TryAcceptCandidate(new OrthoInputItem { Id = "bad2", IsFailedDiagnosticCell = true, SubElements = iNegX.SubElements }));

        // 进入 S2 Preview：验证提示词与中点方向箭头（TC-T7-13）
        Assert.False(t7.HandleReset());
        Assert.Equal("S2", t7.Stage);
        Assert.Equal("左键确认，右键返回", t7.CurrentCursorPrompt());
        var previews = t7.BuildPreview();
        Assert.Equal(5, previews.Count);
        var pNeg = previews.Single(p => p.Source.Id == "1");
        Assert.Equal(Axis.X, pNeg.Arrow.Axis);
        Assert.Equal(-1, pNeg.Arrow.Sign); // 保持 -X 原走向

        // 勾选“切换方向” → 空间线段端点集合不变，起终点反转且箭头反向
        t7.SwitchDirection = true;
        var pNegFlipped = t7.BuildPreview().Single(p => p.Source.Id == "1");
        Assert.Equal(1, pNegFlipped.Arrow.Sign);
        Assert.Equal(pNeg.Result.SubElements[0][1], pNegFlipped.Result.SubElements[0][0]);
        Assert.Equal(pNeg.Result.SubElements[0][0], pNegFlipped.Result.SubElements[0][1]);
        t7.SwitchDirection = false;

        // 全局阻断验证（TC-T7-08）：设置失效模板时整批阻断，不写模型、不建失败 Cell，保留选择
        t7.ElementTemplate = @"Missing\Tpl";
        var blocked = t7.Execute();
        Assert.True(blocked.GlobalBlocked);
        Assert.Empty(host.Written);
        Assert.Empty(host.CreatedCells);
        Assert.Equal(5, t7.Selected.Count);

        // 恢复空模板（当前活动样式），模拟 iDeletedLater 在 Preview 后被删、iWriteFail 创建失败
        t7.ElementTemplate = "";
        host.LiveItems.Remove(iDeletedLater.Id);
        host.FailWriteIds.Add(iWriteFail.Id);

        var sum = t7.Execute();
        Assert.False(sum.GlobalBlocked);
        Assert.Equal(5, sum.InputCount);
        Assert.Equal(3, sum.Succeeded);
        Assert.Equal(1, sum.Failed);
        Assert.Equal(1, sum.Skipped);
        Assert.Equal(1, sum.Degraded); // iLocked 操作降级
        Assert.Equal(new[] { "1" }, host.DeletedIds.ToArray()); // 仅非 Civil 未锁定本地元素 iNegX 被删除；iTieYZ(Civil) 与 iLocked 保留
        Assert.Single(host.CreatedCells);
        Assert.Single(host.CreatedCells[0].FailedInputs); // iDeletedLater 计跳过，未进失败 Cell
        Assert.Equal(new[] { 2.0, 6.0, 0.0 }, host.CreatedCells[0].Origin); // Range Center
        Assert.Contains("自动（X 1 条 / Y 1 条 / Z 1 条）", sum.MessageWindowText);
        Assert.Contains("切换方向=否", sum.MessageWindowText);
        Assert.DoesNotContain("矢量方向反转", sum.MessageWindowText);
        Assert.Equal("S1", t7.Stage);
        Assert.Empty(t7.Selected);
    }
}
