using System;
using System.Collections.Generic;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.MstnPlatformNET.XDataTree;
using DgnXNode = Bentley.DgnPlatformNET.XDataTree.XDataTreeNode;
using ElevationScale.Core;

namespace ElevationScale.Ord.Templates
{
    /// <summary>
    /// Bentley 宿主元素模板读取与应用服务（TPL-01 / TPL-02）：
    /// 1. 读取目录：调用 ElementTemplateMgr.GenerateTreeOfAvailableTemplates((DgnFile)null)，
    ///    迭代遍历 SimpleDataTreeNodeCollection 与 SimpleDataTreeNode.Nodes，将节点 Tag 转为 XDataTreeNode，
    ///    只收集 AllowChildren == false 且 FullPath 非空的模板，并按完整路径去重；失败抛 TemplateCatalogException，不当作空目录。
    /// 2. 应用模板：仅在实际放置元素时 FindTemplateByPath(path) → CopyTemplateToFile(template, targetFile, ref copyRequired)
    ///    → ApplyTemplateDefaultsToElement(ref element, copiedTemplate, true)；失败报告具体路径，不静默回退到活动样式。
    /// 3. 空路径（""）不使用模板；浏览、展开、选择不执行任何 DGN 写入。
    /// </summary>
    public static class ElementTemplateService
    {
        sealed class BentleyTemplateBackend : ITemplatePlacementBackend<Element, DgnFile, DgnXNode>
        {
            public DgnFile GetTargetFile(Element element) => element?.DgnModel?.GetDgnFile();
            public DgnXNode FindTemplateByPath(string path) => ElementTemplateMgr.FindTemplateByPath(path);
            public DgnXNode CopyTemplateToFile(DgnXNode template, DgnFile targetFile, ref bool copyRequired) =>
                ElementTemplateMgr.CopyTemplateToFile(template, targetFile, ref copyRequired);
            public bool ApplyTemplateDefaultsToElement(ref Element element, DgnXNode template, bool addTemplateRef) =>
                ElementTemplateMgr.ApplyTemplateDefaultsToElement(ref element, template, addTemplateRef);
        }

        static readonly BentleyTemplateBackend Backend = new BentleyTemplateBackend();

        public static List<string> ReadCatalog()
        {
            SimpleDataTreeNodeCollection tree;
            try
            {
                tree = ElementTemplateMgr.GenerateTreeOfAvailableTemplates((DgnFile)null);
            }
            catch (Exception ex)
            {
                throw new TemplateCatalogException("读取元素模板目录失败：" + ex.Message, ex);
            }
            if (tree == null)
                throw new TemplateCatalogException("读取元素模板目录失败：宿主未返回模板树");

            try
            {
                var rawRoots = new List<RawTemplateNode>();
                foreach (SimpleDataTreeNode top in tree)
                    if (top != null) rawRoots.Add(ConvertNode(top));
                return TemplateCatalog.CollectFromRawTree(rawRoots);
            }
            catch (TemplateCatalogException) { throw; }
            catch (Exception ex)
            {
                throw new TemplateCatalogException("遍历元素模板目录失败：" + ex.Message, ex);
            }
        }

        static RawTemplateNode ConvertNode(SimpleDataTreeNode node)
        {
            var x = node.Tag as DgnXNode;
            var raw = new RawTemplateNode
            {
                Name = node.Name,
                HasTemplateTag = x != null,
                AllowChildren = x == null || x.AllowChildren,
                FullPath = x?.FullPath,
                SourceName = x?.Owner?.Name ?? "",
            };
            if (node.Nodes != null)
            {
                foreach (SimpleDataTreeNode child in node.Nodes)
                    if (child != null) raw.Children.Add(ConvertNode(child));
            }
            return raw;
        }

        /// <summary>导入报告用：只读查询模板是否存在（T1-IE-04），不写 DGN。</summary>
        public static bool Exists(string path)
        {
            if (string.IsNullOrEmpty(path)) return true;
            try { return ElementTemplateMgr.FindTemplateByPath(path) != null; }
            catch (Exception) { return false; }
        }

        /// <summary>
        /// 实际放置元素时调用（TPL-02）。
        /// 空路径返回 false；非空路径任一步骤失败均抛出包含具体路径的 TemplateApplyException，不静默回退。
        /// </summary>
        public static bool ApplyForPlacement(ref Element element, string path) =>
            TemplatePlacementEngine.ApplyOnPlacement(Backend, ref element, path);

        /// <summary>
        /// 标尺成员创建专用（IE-33 / V-62 / TPL-01）：
        /// - 空路径：按当前活动元素样式创建，不告警；
        /// - 所选非空模板在查找阶段缺失（NotFound）：按当前活动元素样式兜底并返回 V-62 明细报告；
        /// - 复制或应用阶段失败：保留并抛出含具体路径的 TemplateApplyException（触发 TX-01 单条回滚）。
        /// </summary>
        public static string ApplyForRulerMember(ref Element element, string path, string modelName, Action<Element> applyActiveStyle)
        {
            if (string.IsNullOrEmpty(path))
            {
                applyActiveStyle?.Invoke(element);
                return null;
            }
            try
            {
                ApplyForPlacement(ref element, path);
                return null;
            }
            catch (TemplateApplyException ex) when (ex.NotFound)
            {
                applyActiveStyle?.Invoke(element);
                return Messages.Format("V-62", new Dictionary<string, object> { ["Model"] = modelName, ["名称"] = path });
            }
        }
    }
}
