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

    [Theory]
    [InlineData(0.00001)]
    [InlineData(0.0)]
    public void MarkerDedupMatchesOrderedThreeDimensionalDistance(double tolerance)
    {
        var ctrl = new Tool2Controller(new FakeHost()) { BaseMode = BaseMode.MinPerLine };
        var lines = Enumerable.Range(0, 160).Select(i =>
        {
            double x = (i / 5 - 16) * 0.1 + (i % 5 - 2) * 0.000007;
            double z = i % 3 * 0.000003;
            return MakeLine(i + 1, new[] { x, 0.0, z }, new[] { x, 2.0, z });
        }).ToList();
        lines.Add(MakeLine(161, lines[0].StartPt, lines[0].EndPt));
        lines.Reverse();
        ctrl.Start(ConvertModeKind.BySelection, Models(), lines);
        var expected = new List<double[]>();
        foreach (var line in Tool2Controller.SortByF07(lines))
        {
            var point = line.StartPt;
            if (!expected.Any(p => System.Math.Sqrt(p.Zip(point, (x, y) => (x - y) * (x - y)).Sum()) <= tolerance))
                expected.Add(point);
        }
        var actual = ctrl.GetBaseCrossMarkerPoints("Default", tolerance);
        Assert.Equal(expected.Count, actual.Count);
        for (int i = 0; i < actual.Count; i++) Assert.Equal(expected[i], actual[i]);
    }

    [Fact]
    public void F07UsesAllPartsStableTiesAndNoStaleGeometry()
    {
        var a = MakeLine(2, new[] { 1.0, 3, 4 }, new[] { 2.0, 4, 5 });
        var b = MakeLine(1, new[] { 0.0, 2, 3 }, new[] { 1.0, 3, 4 });
        a.SubElements.Add(new List<double[]> { new[] { -1.0, 1, 7 }, new[] { 3.0, 5, -3 } });
        var missing = new LineCandidate { SubElements = null };
        Assert.Equal(new[] { -1.0, 1, -3 }, a.RangeLow);
        Assert.Equal(new[] { a, b, missing }, Tool2Controller.SortByF07(new[] { missing, b, a }));
        a.SubElements.RemoveAt(1);
        Assert.Equal(new[] { b, a }, Tool2Controller.SortByF07(new[] { a, b }));
        var twin = MakeLine(1, b.StartPt, b.EndPt);
        twin.AttachmentPathKey = null;
        Assert.True(twin.SameIdentity(b));
        Assert.Equal(new[] { twin, b }, Tool2Controller.SortByF07(new[] { twin, b }));
        twin.ClipSegmentIndex = 1;
        Assert.False(twin.SameIdentity(b));
    }

    [Fact]
    public void LayerRefreshDeduplicatesNewSnapshotsWithoutLosingAttachmentIdentity()
    {
        var ctrl = new Tool2Controller(new FakeHost()) { SelectedLayer = "Road" };
        var models = Models();
        ctrl.ModelSelection.Initialize(models, "Default");
        var line = MakeLine(1, new[] { 0.0, 0, 0 }, new[] { 0.0, 2, 0 });
        var reference = MakeLine(1, line.StartPt, line.EndPt);
        reference.AttachmentPathKey = "1";
        ctrl.Start(ConvertModeKind.ByLayer, models, new[] { line });
        ctrl.RefreshAfterDisplayChange(models, new[] { line, reference, reference });
        Assert.Equal(new[] { line, reference }, ctrl.Candidates);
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

    /// <summary>
    /// 2026-12-26 两次宿主崩溃的回归：按图层纳入的不支持类型（共享单元、圆弧、文字等）没有直线几何，
    /// 右键完成选择（整组基准）与再次点击该对象（人工排除）都曾因读取其端点抛出未处理异常。
    /// </summary>
    [Fact]
    public void T2_CandidatesWithoutLinearGeometry_NeverHaveTheirEndpointsRead()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var models = Models();
        LineCandidate Cell(long id) => new LineCandidate
        {
            TargetModel = "Default", TargetModelId = 1, SourceElementId = id, LayerName = "Road",
            IsSupportedType = false, SubElements = new List<List<double[]>>(),
        };
        foreach (var mode in new[] { BaseMode.MinGroup, BaseMode.MaxGroup, BaseMode.MinPerLine })
        {
            var t2 = new Tool2Controller(host) { Definition = Def1(), BaseMode = mode, SelectedLayer = "Road" };
            t2.ModelSelection.Initialize(models, "Default");
            var cell = Cell(7);
            var line = MakeLine(1, new[] { 0.0, 2.0, 0 }, new[] { 0.0, 8.0, 0 });
            var oblique = MakeLine(3, new[] { 5.0, -5.0, 0 }, new[] { 8.0, 1.0, 0 });   // 无效但有几何：仍参与整组基准
            t2.Start(ConvertModeKind.ByLayer, models, new[] { cell, line, oblique });   // 无几何者排在最前
            Assert.Equal(3, t2.Candidates.Count);
            Assert.False(cell.HasEndpoints);
            Assert.Equal("V-21-1", cell.RejectCode);

            // 右键完成选择：17:55 的崩溃点
            Assert.False(t2.FinishSelection(models));
            Assert.Equal("S4", t2.Stage);
            bool group = mode != BaseMode.MinPerLine;
            if (group)
            {
                Assert.Equal(mode == BaseMode.MinGroup ? -5.0 : 8.0, t2.ComputeGroupBase("Default").Value, 9);
                Assert.Single(t2.GetBaseCrossMarkerPoints("Default"));
            }
            else Assert.Single(t2.GetBaseCrossMarkerPoints("Default"));   // 逐线：仅有效线元

            // 回到选择阶段，再次点击已在候选集中的无几何对象：17:59 的崩溃点
            Assert.False(t2.HandleRightReset(models));
            Assert.Equal("SEL", t2.Stage);
            Assert.Equal("V-24b", t2.ClickLineInSelectionStage(Cell(7), models));
            Assert.True(cell.ManuallyExcluded);

            // 显示状态刷新时同一对象重新出现：仍按人工排除处理，不读取端点
            t2.RefreshAfterDisplayChange(models, new[] { Cell(7), Cell(8) });
            Assert.Equal(4, t2.Candidates.Count);
            Assert.False(t2.Candidates.Single(c => c.SourceElementId == 8).ManuallyExcluded);
            Assert.False(t2.FinishSelection(models));
            Assert.Equal("S4", t2.Stage);
            Assert.True(t2.ConfirmBaseElevationToPreview(models));
            Assert.Equal(line, t2.GetPreviewCandidates("Default").Single());
        }

        // 候选集中只有无几何对象：整组基准无值，不进入基准阶段，也不抛异常
        var only = new Tool2Controller(host) { Definition = Def1(), BaseMode = BaseMode.MinGroup, SelectedLayer = "Road" };
        only.ModelSelection.Initialize(models, "Default");
        only.Start(ConvertModeKind.ByLayer, models, new[] { Cell(7) });
        Assert.False(only.FinishSelection(models));
        Assert.Equal("SEL", only.Stage);
        Assert.Null(only.ComputeGroupBase("Default"));
        Assert.Empty(Tool2Controller.SortByF07(new[] { Cell(7) }).First().SubElements);

        // 图层上同时有 X、Y 两个方向的线元：先进入轴向确认，确认轴向时计算整组基准——18:17 的崩溃点
        var axis = new Tool2Controller(host) { Definition = Def1(), BaseMode = BaseMode.MinGroup, SelectedLayer = "Road" };
        axis.ModelSelection.Initialize(models, "Default");
        axis.Start(ConvertModeKind.ByLayer, models, new[]
        {
            Cell(7), MakeLine(1, new[] { 0.0, 2.0, 0 }, new[] { 0.0, 8.0, 0 }), MakeLine(2, new[] { 1.0, 0.0, 0 }, new[] { 6.0, 0.0, 0 }),
        });
        Assert.False(axis.FinishSelection(models));
        Assert.Equal("AXIS", axis.Stage);
        axis.CycleAxisOption(1);
        Assert.True(axis.ConfirmAxisFromMenu(models));
        Assert.Equal("S4", axis.Stage);
        Assert.Equal(Axis.Y, axis.LockedAxis);
        Assert.Equal(0.0, axis.ComputeGroupBase("Default").Value, 9);   // 含另一方向的线元（无效未排除），不含无几何对象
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

    [Fact]
    public void TC_T2_BySelectionLayers_ExpandsOnClickBoxStartAndModelToggle()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var models = new List<ModelDescriptor>
        {
            new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Default", Kind = DgnModelKind.Design, Is3D = true },
            new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Model2", Kind = DgnModelKind.Design, Is3D = true },
        };

        LineCandidate MakeLine(string model, int mid, long id, string layer, double x) => new LineCandidate
        {
            TargetModel = model,
            TargetModelId = mid,
            SourceIdentityKey = $"F|{model}|{id}",
            SourceElementId = id,
            LayerName = layer,
            IsSupportedType = true,
            SubElements = new List<List<double[]>> { new List<double[]> { new[] { x, 0.0, 0.0 }, new[] { x, 5.0, 0.0 } } },
        };

        var allPool = new[]
        {
            MakeLine("Default", 1, 101, "L_RulerSrc", 0),
            MakeLine("Default", 1, 102, "L_RulerSrc", 2),
            MakeLine("Default", 1, 103, "L_Other", 4),
            MakeLine("Model2", 2, 201, "L_RulerSrc", 6),
        };

        var t2 = new Tool2Controller(host) { Definition = Def1() };
        t2.ModelSelection.Initialize(models, "Default");
        t2.LayerLinesCollector = (ms, layers) =>
        {
            var eff = new HashSet<string>(t2.EffectiveTargetModels(ms));
            var ls = new HashSet<string>(layers, System.StringComparer.OrdinalIgnoreCase);
            return allPool.Where(p => eff.Contains(p.TargetModel) && ls.Contains(p.LayerName))
                          .Select(p => MakeLine(p.TargetModel, p.TargetModelId, p.SourceElementId, p.LayerName, p.StartPt[0]));
        };

        // 无预选启动“选择集对应的图层”，在 SEL 点选 101 → 同图层 101、102 全部自动加入，L_Other 不加入
        t2.Start(ConvertModeKind.BySelectionLayers, models, null);
        Assert.Empty(t2.Candidates);
        Assert.Equal("V-24a", t2.ClickLineInSelectionStage(MakeLine("Default", 1, 101, "L_RulerSrc", 0), models));
        Assert.Equal(2, t2.Candidates.Count(c => c.IsActiveCandidate));
        Assert.Contains("L_RulerSrc", t2.SelectionModeLayers);

        // 再次点击已加入的 102 → 仅排除该单条线元（V-10b）
        Assert.Equal("V-24b", t2.ClickLineInSelectionStage(MakeLine("Default", 1, 102, "L_RulerSrc", 2), models));
        Assert.Single(t2.Candidates, c => c.IsActiveCandidate);

        // 勾选 Model2 后刷新 → 自动补收 Model2 同图层 201；取消勾选 Model2 → 自动移除 201
        t2.ModelSelection.SetChecked(models, 2, true);
        t2.RefreshAfterDisplayChange(models, t2.LayerLinesCollector(models, t2.SelectionModeLayers));
        Assert.Equal(2, t2.Candidates.Count(c => c.IsActiveCandidate)); // Default:101 + Model2:201（102 保持人工排除）

        t2.ModelSelection.SetChecked(models, 2, false);
        t2.RefreshAfterDisplayChange(models, t2.LayerLinesCollector(models, t2.SelectionModeLayers));
        Assert.Single(t2.Candidates, c => c.IsActiveCandidate);
    }

    // MARK-01 / T2-PREV-06：整组基准只完整预览代表线元，其余有效线元画逻辑中心线；逐线模式全部完整预览
    [Fact]
    public void MARK_01_T2_GroupMode_FollowersAreValidLinesOtherThanRepresentative()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1(), BaseMode = BaseMode.MinGroup, SelectedLayer = "Road" };
        var models = Models();
        t2.ModelSelection.Initialize(models, "Default");
        var a = MakeLine(1, new[] { 0.0, 2.0, 0 }, new[] { 0.0, 8.0, 0 });
        var b = MakeLine(2, new[] { 2.0, 4.0, 0 }, new[] { 2.0, 10.0, 0 });
        var c = MakeLine(3, new[] { 4.0, 1.0, 0 }, new[] { 4.0, 6.0, 0 });
        var invalid = MakeLine(4, new[] { 6.0, 0.0, 0 }, new[] { 9.0, 4.0, 0 });   // 斜线：无效但未排除，不生成标尺
        t2.Start(ConvertModeKind.ByLayer, models, new[] { a, b, c, invalid });
        Assert.False(t2.FinishSelection(models));
        Assert.True(t2.ConfirmBaseElevationToPreview(models));
        Assert.Equal("S5", t2.Stage);

        var representative = Assert.Single(t2.GetPreviewCandidates("Default"));
        var followers = t2.GetGroupFollowerCandidates("Default");
        Assert.Equal(2, followers.Count);
        Assert.DoesNotContain(representative, followers);
        Assert.DoesNotContain(invalid, followers);
        Assert.Empty(t2.GetGroupFollowerCandidates("ModelB"));

        t2.BaseMode = BaseMode.MinPerLine;
        Assert.Equal(3, t2.GetPreviewCandidates("Default").Count);
        Assert.Empty(t2.GetGroupFollowerCandidates("Default"));
    }
    // CIVIL-01 / T2-EXEC-06-A：带土木规则的 Civil 线元在取消“保留原始图元”时仍保留
    [Fact]
    public void T2_EXEC_06_CivilRuledLineIsKept_WhenKeepOriginalUnchecked()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1(), SelectedLayer = "Road", KeepOriginal = false };
        var models = Models();
        t2.ModelSelection.Initialize(models, "Default");

        // 同一图层的两条本地线元：601 带土木规则（Civil），602 为普通线元
        var civil = MakeLine(601, new[] { 0.0, 0, 0 }, new[] { 0.0, 5, 0 });
        civil.IsCivil = true;
        var plain = MakeLine(602, new[] { 3.0, 0, 0 }, new[] { 3.0, 5, 0 });
        t2.Start(ConvertModeKind.ByLayer, models, new[] { civil, plain });
        t2.FinishSelection(models);
        Assert.True(t2.ConfirmBaseElevationToPreview(models));

        var deleted = new List<long>();
        var rep = t2.Execute(models, (m, id) => deleted.Add(id));

        Assert.Equal(2, rep.Success);            // 两条线元都生成标尺
        Assert.Equal(new long[] { 602 }, deleted); // 仅删除普通线元，Civil 线元保留
        Assert.Equal(0, rep.Degraded);           // 按规则保留不计降级
    }

    [Fact]
    public void T2_EXEC_06_AnyCivilSiblingProtectsTheSource()
    {
        var host = new FakeHost { ActiveModel = "Default" };
        var t2 = new Tool2Controller(host) { Definition = Def1(), SelectedLayer = "Road", KeepOriginal = false };
        var models = Models();
        t2.ModelSelection.Initialize(models, "Default");
        var first = MakeLine(601, new[] { 0.0, 0, 0 }, new[] { 0.0, 5, 0 });
        var sibling = MakeLine(601, new[] { 0.0, 6, 0 }, new[] { 0.0, 10, 0 });
        sibling.ClipSegmentIndex = 1;
        sibling.IsCivil = true;
        t2.Start(ConvertModeKind.ByLayer, models, new[] { first, sibling });
        t2.FinishSelection(models);
        Assert.True(t2.ConfirmBaseElevationToPreview(models));
        var deleted = new List<long>();
        Assert.Equal(2, t2.Execute(models, (m, id) => deleted.Add(id)).Success);
        Assert.Empty(deleted);
    }
}
