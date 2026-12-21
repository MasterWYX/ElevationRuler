using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using Xunit;

public class TemplateAndModelTests
{
    sealed class FakeElem { public string AppliedTemplatePath; public FakeDgn File; }
    sealed class FakeDgn { public string Name; public List<string> CopiedPaths = new List<string>(); }
    sealed class FakeTpl { public string Path; public bool InTarget; }

    sealed class FakePlacementBackend : ITemplatePlacementBackend<FakeElem, FakeDgn, FakeTpl>
    {
        public Dictionary<string, FakeTpl> Available = new Dictionary<string, FakeTpl>(StringComparer.Ordinal);
        public bool FailCopy;
        public bool FailApply;
        public int FindCalls, CopyCalls, ApplyCalls;

        public FakeDgn GetTargetFile(FakeElem element) => element?.File;

        public FakeTpl FindTemplateByPath(string path)
        {
            FindCalls++;
            return Available.TryGetValue(path, out var t) ? t : null;
        }

        public FakeTpl CopyTemplateToFile(FakeTpl template, FakeDgn targetFile, ref bool copyRequired)
        {
            CopyCalls++;
            if (FailCopy) return null;
            copyRequired = true;
            targetFile.CopiedPaths.Add(template.Path);
            return new FakeTpl { Path = template.Path, InTarget = true };
        }

        public bool ApplyTemplateDefaultsToElement(ref FakeElem element, FakeTpl template, bool addTemplateRef)
        {
            ApplyCalls++;
            if (FailApply || !template.InTarget || !addTemplateRef) return false;
            element.AppliedTemplatePath = template.Path;
            return true;
        }
    }

    [Fact]
    public void TPL02_CollectFromRawTree_FiltersGroupsAndEmptyAndDeduplicates()
    {
        var roots = new List<RawTemplateNode>
        {
            new RawTemplateNode
            {
                Name = "Road", HasTemplateTag = true, AllowChildren = true, FullPath = "Road",
                Children = new List<RawTemplateNode>
                {
                    new RawTemplateNode
                    {
                        Name = "Cut", HasTemplateTag = true, AllowChildren = true, FullPath = @"Road\Cut",
                        Children = new List<RawTemplateNode>
                        {
                            new RawTemplateNode { Name = "Main", HasTemplateTag = true, AllowChildren = false, FullPath = @"Road\Cut\Main" },
                            new RawTemplateNode { Name = "Empty", HasTemplateTag = true, AllowChildren = false, FullPath = "   " },
                        }
                    },
                    new RawTemplateNode
                    {
                        Name = "Fill", HasTemplateTag = true, AllowChildren = true, FullPath = @"Road\Fill",
                        Children = new List<RawTemplateNode>
                        {
                            new RawTemplateNode { Name = "Main", HasTemplateTag = true, AllowChildren = false, FullPath = @"Road\Fill\Main" },
                            new RawTemplateNode { Name = "Dup", HasTemplateTag = true, AllowChildren = false, FullPath = @"Road\Cut\Main" },
                        }
                    }
                }
            },
            new RawTemplateNode { Name = "NoTag", HasTemplateTag = false, AllowChildren = false, FullPath = "Ghost" }
        };

        var paths = TemplateCatalog.CollectFromRawTree(roots);
        Assert.Equal(new[] { @"Road\Cut\Main", @"Road\Fill\Main" }, paths);
    }

    [Fact]
    public void TPL02_NullCatalog_ThrowsExplicitException_NeverEmptyList()
    {
        var ex = Assert.Throws<TemplateCatalogException>(() => TemplateCatalog.CollectFromRawTree(null));
        Assert.Contains("读取元素模板目录失败", ex.Message);
    }

    [Fact]
    public void TPL02_Placement_EmptyPath_DoesNotTouchDgnOrTemplateMgr()
    {
        var backend = new FakePlacementBackend();
        var dgn = new FakeDgn { Name = "A.dgn" };
        var elem = new FakeElem { File = dgn };

        bool applied = TemplatePlacementEngine.ApplyOnPlacement(backend, ref elem, "");
        Assert.False(applied);
        Assert.Equal(0, backend.FindCalls);
        Assert.Equal(0, backend.CopyCalls);
        Assert.Equal(0, backend.ApplyCalls);
        Assert.Empty(dgn.CopiedPaths);
    }

    [Fact]
    public void TPL02_Placement_CopiesTemplateToTargetFileAndAppliesCopiedNode()
    {
        var backend = new FakePlacementBackend();
        backend.Available[@"Road\Cut\Main"] = new FakeTpl { Path = @"Road\Cut\Main", InTarget = false };
        var dgn = new FakeDgn { Name = "Target.dgn" };
        var elem = new FakeElem { File = dgn };

        bool applied = TemplatePlacementEngine.ApplyOnPlacement(backend, ref elem, @"Road\Cut\Main");
        Assert.True(applied);
        Assert.Equal(1, backend.FindCalls);
        Assert.Equal(1, backend.CopyCalls);
        Assert.Equal(1, backend.ApplyCalls);
        Assert.Equal(new[] { @"Road\Cut\Main" }, dgn.CopiedPaths);
        Assert.Equal(@"Road\Cut\Main", elem.AppliedTemplatePath);
    }

    [Fact]
    public void TPL02_Placement_FindCopyApplyFailures_ReportExactPath_NeverSilentFallback()
    {
        var dgn = new FakeDgn { Name = "Target.dgn" };
        var elem = new FakeElem { File = dgn };

        // 1. 查找失败
        var b1 = new FakePlacementBackend();
        var ex1 = Assert.Throws<TemplateApplyException>(() => TemplatePlacementEngine.ApplyOnPlacement(b1, ref elem, @"Road\Missing\Main"));
        Assert.True(ex1.NotFound);
        Assert.Contains(@"Road\Missing\Main", ex1.Message);

        // 2. 复制失败
        var b2 = new FakePlacementBackend { FailCopy = true };
        b2.Available[@"Road\Cut\Main"] = new FakeTpl { Path = @"Road\Cut\Main" };
        var ex2 = Assert.Throws<TemplateApplyException>(() => TemplatePlacementEngine.ApplyOnPlacement(b2, ref elem, @"Road\Cut\Main"));
        Assert.False(ex2.NotFound);
        Assert.Contains(@"Road\Cut\Main", ex2.Message);
        Assert.Contains("复制", ex2.Message);

        // 3. 应用失败
        var b3 = new FakePlacementBackend { FailApply = true };
        b3.Available[@"Road\Fill\Main"] = new FakeTpl { Path = @"Road\Fill\Main" };
        var ex3 = Assert.Throws<TemplateApplyException>(() => TemplatePlacementEngine.ApplyOnPlacement(b3, ref elem, @"Road\Fill\Main"));
        Assert.Contains(@"Road\Fill\Main", ex3.Message);
        Assert.Contains("应用", ex3.Message);
        Assert.Null(elem.AppliedTemplatePath);
    }

    [Fact]
    public void MS_ModelSelection_FilterBatchKeepOneAndZAxisExclude2D()
    {
        var models = new List<ModelDescriptor>
        {
            new ModelDescriptor { InternalId = 1, DisplayIndex = 1, Name = "Design 2D", Kind = DgnModelKind.Design, Is3D = false },
            new ModelDescriptor { InternalId = 2, DisplayIndex = 2, Name = "Design 3D", Kind = DgnModelKind.Design, Is3D = true },
            new ModelDescriptor { InternalId = 3, DisplayIndex = 3, Name = "Drawing A", Kind = DgnModelKind.Drawing, Is3D = false },
        };
        var st = new ModelSelectionState();
        st.Initialize(models, "Design 2D");
        Assert.Equal(new[] { "Design 2D" }, st.EffectiveModelNames(models));

        // MS-06：取消最后一项保留并返回 V-32
        Assert.Equal("V-32", st.SetChecked(models, 1, false));
        Assert.Equal(new[] { "Design 2D" }, st.EffectiveModelNames(models));

        // MS-02 / MS-03：过滤 Drawing Model 后全选只影响过滤结果
        st.ScopeFilter = "Drawing Model";
        Assert.Null(st.ApplyBatch(models, "all"));
        st.ScopeFilter = "所有Model";
        Assert.Equal(new[] { "Design 2D", "Drawing A" }, st.EffectiveModelNames(models));

        // MS-11：先勾选 3D + 2D，锁定 Z 轴后排除 2D 并返回 V-36 列表；解锁后恢复原勾选
        st.SetChecked(models, 2, true);
        var excluded = st.SetZAxisLock(models, true);
        Assert.Equal(new[] { "Design 2D", "Drawing A" }, excluded);
        Assert.Equal(new[] { "Design 3D" }, st.EffectiveModelNames(models));

        st.SetZAxisLock(models, false);
        Assert.Equal(new[] { "Design 2D", "Design 3D", "Drawing A" }, st.EffectiveModelNames(models));
    }
}
