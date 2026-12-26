using System.Collections.Generic;
using System.Linq;
using System.Xml.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Library;
using Xunit;

public class Tool1ManagerTests
{
    sealed class MemFs : ILibraryFileAccess
    {
        public string Text;
        public bool Writable = true;
        public bool ExistsFlag = true;
        public bool IsDirectory(string p) => false;
        public bool Exists(string p) => ExistsFlag;
        public bool IsWritable(string p) => Writable;
        public string ReadAllText(string p) => Text;
        public void WriteAllTextAtomic(string p, string t) => Text = t;
    }

    static (DefinitionLibrary Lib, MemFs Fs) MakeLib(params RulerDefinition[] defs)
    {
        var fs = new MemFs { Text = DefinitionLibrary.BuildDocument(defs).ToString() };
        return (DefinitionLibrary.Open("C:\\cfg\\scale.xml", fs), fs);
    }

    [Fact]
    public void TC_EL_02_MissingLibraryBlocksOnlyDependentOperations()
    {
        var lib = DefinitionLibrary.Open("1", new MemFs { ExistsFlag = false });
        foreach (var tool in new[] { 1, 2, 3, 5 })
            Assert.Equal((Availability.Disabled, "V-60"), LibraryGate.Check(lib, tool));
        Assert.Equal((Availability.Disabled, "V-60"), LibraryGate.Check(lib, 4, "in"));
        Assert.Equal((Availability.NoWriteOnly, "V-60"), LibraryGate.Check(lib, 4, "cp"));
        foreach (var tool in new[] { 6, 7, 8 })
        {
            Assert.False(LibraryGate.RequiresLibrary(tool));
            Assert.Equal(Availability.Available, LibraryGate.Check(null, tool).Availability);
        }
        foreach (var mode in new[] { "se", "br", "od", "np" })
            Assert.Equal(Availability.Available, LibraryGate.Check(null, 4, mode).Availability);
    }

    [Fact]
    public void TC_EL_03_EmptyWritableLibraryAllowsCreatingDefinitionsButNotUsingThem()
    {
        var (lib, _) = MakeLib();
        Assert.Equal(Availability.Available, LibraryGate.Check(lib, 1).Availability);
        Assert.Equal(Availability.Available, LibraryGate.Check(lib, 4, "in").Availability);
        Assert.Equal(Availability.Available, LibraryGate.Check(lib, 4, "cp").Availability);
        foreach (var tool in new[] { 2, 3, 5 })
            Assert.Equal((Availability.Disabled, "V-61"), LibraryGate.Check(lib, tool));
    }

    [Fact]
    public void RejectNonFiniteAndNearZeroInputsBeforePreview()
    {
        foreach (var invalid in new[] { double.NaN, double.PositiveInfinity, double.NegativeInfinity })
        {
            var d = new RulerDefinition { ElevationStep = invalid, LeftWidth = invalid, LeftTickLength = invalid,
                LabelDistance = invalid, TextHeightMm = invalid };
            Assert.Equal(5, DefinitionValidator.Validate(d).Count);
        }
        Assert.NotEmpty(DefinitionValidator.Validate(new RulerDefinition { ElevationStep = 1e-15 }));
    }

    [Fact]
    public void TC_T1_06_SecondarySuggestedNames_IncrementWithoutStacking()
    {
        int seq = 0;
        var (lib, _) = MakeLib();
        var m = new ManagerModel(lib, () => $"a0000000-0000-0000-0000-{++seq:000000000000}");

        Assert.Equal("1m", m.SuggestSecondaryName(1));
        var (d0, err0) = m.New(1, "桥梁");
        Assert.Null(err0);
        Assert.Contains(d0.DefinitionId, m.Dirty);
        Assert.Equal("桥梁_1", m.SuggestSecondaryName(1));

        // 采用建议名称连续新建两次 → 桥梁_1、桥梁_2，下一建议 桥梁_3（不叠加 _1_1）
        var (d1, err1) = m.New(1, m.SuggestSecondaryName(1));
        Assert.Null(err1);
        Assert.Equal("桥梁_1", d1.Name);
        Assert.Equal("桥梁_2", m.SuggestSecondaryName(1));

        var (d2, err2) = m.New(1, m.SuggestSecondaryName(1));
        Assert.Null(err2);
        Assert.Equal("桥梁_2", d2.Name);
        Assert.Equal("桥梁_3", m.SuggestSecondaryName(1));

        // 手动输入“立面”新建后，建议变为“立面_1”
        var (_, err3) = m.New(1, "立面");
        Assert.Null(err3);
        Assert.Equal("立面_1", m.SuggestSecondaryName(1));
    }

    [Fact]
    public void TC_EL_04_05_06_CorruptNeverOverwrites_ReadOnlyBlocksWrite_WriteFailureKeepsWorkingAndExports()
    {
        // 损坏 XML：V-64，绝不覆盖原文件
        var corruptFs = new MemFs { Text = "<Broken><Unclosed>" };
        var corruptLib = DefinitionLibrary.Open("C:\\bad.xml", corruptFs);
        Assert.Equal(LibraryState.Corrupt, corruptLib.State);
        Assert.Equal("V-64", corruptLib.StateMessageId);
        Assert.Equal("V-64", corruptLib.Save());
        Assert.Equal("<Broken><Unclosed>", corruptFs.Text);

        // 打开时可写，保存前变为只读 → V-63，界面修改保留，仍可导出修改内容
        var (lib, fs) = MakeLib(new RulerDefinition { DefinitionId = "a0000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" });
        var m = new ManagerModel(lib);
        m.Edit("a0000000-0000-0000-0000-000000000001", d => d.ElevationStep = 2.0);
        fs.Writable = false;
        Assert.Equal("V-63", m.Save());
        Assert.True(m.HasUnsaved);
        string exported = m.ExportWorking("a0000000-0000-0000-0000-000000000001");
        var exportedDef = DefinitionLibrary.ParseDocument(XDocument.Parse(exported), strictStructure: false).Single();
        Assert.Equal(2.0, exportedDef.ElevationStep);
    }

    [Fact]
    public void TC_EL_07_ExportedSubsetOpensAsLibrary_MissingCategoriesAreEmpty()
    {
        var (lib, _) = MakeLib(
            new RulerDefinition { DefinitionId = "a0000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m" },
            new RulerDefinition { DefinitionId = "a0000000-0000-0000-0000-000000000002", StyleNo = 3, Name = "2m", ElevationStep = 2.0 });

        // 按分类导出、按单个定义导出的文件都只含一个分类，仍是合法定义库
        foreach (var exported in new[] { lib.Export(style: 1), lib.Export("a0000000-0000-0000-0000-000000000002") })
        {
            Assert.Single(XDocument.Parse(exported).Root.Elements("Category"));
            var fs = new MemFs { Text = exported };
            var opened = DefinitionLibrary.Open("C:\\cfg\\subset.xml", fs);
            Assert.Equal(LibraryState.Writable, opened.State);
            Assert.Null(opened.StateMessageId);
            Assert.Single(opened.Definitions);
            Assert.Equal(exported, fs.Text);   // 打开不改写文件

            // 保存时补齐为五个固定分类，定义不变
            Assert.Null(opened.Save());
            Assert.Equal(DefinitionLibrary.CategoryNames,
                XDocument.Parse(fs.Text).Root.Elements("Category").Select(c => (string)c.Attribute("name")).ToList());
            Assert.Equal(opened.Definitions.Single().DefinitionId,
                DefinitionLibrary.Open("C:\\cfg\\subset.xml", fs).Definitions.Single().DefinitionId);
        }

        // 分类重复、出现固定分类以外的分类、分类无名称、根节点不符：仍判为损坏
        string Cat(string name) => $"<Category name=\"{name}\" />";
        foreach (var bad in new[]
        {
            $"<ElevationScaleLibrary version=\"1\">{Cat("样式01")}{Cat("样式01")}</ElevationScaleLibrary>",
            $"<ElevationScaleLibrary version=\"1\">{Cat("样式01")}{Cat("样式06")}</ElevationScaleLibrary>",
            "<ElevationScaleLibrary version=\"1\"><Category /></ElevationScaleLibrary>",
            $"<Other>{Cat("样式01")}</Other>",
        })
        {
            var corrupt = DefinitionLibrary.Open("C:\\cfg\\bad.xml", new MemFs { Text = bad });
            Assert.Equal(LibraryState.Corrupt, corrupt.State);
            Assert.Equal("V-64", corrupt.StateMessageId);
        }
    }

    [Fact]
    public void TC_IE_02_04_06_ImportDeduplicatesRenamesPreservesSecondaryAndDeterministicGuids()
    {
        var (lib1, _) = MakeLib(new RulerDefinition { DefinitionId = "10000000-0000-0000-0000-000000000001", StyleNo = 1, Name = "1m", ElevationStep = 1.0 });
        var m1 = new ManagerModel(lib1, () => "90000000-0000-0000-0000-000000000099");
        m1.Secondary[1].ElevationStep = 3.5; // 二级临时参数在导入后必须保留

        var incoming = new List<RulerDefinition>
        {
            // 同名同参数 → 跳过并沿用已有 ID
            new RulerDefinition { DefinitionId = "20000000-0000-0000-0000-000000000002", StyleNo = 1, Name = "1M", ElevationStep = 1.0 },
            // 同名不同参数（含重复业务键 2 个候选 GUID，取字符序最小可用 GUID）→ 1m_A0
            new RulerDefinition { DefinitionId = "{30000000-0000-0000-0000-000000000009}", StyleNo = 1, Name = "1m", ElevationStep = 1.5, ElementTemplate = @"Road\MissingTpl" },
            new RulerDefinition { DefinitionId = "30000000-0000-0000-0000-000000000003", StyleNo = 1, Name = "1m", ElevationStep = 1.5, ElementTemplate = @"Road\MissingTpl" },
            // 非法分类 → UnknownCategory
            new RulerDefinition { DefinitionId = "40000000-0000-0000-0000-000000000004", StyleNo = 0, Name = "非法" },
        };

        var (items, err) = m1.Import(incoming);
        Assert.Null(err);
        Assert.Equal(3.5, m1.Secondary[1].ElevationStep); // IE-22 二级临时参数保留
        var renamed = m1.In(1).Single(d => d.Name == "1m_A0");
        Assert.Equal("30000000-0000-0000-0000-000000000003", renamed.DefinitionId); // IE-34-C 最小规范化 GUID

        string report = ManagerModel.FormatImportReport(items, tpl => false, ts => true);
        Assert.Contains("[样式01]", report);
        Assert.Contains("改名导入 1", report);
        Assert.Contains(@"Road\MissingTpl", report);
    }
}
