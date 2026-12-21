using System;
using System.Collections.Generic;

namespace ElevationScale.Core
{
    /// <summary>MS-04-B：当前 DGN 本次会话内记忆（按工具键）。DGN 关闭时宿主调用 Clear(dgn) 恢复首次使用规则。</summary>
    public sealed class SessionMemory
    {
        readonly Dictionary<string, Dictionary<string, object>> _byKey = new Dictionary<string, Dictionary<string, object>>(StringComparer.OrdinalIgnoreCase);
        public static SessionMemory Instance { get; } = new SessionMemory();

        static string K(string dgn, string tool) => dgn + "\u0001" + tool;

        public T Get<T>(string dgn, string tool, string field, T firstUseDefault) =>
            _byKey.TryGetValue(K(dgn, tool), out var d) && d.TryGetValue(field, out var v) && v is T t ? t : firstUseDefault;

        public void Set(string dgn, string tool, string field, object value)
        {
            if (!_byKey.TryGetValue(K(dgn, tool), out var d)) _byKey[K(dgn, tool)] = d = new Dictionary<string, object>();
            d[field] = value;
        }

        public void Clear(string dgn)
        {
            var dead = new List<string>();
            foreach (var k in _byKey.Keys) if (k.StartsWith(dgn + "\u0001", StringComparison.OrdinalIgnoreCase)) dead.Add(k);
            foreach (var k in dead) _byKey.Remove(k);
        }
    }

    /// <summary>首次使用默认值（PRD 3.2 / 5.1 / 7 / 8 / 10 / 13.3），集中定义便于测试核对。</summary>
    public static class FirstUseDefaults
    {
        public const bool Tool2KeepOriginal = false;      // T2-EXEC-06-A
        public const double BaseElevation = 0.0;         // T3-02
        public const double VerticalScale = 1.0;         // T3-02
        public const double Offset = 0.0;                // T2-INPUT-03/04
        public const string Tool3Axis = "自动";            // T3-06
        public const bool Tool6KeepCenterline = true;    // T6-14
        public const bool DeleteIncomplete = true;       // T6-11/12，Tool 8 同（T8-02）
        public const string ElementTemplate = "";        // TPL-01
        public const string Tool7Axis = "自动";            // Q6 确认
    }

    /// <summary>T2-EXEC-07：DGN 持久保存每个“目标 Model + 样式编号 + 定义名称”的历史最大序号（宿主负责持久化，TECH-14）。</summary>
    public sealed class SequenceRegistry
    {
        public readonly Dictionary<string, string> MaxByKey = new Dictionary<string, string>(StringComparer.Ordinal);
        static string Key(string model, int style, string def) => model + "|" + style + "|" + def;

        public string Allocate(string model, int style, string definitionName, ISet<string> occupiedGroupNames)
        {
            MaxByKey.TryGetValue(Key(model, style, definitionName), out var max);
            var r = Naming.NextInstanceName(style, definitionName, max, occupiedGroupNames);
            MaxByKey[Key(model, style, definitionName)] = r.Sequence;      // 不随撤销回退、不复用
            occupiedGroupNames.Add(r.Name);
            return r.Name;
        }
    }
}
