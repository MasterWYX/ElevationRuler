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
        const int MaxVisibleRows = 6;

        readonly bool _delete;
        readonly List<RulerRecord> _candidates;
        readonly string _activeModel;
        readonly Action<bool> _onIncludeIncompleteChanged;
        readonly TableLayoutPanel _body;
        readonly Panel _bottomBar;

        readonly Label _headerLabel = new Label
        {
            AutoSize = true,
            Margin = new Padding(0, 0, 0, 6),
        };
        readonly DataGridView _grid = new DataGridView
        {
            ScrollBars = ScrollBars.None,
            BorderStyle = BorderStyle.FixedSingle,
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
            ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing,
        };
        readonly CheckBox _includeIncompleteBox = new CheckBox
        {
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            Margin = new Padding(0, 0, 10, 0),
        };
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

            _grid.ColumnHeadersHeight = Font.Height * 2 + LogicalToDeviceUnits(8);
            _grid.RowTemplate.Height = Font.Height + LogicalToDeviceUnits(6);
            _grid.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.True;
            _grid.ColumnHeadersDefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            _grid.ColumnHeadersDefaultCellStyle.BackColor = Color.FromArgb(243, 243, 243);
            _grid.ColumnHeadersDefaultCellStyle.Padding = Padding.Empty;
            _grid.DefaultCellStyle.Padding = new Padding(LogicalToDeviceUnits(4), 0, LogicalToDeviceUnits(4), 0);

            var colModel = new DataGridViewTextBoxColumn
            {
                Name = "Model",
                HeaderText = "Model",
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            colModel.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleLeft;
            colModel.HeaderCell.Style.Padding = new Padding(LogicalToDeviceUnits(4), 0, LogicalToDeviceUnits(4), 0);
            colModel.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleLeft;

            var colBlocked = new DataGridViewTextBoxColumn
            {
                Name = "Blocked",
                HeaderText = $"不可{verb}的标尺\n(参考文件/已锁定/数据损坏)",
                SortMode = DataGridViewColumnSortMode.NotSortable,
            };
            colBlocked.HeaderCell.Style.Alignment = DataGridViewContentAlignment.MiddleCenter;
            colBlocked.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;

            var colCount = new DataGridViewTextBoxColumn
            {
                Name = "Count",
                HeaderText = verb + "数量",
                SortMode = DataGridViewColumnSortMode.NotSortable,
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
                b.MinimumSize = new Size(LogicalToDeviceUnits(74), Font.Height + LogicalToDeviceUnits(8));
                b.Margin = Padding.Empty;
            }

            _bottomBar = new Panel
            {
                Margin = new Padding(0, LogicalToDeviceUnits(6), 0, 0),
            };
            _bottomBar.Controls.Add(_includeIncompleteBox);
            _bottomBar.Controls.Add(_okBtn);
            _bottomBar.Controls.Add(_cancelBtn);

            int outerPad = LogicalToDeviceUnits(10);
            _body = new TableLayoutPanel
            {
                ColumnCount = 1,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Location = new Point(outerPad, outerPad),
                Margin = Padding.Empty,
            };
            _body.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, LogicalToDeviceUnits(300)));
            _body.Controls.Add(_headerLabel, 0, 0);
            _body.Controls.Add(_grid, 0, 1);
            _body.Controls.Add(_bottomBar, 0, 2);
            Controls.Add(_body);

            AcceptButton = _okBtn;
            CancelButton = _cancelBtn;
            ActiveControl = _cancelBtn;
            Load += (s, e) => UpdateCompactLayout();
            Shown += (s, e) =>
            {
                UpdateCompactLayout();
                _cancelBtn.Focus(); // V-131-A：默认焦点始终在“取消”
            };

            _includeIncompleteBox.CheckedChanged += (s, e) =>
            {
                _onIncludeIncompleteChanged?.Invoke(_includeIncompleteBox.Checked);
                Refill();
            };

            _ = _grid.Handle;
            Refill();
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
            UpdateCompactLayout();
        }

        int MeasureCellText(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            int max = 0;
            foreach (var line in text.Split('\n'))
            {
                int w = TextRenderer.MeasureText(line, Font, Size.Empty, TextFormatFlags.NoPadding).Width;
                if (w > max) max = w;
            }
            return max;
        }

        void UpdateCompactLayout()
        {
            int cellPad = LogicalToDeviceUnits(16);
            int wModel = MeasureCellText(_grid.Columns[0].HeaderText) + cellPad;
            int wBlocked = MeasureCellText(_grid.Columns[1].HeaderText) + cellPad;
            int wCount = MeasureCellText(_grid.Columns[2].HeaderText) + cellPad;

            foreach (DataGridViewRow row in _grid.Rows)
            {
                wModel = Math.Max(wModel, MeasureCellText(Convert.ToString(row.Cells[0].Value)) + cellPad);
                wBlocked = Math.Max(wBlocked, MeasureCellText(Convert.ToString(row.Cells[1].Value)) + cellPad);
                wCount = Math.Max(wCount, MeasureCellText(Convert.ToString(row.Cells[2].Value)) + cellPad);
            }
            wModel = Math.Min(wModel, LogicalToDeviceUnits(220));

            bool needVScroll = _grid.Rows.Count > MaxVisibleRows;
            _grid.ScrollBars = needVScroll ? ScrollBars.Vertical : ScrollBars.None;
            int vScrollW = needVScroll ? SystemInformation.VerticalScrollBarWidth : 0;

            int btnGap = LogicalToDeviceUnits(6);
            int minMidGap = LogicalToDeviceUnits(12);
            Size chkSize = _includeIncompleteBox.GetPreferredSize(Size.Empty);
            Size okSize = _okBtn.GetPreferredSize(Size.Empty);
            Size cancelSize = _cancelBtn.GetPreferredSize(Size.Empty);
            okSize = new Size(Math.Max(okSize.Width, _okBtn.MinimumSize.Width), Math.Max(okSize.Height, _okBtn.MinimumSize.Height));
            cancelSize = new Size(Math.Max(cancelSize.Width, _cancelBtn.MinimumSize.Width), Math.Max(cancelSize.Height, _cancelBtn.MinimumSize.Height));

            int bottomMinW = chkSize.Width + minMidGap + okSize.Width + btnGap + cancelSize.Width;
            int gridW = wModel + wBlocked + wCount + vScrollW + 2;
            if (gridW < bottomMinW)
            {
                wBlocked += bottomMinW - gridW;
                gridW = bottomMinW;
            }

            _grid.Columns[0].Width = wModel;
            _grid.Columns[1].Width = wBlocked;
            _grid.Columns[2].Width = wCount;

            int visibleRows = Math.Min(Math.Max(_grid.Rows.Count, 1), MaxVisibleRows);
            int rowsH = 0;
            for (int i = 0; i < visibleRows && i < _grid.Rows.Count; i++)
                rowsH += _grid.Rows[i].Height;
            if (rowsH == 0) rowsH = _grid.RowTemplate.Height;

            _grid.Size = new Size(gridW, _grid.ColumnHeadersHeight + rowsH + 2);
            int clientDiff = _grid.ClientSize.Width - (_grid.Columns[0].Width + _grid.Columns[1].Width + _grid.Columns[2].Width);
            if (clientDiff != 0)
                _grid.Columns[1].Width = Math.Max(LogicalToDeviceUnits(60), _grid.Columns[1].Width + clientDiff);

            int bottomH = Math.Max(chkSize.Height, Math.Max(okSize.Height, cancelSize.Height));
            _bottomBar.Size = new Size(gridW, bottomH);
            _includeIncompleteBox.Location = new Point(0, (bottomH - chkSize.Height) / 2);
            _cancelBtn.Size = cancelSize;
            _cancelBtn.Location = new Point(gridW - cancelSize.Width, (bottomH - cancelSize.Height) / 2);
            _okBtn.Size = okSize;
            _okBtn.Location = new Point(_cancelBtn.Left - btnGap - okSize.Width, (bottomH - okSize.Height) / 2);

            _headerLabel.MaximumSize = new Size(gridW, 0);
            _body.ColumnStyles[0] = new ColumnStyle(SizeType.Absolute, gridW);
            _body.PerformLayout();
            var size = _body.GetPreferredSize(Size.Empty);
            ClientSize = new Size(size.Width + _body.Left * 2, size.Height + _body.Top * 2);
        }
    }
}
