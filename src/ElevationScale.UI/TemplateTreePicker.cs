using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 元素模板树形下拉（TPL-01 / TPL-02）：
    /// 1. 首项为“激活样式”（Tag = ""），实际空值行为由各工具决定。
    /// 2. 按反斜杠拆分完整路径、按路径前缀合并分组；叶节点 Tag 保存完整路径；Road\Cut\Main 与 Road\Fill\Main 分属不同叶节点不合并。
    /// 3. 打开下拉时展开当前选中模板的全部父分组并调用 EnsureVisible；分组仅允许展开/折叠、不可提交；Esc 关闭并保留原值。
    /// 4. 过滤器仅影响可见节点，始终保留当前已选模板。浏览、展开、选择不执行任何 DGN 写入。
    /// 5. 目录读取抛出 TemplateCatalogException 时明确显示并报告错误，不当作空目录。
    /// </summary>
    public sealed class TemplateTreePicker : UserControl
    {
        sealed class DropButton : Button
        {
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Enabled ? SystemColors.Window : SystemColors.Control);
                ControlPaint.DrawBorder(g, ClientRectangle, Focused ? SystemColors.Highlight : SystemColors.ControlDark, ButtonBorderStyle.Solid);
                int arrow = Math.Min(Height - 2, LogicalToDeviceUnits(19));
                if (arrow < 2 || Width <= arrow + 6) return;
                var rect = new Rectangle(Width - arrow - 1, 1, arrow, Height - 2);
                if (ComboBoxRenderer.IsSupported)
                    ComboBoxRenderer.DrawDropDownButton(g, rect, Enabled
                        ? System.Windows.Forms.VisualStyles.ComboBoxState.Normal
                        : System.Windows.Forms.VisualStyles.ComboBoxState.Disabled);
                else ControlPaint.DrawComboButton(g, rect, Enabled ? ButtonState.Normal : ButtonState.Inactive);
                TextRenderer.DrawText(g, Text, Font, new Rectangle(4, 1, rect.Left - 5, Height - 2),
                    Enabled ? ForeColor : SystemColors.GrayText,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        readonly Button _display = new DropButton { Dock = DockStyle.Fill, AccessibleRole = AccessibleRole.ComboBox };
        readonly ToolStripDropDown _drop = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty };
        readonly TreeView _tree = new TreeView
        {
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            ShowLines = true,
            ShowPlusMinus = true,
            ShowRootLines = true,
            ShowNodeToolTips = true,
            PathSeparator = "\\",
            Scrollable = true,
        };
        readonly ToolStripControlHost _host;
        readonly ToolTip _tip = new ToolTip();

        List<string> _paths = new List<string>();
        string _selected = TemplateCatalog.Empty;
        string _pathBeforeOpen = TemplateCatalog.Empty;
        string _filter = "";
        string _emptyText = TemplateCatalog.ActiveStyleText;

        public event EventHandler SelectedPathChanged;
        public Action<string> ErrorReporter { get; set; }
        public string LoadError { get; private set; }
        public TreeView Tree => _tree;
        public string DisplayText => _display.Text;
        public bool IsDropDownOpen => _drop.Visible;

        public TemplateTreePicker()
        {
            Height = 24;
            MinimumSize = new Size(90, 22);
            Controls.Add(_display);
            _host = new ToolStripControlHost(_tree) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false };
            _drop.Items.Add(_host);

            _display.Click += (s, e) => OpenDropDown();
            _display.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.F4 || (e.Alt && e.KeyCode == Keys.Down))
                {
                    OpenDropDown();
                    e.Handled = true;
                }
            };
            _tree.NodeMouseClick += OnNodeMouseClick;
            _tree.NodeMouseDoubleClick += OnNodeMouseDoubleClick;
            _tree.KeyDown += OnTreeKeyDown;
            _tree.VisibleChanged += (s, e) =>
            {
                if (_tree.Visible && _tree.SelectedNode != null)
                {
                    _tree.SelectedNode.EnsureVisible();
                    _tree.Focus();
                }
            };
            UpdateDisplay();
        }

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
            catch (TemplateCatalogException ex)
            {
                _paths = new List<string>();
                LoadError = ex.Message;
            }
            catch (Exception ex)
            {
                _paths = new List<string>();
                LoadError = "读取元素模板目录失败：" + ex.Message;
            }
            UpdateDisplay();
        }

        public string SelectedPath
        {
            get => _selected;
            set
            {
                _selected = value ?? TemplateCatalog.Empty;
                UpdateDisplay();
            }
        }

        public string FilterText
        {
            get => _filter;
            set
            {
                _filter = value ?? "";
                if (_drop.Visible) BuildTreeAndSelectCurrent();
            }
        }

        void UpdateDisplay()
        {
            string text = LoadError != null ? "（" + LoadError + "）"
                        : string.IsNullOrEmpty(_selected) ? _emptyText : _selected;
            _display.Text = text;
            _display.ForeColor = LoadError != null ? Color.Firebrick : SystemColors.ControlText;
            _tip.SetToolTip(_display, text);
        }

        public bool OpenDropDown()
        {
            if (LoadError != null)
            {
                if (ErrorReporter != null) ErrorReporter(LoadError);
                else MessageBox.Show(this, LoadError, "元素模板", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
            _pathBeforeOpen = _selected;
            int w = Math.Max(Width, LogicalToDeviceUnits(260));
            int h = LogicalToDeviceUnits(300);
            _host.Size = new Size(w, h);
            _tree.Size = new Size(w, h);
            BuildTreeAndSelectCurrent();
            if (IsHandleCreated)
            {
                _drop.Show(this, new Point(0, Height));
                if (_tree.SelectedNode != null)
                {
                    _tree.SelectedNode.EnsureVisible();
                    _tree.Focus();
                }
            }
            return true;
        }

        public void BuildTreeAndSelectCurrent()
        {
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            var emptyNode = new TreeNode(_emptyText) { Tag = TemplateCatalog.Empty, ToolTipText = _emptyText };
            _tree.Nodes.Add(emptyNode);

            string f = (_filter ?? "").Trim();
            var visible = ListFilter.Visible(_paths, f, string.IsNullOrEmpty(_selected) ? Array.Empty<string>() : new[] { _selected });
            foreach (var item in TemplateCatalog.BuildTree(visible))
                _tree.Nodes.Add(ToNode(item));

            var target = FindNodeByPath(_tree.Nodes, _selected) ?? emptyNode;
            for (var p = target.Parent; p != null; p = p.Parent)
                p.Expand();
            _tree.SelectedNode = target;
            _tree.EndUpdate();
            target.EnsureVisible();
        }

        static TreeNode ToNode(TemplateTreeItem item)
        {
            var n = new TreeNode(item.Text)
            {
                Tag = item.FullPath,   // 叶节点为完整路径 string；分组节点为 null
                ToolTipText = item.FullPath ?? item.Text,
            };
            foreach (var c in item.Children)
                n.Nodes.Add(ToNode(c));
            return n;
        }

        public static TreeNode FindNodeByPath(TreeNodeCollection nodes, string path)
        {
            foreach (TreeNode n in nodes)
            {
                if (n.Tag is string s && string.Equals(s, path ?? "", StringComparison.Ordinal))
                    return n;
                var child = FindNodeByPath(n.Nodes, path);
                if (child != null) return child;
            }
            return null;
        }

        void OnNodeMouseClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button != MouseButtons.Left || e.Node == null) return;
            var hit = _tree.HitTest(e.Location);
            if (hit.Location == TreeViewHitTestLocations.PlusMinus) return;
            HandleActivateNode(e.Node);
        }

        void OnNodeMouseDoubleClick(object sender, TreeNodeMouseClickEventArgs e)
        {
            if (e.Button == MouseButtons.Left && e.Node != null && e.Node.Tag is string p)
                Commit(p);
        }

        void OnTreeKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Escape)
            {
                CancelDropDown();
                e.Handled = true;
                e.SuppressKeyPress = true;
                return;
            }
            if (e.KeyCode == Keys.Enter && _tree.SelectedNode != null)
            {
                HandleActivateNode(_tree.SelectedNode);
                e.Handled = true;
                e.SuppressKeyPress = true;
            }
        }

        /// <summary>叶节点（含空值项 Tag==""）提交选择；分组节点（Tag==null）只能展开或折叠，不能提交（TPL-02）。</summary>
        public bool HandleActivateNode(TreeNode node)
        {
            if (node == null) return false;
            if (node.Tag is string p)
            {
                Commit(p);
                return true;
            }
            node.Toggle();
            return false;
        }

        public void CancelDropDown()
        {
            _selected = _pathBeforeOpen;
            UpdateDisplay();
            if (_drop.Visible) _drop.Close(ToolStripDropDownCloseReason.Keyboard);
        }

        void Commit(string path)
        {
            if (_drop.Visible) _drop.Close(ToolStripDropDownCloseReason.ItemClicked);
            string normalized = path ?? TemplateCatalog.Empty;
            if (string.Equals(normalized, _selected, StringComparison.Ordinal)) return;
            _selected = normalized;
            UpdateDisplay();
            SelectedPathChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _drop.Dispose();
                _tip.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
