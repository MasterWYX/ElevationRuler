using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core;
using Xunit;

// 与 verify/test_core.py 同一组向量；未在本环境编译运行，需在装有 .NET SDK 的机器执行 dotnet test。
public class FormulaTests
{
    [Theory]
    [InlineData(1.5, 0, "2")] [InlineData(-1.5, 0, "-2")] [InlineData(2.5, 0, "3")]
    [InlineData(-0.0001, 2, "0.00")] [InlineData(1.2345, 3, "1.235")] [InlineData(-0.4, 0, "0")]
    public void F19_Round(double v, int d, string s) => Assert.Equal(s, Formulas.FormatLabel(v, d));

    [Fact] public void F16_Grid_1_5m() =>
        Assert.Equal(new[] { 0, 1.5, 3, 4.5, 6, 7.5, 9 }, Formulas.GridElevations(0, 10, 1.5).Select(x => System.Math.Round(x, 9)));

    [Theory] [InlineData(3, 0, true)] [InlineData(2, 0, false)] [InlineData(2.5, 0, true)] [InlineData(3.4, 1, false)]
    public void F20_Odd(double v, int d, bool e) => Assert.Equal(e, Formulas.IsOddLabel(v, d));

    [Theory] [InlineData(1, 2, true)] [InlineData(1, 1, false)] [InlineData(1.5, 4, true)]
    public void F21_AllEven(double dh, int m, bool e) => Assert.Equal(e, Formulas.AllLabelsEven(dh, m));

    [Fact] public void F01_F18_RoundTrip() => Assert.Equal(31.5, Formulas.Elevation(Formulas.Coordinate(31.5, 100, 25, 2), 100, 25, 2), 9);
}

public class AutoAxisTests
{
    [Theory]
    [InlineData(5, 5, 0, false, Axis.Y)] [InlineData(5, 5.0008, 0, false, Axis.Y)] [InlineData(5, 5, 5, true, Axis.Y)]
    [InlineData(0, 5, 5, true, Axis.Z)] [InlineData(5, 0, 5, true, Axis.Z)] [InlineData(5, 3, 0, false, Axis.X)]
    [InlineData(5.002, 5, 0, false, Axis.X)]
    public void Resolve(double x, double y, double z, bool is3D, Axis e) => Assert.Equal(e, AutoAxis.Resolve(x, y, z, is3D));
    [Fact] public void ZeroVector() => Assert.Null(AutoAxis.Resolve(0, 0, 0, true));
}

public class NamingTests
{
    [Theory] [InlineData(0, "AA00")] [InlineData(100, "AB00")] [InlineData(67599, "ZZ99")] [InlineData(67600, "AAA000")]
    public void Sequence(long i, string s) { Assert.Equal(s, Naming.SequenceText(i)); Assert.Equal(i, Naming.SequenceIndex(s)); }
    [Fact] public void NoReuse() => Assert.Equal("T1_1m_AA07", Naming.NextInstanceName(1, "1m", "AA05", new HashSet<string> { "T1_1m_AA06" }).Name);
    [Fact] public void Derive() => Assert.Equal("1m_A2", Naming.Derive("1m", new[] { "1m_A0", "1M_a1" }));
    [Fact] public void Capacity() { Assert.Equal(250, Naming.DerivedSuffixes.Count); Assert.DoesNotContain(Naming.DerivedSuffixes, s => s.Contains("I")); }
}

public class EditTests
{
    [Fact] public void F10() { var r = EditOps.ShortenExtend(10, 0, -13, 0, 1e-5); Assert.True(r.Flipped); Assert.Equal(13, r.NewMove, 9); Assert.Equal(3, r.Length, 9); }
    [Fact] public void F12() { Assert.Equal("V-85", EditOps.Break(0, 10, 0.05, 5, 1e-5).Error); Assert.Equal("V-84", EditOps.Break(0, 10, -1, 5, 1e-5).Error); }
}

public class OrthoTests
{
    static IList<IList<double[]>> One(params double[][] p) => new List<IList<double[]>> { p.ToList() };
    [Fact] public void R02_AutoKeepsSign_AndSwitchDirectionReversesStartEndWithoutFlippingSide()
    {
        var rOff = OrthoConverter.Convert(One(new[] { 0.0, 0, 0 }, new[] { 6.0, 8.0, 0 }), null, Anchor.Start, false, false, 0.001);
        Assert.Null(rOff.Error);
        Assert.Equal(Axis.Y, rOff.Axis);
        Assert.Equal(1, rOff.Sign);
        Assert.Equal(new[] { 0.0, 0.0, 0.0 }, rOff.SubElements[0][0]);
        Assert.Equal(new[] { 0.0, 10.0, 0.0 }, rOff.SubElements[0][1]);

        // 勾选“切换方向”：空间位置仍为 (0,0)-(0,10)，但新线元从 (0,10) 指向 (0,0)
        var rOn = OrthoConverter.Convert(One(new[] { 0.0, 0, 0 }, new[] { 6.0, 8.0, 0 }), null, Anchor.Start, true, false, 0.001);
        Assert.Null(rOn.Error);
        Assert.Equal(Axis.Y, rOn.Axis);
        Assert.Equal(-1, rOn.Sign);
        Assert.Equal(new[] { 0.0, 10.0, 0.0 }, rOn.SubElements[0][0]);
        Assert.Equal(new[] { 0.0, 0.0, 0.0 }, rOn.SubElements[0][1]);
    }
    [Fact] public void Collinear() =>
        Assert.Equal("V-21-2", OrthoConverter.Convert(One(new[] { 0.0, 0, 0 }, new[] { 5, 0.006, 0 }, new[] { 10.0, 0, 0 }), Axis.X, Anchor.Start, false, false, 0.001).Error);
}

public class TemplateTests
{
    [Fact] public void TPL02_SameLeafNameDifferentPath()
    {
        var roots = TemplateCatalog.BuildTree(new[] { @"Road\Cut\Main", @"Road\Fill\Main", @"Road\Cut\Main", "" });
        var road = Assert.Single(roots);
        Assert.Equal(2, road.Children.Count);
        Assert.Equal(@"Road\Cut\Main", road.Children[0].Children.Single().FullPath);
        Assert.Equal(@"Road\Fill\Main", road.Children[1].Children.Single().FullPath);
        Assert.Equal(new[] { "Road", "Fill" }, TemplateCatalog.AncestorsOf(roots, @"Road\Fill\Main").Select(n => n.Text));
    }
    [Fact] public void TPL01_DefaultEmpty()
    {
        Assert.Equal(TemplateCatalog.Empty, new RulerDefinition().ElementTemplate);
        Assert.DoesNotContain(DefinitionValidator.Validate(new RulerDefinition { DefinitionId = "a0000000-0000-0000-0000-000000000001" }), i => i.Field == "ElementTemplate");
    }
}
