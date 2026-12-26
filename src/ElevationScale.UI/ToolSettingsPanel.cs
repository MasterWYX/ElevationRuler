using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 通用 Tool Settings 面板（5.1 / 7 / 8 / 9 / 10 / 11 / 13.3）：
    /// - 只承载参数，不设 Web 式“开始 / 执行 / 下一步”按钮；
    /// - 数值框 Enter 仅提交数值（ENTER-01），无效值恢复上次有效值并报告 V-42 / V-43；
    /// - 锁定长度行：复选框位于最左端（标签之前）、无“锁定”文字、鼠标悬停提示“锁定长度”，Enter 自动勾选，End 解锁（T3-12 / T4-SE-14）；
    /// - 支持高 DPI（100%～200%，UI-01）。
    /// </summary>
    public sealed class ToolSettingsPanel : UserControl
    {
        readonly TableLayoutPanel _table = new TableLayoutPanel
        {
            ColumnCount = 3,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Dock = DockStyle.Top,
            Padding = new Padding(6),
        };
        readonly ToolTip _tip = new ToolTip();
        bool _suppressCallbacks;
        public Action<string> StatusSink { get; set; }

        /// <summary>
        /// 参数变化回调的执行入口。宿主工具在此接入自己的异常边界：回调里未处理的异常会使宿主进程退出，
        /// 由工具捕获后报告并退出工具。未设置时直接执行。
        /// </summary>
        public Action<Action> CallbackRunner { get; set; }

        void Run(Action callback)
        {
            if (CallbackRunner != null) CallbackRunner(callback);
            else callback();
        }

        Action<T> Routed<T>(Action<T> callback) => callback == null ? null : new Action<T>(v => Run(() => callback(v)));
        Action Routed(Action callback) => callback == null ? null : new Action(() => Run(callback));
        public TableLayoutPanel Table => _table;
        public ToolTip ToolTipControl => _tip;

        /// <summary>视口动态联动面板显示值（不触发校验报警或递归回调；用户正在该框内输入时不覆盖）。</summary>
        public void SetSilentText(TextBox box, string text)
        {
            if (box == null || box.IsDisposed || box.Focused || box.Text == text) return;
            _suppressCallbacks = true;
            try
            {
                box.Text = text;
                if (box.BackColor != SystemColors.Window) box.BackColor = SystemColors.Window;
                _tip.SetToolTip(box, "");
            }
            finally { _suppressCallbacks = false; }
        }

        public void SetSilentChecked(CheckBox box, bool isChecked)
        {
            if (box == null || box.IsDisposed || box.Checked == isChecked) return;
            _suppressCallbacks = true;
            try { box.Checked = isChecked; }
            finally { _suppressCallbacks = false; }
        }

        public void SetSilentCombo(ComboBox box, string text)
        {
            if (box == null || box.IsDisposed || text == null || !box.Items.Contains(text)) return;
            if (Equals(box.SelectedItem, text)) return;
            _suppressCallbacks = true;
            try { box.SelectedItem = text; }
            finally { _suppressCallbacks = false; }
        }

        public ToolSettingsPanel()
        {
            AutoScaleMode = AutoScaleMode.Dpi;
            AutoScroll = true;
            Font = SystemFonts.MessageBoxFont;
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            Controls.Add(_table);
        }

        public ComboBox AddCombo(string label, IEnumerable<string> items, string current, Action<string> onChanged, bool enabled = true)
        {
            onChanged = Routed(onChanged);
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Enabled = enabled, MinimumSize = new Size(130, 0) };
            foreach (var it in items) cb.Items.Add(it);
            if (current != null && cb.Items.Contains(current)) cb.SelectedItem = current;
            else if (cb.Items.Count > 0) cb.SelectedIndex = 0;
            cb.SelectedIndexChanged += (s, e) => { if (!_suppressCallbacks && cb.SelectedItem != null) onChanged?.Invoke(cb.SelectedItem.ToString()); };
            AddRow(null, label, cb);
            return cb;
        }

        public TextBox AddText(string label, string current, Action<string> onLiveChanged, bool enabled = true, bool definitionName = false)
        {
            onLiveChanged = Routed(onLiveChanged);
            var tb = new TextBox { Text = current ?? "", Dock = DockStyle.Fill, Enabled = enabled, MinimumSize = new Size(130, 0) };
            tb.TextChanged += (s, e) => onLiveChanged?.Invoke(tb.Text);
            if (definitionName)
                WatchInput(tb, () => Naming.IsValidName(tb.Text) ? null : "名称限 1～64 个中英文、数字、下划线或短横杠。");
            AddRow(null, label, tb);
            return tb;
        }

        void WatchInput(TextBox box, Func<string> validate)
        {
            box.TextChanged += (s, e) =>
            {
                if (_suppressCallbacks) return;
                var error = validate();
                box.BackColor = error == null ? SystemColors.Window : Color.MistyRose;
                _tip.SetToolTip(box, error ?? "");
                if (error != null && box.Enabled) StatusSink?.Invoke(error);
            };
        }

        static bool IsNumber(string text, out double value) =>
            double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
                && !double.IsInfinity(value) && !double.IsNaN(value);

        public TextBox AddNumber(string label, Func<double> getter, Action<double> setter, bool mustBePositive = false, bool enabled = true, string format = "0.000")
        {
            setter = Routed(setter);
            var tb = new TextBox
            {
                Text = getter().ToString(format, CultureInfo.InvariantCulture),
                Dock = DockStyle.Fill,
                Enabled = enabled,
                MinimumSize = new Size(130, 0),
            };
            WatchInput(tb, () => !IsNumber(tb.Text, out var value) ? label + "：请输入有效数字。"
                : mustBePositive && value <= 0 ? label + "：须大于 0。" : null);
            void CommitValue()
            {
                string raw = (tb.Text ?? "").Trim();
                if (!IsNumber(raw, out var v))
                {
                    string oldText = getter().ToString(format, CultureInfo.InvariantCulture);
                    tb.Text = oldText;
                    StatusSink?.Invoke(Messages.Format("V-42", new Dictionary<string, object> { ["值"] = oldText }));
                    return;
                }
                if (mustBePositive && v <= 0)
                {
                    tb.Text = getter().ToString(format, CultureInfo.InvariantCulture);
                    StatusSink?.Invoke(Messages.Format("V-43"));
                    return;
                }
                setter(v);
                tb.Text = getter().ToString(format, CultureInfo.InvariantCulture);
            }
            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Enter)
                {
                    CommitValue();
                    _table.Focus();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
                else if (e.KeyCode == Keys.Escape)
                {
                    tb.Text = getter().ToString(format, CultureInfo.InvariantCulture); // T2-UI-03 取消未提交值
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };
            tb.Leave += (s, e) => CommitValue();
            AddRow(null, label, tb);
            return tb;
        }

        /// <summary>T3-12 / T4-SE-14：最左端无文字复选框 + 悬停“锁定长度” + Enter 自动勾选锁定 + End 解锁。</summary>
        public (CheckBox LockBox, TextBox ValueBox) AddLockedNumber(
            string label,
            Func<double> getter,
            Action<double> setter,
            Func<bool> lockGetter,
            Action<bool> lockSetter,
            double minLength = Formulas.MinLength,
            double uorTolerance = 1e-5,
            string minErrorMessageId = "V-154")
        {
            setter = Routed(setter);
            lockSetter = Routed(lockSetter);
            var lockCb = new CheckBox { Text = "", AutoSize = true, Checked = lockGetter(), Anchor = AnchorStyles.Left, Margin = new Padding(0, 3, 2, 3) };
            _tip.SetToolTip(lockCb, "锁定长度");

            var tb = new TextBox
            {
                Text = getter().ToString("0.000", CultureInfo.InvariantCulture),
                Dock = DockStyle.Fill,
                MinimumSize = new Size(130, 0),
            };
            WatchInput(tb, () => !IsNumber(tb.Text, out var value) ? label + "：请输入有效数字。"
                : minLength > 0 && value < minLength - uorTolerance ? Messages.Format(minErrorMessageId) : null);
            bool syncing = false;
            lockCb.CheckedChanged += (s, e) =>
            {
                if (syncing || _suppressCallbacks) return;
                if (lockCb.Checked && IsNumber(tb.Text, out var curV) && (minLength <= 0 || curV >= minLength - uorTolerance))
                    setter?.Invoke(curV);
                lockSetter?.Invoke(lockCb.Checked);
            };

            tb.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.End)
                {
                    syncing = true;
                    lockCb.Checked = false;
                    syncing = false;
                    lockSetter?.Invoke(false);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Escape)
                {
                    tb.Text = getter().ToString("0.000", CultureInfo.InvariantCulture);
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                    return;
                }
                if (e.KeyCode == Keys.Enter)
                {
                    if (!IsNumber(tb.Text, out var v))
                    {
                        string old = getter().ToString("0.000", CultureInfo.InvariantCulture);
                        tb.Text = old;
                        StatusSink?.Invoke(Messages.Format("V-42", new Dictionary<string, object> { ["值"] = old }));
                    }
                    else if (minLength > 0 && v < minLength - uorTolerance)
                    {
                        tb.Text = getter().ToString("0.000", CultureInfo.InvariantCulture);
                        StatusSink?.Invoke(Messages.Format(minErrorMessageId));
                    }
                    else
                    {
                        setter?.Invoke(v);
                        tb.Text = v.ToString("0.000", CultureInfo.InvariantCulture);
                        syncing = true;
                        lockCb.Checked = true;
                        syncing = false;
                        lockSetter?.Invoke(true);
                    }
                    _table.Focus();
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };

            AddRow(lockCb, label, tb);
            return (lockCb, tb);
        }

        public CheckBox AddCheck(string label, bool current, Action<bool> onChanged, bool enabled = true)
        {
            onChanged = Routed(onChanged);
            var cb = new CheckBox { Text = label, AutoSize = true, Checked = current, Enabled = enabled, Margin = new Padding(0, 4, 0, 4) };
            cb.CheckedChanged += (s, e) => onChanged?.Invoke(cb.Checked);
            int r = _table.RowCount++;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _table.Controls.Add(new Label { Width = 1, Height = 1 }, 0, r);
            _table.Controls.Add(cb, 1, r);
            _table.SetColumnSpan(cb, 2);
            return cb;
        }

        public const string ModelRowText = "模型选择";

        /// <summary>“模型选择”与其他条目同为一行：左侧条目名，右侧齿轮图标，单击弹出选择窗口。</summary>
        public Button AddModelSelectButton(Func<string> summaryText, Action onOpenDialog)
        {
            onOpenDialog = Routed(onOpenDialog);
            var btn = new GearButton { AccessibleName = ModelRowText, Size = new Size(LogicalToDeviceUnits(26), Font.Height + LogicalToDeviceUnits(8)) };
            void ShowSummary() => _tip.SetToolTip(btn, ModelRowText + (summaryText == null ? "" : "：已选 " + summaryText()));
            btn.Click += (s, e) => { onOpenDialog?.Invoke(); ShowSummary(); };
            ShowSummary();
            AddRow(null, ModelRowText, btn);
            btn.Anchor = AnchorStyles.Left;
            return btn;
        }

        public T AddCustom<T>(string label, T control) where T : Control
        {
            control.Dock = DockStyle.Fill;
            AddRow(null, label, control);
            return control;
        }

        /// <summary>用于预览框：不显示左侧标签文字，控件与普通条目标签左边界对齐。</summary>
        public T AddPreview<T>(T control) where T : Control
        {
            int r = _table.RowCount++;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _table.Controls.Add(new Label { Width = 1, Height = 1 }, 0, r);
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(0, 2, 0, 2);
            _table.Controls.Add(control, 1, r);
            _table.SetColumnSpan(control, 2);
            return control;
        }

        /// <summary>按实际行数得到的紧凑尺寸，供宿主窗口贴合内容，不留空白。</summary>
        public Size CompactSize(int minWidth)
        {
            _table.PerformLayout();
            var p = _table.GetPreferredSize(new Size(minWidth, 0));
            return new Size(Math.Max(minWidth, p.Width), p.Height);
        }

        void AddRow(Control leftPrefix, string label, Control editor)
        {
            int r = _table.RowCount++;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _table.Controls.Add(leftPrefix ?? new Label { Width = 1, Height = 1 }, 0, r);
            _table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(0, 4, 8, 4) }, 1, r);
            editor.Margin = new Padding(0, 2, 0, 2);
            _table.Controls.Add(editor, 2, r);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _tip.Dispose();
            base.Dispose(disposing);
        }
    }
}
