using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 带模糊搜索的下拉（SRCH-01）：元素模板、文字样式、高程标尺定义、图层共用。
    /// 收起时显示当前值；展开后焦点在搜索框，↑↓ 选择、Enter 采用、Esc 保留原值。
    /// 节点 Tag 为 null 表示分组或提示，只能展开/折叠，不能提交。
    /// </summary>
    public abstract class SearchPicker : UserControl
    {
        public const string NoMatchText = "无匹配项";
        /// <summary>TreeView 每千个节点约需 0.2～1 s，搜索结果只列出前若干项，其余提示补充关键字。</summary>
        protected const int MaxResults = 100;

        /// <summary>当前展开的下拉。工具运行时宿主会先处理 Esc、Enter 和方向键，须由键盘钩子转交给它。</summary>
        public static SearchPicker Active { get; private set; }

        readonly DropButton _display = new DropButton { Dock = DockStyle.Fill, AccessibleRole = AccessibleRole.ComboBox };
        readonly ToolStripDropDown _drop = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty };
        readonly SearchBoxControl _search = new SearchBoxControl { Dock = DockStyle.Top, AccessibleName = "搜索" };
        readonly Panel _body = new Panel { Padding = new Padding(1), BackColor = SystemColors.ControlDark };
        readonly ToolStripControlHost _host;
        readonly ToolTip _tip = new ToolTip();
        int _closedAt;

        public TreeView Tree { get; } = new TreeView
        {
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ShowLines = true, ShowPlusMinus = true,
            ShowRootLines = true, ShowNodeToolTips = true, PathSeparator = "\\", Scrollable = true,
        };
        public TextBox SearchBox => _search;
        public string DisplayText => _display.Text;
        public bool IsDropDownOpen => _drop.Visible;

        protected SearchPicker()
        {
            Height = 24;
            MinimumSize = new Size(90, 22);
            Controls.Add(_display);
            _body.Controls.Add(Tree);
            _body.Controls.Add(_search);
            _host = new ToolStripControlHost(_body) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false };
            _drop.Items.Add(_host);
            TreeHighlight.Attach(Tree);

            // 再次单击已展开的下拉时，AutoClose 会先关闭它，不应随即重新打开。
            _display.Click += (s, e) => { if (Environment.TickCount - _closedAt > 200) OpenDropDown(); };
            _display.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.F4 && !(e.Alt && e.KeyCode == Keys.Down)) return;
                OpenDropDown();
                e.Handled = true;
            };
            _display.KeyPress += (s, e) =>
            {
                if (char.IsControl(e.KeyChar) || char.IsWhiteSpace(e.KeyChar) || !OpenDropDown()) return;
                _search.Text = e.KeyChar.ToString();
                _search.SelectionStart = 1;
                e.Handled = true;
            };
            _drop.Closed += (s, e) => { _closedAt = Environment.TickCount; if (Active == this) Active = null; };
            _drop.Opened += (s, e) => { Active = this; Tree.SelectedNode?.EnsureVisible(); _search.Focus(); };
            _search.TextChanged += (s, e) => Populate();
            _search.KeyDown += (s, e) => e.Handled = e.SuppressKeyPress = HandleKey(e.KeyCode, true);
            Tree.KeyDown += (s, e) => e.Handled = e.SuppressKeyPress = HandleKey(e.KeyCode, false);
            Tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button == MouseButtons.Left && Tree.HitTest(e.Location).Location != TreeViewHitTestLocations.PlusMinus)
                    ActivateNode(e.Node);
            };
        }

        /// <summary>按关键字填充节点，返回应选中的节点；关键字为空时应为当前值，否则为首个匹配项。</summary>
        protected abstract TreeNode Fill(TreeNodeCollection nodes, string query);
        /// <summary>提交叶节点的 Tag。</summary>
        protected abstract void Commit(object tag);
        protected virtual bool BeforeOpen() => true;
        /// <summary>条目总数，用于确定下拉高度。</summary>
        protected abstract int ItemCount { get; }
        protected virtual int ListWidth => LogicalToDeviceUnits(240);

        protected void SetDisplay(string text, bool error = false)
        {
            _display.Text = text ?? "";
            _display.ForeColor = error ? Color.Firebrick : SystemColors.ControlText;
            _display.Invalidate();
            _tip.SetToolTip(_display, text);
        }

        public bool OpenDropDown()
        {
            if (!BeforeOpen()) return false;
            _body.Font = Font;
            _search.Clear();
            Populate();
            int rows = Math.Min(14, Math.Max(4, ItemCount + 1));
            _body.Size = _host.Size = new Size(Math.Max(Width, ListWidth),
                _search.PreferredHeight + rows * Tree.ItemHeight + LogicalToDeviceUnits(6));
            if (IsHandleCreated) _drop.Show(this, new Point(0, Height));
            return true;
        }

        public void CancelDropDown()
        {
            if (_drop.Visible) _drop.Close(ToolStripDropDownCloseReason.Keyboard);
        }

        /// <summary>重建候选节点；只影响下拉内容，不改变当前值。</summary>
        public void Populate()
        {
            string query = _search.Text.Trim();
            Tree.BeginUpdate();
            try
            {
                Tree.Nodes.Clear();
                var target = Fill(Tree.Nodes, query);
                if (target == null && query.Length > 0)
                {
                    target = new TreeNode(NoMatchText);
                    Tree.Nodes.Add(target);
                }
                for (var p = target?.Parent; p != null; p = p.Parent) p.Expand();
                Tree.SelectedNode = target;
            }
            finally { Tree.EndUpdate(); }
            Tree.SelectedNode?.EnsureVisible();
        }

        /// <summary>叶节点提交；分组只展开或折叠。</summary>
        public bool ActivateNode(TreeNode node)
        {
            if (node == null) return false;
            if (node.Tag == null) { node.Toggle(); return false; }
            var tag = node.Tag;
            if (_drop.Visible) _drop.Close(ToolStripDropDownCloseReason.ItemClicked);
            Commit(tag);
            return true;
        }

        /// <summary>处理钩子截获的按键；返回 true 表示已处理，不再交给宿主。</summary>
        public bool HandleHostKey(Keys key)
        {
            if (key != Keys.Escape && key != Keys.Enter && key != Keys.Down && key != Keys.Up) return false;
            BeginInvoke((Action)(() => HandleKey(key, true)));
            return true;
        }

        bool HandleKey(Keys key, bool fromSearch)
        {
            if (key == Keys.Escape) { CancelDropDown(); return true; }
            if (key == Keys.Enter) { ActivateNode(Tree.SelectedNode); return true; }
            if (!fromSearch || key != Keys.Down && key != Keys.Up) return false;
            var n = Tree.SelectedNode ?? (Tree.Nodes.Count > 0 ? Tree.Nodes[0] : null);
            if (n == null) return true;
            // 分组随方向键展开，使键盘可以到达未匹配时折叠的叶节点。
            if (key == Keys.Down && n.Tag == null) n.Expand();
            var next = key == Keys.Down ? n.NextVisibleNode : n.PrevVisibleNode;
            if (next != null) { Tree.SelectedNode = next; next.EnsureVisible(); }
            return true;
        }

        protected static TreeNode MoreNode(int hidden) => new TreeNode($"还有 {hidden} 项，请补充关键字");

        protected static IEnumerable<TreeNode> Leaves(TreeNodeCollection nodes) =>
            nodes.Cast<TreeNode>().SelectMany(n => n.Tag != null ? new[] { n } : Leaves(n.Nodes));

        protected override void Dispose(bool disposing)
        {
            if (disposing) { if (Active == this) Active = null; _drop.Dispose(); _tip.Dispose(); }
            base.Dispose(disposing);
        }

        sealed class SearchBoxControl : TextBox
        {
            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            static extern IntPtr SendMessage(IntPtr h, int m, IntPtr w, string l);

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SendMessage(Handle, 0x1501, (IntPtr)1, "输入关键字搜索");
            }

            // 弹出窗口会把这些键当作菜单导航处理，须交给搜索框自身。
            protected override bool IsInputKey(Keys keyData) =>
                keyData == Keys.Enter || keyData == Keys.Escape || keyData == Keys.Up || keyData == Keys.Down || base.IsInputKey(keyData);
        }
    }

    /// <summary>平铺列表的搜索下拉，用于文字样式和图层。AllowEmpty 时首项为默认值（空字符串）。</summary>
    public sealed class ListPicker : SearchPicker
    {
        const int Batch = 60;
        readonly Timer _more = new Timer { Interval = 15 };
        readonly Queue<TreeNode> _pending = new Queue<TreeNode>();
        string _selected = "";
        string _emptyText = "";

        public event EventHandler SelectedIndexChanged;
        public List<string> Items { get; } = new List<string>();
        public bool AllowEmpty { get; set; }

        public ListPicker()
        {
            Tree.ShowLines = Tree.ShowPlusMinus = Tree.ShowRootLines = false;
            // 长列表先显示首批，其余在空闲时补齐，避免展开时停顿。
            _more.Tick += (s, e) =>
            {
                Tree.BeginUpdate();
                for (int i = 0; i < Batch && _pending.Count > 0; i++) Tree.Nodes.Add(_pending.Dequeue());
                Tree.EndUpdate();
                if (_pending.Count == 0) _more.Stop();
            };
        }

        protected override int ItemCount => Items.Count;

        protected override void Dispose(bool disposing)
        {
            if (disposing) _more.Dispose();
            base.Dispose(disposing);
        }

        public string EmptyText
        {
            get => _emptyText;
            set { _emptyText = value ?? ""; UpdateDisplay(); }
        }

        public string SelectedItem
        {
            get => _selected;
            set
            {
                if (_selected == (value ?? "")) { UpdateDisplay(); return; }
                _selected = value ?? "";
                UpdateDisplay();
                SelectedIndexChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        public int SelectedIndex
        {
            get => Items.IndexOf(_selected);
            set => SelectedItem = value >= 0 && value < Items.Count ? Items[value] : "";
        }

        public override string Text { get => _selected; set => SelectedItem = value; }

        void UpdateDisplay() => SetDisplay(_selected.Length == 0 ? _emptyText : _selected);

        // 最长名称决定宽度；逐项测量上千个名称明显偏慢，只测字数最多的几项。
        protected override int ListWidth => Math.Min(LogicalToDeviceUnits(420), Items.OrderByDescending(x => x.Length).Take(8).Select(x =>
            TextRenderer.MeasureText(x, Font).Width).DefaultIfEmpty().Max() + SystemInformation.VerticalScrollBarWidth + LogicalToDeviceUnits(16));

        protected override TreeNode Fill(TreeNodeCollection nodes, string query)
        {
            _more.Stop();
            _pending.Clear();
            var empty = new TreeNode(_emptyText) { Tag = "" };
            if (AllowEmpty) nodes.Add(empty);
            var found = FuzzySearch.Filter(Items, x => x, query);
            var shown = found.Take(query.Length > 0 ? MaxResults : Math.Max(Batch, found.IndexOf(_selected) + 20))
                .Select(x => new TreeNode(x) { Tag = x }).ToArray();
            nodes.AddRange(shown);
            if (query.Length > 0)
            {
                if (found.Count > shown.Length) nodes.Add(MoreNode(found.Count - shown.Length));
                return shown.FirstOrDefault();
            }
            foreach (var x in found.Skip(shown.Length)) _pending.Enqueue(new TreeNode(x) { Tag = x });
            if (_pending.Count > 0) _more.Start();
            return shown.FirstOrDefault(n => (string)n.Tag == _selected) ?? (AllowEmpty ? empty : null);
        }

        protected override void Commit(object tag) => SelectedItem = (string)tag;
    }
}