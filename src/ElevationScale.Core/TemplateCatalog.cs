using System;
using System.Collections.Generic;
using System.Linq;

namespace ElevationScale.Core
{
    /// <summary>元素模板目录读取失败异常（TPL-02：不得当作空目录静默处理）。</summary>
    public sealed class TemplateCatalogException : Exception
    {
        public TemplateCatalogException(string message, Exception inner = null) : base(message, inner) { }
    }

    /// <summary>元素模板查找、复制或应用失败异常（TPL-02：Message 包含具体模板完整路径，不静默回退）。</summary>
    public sealed class TemplateApplyException : Exception
    {
        public string TemplatePath { get; }
        public string Stage { get; }
        public bool NotFound { get; }

        public TemplateApplyException(string path, string stage, Exception inner = null, bool notFound = false)
            : base($"元素模板“{path}”{stage}失败", inner)
        {
            TemplatePath = path;
            Stage = stage;
            NotFound = notFound;
        }
    }

    /// <summary>原始树节点快照，供目录遍历器验证 AllowChildren == false 且 FullPath 非空（TPL-02）。</summary>
    public sealed class RawTemplateNode
    {
        public string Name;
        public bool HasTemplateTag;
        public bool AllowChildren;
        public string FullPath;
        public string SourceName;
        public List<RawTemplateNode> Children = new List<RawTemplateNode>();
    }

    public sealed class TemplateTreeItem
    {
        public string Text;                 // 显示名（路径的一段）
        public string FullPath;             // 叶节点：完整路径；分组：null
        public bool IsLeaf => FullPath != null;
        public List<TemplateTreeItem> Children = new List<TemplateTreeItem>();
    }

    /// <summary>元素模板目录与放置期应用引擎（TPL-01 / TPL-02）。</summary>
    public static class TemplateCatalog
    {
        public const string Empty = "";
        public const string ActiveStyleText = "使用当前活动元素样式";          // 管理器、Tool 4 构造参数、Tool 6
        public const string InheritSourceText = "不使用模板（继承源元素）";    // Tool 7（13.7）

        public static List<string> Distinct(IEnumerable<string> fullPaths)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var r = new List<string>();
            if (fullPaths == null) return r;
            foreach (var p in fullPaths)
                if (!string.IsNullOrWhiteSpace(p) && seen.Add(p))
                    r.Add(p);
            return r;
        }

        /// <summary>
        /// TPL-02 目录收集：迭代遍历节点树，只收集 HasTemplateTag &amp;&amp; !AllowChildren &amp;&amp; FullPath 非空的叶模板，并按完整路径去重。
        /// roots == null 时明确抛 TemplateCatalogException，不当作空目录。
        /// </summary>
        public static List<string> CollectFromRawTree(IEnumerable<RawTemplateNode> roots)
        {
            if (roots == null) throw new TemplateCatalogException("读取元素模板目录失败：宿主未返回模板树");
            var paths = new List<string>();
            var stack = new Stack<RawTemplateNode>();
            var top = roots.ToList();
            for (int i = top.Count - 1; i >= 0; i--)
                if (top[i] != null) stack.Push(top[i]);

            while (stack.Count > 0)
            {
                var node = stack.Pop();
                if (node.HasTemplateTag && !node.AllowChildren && !string.IsNullOrWhiteSpace(node.FullPath))
                    paths.Add(node.FullPath);
                if (node.Children != null)
                {
                    for (int i = node.Children.Count - 1; i >= 0; i--)
                        if (node.Children[i] != null) stack.Push(node.Children[i]);
                }
            }
            return Distinct(paths);
        }

        /// <summary>
        /// TPL-02 显示树：按反斜杠拆分完整路径，以路径前缀合并分组；叶节点保留完整路径，同名叶（如 Road\Cut\Main 与 Road\Fill\Main）绝不合并。
        /// </summary>
        public static List<TemplateTreeItem> BuildTree(IEnumerable<string> fullPaths)
        {
            var roots = new List<TemplateTreeItem>();
            var groups = new Dictionary<(List<TemplateTreeItem> Parent, string Name), TemplateTreeItem>();
            foreach (var path in Distinct(fullPaths))
            {
                var parts = path.Split(new[] { '\\' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                var level = roots;
                for (int i = 0; i < parts.Length; i++)
                {
                    bool leaf = i == parts.Length - 1;
                    TemplateTreeItem node = null;
                    if (!leaf)
                        groups.TryGetValue((level, parts[i]), out node);
                    if (node == null)
                    {
                        node = new TemplateTreeItem { Text = parts[i], FullPath = leaf ? path : null };
                        level.Add(node);
                        if (!leaf) groups.Add((level, parts[i]), node);
                    }
                    level = node.Children;
                }
            }
            return roots;
        }

        public static List<TemplateTreeItem> AncestorsOf(List<TemplateTreeItem> roots, string fullPath)
        {
            var chain = new List<TemplateTreeItem>();
            return !string.IsNullOrEmpty(fullPath) && Find(roots, fullPath, chain) ? chain : new List<TemplateTreeItem>();
        }

        static bool Find(List<TemplateTreeItem> level, string path, List<TemplateTreeItem> chain)
        {
            foreach (var n in level)
            {
                if (n.IsLeaf && string.Equals(n.FullPath, path, StringComparison.Ordinal)) return true;
                if (!n.IsLeaf)
                {
                    chain.Add(n);
                    if (Find(n.Children, path, chain)) return true;
                    chain.RemoveAt(chain.Count - 1);
                }
            }
            return false;
        }
    }

    /// <summary>放置期元素模板适配器接口，隔离 Bentley ElementTemplateMgr 与纯单测验证。</summary>
    public interface ITemplatePlacementBackend<TElement, TFile, TTemplate>
        where TFile : class
        where TTemplate : class
    {
        TFile GetTargetFile(TElement element);
        TTemplate FindTemplateByPath(string path);
        TTemplate CopyTemplateToFile(TTemplate template, TFile targetFile, ref bool copyRequired);
        bool ApplyTemplateDefaultsToElement(ref TElement element, TTemplate template, bool addTemplateRef);
    }

    /// <summary>
    /// TPL-02 应用模板核心流程：
    /// 仅在实际放置元素时 FindTemplateByPath → CopyTemplateToFile → ApplyTemplateDefaultsToElement(ref element, copied, true)。
    /// 查找、复制或应用失败均抛出包含具体路径的 TemplateApplyException，绝不静默回退到活动样式；空路径返回 false。
    /// </summary>
    public static class TemplatePlacementEngine
    {
        public static bool ApplyOnPlacement<TElement, TFile, TTemplate>(
            ITemplatePlacementBackend<TElement, TFile, TTemplate> backend,
            ref TElement element,
            string path)
            where TElement : class
            where TFile : class
            where TTemplate : class
        {
            if (backend == null) throw new ArgumentNullException(nameof(backend));
            if (string.IsNullOrEmpty(path)) return false;
            if (element == null) throw new ArgumentNullException(nameof(element));

            TFile targetFile;
            try { targetFile = backend.GetTargetFile(element); }
            catch (Exception ex) { throw new TemplateApplyException(path, "定位目标 DGN 文件", ex); }
            if (targetFile == null) throw new TemplateApplyException(path, "定位目标 DGN 文件");

            TTemplate found;
            try { found = backend.FindTemplateByPath(path); }
            catch (Exception ex) { throw new TemplateApplyException(path, "查找", ex); }
            if (found == null) throw new TemplateApplyException(path, "查找", null, notFound: true);

            bool copyRequired = false;
            TTemplate copied;
            try { copied = backend.CopyTemplateToFile(found, targetFile, ref copyRequired); }
            catch (Exception ex) { throw new TemplateApplyException(path, "复制到目标 DGN", ex); }
            if (copied == null) throw new TemplateApplyException(path, "复制到目标 DGN");

            bool ok;
            try { ok = backend.ApplyTemplateDefaultsToElement(ref element, copied, true); }
            catch (Exception ex) { throw new TemplateApplyException(path, "应用", ex); }
            if (!ok) throw new TemplateApplyException(path, "应用");

            return true;
        }
    }

    /// <summary>T1-08 文字样式来源标识（区分当前 DGN、参考文件、DGNLib 同名文字样式）。</summary>
    public enum ResourceSourceKind { CurrentDgn, Reference, DgnLib }

    public sealed class TextStyleOption
    {
        public ResourceSourceKind SourceKind;
        public string SourceName;       // 当前 DGN 为空；参考或 DGNLib 为文件名
        public string StyleName;        // 短名称，如“标注”

        /// <summary>持久化标识：当前 DGN 存短名；外部同名资源存带来源前缀标识（T1-08）。</summary>
        public string StoredKey => SourceKind == ResourceSourceKind.CurrentDgn || string.IsNullOrEmpty(SourceName)
            ? StyleName
            : $"{SourceName}:{StyleName}";

        public string DisplayLabel(bool hasDuplicateShortName)
        {
            if (!hasDuplicateShortName && SourceKind == ResourceSourceKind.CurrentDgn) return StyleName;
            string src = SourceKind == ResourceSourceKind.CurrentDgn ? "当前 DGN"
                       : string.IsNullOrEmpty(SourceName) ? SourceKind.ToString() : SourceName;
            return $"{StyleName}（{src}）";
        }

        public static (string SourceFile, string ShortName) ParseStoredKey(string stored)
        {
            if (string.IsNullOrEmpty(stored)) return ("", "");
            int idx = stored.IndexOf(':');
            return idx > 0 ? (stored.Substring(0, idx), stored.Substring(idx + 1)) : ("", stored);
        }
    }

    /// <summary>LY / 13.3 / T6-15：过滤器只过滤列表，列表始终包含当前已选项；过滤结果为空时仍显示已选项名称。</summary>
    public static class ListFilter
    {
        public static List<string> Visible(IEnumerable<string> all, string filter, IEnumerable<string> selected)
        {
            var sel = new HashSet<string>(selected ?? new string[0], StringComparer.Ordinal);
            var r = new List<string>();
            foreach (var x in all ?? Enumerable.Empty<string>())
                if (sel.Contains(x) || string.IsNullOrEmpty(filter) || x.IndexOf(filter, StringComparison.OrdinalIgnoreCase) >= 0)
                    r.Add(x);
            foreach (var s in sel)
                if (!r.Contains(s) && !string.IsNullOrEmpty(s))
                    r.Insert(0, s);
            return r;
        }
    }
}
