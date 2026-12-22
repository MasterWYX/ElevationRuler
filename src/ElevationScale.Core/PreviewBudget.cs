using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core
{
    /// <summary>
    /// 大批量预览的细节取舍（TECH-21）：绘制耗时随图元数线性增长，超出预算时标注等间隔抽稀，
    /// 仍超出则后续标尺只画外框与中线。每条标尺都会出现，只影响预览，不影响创建结果。
    /// </summary>
    public static class PreviewBudget
    {
        public const int Labels = 80;
        public const int Parts = 240;

        public static List<List<Member>> Select(IReadOnlyList<List<Member>> rulers, out bool simplified,
            int labelBudget = Labels, int partBudget = Parts)
        {
            int labels = rulers.Sum(r => r.Count(IsLabel));
            int stride = labels <= labelBudget ? 1 : (labels + labelBudget - 1) / labelBudget;
            simplified = stride > 1;
            var result = new List<List<Member>>();
            int parts = 0;
            foreach (var r in rulers)
            {
                bool detailed = parts == 0 || parts + r.Count(m => !IsLabel(m)) <= partBudget;
                if (!detailed) simplified = true;
                var keep = new List<Member>();
                int left = 0, right = 0;
                foreach (var m in r)
                {
                    if (m.Role == MemberRole.LeftLabel) { if (left++ % stride == 0) keep.Add(m); }
                    else if (m.Role == MemberRole.RightLabel) { if (right++ % stride == 0) keep.Add(m); }
                    else if (detailed || m.Role == MemberRole.Outline || m.Role == MemberRole.Center) { keep.Add(m); parts++; }
                }
                result.Add(keep);
            }
            return result;
        }

        static bool IsLabel(Member m) => m.Role == MemberRole.LeftLabel || m.Role == MemberRole.RightLabel;
    }
}