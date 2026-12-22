using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 元素模板树形下拉（TPL-01 / TPL-02 / SRCH-01）：
    /// 1. 首项为“激活样式”（Tag = ""），实际空值行为由各工具决定。
    /// 2. 按反斜杠拆分完整路径、按路径前缀合并分组；叶节点 Tag 保存完整路径，同名叶分属不同分组时不合并。
    /// 3. 打开时展开当前选中模板的全部父分组并使其可见；按完整路径模糊搜索，匹配项的分组自动展开。
    /// 4. 浏览、搜索、展开、选择不执行任何 DGN 写入。
    /// 5. 目录读取失败时明确显示并报告错误，不当作空目录。
    /// </summary>
    public sealed class TemplateTreePicker : SearchPicker
    {
        List<string> _paths = new List<string>();
        string _selected = TemplateCatalog.Empty;
        string _emptyText = TemplateCatalog.ActiveStyleText;

        public event EventHandler SelectedPathChanged;
        public Action<string> ErrorReporter { get; set; }
        public string LoadError { get; private set; }

        public TemplateTreePicker()
        {
            Tree.BeforeExpand += (s, e) => (e.Node as GroupNode)?.Load();
            UpdateDisplay();
        }
        protected override int ItemCount => _paths.Count;

        public string EmptyText
        {
            get => _emptyText;
            set { _emptyText = value ?? TemplateCatalog.ActiveStyleText; UpdateDisplay(); }
        }

        public void LoadCatalog(Func<List<string>> catalogLoader)
        {
            if (catalogLoader == null) throw new ArgumentNullException(nameof(catalogLoader));
            try
            {
                var loaded = catalogLoader();
                if (loaded == null) throw new TemplateCatalogException("读取元素模板目录失败：目录为空引用");
                _paths = TemplateCatalog.Distinct(loaded);
                LoadError = null;
            }
            catch (Exception ex)
            {
                _paths = new List<string>();
                LoadError = ex is TemplateCatalogException ? ex.Message : "读取元素模板目录失败：" + ex.Message;
            }
            UpdateDisplay();
        }

        public string SelectedPath
        {
            get => _selected;
            set { _selected = value ?? TemplateCatalog.Empty; UpdateDisplay(); }
        }

        void UpdateDisplay() => SetDisplay(LoadError != null ? "（" + LoadError + "）"
            : _selected.Length == 0 ? _emptyText : _selected, LoadError != null);

        protected override int ListWidth => LogicalToDeviceUnits(260);

        protected override bool BeforeOpen()
        {
            if (LoadError == null) return true;
            if (ErrorReporter != null) ErrorReporter(LoadError);
            else MessageBox.Show(this, LoadError, "元素模板", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        protected override TreeNode Fill(TreeNodeCollection nodes, string query)
        {
            var empty = new TreeNode(_emptyText) { Tag = TemplateCatalog.Empty };
            nodes.Add(empty);
            var found = FuzzySearch.Filter(_paths, x => x, query);
            nodes.AddRange(TemplateCatalog.BuildTree(query.Length > 0 ? found.Take(MaxResults) : found).Select(ToNode).ToArray());
            if (query.Length == 0) return Reveal(nodes, _selected) ?? empty;
            foreach (TreeNode n in nodes) LoadAll(n);
            if (found.Count > MaxResults) nodes.Add(MoreNode(found.Count - MaxResults));
            return Leaves(nodes).Skip(1).FirstOrDefault();
        }

        static TreeNode ToNode(TemplateTreeItem item) =>
            item.IsLeaf ? new TreeNode(item.Text) { Tag = item.FullPath, ToolTipText = item.FullPath } : new GroupNode(item);

        /// <summary>分组节点（Tag 为 null），展开时才创建下级，目录有上千个模板时仍可立即打开。</summary>
        sealed class GroupNode : TreeNode
        {
            readonly TemplateTreeItem _item;
            bool _loaded;

            public GroupNode(TemplateTreeItem item) : base(item.Text)
            {
                _item = item;
                ToolTipText = item.Text;
                Nodes.Add(new TreeNode());
            }

            public void Load()
            {
                if (_loaded) return;
                _loaded = true;
                Nodes.Clear();
                Nodes.AddRange(_item.Children.Select(ToNode).ToArray());
            }

            public bool Contains(string path) => Has(_item, path);
            static bool Has(TemplateTreeItem x, string path) => x.FullPath == path || x.Children.Any(c => Has(c, path));
        }

        static void LoadAll(TreeNode n)
        {
            (n as GroupNode)?.Load();
            foreach (TreeNode c in n.Nodes) LoadAll(c);
            n.Expand();
        }

        static TreeNode Reveal(TreeNodeCollection nodes, string path)
        {
            foreach (TreeNode n in nodes)
            {
                if (n is GroupNode g && g.Contains(path)) { g.Load(); return Reveal(g.Nodes, path); }
                if (string.Equals(n.Tag as string, path, StringComparison.Ordinal)) return n;
            }
            return null;
        }

        public static TreeNode FindNodeByPath(TreeNodeCollection nodes, string path) =>
            Leaves(nodes).FirstOrDefault(n => string.Equals((string)n.Tag, path ?? "", StringComparison.Ordinal));

        protected override void Commit(object tag)
        {
            var path = (string)tag;
            if (string.Equals(path, _selected, StringComparison.Ordinal)) return;
            SelectedPath = path;
            SelectedPathChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}