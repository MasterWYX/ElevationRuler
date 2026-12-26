using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core.Tools;
using Xunit;

/// <summary>
/// CIVIL-01：土木规则判定。类集合取自 ORD 中国版宿主中的实际图元（verify/HostHarness/civil-classes.txt，
/// 专用二维与三维 Model），不是手工设想的数据。
/// </summary>
public class CivilRuleTests
{
    const string Civil = "CivilSchema", Geometry = "Bentley_Civil__Model_Geometry", Content = "Bentley_Civil__Model_ContentManagement",
        Cif = "CifElementSchema", Dgn = "DgnElementSchema";

    static IEnumerable<(string, string)> C(params string[] qualified) =>
        qualified.Select(q => (q.Substring(0, q.IndexOf(':')), q.Substring(q.IndexOf(':') + 1)));

    public static IEnumerable<object[]> Cases() => new[]
    {
        // 普通线：二维为 Line_Presentation；三维为 ReadOnlyLine3d_Presentation（只因是三维，不是因为有规则）
        new object[] { "ordinary line 2D", false, new[] { Dgn + ":LineElement", Civil + ":Line_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":FeatureWithName_Presentation" } },
        new object[] { "ordinary line 3D", false, new[] { Dgn + ":LineElement", Civil + ":ReadOnlyLine3d_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 普通 MicroStation 复合链
        new object[] { "ordinary chain 2D", false, new[] { Dgn + ":ComplexStringElement", Civil + ":LinearComplex_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":FeatureWithName_Presentation" } },
        new object[] { "ordinary chain 3D", false, new[] { Dgn + ":ComplexStringElement", Civil + ":ReadOnlyLinearComplex_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 土木线元（二维、三维 Model 中相同）
        new object[] { "civil line", true, new[] { Cif + ":CifLineElement", Geometry + ":LinearEntity2dInPlan", Content + ":GeometryAspectRule", Content + ":ObjectSettingsRule", Civil + ":ReadOnlyLine_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":LineSegmentRule_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 为普通线创建规则之后
        new object[] { "ordinary line after rule creation", true, new[] { Cif + ":CifLineElement", Civil + ":ReadOnlyLine_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":LineSegmentRule_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 移除规则之后：仍是土木几何模型中的对象，但已无规则
        new object[] { "civil line after rule removal", false, new[] { Cif + ":CifLineElement", Geometry + ":LinearEntity2dInPlan", Content + ":GeometryAspectRule", Content + ":ObjectSettingsRule", Civil + ":Line_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 交点法土木复合元素：本身没有规则类
        new object[] { "civil complex by PI", true, new[] { Cif + ":CifComplexStringElement", Geometry + ":LinearEntity2dInPlan", Content + ":GeometryAspectRule", Content + ":ObjectSettingsRule", Civil + ":ReadOnlyLinearComplex_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":FeatureWithName_Presentation" } },
        new object[] { "component line of civil complex", true, new[] { Geometry + ":LinearEntity2dInPlan", Content + ":GeometryAspectRule", Civil + ":ReadOnlyLine_Presentation", Civil + ":ComponentStationPropertiesClass_Presentation", Civil + ":LineSegmentRule_Presentation", Civil + ":FeatureWithName_Presentation" } },
        // 土木点对象
        new object[] { "civil point", false, new[] { Geometry + ":PointEntity2d", Civil + ":PointEntity2d_Presentation", Civil + ":FeatureWithName_Presentation" } },
        new object[] { "no classes", false, new string[0] },
    };

    [Theory]
    [MemberData(nameof(Cases))]
    public void CIVIL_01_RulePresenceIsTheSameIn2DAnd3DModels(string kind, bool expected, string[] classes)
    {
        Assert.True(expected == CivilRule.HasRule(C(classes)), kind);
        Assert.True(expected == CivilRule.HasRule(C(classes).Reverse()), kind + " (reversed order)");
    }

    [Fact]
    public void CIVIL_01_ContentManagementRulesAndNullEntriesAreNotGeometryRules()
    {
        Assert.False(CivilRule.HasRule(null));
        Assert.False(CivilRule.HasRule(new[] { ((string)null, "LineSegmentRule_Presentation"), ("CivilSchema", (string)null) }));
        Assert.False(CivilRule.HasRule(C(Content + ":GeometryAspectRule", Content + ":ObjectSettingsRule", Dgn + ":LineElement")));
        // 规则类必须在 CivilSchema 中
        Assert.False(CivilRule.HasRule(C("OtherSchema:LineSegmentRule_Presentation")));
    }
}
