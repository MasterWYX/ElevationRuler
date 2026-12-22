using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 第 4 章公共组件“Model 选择”对话框（MS-00～MS-13）：
    /// - Model范围下拉（所有Model / Design Model / Drawing Model / Sheet Model），仅过滤显示（MS-02）
    /// - 列表含：勾选列、编号、Model名称；宽度按最长名称自适应，超长省略并悬停显示全名；行数过多出现竖向滚动条（MS-07/09）
    /// - 全选 / 取消全选 / 反选仅作用于当前过滤可见行（MS-03）
    /// - 无“确定/取消”按钮，勾选立即生效，点右上角 X 关闭；不显示底部说明文字；V-32 输出到状态栏；Z 轴锁定 2D 行灰显且悬停提示 V-33（MS-06/07/11）
    /// </summary>
    public sealed class ModelSelectDialog : Form
    {
        readonly List<ModelDescriptor> _models;
        readonly ModelSelectionState _state;
        readonly Action<string> _statusSink;
        readonly ComboBox _scope = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        readonly ListView _list = new ListView
        {
            View = View.Details,
            CheckBoxes = true,
            FullRowSelect = true,
            GridLines = true,
            HeaderStyle = ColumnHeaderStyle.Nonclickable,
            ShowItemToolTips = true,
            Dock = DockStyle.Fill,
        };
        bool _suppressItemCheck;

        public event EventHandler SelectionChanged;
        public ComboBox ScopeCombo => _scope;
        public ListView ModelList => _list;

        public ModelSelectDialog(IReadOnlyList<ModelDescriptor> models, ModelSelectionState state, Action<string> statusSink = null)
        {
            _models = (models ?? Array.Empty<ModelDescriptor>()).OrderBy(m => m.DisplayIndex).ToList();
            _state = state ?? throw new ArgumentNullException(nameof(state));
            _statusSink = statusSink;

            Text = ToolSettingsPanel.ModelRowText;
            KeyPreview = true; // 勾选即时生效，Esc 等同于关闭窗口
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            ShowInTaskbar = false;
            Padding = new Padding(8);

            var topRow = new TableLayoutPanel { ColumnCount = 2, Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, 6) };
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _scope.Items.AddRange(ModelSelectionState.ScopeFilters);
            _scope.SelectedItem = _state.ScopeFilter;
            topRow.Controls.Add(new Label { Text = "Model范围", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 6, 3) }, 0, 0);
            topRow.Controls.Add(_scope, 1, 0);

            _list.Columns.Add("", LogicalToDeviceUnits(28));
            _list.Columns.Add("编号", LogicalToDeviceUnits(48), HorizontalAlignment.Center);
            int maxNamePx;
            using (var g = CreateGraphics())
            {
                maxNamePx = _models.Select(m => TextRenderer.MeasureText(g, m.Name ?? "", Font).Width).DefaultIfEmpty(80).Max() + LogicalToDeviceUnits(20);
            }
            int cappedNameCol = Math.Min(Math.Max(maxNamePx, LogicalToDeviceUnits(120)), LogicalToDeviceUnits(300));
            _list.Columns.Add("Model名称", cappedNameCol);

            int buttonH = Font.Height + LogicalToDeviceUnits(9);
            var foot = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, Dock = DockStyle.Bottom, Height = buttonH + LogicalToDeviceUnits(8), Padding = new Padding(0, LogicalToDeviceUnits(8), 0, 0) };
            foot.RowStyles.Add(new RowStyle(SizeType.Absolute, buttonH));
            for (int i = 0; i < 3; i++) foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            foot.Controls.Add(MakeBtn("全选", () => Batch("all")), 0, 0);
            foot.Controls.Add(MakeBtn("取消全选", () => Batch("none")), 1, 0);
            foot.Controls.Add(MakeBtn("反选", () => Batch("invert")), 2, 0);

            Controls.Add(_list);
            Controls.Add(topRow);
            Controls.Add(foot);

            _scope.SelectedIndexChanged += (s, e) =>
            {
                _state.ScopeFilter = (string)_scope.SelectedItem;
                Refill();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            };
            _list.ItemCheck += OnItemCheck;

            int visibleRows = Math.Min(Math.Max(_models.Count, 3), 10);
            int rowH = Math.Max(LogicalToDeviceUnits(20), Font.Height + 6);
            int listH = rowH * (visibleRows + 1) + LogicalToDeviceUnits(12);
            int totalW = Math.Max(LogicalToDeviceUnits(240), LogicalToDeviceUnits(28 + 48 + 36) + cappedNameCol);
            ClientSize = new Size(totalW, topRow.PreferredSize.Height + listH + foot.Height + Padding.Vertical);
            _ = _list.Handle;

            Refill();
        }

        Button MakeBtn(string text, Action onClick)
        {
            var b = new Button { Text = text, Dock = DockStyle.Fill, Margin = new Padding(2, 0, 2, 0) };
            b.Click += (s, e) => onClick();
            return b;
        }

        void Batch(string op)
        {
            var msg = _state.ApplyBatch(_models, op);
            if (msg != null) _statusSink?.Invoke(Messages.Format(msg));
            Refill();
            SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        void OnItemCheck(object sender, ItemCheckEventArgs e)
        {
            if (_suppressItemCheck) return;
            var m = (ModelDescriptor)_list.Items[e.Index].Tag;
            if (_state.IsRowDisabled(m))
            {
                e.NewValue = CheckState.Unchecked;
                _statusSink?.Invoke(Messages.Format("V-33"));
                return;
            }
            var msg = _state.SetChecked(_models, m.InternalId, e.NewValue == CheckState.Checked);
            if (msg != null)
            {
                e.NewValue = CheckState.Checked;
                _statusSink?.Invoke(Messages.Format(msg));
                return;
            }
            if (IsHandleCreated) BeginInvoke((Action)(() => SelectionChanged?.Invoke(this, EventArgs.Empty)));
            else SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        public void Refill()
        {
            _suppressItemCheck = true;
            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (var m in _state.VisibleModels(_models))
            {
                bool dis = _state.IsRowDisabled(m);
                var item = new ListViewItem(new[] { "", m.DisplayIndex.ToString(), m.Name })
                {
                    Tag = m,
                    Checked = _state.IsChecked(m),
                    ForeColor = dis ? SystemColors.GrayText : SystemColors.WindowText,
                    ToolTipText = dis ? Messages.Format("V-33") : m.Name,
                };
                _list.Items.Add(item);
            }
            _list.EndUpdate();
            _suppressItemCheck = false;
        }
    }
}
