using Bentley.DgnPlatformNET;

namespace ElevationScale.Ord.Host
{
    /// <summary>
    /// 图层句柄读取。图元引用的图层不在图层表中时，GetLevel 返回的句柄非空但无效，
    /// 读取其 Name 等属性会在宿主内部解引用空指针（访问冲突，托管代码无法捕获）。
    /// </summary>
    internal static class Levels
    {
        /// <summary>返回可安全读取属性的图层句柄；图层不存在或句柄无效时返回 null。</summary>
        public static LevelHandle Find(LevelCache cache, LevelId id)
        {
            var handle = cache?.GetLevel(id);
            return handle != null && handle.IsValid ? handle : null;
        }
    }
}
