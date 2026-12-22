using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Core.Instances;
using ElevationScale.Core.Tools;

namespace ElevationScale.UI
{
    /// <summary>
    /// Tool 6 删除 / Tool 8 打散确认框（V-131-L～F / V-141）：
    /// - 三列 DataGridView：Model（左对齐）| 双行居中表头“不可删除的标尺\n(参考文件/已锁定/数据损坏)”| 删除/打散数量；
    /// - I-5-A 不计入任何列；I-5-B 计入中间列（V-131-C）；未勾选不完整复选框时结构不完整标尺不计入任何列（T6-11）；
    /// - 活动 Model 行底色突出显示（V-131-E）；列表固定高度可滚动（V-131-D）；
    /// - 复选框变化即时更新 N、M、H（H=0 省略括号）及“确认”按钮可用性（M=0 时灰显，V-131-F）；
    /// - 默认焦点在“取消删除 / 取消打散”，Esc 或 × 等同取消（V-131-A）。
    /// </summary>
    public sealed class RemovalConfirmDialog : Form
    {
        readonly bool _delete;
        readonly List<RulerRecord> _candidates;
        readonly string _activeModel;
        readonly Action<bool> _onIncludeIncompleteChanged;

        readonly Label _headerLabel = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 8),
        };
        readonly DataGridView _grid = new DataGridView
        {
            ScrollBars = ScrollBars.Vertical,
            Margin = Padding.Empty,
            ReadOnly = true,
            AllowUserToAddRows = false,
            AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false,
            RowHeadersVisible = false,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect,
            MultiSelect = false,
            BackgroundColor = Color.White,
            EnableHeadersVisualStyles = false,
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.EnableResizing,
        };
        readonly CheckBox _includeIncompleteBox = new CheckBox { AutoSize = true, Margin = new Padding(0, 8, 0, 6) };
        readonly Button _okBtn = new Button { AutoSize = true, DialogResult = DialogResult.OK };
        readonly Button _cancelBtn = new Button { AutoSize = true, DialogResult = DialogResult.Cancel };

        public Label HeaderLabel => _headerLabel;
        public DataGridView Grid => _grid;
        public CheckBox IncludeIncompleteCheckBox => _includeIncompleteBox;
        public Button ConfirmButton => _okBtn;
        public Button CancelActionButton => _cancelBtn;
        public bool IncludeIncomplete => _includeIncompleteBox.Checked;

        public RemovalConfirmDialog(
            bool isDelete,
            IEnumerable<RulerRecord> candidates,
            string activeModel,
            bool initialIncludeIncomplete = true,
            Action<bool> onIncludeIncompleteChanged = null)
        {
            _delete = isDelete;
            _candidates = (candidates ?? Enumerable.Empty<RulerRecord>()).ToList();
            _activeModel = activeModel ?? "";
            _onIncludeIncompleteChanged = onIncludeIncompleteChanged;

            string verb = isDelete ? "删除" : "打散";
            Text = verb + "高程标尺";
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;

            // 停靠控件不参与窗体自动尺寸计算，会把窗口压到最窄；改为固定内容宽度 + 表格布局求高度。
            int inner = Math.Max(LogicalToDeviceUnits(440), Font.Height * 28);
            _headerLabel.MaximumSize = new Size(inner, 0);
            _grid.ColumnHeadersHeight = Font.Height * 2 + LogicalToDeviceUnits(10);
            _grid.RowTemplate.Height = Font.Height + LogicalToDeviceUnits(8);
            _grid.Size = new Size(inner, _grid.ColumnHeadersHeight + _grid.RowTemplate.Height * 5 + 4);
            _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 243, 243);

            var colModel = new DataGridViewTextBoxColumn
            {
                Name = "Model",
                HeaderText = "Model",
                Width = inner * 32 / 100,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            colModel.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            colModel.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;

            var colBlocked = new DataGridViewTextBoxColumn
            {
                Name = "Blocked",
                HeaderText = $"不可{verb}的标尺\n(参考文件/已锁定/数据损坏)",
                Width = inner * 46 / 100,
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            colBlocked.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            colBlocked.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            var colCount = new DataGridViewTextBoxColumn
            {
                Name = "Count",
                HeaderText = verb + "数量",
                SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
            };
            colCount.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            colCount.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            _grid.Columns.AddRange(colModel, colBlocked, colCount);

            _includeIncompleteBox.Text = verb + "不完整的标尺";
            _includeIncompleteBox.Checked = initialIncludeIncomplete;

            _okBtn.Text = "确认" + verb;
            _cancelBtn.Text = "取消" + verb;
            foreach (var b in new[] { _okBtn, _cancelBtn })
            {
                b.MinimumSize = new Size(LogicalToDeviceUnits(84), Font.Height + LogicalToDeviceUnits(10));
                b.Margin = new Padding(6, 0, 0, 0);
            }
            var btnBar = new FlowLayoutPanel
            {
                FlowDirection = FlowDirection.LeftToRight,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = false,
                Anchor = AnchorStyles.Right,
                Margin = new Padding(0, 4, 0, 0),
            };
            btnBar.Controls.Add(_okBtn);
            btnBar.Controls.Add(_cancelBtn);

            var body = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(LogicalToDeviceUnits(12), LogicalToDeviceUnits(12)),
            };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, inner));
            body.Controls.Add(_headerLabel, 0, 0);
            body.Controls.Add(_grid, 0, 1);
            body.Controls.Add(_includeIncompleteBox, 0, 2);
            body.Controls.Add(btnBar, 0, 3);
            Controls.Add(body);
            void Fit()
            {
                var size = body.GetPreferredSize(Size.Empty);
                ClientSize = new Size(size.Width + body.Left * 2, size.Height + body.Top * 2);
            }
            body.SizeChanged += (s, e) => Fit();

            AcceptButton = _okBtn;
            CancelButton = _cancelBtn;
            ActiveControl = _cancelBtn;
            Shown += (s, e) => _cancelBtn.Focus(); // V-131-A：默认焦点始终在“取消”

            _includeIncompleteBox.CheckedChanged += (s, e) =>
            {
                _onIncludeIncompleteChanged?.Invoke(_includeIncompleteBox.Checked);
                Refill();
            };

            _ = _grid.Handle;
            Refill();
            Fit();
        }

        public void Refill()
        {
            string verb = _delete ? "删除" : "打散";
            var exec = _candidates
                .Where(r => r != null && r.Assessment != null && r.Assessment.DeleteEligible &&
                            (r.Assessment.Status == RulerStatus.Complete || _includeIncompleteBox.Checked))
                .ToList();

            var executable = new HashSet<RulerRecord>(exec);
            var (n, m, h) = RemovalPlanner.Counts(exec.Select(r => (r.Model, r.Visible)));
            string invisPart = h > 0 ? $"（其中 {h} 条当前不可见）" : "";
            _headerLabel.Text = $"是否{verb}选中的高程标尺？将{verb} {n} 个 Model 中的 {m} 条高程标尺{invisPart}";

            _grid.Rows.Clear();
            var visibleRecords = _candidates.Where(r => r != null && r.Assessment?.Status != RulerStatus.DataDamagedA).ToList();
            var groups = visibleRecords
                .GroupBy(r => r.Model)
                .OrderBy(g => !string.Equals(g.Key, _activeModel, StringComparison.Ordinal))
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .ToList();

            // V-131-B：选择集范围即使当前 0 条可执行也确保显示单行活动 Model 版式
            if (groups.Count == 0 && !string.IsNullOrEmpty(_activeModel))
            {
                int rowIdx = _grid.Rows.Add(_activeModel, "0", "0");
                _grid.Rows[rowIdx].DefaultCellStyle.BackColor = Color.FromArgb(220, 236, 252);
            }
            else
            {
                foreach (var g in groups)
                {
                    // V-131-C：中间列统计参考文件、已锁定、I-5-B 数据损坏（按实例去重）；未勾选排除的普通不完整标尺不计入任何列
                    int blocked = g.Count(r => !r.Assessment.DeleteEligible && r.Assessment.Status != RulerStatus.DataDamagedA);
                    int toAct = g.Count(executable.Contains);
                    int rowIdx = _grid.Rows.Add(g.Key, blocked.ToString(), toAct.ToString());
                    if (string.Equals(g.Key, _activeModel, StringComparison.Ordinal))
                        _grid.Rows[rowIdx].DefaultCellStyle.BackColor = Color.FromArgb(220, 236, 252); // V-131-E
                }
            }

            _grid.ClearSelection();
            _okBtn.Enabled = m > 0; // V-131-F：数量为 0 时“确认删除/打散”灰显
        }
    }
}
