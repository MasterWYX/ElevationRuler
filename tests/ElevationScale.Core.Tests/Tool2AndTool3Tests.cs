using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;
using Xunit;

public class Tool2AndTool3Tests
{
    static RulerDefinition Def1() => new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" };

    static List<ModelDescriptor> Models() => new List<ModelDescriptor>
    {
        new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true },
        new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "ModelB", Kind = DgnModelKind.Design, Is3D = true },
        new ModelDescriptor { InternalId = 3, DisplayIndex = 3, Name = "Plan2D", Kind = DgnModelKind.Drawing, Is3D = false },
    };

    static LineCandidate MakeLine(long id, double[] a, double[] b, string model = "Default", string layer = "Road", int modelId = 1) => new LineCandidate
    {
        TargetModel = model,
        TargetModelId = modelId,
        SourceElementId = id,
        LayerName = layer,
        SubElements = new List<List<double[]>> { new List<double[]> { a, b } },
    };

    [Fact]
    public void TC_T2_02_03_05_SelectionAxisLock_BoxMultiAxisArrowSwitch_AndRejectReasons()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1() };
        var models = Models();
        t2.Start(ConvertModeKind.BySelection, models);

        // 斜线拒绝（V-21-7），不触发轴向锁定
        var oblique = MakeLine(1, new[] { 0.0, 0, 0 }, new[] { 3.0, 4, 0 });
        Assert.Equal("V-21-7", t2.ClickLineInSelectionStage(oblique, models));
        Assert.Null(t2.LockedAxis);

        // 标尺成员拒绝（V-21-8）
        var rulerEl = MakeLine(2, new[] { 0.0, 0, 0 }, new[] { 0.0, 5, 0 });
        rulerEl.IsRulerMember = true;
        Assert.Equal("V-21-8", t2.ClickLineInSelectionStage(rulerEl, models));

        // 投影 < 0.1m 拒绝（V-75）
        var tooShort = MakeLine(3, new[] { 0.0, 0, 0 }, new[] { 0.0, 0.095, 0 });
        Assert.Equal("V-75", t2.ClickLineInSelectionStage(tooShort, models));

        // 框选同时含 X、Y 有效线元 → 进入 AXIS 确认阶段，方向键切换后左键锁定
        var xLine = MakeLine(10, new[] { 0.0, 0, 0 }, new[] { 5.0, 0.004, 0 }); // 4 mm 偏差 ≤ 5 mm 视为平行
        var yLine = MakeLine(11, new[] { 0.0, 0, 0 }, new[] { 0.0, 6.0, 0 });
        Assert.Equal("AXIS", t2.BoxSelectInSelectionStage(new[] { xLine, yLine }, models));
        Assert.Equal(new[] { Axis.X, Axis.Y }, t2.AxisOptions);
        t2.CycleAxisOption(1); // 切到 Y 轴
        Assert.True(t2.ConfirmAxisFromMenu(models));
        Assert.Equal(Axis.Y, t2.LockedAxis);
        Assert.Equal("S4", t2.Stage);
    }

    [Fact]
    public void ByLayerUsesActiveLayerUntilOneIsChosen()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var models = Models();
        var t2 = new Tool2Controller(host) { Definition = Def1(), ActiveLayer = "Road" };
        t2.ModelSelection.Initialize(models, "Default");
        var line = MakeLine(1, new[] { 0.0, 2.0, 0 }, new[] { 0.0, 8.0, 0 });
        t2.Start(ConvertModeKind.ByLayer, models, new[] { line });
        Assert.Equal("Road", t2.EffectiveLayer);
        Assert.Single(t2.Candidates);

        t2.SelectedLayer = "Edge";
        t2.Start(ConvertModeKind.ByLayer, models, new[] { line });
        Assert.Empty(t2.Candidates);
        Assert.Contains(Messages.Format("V-06"), host.StatusLog);
    }

    [Fact]
    public void TC_T2_10_12_14_31_GroupBaseIncludesInvalidUnexcluded_CrossDedup_AndParamChangeInvalidatesS5()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1(), BaseMode = BaseMode.MinGroup, BaseElevation = 100.0 };
        var models = Models();
        t2.ModelSelection.Initialize(models, "Default");
        t2.SelectedLayer = "Road";

        // 按图层纳入 2 条有效 Y 轴线元 + 1 条无效但未排除斜线（y 最小值 = -5 由无效未排除线元提供！）
        var lValid1 = MakeLine(1, new[] { 0.0, 2.0, 0 }, new[] { 0.0, 8.0, 0 });
        var lValid2 = MakeLine(2, new[] { 2.0, 4.0, 0 }, new[] { 2.0, 10.0, 0 });
        var lInvalidUnexcluded = MakeLine(3, new[] { 5.0, -5.0, 0 }, new[] { 8.0, 1.0, 0 });
        t2.Start(ConvertModeKind.ByLayer, models, new[] { lValid1, lValid2, lInvalidUnexcluded });

        Assert.False(t2.FinishSelection(models));
        Assert.Equal("S4", t2.Stage);
        Assert.Equal(-5.0, t2.ComputeGroupBase("Default").Value, 9); // F-04：含无效未排除线元
        Assert.Single(t2.GetBaseCrossMarkerPoints("Default"));       // 整组模式仅 1 个十字

        // 人工排除提供极值的无效线元 → 整组基准实时重算为 2.0 并提示 V-02
        t2.ClickLineInSelectionStage(lInvalidUnexcluded, models);
        t2.RefreshAfterDisplayChange(models);
        Assert.Equal(2.0, t2.ComputeGroupBase("Default").Value, 9);
        Assert.Contains(Messages.Format("V-02"), host.StatusLog);

        // 进入 S5，整组模式仅预览首条 F-07 代表线元；修改 K 后作废预览返回 S4 但保持轴向锁定
        Assert.True(t2.ConfirmBaseElevationToPreview(models));
        Assert.Equal("S5", t2.Stage);
        Assert.Single(t2.GetPreviewCandidates("Default"));
        t2.VerticalScale = 2.0;
        t2.OnResultParameterChanged();
        Assert.Equal("S4", t2.Stage);
        Assert.Equal(Axis.Y, t2.LockedAxis);
    }

    [Fact]
    public void TC_T2_16_17_21_23_LayerOffKept_FrozenRemoved_ClipExclusionReconcile_AndSourceDependencyProtection()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1(), SelectedLayer = "Road", KeepOriginal = false };
        var models = Models();
        t2.ModelSelection.Initialize(models, "Default");
        t2.ModelSelection.SetChecked(models, 2, true); // 勾选 Default + ModelB

        // 同一源线元 SRC_99 在 Default 和 ModelB 中各产生计划转换，测试 ModelB 创建失败时源线元保护性保留（T2-EXEC-06-B）
        var localShared1 = MakeLine(99, new[] { 0.0, 0, 0 }, new[] { 0.0, 5, 0 }, "Default", "Road", 1);
        localShared1.SourceIdentityKey = "SRC_99";
        var localShared2 = MakeLine(99, new[] { 0.0, 0, 0 }, new[] { 0.0, 5, 0 }, "ModelB", "Road", 2);
        localShared2.SourceIdentityKey = "SRC_99";

        var frozenLine = MakeLine(100, new[] { 3.0, 0, 0 }, new[] { 3.0, 5, 0 }, "Default", "Road", 1);
        t2.Start(ConvertModeKind.ByLayer, models, new[] { localShared1, localShared2, frozenLine });
        t2.FinishSelection(models);

        // 纳入后 localShared1 关闭图层保留；frozenLine 冻结移出并报 V-25
        localShared1.LayerOff = true;
        frozenLine.LayerFrozen = true;
        t2.RefreshAfterDisplayChange(models);
        Assert.Contains(host.StatusLog, s => s.Contains("条线元已移出候选集合"));
        Assert.Contains(t2.Candidates, c => c.SourceElementId == 99 && c.TargetModel == "Default");
        Assert.DoesNotContain(t2.Candidates, c => c.SourceElementId == 100);

        // 执行时注入 ModelB 失败 → Default 标尺成功，但 SRC_99 因同源依赖未全部完成而保护性保留（计降级 V-55，不删原线元）
        host.FailOnCreateModel = "ModelB";
        int deletedLocalLines = 0;
        t2.ConfirmBaseElevationToPreview(models);
        var rep = t2.Execute(models, (m, id) => deletedLocalLines++);
        Assert.Equal(1, rep.Success);
        Assert.Equal(1, rep.Failed);
        Assert.Equal(1, rep.Degraded);
        Assert.Equal(0, deletedLocalLines);
        Assert.Contains(host.MessageLog, m => m.Contains("保护性保留"));
        Assert.Contains(Messages.Format("V-59c"), host.StatusLog); // 图层关闭仍允许执行并提示 V-59c

        // T2-MODEL-12-B/C：裁剪变化唯一匹配保留排除 vs 拆分歧义保守排除全部同源段（V-59a/b）
        var seg0 = MakeLine(500, new[] { 0.0, 0, 0 }, new[] { 0.0, 3, 0 }, "Default", "Road", 1);
        seg0.AttachmentPathKey = "ref1"; seg0.AttachmentDisplayName = "RefRoad.dgn"; seg0.ClipSegmentIndex = 0; seg0.IsClipped = true;
        var seg1 = MakeLine(500, new[] { 0.0, 5, 0 }, new[] { 0.0, 9, 0 }, "Default", "Road", 1);
        seg1.AttachmentPathKey = "ref1"; seg1.AttachmentDisplayName = "RefRoad.dgn"; seg1.ClipSegmentIndex = 1; seg1.IsClipped = true;

        t2.Start(ConvertModeKind.ByLayer, models, new[] { seg0, seg1 });
        t2.ClickLineInSelectionStage(seg0, models); // 人工排除 seg0
        Assert.True(seg0.ManuallyExcluded);

        // 1) 段序号互换但端点不变 → 唯一匹配恢复 seg0 的排除状态
        var swapped0 = MakeLine(500, new[] { 0.0, 5, 0 }, new[] { 0.0, 9, 0 }, "Default", "Road", 1);
        swapped0.AttachmentPathKey = "ref1"; swapped0.ClipSegmentIndex = 0; swapped0.IsClipped = true;
        var swapped1 = MakeLine(500, new[] { 0.0, 3, 0 }, new[] { 0.0, 0, 0 }, "Default", "Road", 1); // 端点反向也可匹配
        swapped1.AttachmentPathKey = "ref1"; swapped1.ClipSegmentIndex = 1; swapped1.IsClipped = true;
        t2.ReconcileClippedSegments(1, "Default", "ref1", "RefRoad.dgn", 500, new[] { swapped0, swapped1 });
        Assert.False(swapped0.ManuallyExcluded);
        Assert.True(swapped1.ManuallyExcluded);

        // 2) 裁剪边界改变导致原排除段拆分为两段，无法唯一匹配 → 全部同源段保守排除并报 V-59a / V-59b
        var splitA = MakeLine(500, new[] { 0.0, 0, 0 }, new[] { 0.0, 1.2, 0 }, "Default", "Road", 1);
        splitA.AttachmentPathKey = "ref1"; splitA.ClipSegmentIndex = 0; splitA.IsClipped = true;
        var splitB = MakeLine(500, new[] { 0.0, 1.8, 0 }, new[] { 0.0, 3.0, 0 }, "Default", "Road", 1);
        splitB.AttachmentPathKey = "ref1"; splitB.ClipSegmentIndex = 1; splitB.IsClipped = true;
        t2.ReconcileClippedSegments(1, "Default", "ref1", "RefRoad.dgn", 500, new[] { splitA, splitB });
        Assert.All(t2.Candidates, c => Assert.True(c.ConservativelyExcluded));
        Assert.Contains(host.MessageLog, m => m.Contains("RefRoad.dgn / 500"));
    }

    [Fact]
    public void TC_T3_01_To_12_DrawFlow_AutoAxisWithLockedLength_ModelSwitchAnd2DZFallback()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t3 = new Tool3Controller(host);

        // 未选定义左键空白 → V-155
        Assert.False(t3.ClickBlankInS1());
        Assert.Contains(Messages.Format("V-155"), host.StatusLog);

        t3.Definition = Def1();
        Assert.True(t3.PickElevationFromStrings(new[] { "EL 88.500" }));
        Assert.Equal(88.5, t3.BaseElevation, 9);
        Assert.True(t3.ClickBlankInS1());
        Assert.Equal("S2", t3.Stage);

        // S2 放第一点 → S3
        Assert.True(t3.PlaceFirstPoint(new[] { 10.0, 20.0, 5.0 }));
        Assert.Equal("S3", t3.Stage);

        // T3-12 & T3-AUTO-04：锁定长度 3.0 m，鼠标向 -X 移动时轴向实时判为 X、方向 -1、长度保持 3.0 m
        Assert.False(t3.SubmitLengthInput(0.05, 1e-5)); // < 0.1m 拒绝 V-154
        Assert.True(t3.SubmitLengthInput(3.0, 1e-5));
        Assert.True(t3.IsLengthLocked);

        var pState = t3.ComputePreviewState(new[] { 2.0, 20.5, 5.0 });
        Assert.Equal(Axis.X, pState.Axis);
        Assert.Equal(-1, pState.Sign);
        Assert.Equal(3.0, pState.Length, 9);
        Assert.Equal(new[] { 7.0, 20.0, 5.0 }, pState.SecondPoint);
        Assert.Contains("3.000 m（X 轴）", t3.CurrentCursorPrompt(new[] { 2.0, 20.5, 5.0 }));

        // 鼠标回到第一点重合位置 → 沿用最后有效轴向 X 与方向 -1
        var atOrigin = t3.ComputePreviewState(new[] { 10.0, 20.0, 5.0 });
        Assert.Equal(Axis.X, atOrigin.Axis);
        Assert.Equal(-1, atOrigin.Sign);

        // T3-09：S3 切换活动 Model → 取消第一点返回 S2，保留参数
        host.ActiveModel = "Model2";
        t3.OnActiveModelChanged();
        Assert.Equal("S2", t3.Stage);
        Assert.Null(t3.FirstPoint);
        Assert.Equal(88.5, t3.BaseElevation, 9);

        // 完成一条标尺创建 → 返回 S2，记录实际轴向 X，C0 = 第一点轴向坐标，偏移 = 0
        Assert.True(t3.PlaceFirstPoint(new[] { 10.0, 20.0, 0.0 }));
        var created = t3.PlaceSecondPoint(new[] { 2.0, 20.5, 0.0 });
        Assert.NotNull(created);
        Assert.Equal("S2", t3.Stage);
        Assert.Equal(Axis.X, created.Axis);
        Assert.Equal(10.0, created.C0, 9);
        Assert.Equal(0.0, created.Offset, 9);
        Assert.Equal(BaseMode.Draw, created.BaseMode);

        // T3-06：3D 下设 Z 轴，切到 2D 时自动降为 Y 轴
        t3.SetAxisMode("Z", is3D: true);
        Assert.Equal("Z", t3.AxisMode);
        t3.SetAxisMode(t3.AxisMode, is3D: false);
        Assert.Equal("Y", t3.AxisMode);
    }
}
