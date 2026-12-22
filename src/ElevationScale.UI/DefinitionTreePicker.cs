using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Library;

namespace ElevationScale.UI
{
    /// <summary>
    /// 标尺定义结构树下拉（5.1 / T3-07 / T5-14 / SRCH-01）：按二级分类展开三级定义，
    /// 分类只能展开或折叠，不可作为定义提交；按“分类/名称”模糊搜索。
    /// </summary>
    public sealed class DefinitionTreePicker : SearchPicker
    {
        List<RulerDefinition> _defs = new List<RulerDefinition>();
        RulerDefinition _selected;
        string _emptyText = "（请选择目标定义）";

        public event EventHandler SelectedDefinitionChanged;
        public bool AllowEmpty { get; set; }

        public DefinitionTreePicker() { UpdateDisplay(); }
        protected override int ItemCount => _defs.Count + _defs.Select(d => d.StyleNo).Distinct().Count();

        public string EmptyText
        {
            get => _emptyText;
            set { _emptyText = value ?? ""; UpdateDisplay(); }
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

        static string FullName(RulerDefinition d) => $"{DefinitionLibrary.CategoryNames[d.StyleNo - 1]}/{d.Name}";

        void UpdateDisplay() => SetDisplay(_selected == null ? _emptyText : FullName(_selected));

        protected override TreeNode Fill(TreeNodeCollection nodes, string query)
        {
            var empty = new TreeNode(_emptyText) { Tag = "" };
            if (AllowEmpty) nodes.Add(empty);
            TreeNode current = null, first = null;
            var visible = FuzzySearch.Filter(_defs, FullName, query);
            foreach (var group in visible.GroupBy(d => d.StyleNo).OrderBy(g => g.Key))
            {
                var category = new TreeNode(DefinitionLibrary.CategoryNames[group.Key - 1]);
                foreach (var d in group.OrderBy(d => d.Name, StringComparer.OrdinalIgnoreCase))
                {
                    var n = new TreeNode(d.Name) { Tag = d };
                    category.Nodes.Add(n);
                    first = first ?? n;
                    if (d.DefinitionId == _selected?.DefinitionId) current = n;
                }
                category.Expand();
                nodes.Add(category);
            }
            return query.Length > 0 ? first : current ?? (AllowEmpty ? empty : null);
        }

        protected override void Commit(object tag)
        {
            var d = tag as RulerDefinition;
            if (_selected?.DefinitionId == d?.DefinitionId) return;
            SelectedDefinition = d;
            SelectedDefinitionChanged?.Invoke(this, EventArgs.Empty);
        }
    }
}