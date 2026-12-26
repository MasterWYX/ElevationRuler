using System;
using System.Collections.Generic;
using System.Linq;
using ElevationScale.Core.Host;

namespace ElevationScale.Core.Tools
{
    /// <summary>
    /// MARK-01：参与运算标尺的临时标记规则。示例标尺显示完整实时预览；
    /// 其余参与标尺均显示逻辑中心线，不区分手动选择或范围带入，手动选择另保留外框。
    /// 只标记活动 Model 内的标尺，数量不超过预览上限；标记不影响执行范围。
    /// </summary>
    public static class RulerMarks
    {
        /// <summary>TECH-21：单次预览图元上限，逻辑中心线沿用同一上限。</summary>
        public const int Limit = 2500;

        /// <summary>
        /// 从参与运算的标尺中取出需要画逻辑中心线的部分：位于活动 Model、带实例数据、且不在 <paramref name="fullPreview"/>
        /// （正在完整预览的示例标尺）之内。外框不代替中心线。超过上限的部分计入 <paramref name="omitted"/>。
        /// </summary>
        public static List<RulerRecord> ScopeIncluded(IEnumerable<RulerRecord> participating, IReadOnlyCollection<RulerRecord> fullPreview,
            string activeModel, out int omitted, int limit = Limit)
        {
            var list = (participating ?? Enumerable.Empty<RulerRecord>())
                .Where(r => r?.Instance != null && r.Model == activeModel &&
                            (fullPreview == null || !fullPreview.Any(s => s != null && s.SameLocalInstance(r))))
                .ToList();
            omitted = Math.Max(0, list.Count - limit);
            if (omitted > 0) list.RemoveRange(limit, omitted);
            return list;
        }
    }
}
