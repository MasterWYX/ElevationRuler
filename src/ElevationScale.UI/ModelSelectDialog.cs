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
    /// 第 4 章公共组件“Model 选择”对话框（MS-00～MS-13）：
    /// - Model范围下拉（所有Model / Design Model / Drawing Model / Sheet Model），仅过滤显示（MS-02）
    /// - 列表含：勾选列、编号、Model名称；宽度按最长名称自适应，超长省略并悬停显示全名；行数过多出现竖向滚动条（MS-07/09）
    /// - 全选 / 取消全选 / 反选仅作用于当前过滤可见行（MS-03）
    /// - 无“确定/取消”按钮，勾选立即生效，点右上角 X 关闭；不显示底部说明文字；V-32 输出到状态栏；Z 轴锁定 2D 行灰显且悬停提示 V-33（MS-06/07/11）
    /// </summary>
    public sealed class ModelSelectDialog : Form
    {
        const int MaxVisibleRows = 10;

        readonly List<ModelDescriptor> _models;
        readonly ModelSelectionState _state;
        readonly Action<string> _statusSink;
        Control _anchorControl;
        readonly TableLayoutPanel _topRow;
        readonly TableLayoutPanel _foot;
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

        public ModelSelectDialog(IReadOnlyList<ModelDescriptor> models, ModelSelectionState state, Action<string> statusSink = null, Control anchorControl = null)
        {
            _models = (models ?? Array.Empty<ModelDescriptor>()).OrderBy(m => m.DisplayIndex).ToList();
            _state = state ?? throw new ArgumentNullException(nameof(state));
            _statusSink = statusSink;
            _anchorControl = anchorControl;

            Text = ToolSettingsPanel.ModelRowText;
            KeyPreview = true; // 勾选即时生效，Esc 等同于关闭窗口
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = SystemFonts.MessageBoxFont;
            FormBorderStyle = FormBorderStyle.FixedToolWindow;
            MaximizeBox = MinimizeBox = false;
            StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false;
            int outerPad = LogicalToDeviceUnits(6);
            Padding = new Padding(outerPad);

            _topRow = new TableLayoutPanel
            {
                ColumnCount = 2,
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(0, 0, 0, LogicalToDeviceUnits(4)),
            };
            _topRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _topRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _scope.Items.AddRange(ModelSelectionState.ScopeFilters);
            _scope.SelectedItem = _state.ScopeFilter;
            _topRow.Controls.Add(new Label { Text = "Model范围", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 6, 3) }, 0, 0);
            _topRow.Controls.Add(_scope, 1, 0);

            _list.Columns.Add("", LogicalToDeviceUnits(24));
            _list.Columns.Add("编号", LogicalToDeviceUnits(38), HorizontalAlignment.Center);
            _list.Columns.Add("Model名称", LogicalToDeviceUnits(80));

            int buttonH = Font.Height + LogicalToDeviceUnits(7);
            int footTopPad = LogicalToDeviceUnits(5);
            _foot = new TableLayoutPanel
            {
                ColumnCount = 3,
                RowCount = 1,
                Dock = DockStyle.Bottom,
                Height = buttonH + footTopPad,
                Padding = new Padding(0, footTopPad, 0, 0),
            };
            _foot.RowStyles.Add(new RowStyle(SizeType.Absolute, buttonH));
            for (int i = 0; i < 3; i++) _foot.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.33f));
            _foot.Controls.Add(MakeBtn("全选", () => Batch("all")), 0, 0);
            _foot.Controls.Add(MakeBtn("取消全选", () => Batch("none")), 1, 0);
            _foot.Controls.Add(MakeBtn("反选", () => Batch("invert")), 2, 0);

            Controls.Add(_list);
            Controls.Add(_topRow);
            Controls.Add(_foot);

            _scope.SelectedIndexChanged += (s, e) =>
            {
                _state.ScopeFilter = (string)_scope.SelectedItem;
                Refill();
                SelectionChanged?.Invoke(this, EventArgs.Empty);
            };
            _list.ItemCheck += OnItemCheck;
            Load += (s, e) =>
            {
                FitCompactLayout();
                PlaceBesideOwner();
            };
            Shown += (s, e) =>
            {
                FitCompactLayout();
                PlaceBesideOwner();
            };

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
            FitCompactLayout();
        }

        int MeasureTextWidth(string text) =>
            string.IsNullOrEmpty(text) ? 0 : TextRenderer.MeasureText(text, Font, Size.Empty, TextFormatFlags.NoPadding).Width;

        void FitCompactLayout()
        {
            int col0 = LogicalToDeviceUnits(24);
            int pad = LogicalToDeviceUnits(14);
            int col1 = MeasureTextWidth("编号") + pad;
            int col2 = MeasureTextWidth("Model名称") + pad;

            foreach (ListViewItem item in _list.Items)
            {
                if (item.SubItems.Count > 1)
                    col1 = Math.Max(col1, MeasureTextWidth(item.SubItems[1].Text) + pad);
                if (item.SubItems.Count > 2)
                    col2 = Math.Max(col2, MeasureTextWidth(item.SubItems[2].Text) + LogicalToDeviceUnits(16));
            }
            col2 = Math.Min(col2, LogicalToDeviceUnits(280));

            int count = _list.Items.Count;
            int visibleRows = Math.Min(Math.Max(count, 1), MaxVisibleRows);
            bool needVScroll = count > MaxVisibleRows;
            int vScrollW = needVScroll ? SystemInformation.VerticalScrollBarWidth : 0;

            int singleBtnMinW = MeasureTextWidth("取消全选") + LogicalToDeviceUnits(16);
            int footMinW = singleBtnMinW * 3 + LogicalToDeviceUnits(8);
            int topMinW = MeasureTextWidth("Model范围") + MeasureTextWidth("Drawing Model") + LogicalToDeviceUnits(42);

            int borderW = Math.Max(4, _list.Width > _list.ClientSize.Width ? _list.Width - _list.ClientSize.Width : 4);
            int contentW = Math.Max(Math.Max(footMinW, topMinW), col0 + col1 + col2 + vScrollW + borderW);

            int listH;
            if (count > 0 && _list.IsHandleCreated)
            {
                var r0 = _list.GetItemRect(0);
                int borderH = Math.Max(4, _list.Height > _list.ClientSize.Height ? _list.Height - _list.ClientSize.Height : 4);
                listH = r0.Top + r0.Height * visibleRows + borderH + 2;
            }
            else
            {
                int rowH = Math.Max(LogicalToDeviceUnits(20), Font.Height + LogicalToDeviceUnits(5));
                listH = rowH * 2 + 6;
            }

            ClientSize = new Size(
                contentW + Padding.Horizontal,
                _topRow.PreferredSize.Height + listH + _foot.Height + Padding.Vertical);
            PerformLayout();

            _list.Columns[0].Width = col0;
            _list.Columns[1].Width = col1;
            int fillCol2 = _list.ClientSize.Width - col0 - col1;
            _list.Columns[2].Width = Math.Max(col2, fillCol2);
        }

        public DialogResult ShowBeside(Control anchorControl = null)
        {
            if (anchorControl != null) _anchorControl = anchorControl;
            var anchor = _anchorControl;
            if (anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated)
            {
                IntPtr rootHwnd = GetAncestor(anchor.Handle, GA_ROOT);
                if (rootHwnd != IntPtr.Zero)
                    return ShowDialog(new Win32Owner(rootHwnd));
                return ShowDialog(anchor);
            }
            return ShowDialog();
        }

        public static Rectangle ResolveAnchorBounds(Control anchor, Form fallbackOwner)
        {
            if (anchor != null && !anchor.IsDisposed && anchor.IsHandleCreated)
            {
                Rectangle panelRect = anchor is Form af
                    ? af.Bounds
                    : anchor.RectangleToScreen(anchor.ClientRectangle);

                IntPtr rootHwnd = GetAncestor(anchor.Handle, GA_ROOT);
                if (rootHwnd != IntPtr.Zero && GetWindowRect(rootHwnd, out RECT r))
                {
                    var rootRect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    int maxFloatingW = Math.Max(panelRect.Width + 120, 480);
                    int maxFloatingH = Math.Max(panelRect.Height + 160, 680);
                    if (rootRect.Width > 0 && rootRect.Height > 0 && rootRect.Width <= maxFloatingW && rootRect.Height <= maxFloatingH)
                        return rootRect;
                }
                if (panelRect.Width > 0 && panelRect.Height > 0)
                    return panelRect;
            }
            if (fallbackOwner != null && !fallbackOwner.IsDisposed)
                return fallbackOwner.Bounds;
            return Rectangle.Empty;
        }

        public void PlaceBesideOwner()
        {
            var anchorRect = ResolveAnchorBounds(_anchorControl, Owner);
            if (anchorRect.Width <= 0 || anchorRect.Height <= 0)
            {
                var waCenter = Screen.FromPoint(Cursor.Position).WorkingArea;
                Location = new Point(
                    waCenter.Left + Math.Max(0, (waCenter.Width - Width) / 2),
                    waCenter.Top + Math.Max(0, (waCenter.Height - Height) / 2));
                return;
            }
            int gap = LogicalToDeviceUnits(6);
            var wa = Screen.FromRectangle(anchorRect).WorkingArea;
            int y = Math.Max(wa.Top, Math.Min(anchorRect.Top, wa.Bottom - Height));
            int rightX = anchorRect.Right + gap;
            int leftX = anchorRect.Left - gap - Width;
            int x;
            if (rightX + Width <= wa.Right)
                x = rightX;
            else if (leftX >= wa.Left)
                x = leftX;
            else
                x = (wa.Right - anchorRect.Right) >= (anchorRect.Left - wa.Left)
                    ? Math.Max(wa.Left, wa.Right - Width)
                    : wa.Left;
            Location = new Point(x, y);
        }

        const uint GA_ROOT = 2;
        [StructLayout(LayoutKind.Sequential)]
        struct RECT { public int Left, Top, Right, Bottom; }
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        sealed class Win32Owner : IWin32Window
        {
            public IntPtr Handle { get; }
            public Win32Owner(IntPtr handle) { Handle = handle; }
        }
    }
}
