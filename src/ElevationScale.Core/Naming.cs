using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace ElevationScale.Core
{
    /// <summary>IE-12/13、IE-NAME 定义派生命名；T2-EXEC-07 实例命名；IE-34-C GUID 选取。</summary>
    public static class Naming
    {
        public const int MaxNameLength = 64;
        static readonly Regex NameRe = new Regex(@"^[\u4e00-\u9fffA-Za-z0-9_\-]{1,64}$", RegexOptions.CultureInvariant);
        static readonly Regex GuidRe = new Regex(@"^\{?[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}\}?$");

        /// <summary>_A0～_Z9（排除 I），字母优先、数字递增；共 250 个（F-14）。</summary>
        public static readonly IReadOnlyList<string> DerivedSuffixes =
            (from l in "ABCDEFGHJKLMNOPQRSTUVWXYZ" from d in Enumerable.Range(0, 10) select "_" + l + d).ToList();

        public static bool IsValidName(string name) => name != null && NameRe.IsMatch(name);

        /// <summary>按 IE-12/13 取最小可用派生名；同分类内忽略大小写比较；超长截断基础名保留后缀；耗尽返回 null（V-95）。
        /// baseName 须为原始基础名称（IE-NAME：系统派生名再次派生时不叠加后缀，由调用方传入快照中的原始基础名称）。</summary>
        public static string Derive(string baseName, IEnumerable<string> existingInCategory)
        {
            var ex = new HashSet<string>(existingInCategory ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var s in DerivedSuffixes)
            {
                string b = baseName.Length + s.Length > MaxNameLength ? baseName.Substring(0, MaxNameLength - s.Length) : baseName;
                if (!ex.Contains(b + s)) return b + s;
            }
            return null;
        }

        static long Pow(long b, int e) { long r = 1; for (int i = 0; i < e; i++) r *= b; return r; }

        /// <summary>T2-EXEC-07：序号索引 → 文本 AA00…ZZ99，AAA000…（26 字母含 I，数字优先递增）。</summary>
        public static string SequenceText(long index)
        {
            if (index < 0) throw new ArgumentOutOfRangeException(nameof(index));
            int len = 2;
            while (true) { long cap = Pow(26, len) * Pow(10, len); if (index < cap) break; index -= cap; len++; }
            long digits = index % Pow(10, len), letters = index / Pow(10, len);
            var sb = new StringBuilder();
            for (int i = 0; i < len; i++) { sb.Insert(0, (char)('A' + letters % 26)); letters /= 26; }
            return sb.ToString() + digits.ToString().PadLeft(len, '0');
        }

        public static long SequenceIndex(string text)
        {
            int len = text.Length / 2; long b = 0;
            for (int k = 2; k < len; k++) b += Pow(26, k) * Pow(10, k);
            long letters = 0; foreach (char ch in text.Substring(0, len)) letters = letters * 26 + (ch - 'A');
            return b + letters * Pow(10, len) + long.Parse(text.Substring(len));
        }

        /// <summary>新序号大于历史最大值且名称未占用；冲突继续递增（不复用）。返回名称及应写回的新最大序号。</summary>
        public static (string Name, string Sequence) NextInstanceName(int styleNo, string definitionName, string historicalMax, ISet<string> occupied)
        {
            if (styleNo < 1 || styleNo > 5) throw new ArgumentOutOfRangeException(nameof(styleNo));
            long i = historicalMax == null ? 0 : SequenceIndex(historicalMax) + 1;
            while (true)
            {
                string seq = SequenceText(i), name = $"T{styleNo}_{definitionName}_{seq}";
                if (occupied == null || !occupied.Contains(name)) return (name, seq);
                i++;
            }
        }

        /// <summary>IE-34-B/C：仅合法且未占用的来源 GUID；规范为小写无花括号后升序取第一个；无可用返回 null（IE-34-D 生成新 GUID）。</summary>
        public static string PickInheritedGuid(IEnumerable<string> candidates, IEnumerable<string> occupied)
        {
            var occ = new HashSet<string>((occupied ?? Enumerable.Empty<string>()).Select(Normalize), StringComparer.Ordinal);
            return candidates.Where(c => c != null && GuidRe.IsMatch(c)).Select(Normalize).Distinct()
                             .OrderBy(g => g, StringComparer.Ordinal).FirstOrDefault(g => !occ.Contains(g));
        }
        static string Normalize(string g) => g.Trim('{', '}').ToLowerInvariant();
    }
}
