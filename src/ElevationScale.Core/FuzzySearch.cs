using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace ElevationScale.Core
{
    /// <summary>
    /// 条目模糊搜索（SRCH-01）。空格分隔的关键字须全部命中，忽略大小写与全半角。
    /// 依次尝试三级匹配，只返回最先有结果的一级，避免宽松匹配淹没准确结果：
    /// 1. 原样包含；2. 忽略空格与符号后包含（arial35 → Arial 3.5）；3. 按顺序包含各字符（ctrbt → Ctr Bot），
    ///    模板路径须在同一级名称内，避免跨多级目录凑出无关结果。
    /// </summary>
    public static class FuzzySearch
    {
        const int NoMatch = 3;

        public static List<T> Filter<T>(IEnumerable<T> items, Func<T, string> text, string query)
        {
            var all = (items ?? Enumerable.Empty<T>()).ToList();
            var words = Fold(query).Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return all;
            var compact = words.Select(Compact).ToArray();
            var levels = all.Select(x => Level(Fold(text(x)), words, compact)).ToList();
            int best = levels.DefaultIfEmpty(NoMatch).Min();
            return best == NoMatch ? new List<T>() : all.Where((x, i) => levels[i] == best).ToList();
        }

        static int Level(string text, string[] words, string[] compact)
        {
            string tight = null;
            int worst = 0;
            for (int i = 0; i < words.Length; i++)
            {
                if (text.Contains(words[i])) continue;
                if (compact[i].Length == 0) return NoMatch;
                tight = tight ?? Compact(text);
                int level = tight.Contains(compact[i]) ? 1
                    : text.Split('\\').Any(part => InOrder(part, compact[i])) ? 2 : NoMatch;
                if (level == NoMatch) return NoMatch;
                worst = Math.Max(worst, level);
            }
            return worst;
        }

        static bool InOrder(string text, string word)
        {
            int n = 0;
            foreach (char c in text)
                if (c == word[n] && ++n == word.Length) return true;
            return false;
        }

        static string Fold(string s)
        {
            s = s ?? "";
            try { s = s.Normalize(NormalizationForm.FormKC); }
            catch (ArgumentException) { } // 名称含非法代理项时按原文匹配
            return s.ToUpper(CultureInfo.InvariantCulture);
        }

        static string Compact(string s) => new string(s.Where(char.IsLetterOrDigit).ToArray());
    }
}