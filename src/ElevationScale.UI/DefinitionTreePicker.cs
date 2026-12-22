using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Library;

namespace ElevationScale.UI
{
    /// <summary>
    /// 标尺定义结构树下拉（5.1 / T3-07 / T5-14）：
    /// 按二级分类（样式01～05）展开三级定义；二级分类只能展开/折叠，不可作为定义提交；Esc 保留原值。
    /// </summary>
    public sealed class DefinitionTreePicker : UserControl
    {
        readonly Button _display = new DropButton { Dock = DockStyle.Fill, AccessibleRole = AccessibleRole.ComboBox };
        readonly ToolStripDropDown _drop = new ToolStripDropDown { AutoClose = true, Padding = Padding.Empty };
        readonly TreeView _tree = new TreeView
        {
            HideSelection = false,
            BorderStyle = BorderStyle.FixedSingle,
            ShowLines = true,
            ShowPlusMinus = true,
            ShowRootLines = true,
            Scrollable = true,
        };
        readonly ToolStripControlHost _host;
        List<RulerDefinition> _defs = new List<RulerDefinition>();
        RulerDefinition _selected;
        RulerDefinition _beforeOpen;

        public event EventHandler SelectedDefinitionChanged;
        public bool AllowEmpty { get; set; }
        public string EmptyText { get; set; } = "（请选择目标定义）";
        public TreeView Tree => _tree;
        public string DisplayText => _display.Text;

        public DefinitionTreePicker()
        {
            Height = 24;
            MinimumSize = new Size(120, 22);
            Controls.Add(_display);
            _host = new ToolStripControlHost(_tree) { Margin = Padding.Empty, Padding = Padding.Empty, AutoSize = false };
            _drop.Items.Add(_host);
            TreeHighlight.Attach(_tree);
            _display.Click += (s, e) => OpenDropDown();
            _display.KeyDown += (s, e) =>
            {
                if (e.KeyCode != Keys.F4 && !(e.Alt && e.KeyCode == Keys.Down)) return;
                OpenDropDown();
                e.Handled = true;
            };
            _tree.NodeMouseClick += (s, e) =>
            {
                if (e.Button != MouseButtons.Left || e.Node == null) return;
                if (_tree.HitTest(e.Location).Location == TreeViewHitTestLocations.PlusMinus) return;
                ActivateNode(e.Node);
            };
            _tree.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape)
                {
                    _selected = _beforeOpen;
                    UpdateDisplay();
                    _drop.Close(ToolStripDropDownCloseReason.Keyboard);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
                else if (e.KeyCode == Keys.Enter && _tree.SelectedNode != null)
                {
                    ActivateNode(_tree.SelectedNode);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            UpdateDisplay();
        }

        public void LoadDefinitions(IEnumerable<RulerDefinition> definitions)
        {
            _defs = (definitions ?? Enumerable.Empty<RulerDefinition>()).ToList();
            if (_selected != null)
                _selected = _defs.FirstOrDefault(d => d.DefinitionId == _selected.DefinitionId);
            UpdateDisplay();
        }

        public RulerDefinition SelectedDefinition
        {
            get => _selected;
            set { _selected = value; UpdateDisplay(); }
        }

        void UpdateDisplay()
        {
            _display.Text = _selected == null ? EmptyText
                : $"{DefinitionLibrary.CategoryNames[_selected.StyleNo - 1]}/{_selected.Name}";
        }

        public void OpenDropDown()
        {
            _beforeOpen = _selected;
            int w = Math.Max(Width, LogicalToDeviceUnits(240));
            int h = LogicalToDeviceUnits(280);
            _host.Size = new Size(w, h);
            _tree.Size = new Size(w, h);
            BuildTree();
            if (IsHandleCreated)
            {
                _drop.Show(this, new Point(0, Height));
                _tree.SelectedNode?.EnsureVisible();
                _tree.Focus();
            }
        }

        public void BuildTree()
        {
            _tree.BeginUpdate();
            _tree.Nodes.Clear();
            TreeNode target = null;
            if (AllowEmpty)
            {
                var empty = new TreeNode(EmptyText) { Tag = "" };
                _tree.Nodes.Add(empty);
                if (_selected == null) target = empty;
            }
            for (int s = 1; s <= 5; s++)
            {
                var inCat = _defs.Where(d => d.StyleNo == s).OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
                if (inCat.Count == 0) continue;
                var catNode = new TreeNode(DefinitionLibrary.CategoryNames[s - 1]) { Tag = null };
                foreach (var d in inCat)
                {
                    var dn = new TreeNode(d.Name) { Tag = d };
                    catNode.Nodes.Add(dn);
                    if (_selected != null && d.DefinitionId == _selected.DefinitionId) target = dn;
                }
                catNode.Expand();
                _tree.Nodes.Add(catNode);
            }
            if (target != null)
            {
                target.Parent?.Expand();
                _tree.SelectedNode = target;
                target.EnsureVisible();
            }
            _tree.EndUpdate();
        }

        public bool ActivateNode(TreeNode node)
        {
            if (node == null) return false;
            if (node.Tag is RulerDefinition d) { Commit(d); return true; }
            if (AllowEmpty && node.Tag is string s && s.Length == 0) { Commit(null); return true; }
            node.Toggle();
            return false;
        }

        void Commit(RulerDefinition d)
        {
            if (_drop.Visible) _drop.Close(ToolStripDropDownCloseReason.ItemClicked);
            if (_selected?.DefinitionId == d?.DefinitionId) return;
            _selected = d;
            UpdateDisplay();
            SelectedDefinitionChanged?.Invoke(this, EventArgs.Empty);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _drop.Dispose();
            base.Dispose(disposing);
        }
    }
}
