using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using Xunit;

public class InteractionTests
{
    [Theory]
    [InlineData("", "Arial 3.5 mm Ctr Bot|Arial 0.5 mm Ctr Bot|Civil-Title|桥梁_标注")]
    [InlineData("arial 3.5", "Arial 3.5 mm Ctr Bot")]        // 多关键字、忽略大小写
    [InlineData("bot 3.5", "Arial 3.5 mm Ctr Bot")]          // 与顺序无关
    [InlineData("ＡＲＩＡＬ35", "Arial 3.5 mm Ctr Bot")]      // 全角、忽略符号
    [InlineData("cvttl", "Civil-Title")]                     // 按顺序的缩写
    [InlineData("桥标", "桥梁_标注")]
    [InlineData("zz", "")]
    [InlineData("###", "")]
    public void FuzzySearchReturnsOnlyTheClosestLevel(string query, string expected)
    {
        var all = new[] { "Arial 3.5 mm Ctr Bot", "Arial 0.5 mm Ctr Bot", "Civil-Title", "桥梁_标注" };
        Assert.Equal(expected, string.Join("|", FuzzySearch.Filter(all, x => x, query)));
    }

    [Fact]
    public void FuzzySearchDoesNotAssembleAMatchAcrossTemplateFolders()
    {
        var paths = new[] { @"Linear\Boundaries\BNDY_Commencing Line", @"Linear\Curb\Road_Curb_Flowline" };
        Assert.Equal(new[] { paths[1] }, FuzzySearch.Filter(paths, x => x, "road cl"));
    }

    static (double, double)[] L(double x0, double y0, double x1, double y1) => new[] { (x0, y0), (x1, y1) };

    [Fact]
    public void BoxLeftToRightNeedsFullContainment_RightToLeftAcceptsCrossing()
    {
        var window = new BoxSelector(0, 0, 10, 10);
        Assert.False(window.Crossing);
        Assert.True(window.AcceptsPolyline(L(1, 1, 9, 9)));
        Assert.False(window.AcceptsPolyline(L(1, 1, 11, 9)));

        var crossing = new BoxSelector(10, 10, 0, 0);
        Assert.True(crossing.Crossing);
        Assert.True(crossing.AcceptsPolyline(L(-5, 5, 15, 5)));   // 两端都在框外但穿过
        Assert.False(crossing.AcceptsPolyline(L(-5, 8, 2, 15)));  // 仅包围盒重叠，线段未碰到框
        Assert.True(crossing.MayAccept(-5, 8, 2, 15));
    }

    [Fact]
    public void ArrowKeysChooseEnterAppliesResetCancels()
    {
        var applied = new List<string>();
        var groups = new[]
        {
            new OptionGroup { Title = "模式", Labels = new[] { "a", "b", "c" }, Current = 0, Apply = i => applied.Add("m" + i) },
            new OptionGroup { Title = "轴向", Labels = new[] { "x", "y" }, Current = 1, Apply = i => applied.Add("a" + i) },
        };
        var c = new OptionCursor();
        Assert.False(c.Move(new OptionGroup[0], false, 1));
        Assert.False(c.Accept());                      // 无待选项时 Enter 不推进

        c.Move(groups, false, 1);
        Assert.Equal(("模式", 1), (c.Active.Title, c.Index));
        c.Move(groups, false, 1);
        Assert.Empty(applied);                         // 切换过程不提交
        Assert.True(c.Accept());
        Assert.Equal(new[] { "m2" }, applied);
        Assert.False(c.Pending);

        c.Move(groups, false, -1);
        Assert.Equal(2, c.Index);                      // 向上循环
        c.Move(groups, true, 1);
        Assert.Equal(("轴向", 1), (c.Active.Title, c.Index));
        c.Cancel();
        Assert.Single(applied);
    }

    [Fact]
    public void ManyRulersKeepEveryRulerWhileThinningLabels()
    {
        var d = new RulerDefinition();
        List<Member> One() => RulerGeometry.Build(d, new RulerPlacement { CMin = 0, CMax = 20, C0 = 0, E0 = 0 });
        var few = PreviewBudget.Select(new[] { One(), One() }, out bool simplified);
        Assert.False(simplified);
        Assert.Equal(One().Count, few[0].Count);

        var many = PreviewBudget.Select(Enumerable.Range(0, 40).Select(_ => One()).ToList(), out simplified);
        Assert.True(simplified);
        Assert.Equal(40, many.Count);
        Assert.All(many, r => Assert.Contains(r, m => m.Role == MemberRole.Outline));
        Assert.True(many.Sum(r => r.Count) < 500);
        Assert.All(many, r => Assert.Contains(r, m => m.Role == MemberRole.LeftLabel));
    }

    [Fact]
    public void ReasonsShowOnlyTheActualCause()
    {
        var text = Messages.Format("V-73", new Dictionary<string, object> { ["原因"] = "已锁定" });
        Assert.Equal("该元素不是可编辑的高程标尺：已锁定", text);
        Assert.StartsWith("不支持的元素类型：请选择", Messages.Format("V-21-1"));
    }
}