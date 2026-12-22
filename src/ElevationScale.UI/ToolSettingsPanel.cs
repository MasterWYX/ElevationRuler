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
        public Action<string> StatusSink { get; set; }
        public TableLayoutPanel Table => _table;
        public ToolTip ToolTipControl => _tip;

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

        public void ClearRows()
        {
            _table.SuspendLayout();
            _table.Controls.Clear();
            _table.RowStyles.Clear();
            _table.RowCount = 0;
            _table.ResumeLayout();
        }

        public ComboBox AddCombo(string label, IEnumerable<string> items, string current, Action<string> onChanged, bool enabled = true)
        {
            var cb = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, Enabled = enabled, MinimumSize = new Size(130, 0) };
            foreach (var it in items) cb.Items.Add(it);
            if (current != null && cb.Items.Contains(current)) cb.SelectedItem = current;
            else if (cb.Items.Count > 0) cb.SelectedIndex = 0;
            cb.SelectedIndexChanged += (s, e) => { if (cb.SelectedItem != null) onChanged?.Invoke(cb.SelectedItem.ToString()); };
            AddRow(null, label, cb);
            return cb;
        }

        public TextBox AddText(string label, string current, Action<string> onLiveChanged, bool enabled = true, bool definitionName = false)
        {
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
            lockCb.CheckedChanged += (s, e) => { if (!syncing) lockSetter?.Invoke(lockCb.Checked); };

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
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            };

            AddRow(lockCb, label, tb);
            return (lockCb, tb);
        }

        public CheckBox AddCheck(string label, bool current, Action<bool> onChanged, bool enabled = true)
        {
            var cb = new CheckBox { Text = label, AutoSize = true, Checked = current, Enabled = enabled, Margin = new Padding(0, 4, 0, 4) };
            cb.CheckedChanged += (s, e) => onChanged?.Invoke(cb.Checked);
            int r = _table.RowCount++;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _table.Controls.Add(new Label { Width = 1, Height = 1 }, 0, r);
            _table.Controls.Add(cb, 1, r);
            _table.SetColumnSpan(cb, 2);
            return cb;
        }

        public Button AddModelSelectButton(Func<string> summaryText, Action onOpenDialog)
        {
            string Caption() => "⚙ Model选择" + (summaryText == null ? "" : $"（{summaryText()}）");
            var btn = new Button { Text = Caption(), Dock = DockStyle.Fill, Height = Font.Height + LogicalToDeviceUnits(9), Margin = new Padding(0, 2, 0, 2) };
            btn.Click += (s, e) =>
            {
                onOpenDialog?.Invoke();
                btn.Text = Caption();
            };
            // 条目只保留按钮，横跨标签列与输入列。
            int r = _table.RowCount++;
            _table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _table.Controls.Add(btn, 0, r);
            _table.SetColumnSpan(btn, 3);
            return btn;
        }

        public T AddCustom<T>(string label, T control) where T : Control
        {
            control.Dock = DockStyle.Fill;
            AddRow(null, label, control);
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
