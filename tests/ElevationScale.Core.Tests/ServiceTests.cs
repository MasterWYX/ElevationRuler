using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Core.Workflow;
using Xunit;

public class ServiceTests
{
    static RulerDefinition Def(string id = "a0000000-0000-0000-0000-000000000001") => new RulerDefinition { DefinitionId = id };
    static (FakeHost, RulerService) Make() { var h = new FakeHost(); int n = 0; return (h, new RulerService(h) { NewGuid = () => $"c0000000-0000-0000-0000-{++n:000000000000}" }); }
    static RulerService.CreateRequest Req(string model = "Default") => new RulerService.CreateRequest
    { Model = model, Definition = Def(), Axis = Axis.Y, Start = new[] { 5.0, 0, 0 }, End = new[] { 5.0, 10, 0 }, C0 = 0, E0 = 0, K = 1, Source = SourceTool.Tool3, Mode = BaseMode.Draw };

    [Fact] public void Create_NamesAndComplete()
    {
        var (h, s) = Make();
        s.Create(new[] { Req(), Req() }, out var made);
        Assert.Equal(new[] { "T1_1m_AA00", "T1_1m_AA01" }, made.Select(m => m.GroupName));
        Assert.All(h.EnumerateRulers("Default"), r => Assert.Equal(RulerStatus.Complete, r.Assessment.Status));
        Assert.Equal(0, h.Undo);
    }

    [Fact] public void Create_CancelRollsBackAll()
    {
        var (h, s) = Make(); h.CancelAfter = 1;
        var rep = s.Create(new[] { Req(), Req() }, out var made);
        Assert.True(rep.Cancelled); Assert.Equal(0, rep.Success);
        Assert.Empty(made); Assert.Equal(0, h.ElementCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Removal_NeverExpandsAfterConfirmation(bool delete)
    {
        var (h, s) = Make();
        var models = new[] { new ModelDescriptor { Name = "Default", InternalId = 1, DisplayIndex = 1, Kind = DgnModelKind.Design, Is3D = true } };
        s.Create(new[] { Req() }, out _);
        var tool = new Tool6And8Controller(delete, h, s) { Scope = RangeScopeKind.AllRulers };
        tool.ModelSelection.Initialize(models, "Default");
        tool.Start(models);
        Assert.True(tool.RequestOpenConfirmDialog(models, out _));
        s.Create(new[] { Req() }, out var added);
        Assert.Equal(1, tool.ConfirmAndExecute(models).Success);
        Assert.Equal(added.Single().InstanceId, h.EnumerateRulers("Default").Single().Instance.InstanceId);
        Assert.Throws<HostException>(() => tool.ConfirmAndExecute(models));
    }

    [Fact] public void Removal_CancelAndCommitFailureRestoreElements()
    {
        var (h, s) = Make();
        s.Create(new[] { Req(), Req() }, out _);
        int count = h.ElementCount;
        var records = h.EnumerateRulers("Default").ToList();
        h.CancelAfter = 1;
        var rep = s.Delete(records, true, true, "", out int kept);
        Assert.True(rep.Cancelled); Assert.Equal(0, rep.Success); Assert.Equal(0, kept);
        Assert.Equal(count, h.ElementCount); Assert.Empty(h.Lines); Assert.Equal(0, h.Undo);
        h.CancelAfter = -1;
        h.FailNextOuterCommit = true;
        Assert.Throws<HostException>(() => s.Delete(records, true, false, "", out _));
        Assert.Equal(count, h.ElementCount); Assert.Equal(0, h.Undo);
    }

    [Fact] public void Create_PartialFailure()
    {
        var (h, s) = Make(); h.FailOnCreateModel = "B";
        var rep = s.Create(new[] { Req("A"), Req("B") }, out var made);
        Assert.Equal(1, rep.Success); Assert.Equal(1, rep.Failed); Assert.Single(made);
    }

    [Fact] public void Break_SecondSegmentNewNameAndId()
    {
        var (h, s) = Make(); s.Create(new[] { Req() }, out _);
        var r = h.EnumerateRulers("Default").Single();
        Assert.Equal(EditOutcome.Success, s.Break(r, 6, 4));
        var all = h.EnumerateRulers("Default").OrderBy(x => x.Instance.CMin).ToList();
        Assert.Equal("T1_1m_AA00", all[0].GroupName); Assert.Equal("T1_1m_AA01", all[1].GroupName);
        Assert.Equal(r.Instance.InstanceId, all[0].Instance.InstanceId);
        Assert.All(all, x => Assert.Equal(RulerStatus.Complete, x.Assessment.Status));
    }

    [Fact] public void Delete_KeepCenterline()
    {
        var (h, s) = Make(); s.Create(new[] { Req() }, out _);
        s.Delete(h.EnumerateRulers("Default").ToList(), true, true, "", out int kept);
        Assert.Equal(1, kept); Assert.Empty(h.GroupsIn("Default")); Assert.Equal(0, h.ElementCount);
        Assert.Equal(new[] { 5.0, 10, 0 }, h.Lines.Single().E);
    }

    [Fact] public void Explode_KeepsElements()
    {
        var (h, s) = Make(); s.Create(new[] { Req() }, out _);
        int before = h.ElementCount;
        s.Explode(h.EnumerateRulers("Default").ToList(), true);
        Assert.Empty(h.GroupsIn("Default")); Assert.Equal(before, h.ElementCount);
    }

    [Fact] public void Odd_OnThenRestore()
    {
        var (h, s) = Make(); s.Create(new[] { Req() }, out _);
        s.ToggleOdd(h.EnumerateRulers("Default").ToList(), out int on, out _);
        var r = h.EnumerateRulers("Default").Single();
        Assert.Equal(1, on); Assert.True(r.Instance.OddOnly); Assert.Equal(6, r.OddHiddenLabels.Count);   // 0,2,4,6,8,10 隐藏
        Assert.Equal(RulerStatus.Complete, r.Assessment.Status);
        s.ToggleOdd(h.EnumerateRulers("Default").ToList(), out _, out int restored);
        Assert.Equal(1, restored); Assert.Empty(h.EnumerateRulers("Default").Single().OddHiddenLabels);
    }

    [Fact] public void Sync_RebuildsAndClearsOdd()
    {
        var (h, s) = Make(); s.Create(new[] { Req() }, out _);
        var lib = DefinitionLibraryTestFactory.WithDefs(new RulerDefinition { DefinitionId = Def().DefinitionId, LeftWidth = 0.1 });
        var rep = s.Sync(h.EnumerateRulers("Default").ToList(), lib);
        Assert.Equal(1, rep.Success);
        Assert.Equal(0.1, h.EnumerateRulers("Default").Single().Instance.Snapshot.LeftWidth);
    }

    [Fact] public void FlowEngine_Tool3()
    {
        var f = new FlowEngine("tool3", System.IO.File.ReadAllText(System.IO.Path.Combine(TestPaths.Root, "src/ElevationScale.Core/Workflow/flows.json")));
        Assert.Equal("V-150", f.Prompt);
        f.Fire("left_blank", new Dictionary<string, bool> { ["definition_selected"] = true });
        Assert.Equal("V-151", f.Prompt);
        Assert.True(f.Fire("right").To == "S1");
        Assert.True(f.Fire("right").Exit);
    }
}

static class DefinitionLibraryTestFactory
{
    public static DefinitionLibrary WithDefs(params RulerDefinition[] defs)
    {
        var fs = new MemFs { Text = DefinitionLibrary.BuildDocument(defs).ToString() };
        return DefinitionLibrary.Open("lib.xml", fs);
    }
    sealed class MemFs : ILibraryFileAccess
    {
        public string Text;
        public bool IsDirectory(string p) => false; public bool Exists(string p) => true; public bool IsWritable(string p) => true;
        public string ReadAllText(string p) => Text; public void WriteAllTextAtomic(string p, string t) => Text = t;
    }
}

static class TestPaths
{
    public static string Root
    {
        get { var d = new System.IO.DirectoryInfo(System.AppContext.BaseDirectory); while (d != null && !System.IO.Directory.Exists(System.IO.Path.Combine(d.FullName, "src"))) d = d.Parent; return d.FullName; }
    }
}
