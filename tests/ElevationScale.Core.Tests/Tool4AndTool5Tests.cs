using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using Xunit;

public class Tool4AndTool5Tests
{
    sealed class MemFs : ILibraryFileAccess
    {
        public string Text;
        public bool Writable = true;
        public bool IsDirectory(string p) => false;
        public bool Exists(string p) => true;
        public bool IsWritable(string p) => Writable;
        public string ReadAllText(string p) => Text;
        public void WriteAllTextAtomic(string p, string t) => Text = t;
    }

    static (DefinitionLibrary Lib, MemFs Fs) MakeLib(params RulerDefinition[] defs)
    {
        var fs = new MemFs { Text = DefinitionLibrary.BuildDocument(defs).ToString() };
        return (DefinitionLibrary.Open("C:\\cfg\\scale.xml", fs), fs);
    }

    static List<ModelDescriptor> Models() => new List<ModelDescriptor>
    {
        new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true },
        new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Model2", Kind = DgnModelKind.Design, Is3D = true },
    };

    static RulerDefinition Def1(string id = "10000000-0000-0000-0000-000000000001", int style = 1, string name = "1m") =>
        new RulerDefinition { DefinitionId = id, StyleNo = style, Name = name, ElevationStep = 1.0 };

    static (FakeHost Host, RulerService Svc) MakeHost()
    {
        var h = new FakeHost();
        int n = 0;
        return (h, new RulerService(h) { NewGuid = () => $"90000000-0000-0000-0000-{++n:000000000000}" });
    }

    [Fact]
    public void TC_T4_SE_BatchEmptySetV165_UnlockedBlocksExec_AndActiveModelUncheckedV79()
    {
        var (h, svc) = MakeHost();
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 5, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var models = Models();
        var (lib, _) = MakeLib(Def1());
        var t4 = new Tool4Controller(h, svc) { BatchStyleScope = true };
        t4.ModelSelection.Initialize(models, "Model2"); // 仅勾选 Model2，未勾选活动 Model Default
        t4.Start("se", models, lib);

        var example = h.EnumerateRulers("Default").Single();
        Assert.True(t4.PickRulerInS1(example, lib));
        Assert.True(t4.ConfirmSelectionToS2(models));
        Assert.Contains(Messages.Format("V-79"), h.StatusLog);
        Assert.Contains(Messages.Format("V-165"), h.StatusLog); // Model2 无同定义标尺 → V-165

        // 未锁定数值时禁止执行
        Assert.False(t4.ExecuteBatchOrNormalSe(models));

        // 锁定数值 2.0 并在 Model2 创建同定义标尺后执行 → 仅修改 Model2 中标尺，Default 示例不改
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Model2", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 4, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);
        t4.NumericValue = 2.0;
        t4.IsNumericLocked = true;
        Assert.True(t4.ExecuteBatchOrNormalSe(models));
        Assert.Equal(5.0, h.EnumerateRulers("Default").Single().Instance.Length, 9);
        Assert.Equal(6.0, h.EnumerateRulers("Model2").Single().Instance.Length, 9);
    }

    [Fact]
    public void TC_T4_BR_07_08_PreselectOneEntersS2_CoincidentBreakKeepsEndpointLabel()
    {
        var (h, svc) = MakeHost();
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 6, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var r = h.EnumerateRulers("Default").Single();
        var t4 = new Tool4Controller(h, svc);
        var (lib, _) = MakeLib(Def1());

        // T4-BR-07：预选择集恰好 1 条可编辑标尺时直接进入 S2；多条时忽略回 S1
        t4.Start("br", Models(), lib, new[] { r, r });
        Assert.Equal("S1", t4.Stage);

        t4.Start("br", Models(), lib, new[] { r });
        Assert.Equal("S2", t4.Stage);

        // 重合打断于 c = 3.0（满足 F-17 标注倍数位置）→ 两段均保留高程 3 的标注
        Assert.True(t4.PickBreakPoint(3.0));
        Assert.True(t4.PickBreakPoint(3.0));
        Assert.Equal(EditOutcome.Success, t4.ExecuteBreak());

        var segs = h.EnumerateRulers("Default").OrderBy(x => x.Instance.CMin).ToList();
        Assert.Equal(2, segs.Count);
        Assert.Contains(RulerFactory.Members(segs[0].Instance), m => m.Role == MemberRole.LeftLabel && m.Text == "3");
        Assert.Contains(RulerFactory.Members(segs[1].Instance), m => m.Role == MemberRole.LeftLabel && m.Text == "3");
    }

    static RulerService.CreateRequest Req(string model, RulerDefinition def, double x, double length) => new RulerService.CreateRequest
    {
        Model = model, Definition = def, Axis = Axis.Y, Start = new[] { x, 0, 0 }, End = new[] { x, length, 0 },
        C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw,
    };

    // MARK-01：所有范围均画中心线；仅排除完整预览示例，只画活动 Model。
    [Fact]
    public void MARK_01_T4_BatchScope_MarksStyleMatesInActiveModel_AndResizePreviewMatchesExecution()
    {
        var (h, svc) = MakeHost();
        var other = Def1("20000000-0000-0000-0000-000000000002", 2, "2m");
        svc.Create(new[] { Req("Default", Def1(), 0, 5), Req("Default", Def1(), 3, 4), Req("Default", other, 6, 4), Req("Model2", Def1(), 0, 4) }, out _);
        var models = Models();
        var (lib, _) = MakeLib(Def1(), other);
        var picked = h.EnumerateRulers("Default").Single(r => r.Instance.Start[0] == 0);

        // 选择集范围：手动选择的标尺同样画中心线
        var t4 = new Tool4Controller(h, svc);
        t4.ModelSelection.Initialize(models, "Default", new[] { 1, 2 });
        t4.Start("se", models, lib);
        Assert.True(t4.PickRulerInS1(picked, lib));
        Assert.False(t4.ScopeExpandsSelection);
        Assert.Single(RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), null, "Default", out _));

        // 对应样式：手选与带入的均标记，开始完整预览后仅排除示例。
        t4.BatchStyleScope = true;
        t4.Start("se", models, lib);
        Assert.True(t4.ScopeExpandsSelection);
        Assert.Empty(RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), t4.SelectedRulers, "Default", out _));
        Assert.True(t4.PickRulerInS1(picked, lib));
        Assert.Equal(3, t4.ResolveTargetRulers(models).Count);                      // 含 Model2 中的同定义标尺
        Assert.Equal(2, RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), null, "Default", out _).Count);
        var marked = RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), t4.SelectedRulers, "Default", out int omitted);
        Assert.Equal(0, omitted);
        var mate = Assert.Single(marked);
        Assert.Equal(3.0, mate.Instance.Start[0], 9);                                // 不含手动选中的标尺、其他定义的标尺与 Model2 的标尺

        // 缩短/延长：中心线位置与实际执行结果一致
        t4.MovingEndIsMax = true;
        t4.LengthMode = Tool4Ops.LengthMode.Delta;
        Assert.Equal(6.0, t4.ResizePreview(mate, 2.0).CMax, 9);
        Assert.Equal(0.0, t4.ResizePreview(mate, 2.0).CMin, 9);
        t4.LengthMode = Tool4Ops.LengthMode.Fixed;
        Assert.Equal(3.0, t4.ResizePreview(mate, 3.0).Length, 9);                    // 固定长度按各自标尺计算，不是照搬示例标尺的增量
        Assert.Same(mate.Instance, t4.ResizePreview(mate, 0.01));                    // 低于最小长度会被跳过（V-76）：保持原位
        t4.NumericValue = 3.0;
        t4.IsNumericLocked = true;
        Assert.True(t4.ConfirmSelectionToS2(models));
        Assert.True(t4.ExecuteBatchOrNormalSe(models));
        Assert.Equal(3.0, h.EnumerateRulers("Default").Single(r => r.Instance.Start[0] == 3).Instance.Length, 9);

        // 预览上限：超出部分不画，并报告被省略的条数
        var all = h.EnumerateRulers("Default").ToList();
        var capped = RulerMarks.ScopeIncluded(all, new RulerRecord[0], "Default", out int cut, limit: 2);
        Assert.Equal(2, capped.Count);
        Assert.Equal(1, cut);
    }

    [Fact]
    public void MARK_01_T4_Inbound_And_T5_Scopes_MarkManualAndIncludedRulers()
    {
        var (h, svc) = MakeHost();
        var other = Def1("20000000-0000-0000-0000-000000000002", 2, "2m");
        svc.Create(new[] { Req("Default", Def1(), 0, 5), Req("Default", Def1(), 3, 4), Req("Default", other, 6, 4), Req("Model2", Def1(), 0, 4) }, out _);
        var models = Models();
        var (lib, _) = MakeLib(Def1(), other);
        var picked = h.EnumerateRulers("Default").Single(r => r.Instance.Start[0] == 0);

        // Tool 4 入库：选择集对应的标尺样式
        var t4 = new Tool4Controller(h, svc) { InboundScope = RangeScopeKind.SelectionStyle };
        t4.ModelSelection.Initialize(models, "Default", new[] { 1, 2 });
        t4.Start("in", models, lib);
        Assert.True(t4.ScopeExpandsSelection);
        Assert.True(t4.PickRulerInS1(picked, lib));
        Assert.Equal(2, RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), null, "Default", out _).Count);

        // Tool 4 入库：所有高程标尺 —— 没有手动选择，活动 Model 的参与标尺全部画中心线
        t4.InboundScope = RangeScopeKind.AllRulers;
        t4.Start("in", models, lib);
        Assert.Equal(3, RulerMarks.ScopeIncluded(t4.ResolveTargetRulers(models), t4.SelectedRulers, "Default", out _).Count);

        // Tool 5 同步
        var t5 = new Tool5Controller(h, svc) { Scope = RangeScopeKind.Selection };
        t5.ModelSelection.Initialize(models, "Default", new[] { 1, 2 });
        t5.Start(replaceMode: false, models, lib);
        t5.SelectedRulers.Add(picked);
        Assert.Single(RulerMarks.ScopeIncluded(t5.EditableExecutionSet(models), null, "Default", out _));

        t5.Scope = RangeScopeKind.SelectionStyle;
        Assert.Equal(2, RulerMarks.ScopeIncluded(t5.EditableExecutionSet(models), null, "Default", out _).Count);

        t5.Start(replaceMode: true, models, lib, preselection: new[] { picked });
        Assert.Equal(2, RulerMarks.ScopeIncluded(t5.EditableExecutionSet(models), null, "Default", out _).Count);

        t5.Scope = RangeScopeKind.AllRulers;
        t5.Start(replaceMode: false, models, lib);
        Assert.Empty(t5.SelectedRulers);
        Assert.Equal(3, RulerMarks.ScopeIncluded(t5.EditableExecutionSet(models), t5.SelectedRulers, "Default", out _).Count);
        Assert.Single(RulerMarks.ScopeIncluded(t5.EditableExecutionSet(models), t5.SelectedRulers, "Model2", out _));   // 切换活动 Model 后只标记该 Model
    }

    [Fact]
    public void T4_NP_ShowsAndEditsSmallEndElevation()
    {
        var (h, svc) = MakeHost();
        // 基准坐标 c0 = 0、E0 = 0，但标尺范围为 9～14：小坐标端的实际高程为 9
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 9, 0 }, End = new[] { 0.0, 14, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);
        var (lib, _) = MakeLib(Def1());
        var t4 = new Tool4Controller(h, svc);
        t4.Start("np", Models(), lib);
        Assert.True(t4.PickRulerInS1(h.EnumerateRulers("Default").Single()));
        Assert.Equal(9.0, t4.NpBaseElevation, 9);                         // 拾取后即显示小坐标端的实际高程，而不是存储的 E0

        // 未修改直接确认：无变化，基准坐标不改写
        Assert.Equal(EditOutcome.NoChange, t4.ConfirmNonConstruct());
        Assert.Equal(0.0, h.EnumerateRulers("Default").Single().Instance.C0, 9);

        // 仅修改竖向放大倍数：以小坐标端为基准，小坐标端高程保持 9
        Assert.True(t4.PickRulerInS1(h.EnumerateRulers("Default").Single()));
        t4.NpVerticalScale = 2.0;
        Assert.Equal(EditOutcome.Success, t4.ConfirmNonConstruct());
        var scaled = h.EnumerateRulers("Default").Single().Instance;
        Assert.Equal(9.0, scaled.C0, 9);
        Assert.Equal(9.0, Tool4Ops.SmallEndElevation(scaled), 9);
        Assert.Equal(11.5, Formulas.Elevation(scaled.CMax, scaled.C0, scaled.E0, scaled.K), 9);   // 9 + 5 / 2

        // 修改基准高程：小坐标端高程改为 20，长度不变
        Assert.True(t4.PickRulerInS1(h.EnumerateRulers("Default").Single()));
        Assert.Equal(9.0, t4.NpBaseElevation, 9);
        t4.NpBaseElevation = 20;
        Assert.Equal(EditOutcome.Success, t4.ConfirmNonConstruct());
        var moved = h.EnumerateRulers("Default").Single().Instance;
        Assert.Equal(20.0, Tool4Ops.SmallEndElevation(moved), 9);
        Assert.Equal(5.0, moved.Length, 9);
    }

    [Fact]
    public void TC_T4_16_17_18_23_24_25_ConstructTx04A_CancelS1_InboundEscAbort_AndNonConstruct()
    {
        var (h, svc) = MakeHost();
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = Def1(), Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 5, 0 }, C0 = 0, E0 = 100, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var (lib, _) = MakeLib(Def1());
        var t4 = new Tool4Controller(h, svc);
        t4.Start("cp", Models(), lib);
        var r = h.EnumerateRulers("Default").Single();
        Assert.True(t4.PickRulerInS1(r, lib));
        Assert.Equal("1m_A0", t4.NewDefinitionName);
        Assert.True(t4.ValidateConstructS2ToDialog(lib));

        // TC-T4-17：对话框取消返回 S1，工具不退出
        t4.CancelConstructDialog();
        Assert.Equal("S1", t4.Stage);

        // TC-T4-18（TX-04-A）：XML 写入成功但 DGN 最终提交失败 → 原标尺恢复、XML 新定义保留，输出 V-106 / V-107
        t4.PickRulerInS1(r, lib);
        t4.ValidateConstructS2ToDialog(lib);
        h.FailNextOuterCommit = true;
        var edited = r.Instance.Snapshot.Clone();
        edited.LeftWidth = 0.12;
        Assert.Equal(EditOutcome.Failed, t4.ConfirmConstructDialog(edited, lib));
        Assert.Equal(0, h.Undo);
        Assert.NotNull(lib.FindByName(1, "1m_A0")); // XML 新定义已保留
        Assert.Equal(0.05, h.EnumerateRulers("Default").Single().Instance.Snapshot.LeftWidth, 6); // 原标尺已恢复
        Assert.Contains(Messages.Format("V-106"), h.StatusLog);
        Assert.Contains(h.MessageLog, m => m.Contains("1m_A0") && m.Contains("原标尺未修改"));

        // TC-T4-16：不勾选入库修改 → 置 HasUnsavedEdits = true，输出 V-105
        var rCur = h.EnumerateRulers("Default").Single();
        t4.PickRulerInS1(rCur, lib);
        t4.ToLibrary = false;
        t4.ValidateConstructS2ToDialog(lib);
        Assert.Equal(EditOutcome.Success, t4.ConfirmConstructDialog(edited, lib));
        var afterLocalEdit = h.EnumerateRulers("Default").Single();
        Assert.True(afterLocalEdit.Instance.HasUnsavedEdits);
        Assert.Contains(h.MessageLog, m => m.Contains("后续同步将以库中定义覆盖"));

        // TC-T4-24 / 25：非构造参数调整 E0=50、K=2、偏移 d=1.0 → 整条沿 +X 平移 1 m，C0 与长度保持不变
        t4.Start("np", Models(), lib);
        Assert.False(t4.NpFieldsEnabled); // 未拾取时三项灰显
        Assert.True(t4.PickRulerInS1(afterLocalEdit));
        Assert.True(t4.NpFieldsEnabled);
        t4.NpBaseElevation = 50;
        t4.NpVerticalScale = 2.0;
        t4.NpOffset = 1.0;
        Assert.Equal(EditOutcome.Success, t4.ConfirmNonConstruct());
        var afterNp = h.EnumerateRulers("Default").Single();
        Assert.Equal(1.0, afterNp.Instance.Start[0], 9);
        Assert.Equal(5.0, afterNp.Instance.Length, 9);
        Assert.Equal(0.0, afterNp.Instance.C0, 9);
        Assert.True(afterNp.Instance.HasUnsavedEdits); // 保留未入库标记

        // TC-T4-23：独立入库过程中按 Esc 中断 → 已写入 XML 与第 1 条关联保留，当前恢复，后续不开始
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = new RulerDefinition { DefinitionId = "20000000-0000-0000-0000-000000000002", StyleNo = 2, Name = "入库测试A" }, Axis = Axis.Y, Start = new[] { 5.0, 0, 0 }, End = new[] { 5.0, 4, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
            new RulerService.CreateRequest { Model = "Default", Definition = new RulerDefinition { DefinitionId = "20000000-0000-0000-0000-000000000003", StyleNo = 2, Name = "入库测试B" }, Axis = Axis.Y, Start = new[] { 8.0, 0, 0 }, End = new[] { 8.0, 4, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);
        var (emptyLib, _) = MakeLib();
        h.CancelAfter = 2; // 第 1 条入库关联完成后中断第 2 条
        var (_, links) = svc.Inbound(h.EnumerateRulers("Default").ToList(), emptyLib);
        Assert.Equal(3, emptyLib.Definitions.Count); // XML 已写入定义保留
        Assert.Equal(1, links.Success);
        Assert.Contains(h.MessageLog, m => m.Contains("入库已中断"));
    }

    [Fact]
    public void TC_T5_03_To_16_SyncAndReplace_V126CombinedWarning_V116LiveUpdate_SameTargetV122_InvalidMemoryV121_EmptySetV128()
    {
        var (h, svc) = MakeHost();
        var dOld = Def1("10000000-0000-0000-0000-000000000001", 1, "1m");
        var dMissingIdSameName = Def1("88888888-0000-0000-0000-000000000888", 1, "1m");
        var dCat2 = Def1("20000000-0000-0000-0000-000000000002", 2, "2m");

        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = dOld, Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 5, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
            new RulerService.CreateRequest { Model = "Default", Definition = dMissingIdSameName, Axis = Axis.Y, Start = new[] { 3.0, 0, 0 }, End = new[] { 3.0, 5, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        // 将第 1 条设为 HasUnsavedEdits + OddOnly，第 2 条因 ID 不在库中需按分类+名称补救匹配
        var rList = h.EnumerateRulers("Default").ToList();
        var dirtyCopy = rList[0].Instance.Clone();
        dirtyCopy.HasUnsavedEdits = true;
        dirtyCopy.OddOnly = true;
        h.UpdateInstanceData("Default", dirtyCopy);

        var (lib, _) = MakeLib(
            new RulerDefinition { DefinitionId = dOld.DefinitionId, StyleNo = 1, Name = "1m", LeftWidth = 0.08 },
            dCat2);
        var models = Models();

        // 1) AllRulers 同步：同时存在未入库修改(1)与名称补救(1) → V-126 组合提示，末尾为“右键退出”
        var t5 = new Tool5Controller(h, svc) { Scope = RangeScopeKind.AllRulers };
        t5.ModelSelection.Initialize(models, "Default");
        t5.Start(replaceMode: false, models, lib);
        string v126 = t5.BuildConfirmStatusText(models, lib);
        Assert.Equal("将同步 1 个 Model 中的 2 条标尺（含未入库修改 1 条，按分类及名称匹配定义 1 条），左键确认执行，右键退出", v126);

        Assert.True(t5.Execute(models, lib));
        Assert.Contains(h.MessageLog, m => m.Contains("已按名称匹配到 样式01/1m")); // V-124
        Assert.Contains(h.MessageLog, m => m.Contains("[Default] 已清除 1 条标尺的“仅标注奇数高程”状态")); // V-120

        // 2) T5-17：记忆的目标定义已不存在 → 置空并提示 V-121，不自动改选其他定义
        h.StatusLog.Clear();
        var t5Rep = new Tool5Controller(h, svc) { Scope = RangeScopeKind.Selection };
        t5Rep.ModelSelection.Initialize(models, "Default");
        t5Rep.Start(replaceMode: true, models, lib, rememberedTargetDefinitionId: "deadbeef-0000-0000-0000-000000000000");
        Assert.Null(t5Rep.ReplaceTarget);
        Assert.Contains(Messages.Format("V-121"), h.StatusLog);
        Assert.Equal("添加高程标尺到选择集，右键完成选择", t5Rep.CurrentCursorPrompt());

        // 3) S2 实时修改目标定义即时更新 V-116（T5-15），且替代为同一定义按同步处理输出 V-122（T5-10）
        var currentRuler = h.EnumerateRulers("Default").First();
        t5Rep.SelectedRulers.Add(currentRuler);
        t5Rep.SetReplaceTarget(dCat2, models, lib);
        Assert.True(t5Rep.FinishSelectionToS2(models, lib));
        Assert.Equal("S2", t5Rep.Stage);
        Assert.Contains("将 1 条标尺替代为“样式02/2m”", h.StatusLog.Last());

        var sameTarget = lib.FindById(currentRuler.Instance.DefinitionId);
        t5Rep.SetReplaceTarget(sameTarget, models, lib);
        Assert.Equal("S2", t5Rep.Stage); // 不退回 S1
        Assert.Contains("将 1 条标尺替代为“样式01/1m”", h.StatusLog.Last());
        Assert.True(t5Rep.Execute(models, lib));
        Assert.Contains(h.MessageLog, m => m.Contains("与目标定义相同，已按同步处理")); // V-122

        // 4) TC-T5-16：替代的选择集对应样式范围扩展为空 → V-128
        h.StatusLog.Clear();
        var t5Empty = new Tool5Controller(h, svc) { Scope = RangeScopeKind.SelectionStyle };
        t5Empty.ModelSelection.Initialize(models, "Model2"); // Model2 中无该样式标尺
        t5Empty.Start(replaceMode: true, models, lib, rememberedTargetDefinitionId: dCat2.DefinitionId);
        t5Empty.SelectedRulers.Add(h.EnumerateRulers("Default").First());
        Assert.False(t5Empty.Execute(models, lib));
        Assert.Contains(Messages.Format("V-128"), h.StatusLog);
    }

    [Fact]
    public void TC_T4_CP_PreservesUncheckedToLibraryAcrossRestart_AndScopeSwitchKeepsSelectedRulers()
    {
        var (h, svc) = MakeHost();
        var d1 = Def1("10000000-0000-0000-0000-000000000001", 1, "1m");
        svc.Create(new[]
        {
            new RulerService.CreateRequest { Model = "Default", Definition = d1, Axis = Axis.Y, Start = new[] { 0.0, 0, 0 }, End = new[] { 0.0, 5, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
            new RulerService.CreateRequest { Model = "Model2", Definition = d1, Axis = Axis.Y, Start = new[] { 2.0, 0, 0 }, End = new[] { 2.0, 5, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw },
        }, out _);

        var (writableLib, _) = MakeLib(d1);
        var models = Models();

        // 1) CP 模式取消勾选入库后再次 Start("cp") 不应被重置回 true；只读库则强制置 false
        var t4 = new Tool4Controller(h, svc) { ToLibrary = false };
        t4.Start("cp", models, writableLib);
        Assert.False(t4.ToLibrary);

        var roFs = new MemFs { Text = DefinitionLibrary.BuildDocument(new[] { d1 }).ToString(), Writable = false };
        var roLib = DefinitionLibrary.Open("C:\\cfg\\scale.xml", roFs);
        var t4Ro = new Tool4Controller(h, svc) { ToLibrary = true };
        t4Ro.Start("cp", models, roLib);
        Assert.False(t4Ro.ToLibrary);

        // 2) Tool 5 从 Selection 切换到 SelectionStyle 时传入已选标尺保留选择并扩展同样式标尺
        var t5 = new Tool5Controller(h, svc) { Scope = RangeScopeKind.Selection };
        t5.ModelSelection.Initialize(models, "Default");
        t5.ModelSelection.SetChecked(models, 2, true);
        t5.Start(false, models, writableLib);
        t5.SelectedRulers.Add(h.EnumerateRulers("Default").First());

        var keep = t5.SelectedRulers.ToList();
        t5.Scope = RangeScopeKind.SelectionStyle;
        t5.Start(false, models, writableLib, null, keep);
        Assert.Single(t5.SelectedRulers);
        Assert.Equal(2, t5.EditableExecutionSet(models).Count);
    }
}
