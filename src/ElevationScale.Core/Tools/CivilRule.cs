using System;
using System.Collections.Generic;

namespace ElevationScale.Core.Tools
{
    /// <summary>
    /// CIVIL-01：按图元上的 EC 类判断是否带土木规则。与图层、特征定义无关。
    /// <para>规则类：CivilSchema 中以 Rule_Presentation 结尾的类（如 LineSegmentRule_Presentation），存在即带规则。</para>
    /// <para>
    /// 复合元素本身没有规则类，只带 ReadOnly 开头的呈现类（ReadOnlyLinearComplex_Presentation）。
    /// 但 ReadOnly 呈现类单独出现不能说明有规则：三维 Model 中的普通线、普通复合链也是
    /// ReadOnlyLine3d_Presentation / ReadOnlyLinearComplex_Presentation。因此它必须与土木几何模型类
    /// （Bentley_Civil__Model_Geometry、CifElementSchema）同时存在才算带规则。
    /// </para>
    /// <para>
    /// 土木几何模型类单独出现也不算：移除规则后的线元仍保留 CifLineElement 与 LinearEntity2dInPlan，
    /// 呈现类变回 Line_Presentation。内容管理的 GeometryAspectRule、ObjectSettingsRule 是特征设置，不是几何规则。
    /// </para>
    /// </summary>
    public static class CivilRule
    {
        public static bool HasRule(IEnumerable<(string Schema, string Class)> classes)
        {
            if (classes == null) return false;
            bool readOnlyPresentation = false, civilEntity = false;
            foreach (var (schema, name) in classes)
            {
                if (schema == null || name == null) continue;
                if (schema == "CivilSchema")
                {
                    if (name.EndsWith("Rule_Presentation", StringComparison.Ordinal)) return true;
                    if (name.StartsWith("ReadOnly", StringComparison.Ordinal)) readOnlyPresentation = true;
                }
                else if (schema == "Bentley_Civil__Model_Geometry" || schema == "CifElementSchema")
                {
                    civilEntity = true;
                }
            }
            return readOnlyPresentation && civilEntity;
        }
    }
}
