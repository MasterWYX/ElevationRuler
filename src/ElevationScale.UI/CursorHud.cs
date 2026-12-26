using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 土木精确绘图（Civil AccuDraw）风格的鼠标位置参数行模型。
    /// </summary>
    public sealed class HudField
    {
        public string Label;
        public string ValueText;
        public bool ShowLockBox;
        public bool IsLocked;
        public bool IsEditable;
        public bool CanSwitchMode;
    }

    /// <summary>
    /// 跟随鼠标的 Civil 风格动态输入与操作提示浮窗：
    /// - 上方可选显示土木精确绘图式参数表格（左侧锁定复选框列 + 蓝色字段名 + 蓝底白字动态数值输入格）；
    /// - 支持方向键选项列表（无冗余标题行，选中项蓝底白字高亮）；
    /// - 下方显示当前阶段提示与临时状态反馈；
    /// - 窗口不抢焦点、点击穿透，仅在光标位于本进程绘图视图上时显示。
    /// </summary>
    public sealed class CursorHud : Form
    {
        const int NoticeMs = 4500;
        const int LockColWidth = 20;
        const int BlockGap = 4;

        public static readonly Color CellBack = Color.FromArgb(236, 238, 242);
        public static readonly Color GridBorder = Color.FromArgb(148, 154, 164);
        public static readonly Color CivilFore = Color.FromArgb(0, 51, 153);
        public static readonly Color NoticeFore = Color.FromArgb(164, 38, 44);
        public static readonly Color HighlightBack = Color.FromArgb(0, 114, 198);
        public static readonly Color HighlightFore = Color.White;
        public static readonly Color FocusBorder = Color.FromArgb(215, 135, 30);
        public static readonly Color OptionBack = Color.White;
        public static readonly Color OptionFore = Color.FromArgb(20, 24, 32);

        static CursorHud _instance;

        readonly Timer _timer = new Timer { Interval = 30 };
        readonly List<HudField> _fields = new List<HudField>();
        string _prompt = "", _notice = "";
        long _noticeUntil;
        OptionGroup _options;
        int _selected;
        Point _last = new Point(int.MinValue, 0);

        int _fieldLabelColW;
        int _fieldValueColW;
        Rectangle _fieldsBlockRect;
        Rectangle _promptBlockRect;
        Rectangle _optionsBlockRect;

        CursorHud()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = CellBack;
            Font = SystemFonts.MessageBoxFont;
            DoubleBuffered = true;
            _timer.Tick += (s, e) => Follow();
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x08000000 | 0x00000020 | 0x00000080 | 0x00000008; // 不激活、穿透、工具窗口、置顶
                return cp;
            }
        }

        static CursorHud Instance => _instance == null || _instance.IsDisposed ? _instance = new CursorHud() : _instance;

        /// <summary>工具激活期间才接收状态消息，避免其他命令的消息跟着鼠标。</summary>
        public static bool Active { get; private set; }

        public static void SetPrompt(string text)
        {
            if (string.IsNullOrEmpty(text) && (_instance == null || _instance._fields.Count == 0)) { Clear(); return; }
            Active = true;
            var h = Instance;
            string next = text ?? "";
            if (h._prompt == next) return;
            h._prompt = next;
            h.Rebuild();
        }

        public static void SetFields(IReadOnlyList<HudField> fields)
        {
            if ((fields == null || fields.Count == 0) && (_instance == null || _instance._fields.Count == 0)) return;
            Active = true;
            var h = Instance;
            if (FieldsEqual(h._fields, fields)) return;
            h._fields.Clear();
            if (fields != null)
            {
                for (int i = 0; i < fields.Count; i++)
                    if (fields[i] != null) h._fields.Add(fields[i]);
            }
            h.Rebuild();
        }

        static bool FieldsEqual(List<HudField> a, IReadOnlyList<HudField> b)
        {
            int bc = b?.Count ?? 0;
            if (a.Count != bc) return false;
            for (int i = 0; i < bc; i++)
            {
                var x = a[i];
                var y = b[i];
                if (y == null) return false;
                if (x.Label != y.Label || x.ValueText != y.ValueText || x.ShowLockBox != y.ShowLockBox ||
                    x.IsLocked != y.IsLocked || x.IsEditable != y.IsEditable || x.CanSwitchMode != y.CanSwitchMode)
                    return false;
            }
            return true;
        }

        public static void Notify(string text)
        {
            if (!Active || string.IsNullOrEmpty(text)) return;
            var h = Instance;
            h._notice = text;
            h._noticeUntil = h.Now + NoticeMs;
            h.Rebuild();
        }

        public static void SetOptions(OptionGroup group, int selected)
        {
            if (group == null && (_instance == null || _instance._options == null)) return;
            var h = Instance;
            h._options = group;
            h._selected = selected;
            h.Rebuild();
        }

        public static void Clear()
        {
            Active = false;
            if (_instance == null) return;
            _instance._timer.Stop();
            _instance._prompt = _instance._notice = "";
            _instance._options = null;
            _instance._fields.Clear();
            _instance.Hide();
        }

        public static bool IsCursorOverViewport() => IsOverView(Cursor.Position);

        /// <summary>供验收与单测读取：当前提示、字段及选项全文与是否可见。</summary>
        public static string Describe()
        {
            if (_instance == null) return "(无)";
            var sb = new StringBuilder(_instance.Visible ? "可见" : "隐藏");
            foreach (var f in _instance._fields)
                sb.Append(" | ").Append(f.ShowLockBox ? (f.IsLocked ? "[☑]" : "[☐]") : "").Append(f.Label).Append("=").Append(f.ValueText);
            if (_instance._prompt.Length > 0) sb.Append(" | ").Append(_instance._prompt);
            if (_instance._notice.Length > 0 && _instance._notice != _instance._prompt) sb.Append(" | ").Append(_instance._notice);
            if (_instance._options != null)
            {
                for (int i = 0; i < _instance._options.Labels.Count; i++)
                    sb.Append(" | ").Append(i == _instance._selected ? "▶" : "").Append(_instance._options.Labels[i]);
            }
            return sb.ToString();
        }

        /// <summary>供自动化测试离屏渲染当前 HUD 位图核验像素。</summary>
        public static Bitmap RenderSnapshotBitmap()
        {
            var h = Instance;
            h.RebuildLayoutOnly();
            int w = Math.Max(1, h.Width);
            int ht = Math.Max(1, h.Height);
            var bmp = new Bitmap(w, ht);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.FromArgb(18, 20, 24));
                h.PaintHud(g);
            }
            return bmp;
        }

        readonly Stopwatch _clock = Stopwatch.StartNew();
        long Now => _clock.ElapsedMilliseconds;

        int RowHeight => Font.Height + 6;

        int MeasureTextW(string s) =>
            string.IsNullOrEmpty(s) ? 0 : TextRenderer.MeasureText(s, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;

        bool HasAnyContent => _fields.Count > 0 || _prompt.Length > 0 || (_notice.Length > 0 && _notice != _prompt) || _options != null;

        void RebuildLayoutOnly()
        {
            _fieldsBlockRect = Rectangle.Empty;
            _promptBlockRect = Rectangle.Empty;
            _optionsBlockRect = Rectangle.Empty;
            _fieldLabelColW = 0;
            _fieldValueColW = 0;

            int y = 0;
            int totalW = 0;
            int rowH = RowHeight;

            if (_fields.Count > 0)
            {
                foreach (var f in _fields)
                {
                    int lw = MeasureTextW(f.Label) + (f.CanSwitchMode ? 18 : 10);
                    int vw = Math.Max(68, MeasureTextW(f.ValueText) + 14);
                    if (lw > _fieldLabelColW) _fieldLabelColW = lw;
                    if (vw > _fieldValueColW) _fieldValueColW = vw;
                }
                int fw = LockColWidth + _fieldLabelColW + _fieldValueColW + 2;
                int fh = _fields.Count * rowH + 1;
                _fieldsBlockRect = new Rectangle(0, y, fw, fh);
                totalW = Math.Max(totalW, fw);
                y += fh;
            }

            int promptRows = (_prompt.Length > 0 ? 1 : 0) + (_notice.Length > 0 && _notice != _prompt ? 1 : 0);
            if (promptRows > 0)
            {
                if (y > 0) y += BlockGap;
                int pw = 0;
                if (_prompt.Length > 0) pw = Math.Max(pw, MeasureTextW(_prompt));
                if (_notice.Length > 0 && _notice != _prompt) pw = Math.Max(pw, MeasureTextW(_notice));
                int blockW = LockColWidth + pw + 12;
                int blockH = promptRows * rowH + 1;
                _promptBlockRect = new Rectangle(0, y, blockW, blockH);
                totalW = Math.Max(totalW, blockW);
                y += blockH;
            }

            if (_options != null && _options.Labels != null && _options.Labels.Count > 0)
            {
                if (y > 0) y += BlockGap;
                int ow = 0;
                for (int i = 0; i < _options.Labels.Count; i++)
                    ow = Math.Max(ow, MeasureTextW(_options.Labels[i]));
                int blockW = Math.Max(ow + 20, _promptBlockRect.Width > 0 ? Math.Min(_promptBlockRect.Width, ow + 48) : ow + 20);
                int blockH = _options.Labels.Count * rowH + 2;
                _optionsBlockRect = new Rectangle(0, y, blockW, blockH);
                totalW = Math.Max(totalW, blockW);
                y += blockH;
            }

            var size = new Size(Math.Max(1, totalW), Math.Max(1, y));
            if (Size != size) Size = size;

            Region newRegion = null;
            void AddRegionRect(Rectangle r)
            {
                if (r.Width <= 0 || r.Height <= 0) return;
                if (newRegion == null) newRegion = new Region(r);
                else newRegion.Union(r);
            }
            AddRegionRect(_fieldsBlockRect);
            AddRegionRect(_promptBlockRect);
            AddRegionRect(_optionsBlockRect);
            var oldRegion = Region;
            Region = newRegion;
            oldRegion?.Dispose();
        }

        void Rebuild()
        {
            if (!HasAnyContent)
            {
                if (Visible) Hide();
                return;
            }
            RebuildLayoutOnly();
            _last = new Point(int.MinValue, 0);
            Invalidate();
            _timer.Start();
            Follow();
        }

        void Follow()
        {
            if (_notice.Length > 0 && Now > _noticeUntil) { _notice = ""; Rebuild(); return; }
            var p = Cursor.Position;
            if (!HasAnyContent || !IsOverView(p))
            {
                if (Visible) Hide();
                return;
            }
            if (p != _last)
            {
                _last = p;
                var b = Screen.FromPoint(p).WorkingArea;
                int x = p.X + 20, y = p.Y + 20;
                if (x + Width > b.Right) x = p.X - Width - 14;
                if (y + Height > b.Bottom) y = p.Y - Height - 14;
                Location = new Point(Math.Max(b.Left, x), Math.Max(b.Top, y));
            }
            if (!Visible) Show();
        }

        protected override void OnPaint(PaintEventArgs e) => PaintHud(e.Graphics);

        void PaintHud(Graphics g)
        {
            int rowH = RowHeight;
            using (var cellBrush = new SolidBrush(CellBack))
            using (var borderPen = new Pen(GridBorder))
            using (var hiBrush = new SolidBrush(HighlightBack))
            using (var focusPen = new Pen(FocusBorder))
            using (var optBrush = new SolidBrush(OptionBack))
            {
                // 1. Civil 精确绘图参数表格区
                if (_fieldsBlockRect.Width > 0 && _fieldsBlockRect.Height > 0)
                {
                    g.FillRectangle(cellBrush, _fieldsBlockRect);
                    int xDiv1 = _fieldsBlockRect.Left + LockColWidth;
                    int xDiv2 = xDiv1 + _fieldLabelColW;
                    for (int i = 0; i < _fields.Count; i++)
                    {
                        var f = _fields[i];
                        int ry = _fieldsBlockRect.Top + i * rowH;

                        if (f.ShowLockBox)
                            DrawLockCheckBox(g, new Rectangle(_fieldsBlockRect.Left, ry, LockColWidth, rowH), f.IsLocked);

                        var labelRect = new Rectangle(xDiv1 + 5, ry, _fieldLabelColW - (f.CanSwitchMode ? 15 : 6), rowH);
                        TextRenderer.DrawText(g, f.Label ?? "", Font, labelRect, CivilFore,
                            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

                        if (f.CanSwitchMode)
                            DrawSwitchArrows(g, new Rectangle(xDiv2 - 12, ry, 10, rowH));

                        var valCell = new Rectangle(xDiv2 + 1, ry + 1, _fieldsBlockRect.Right - xDiv2 - 2, rowH - 1);
                        if (f.IsEditable)
                        {
                            var box = new Rectangle(valCell.X + 2, valCell.Y + 1, Math.Max(8, valCell.Width - 4), Math.Max(8, valCell.Height - 2));
                            g.FillRectangle(hiBrush, box);
                            g.DrawRectangle(focusPen, box.X, box.Y, box.Width - 1, box.Height - 1);
                            TextRenderer.DrawText(g, f.ValueText ?? "", Font,
                                new Rectangle(box.X + 4, box.Y, Math.Max(2, box.Width - 6), box.Height),
                                HighlightFore, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        }
                        else
                        {
                            TextRenderer.DrawText(g, f.ValueText ?? "", Font,
                                new Rectangle(valCell.X + 5, valCell.Y, Math.Max(2, valCell.Width - 8), valCell.Height),
                                CivilFore, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        }

                        if (i > 0)
                            g.DrawLine(borderPen, _fieldsBlockRect.Left, ry, _fieldsBlockRect.Right - 1, ry);
                    }
                    g.DrawLine(borderPen, xDiv1, _fieldsBlockRect.Top, xDiv1, _fieldsBlockRect.Bottom - 1);
                    g.DrawLine(borderPen, xDiv2, _fieldsBlockRect.Top, xDiv2, _fieldsBlockRect.Bottom - 1);
                    g.DrawRectangle(borderPen, _fieldsBlockRect.Left, _fieldsBlockRect.Top, _fieldsBlockRect.Width - 1, _fieldsBlockRect.Height - 1);
                }

                // 2. 操作提示行与临时反馈行
                if (_promptBlockRect.Width > 0 && _promptBlockRect.Height > 0)
                {
                    g.FillRectangle(cellBrush, _promptBlockRect);
                    int xDiv = _promptBlockRect.Left + LockColWidth;
                    int ry = _promptBlockRect.Top;
                    if (_prompt.Length > 0)
                    {
                        TextRenderer.DrawText(g, _prompt, Font,
                            new Rectangle(xDiv + 5, ry, _promptBlockRect.Right - xDiv - 8, rowH),
                            CivilFore, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                        ry += rowH;
                    }
                    if (_notice.Length > 0 && _notice != _prompt)
                    {
                        if (ry > _promptBlockRect.Top)
                            g.DrawLine(borderPen, _promptBlockRect.Left, ry, _promptBlockRect.Right - 1, ry);
                        TextRenderer.DrawText(g, _notice, Font,
                            new Rectangle(xDiv + 5, ry, _promptBlockRect.Right - xDiv - 8, rowH),
                            NoticeFore, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }
                    g.DrawLine(borderPen, xDiv, _promptBlockRect.Top, xDiv, _promptBlockRect.Bottom - 1);
                    g.DrawRectangle(borderPen, _promptBlockRect.Left, _promptBlockRect.Top, _promptBlockRect.Width - 1, _promptBlockRect.Height - 1);
                }

                // 3. 方向键选项列表（无冗余第二行标题，选中项蓝底白字高亮）
                if (_optionsBlockRect.Width > 0 && _optionsBlockRect.Height > 0 && _options != null)
                {
                    g.FillRectangle(optBrush, _optionsBlockRect);
                    for (int i = 0; i < _options.Labels.Count; i++)
                    {
                        bool sel = i == _selected;
                        var itemRect = new Rectangle(_optionsBlockRect.Left + 1, _optionsBlockRect.Top + 1 + i * rowH, _optionsBlockRect.Width - 2, rowH);
                        if (sel) g.FillRectangle(hiBrush, itemRect);
                        TextRenderer.DrawText(g, _options.Labels[i], Font,
                            new Rectangle(itemRect.X + 8, itemRect.Y, Math.Max(4, itemRect.Width - 12), itemRect.Height),
                            sel ? HighlightFore : OptionFore,
                            TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                    }
                    g.DrawRectangle(borderPen, _optionsBlockRect.Left, _optionsBlockRect.Top, _optionsBlockRect.Width - 1, _optionsBlockRect.Height - 1);
                }
            }
        }

        static void DrawLockCheckBox(Graphics g, Rectangle cell, bool isLocked)
        {
            int s = 11;
            var box = new Rectangle(cell.X + (cell.Width - s) / 2, cell.Y + (cell.Height - s) / 2, s, s);
            var prev = g.SmoothingMode;
            if (isLocked)
            {
                using (var br = new SolidBrush(HighlightBack))
                    g.FillRectangle(br, box);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(Color.White, 1.6f))
                {
                    g.DrawLine(pen, box.X + 2f, box.Y + 5.5f, box.X + 4.5f, box.Y + 8f);
                    g.DrawLine(pen, box.X + 4.5f, box.Y + 8f, box.X + 9f, box.Y + 2.5f);
                }
            }
            else
            {
                g.FillRectangle(Brushes.White, box);
                using (var pen = new Pen(Color.FromArgb(110, 118, 130)))
                    g.DrawRectangle(pen, box.X, box.Y, box.Width - 1, box.Height - 1);
            }
            g.SmoothingMode = prev;
        }

        static void DrawSwitchArrows(Graphics g, Rectangle area)
        {
            int cx = area.X + area.Width / 2;
            int cy = area.Y + area.Height / 2;
            using (var br = new SolidBrush(CivilFore))
            {
                g.FillPolygon(br, new[] { new Point(cx, cy - 5), new Point(cx - 3, cy - 1), new Point(cx + 3, cy - 1) });
                g.FillPolygon(br, new[] { new Point(cx, cy + 5), new Point(cx - 3, cy + 1), new Point(cx + 3, cy + 1) });
            }
        }

        protected override void WndProc(ref Message m)
        {
            // 命中测试穿透：光标快速移到提示框上时，仍识别为下方的视图，避免提示闪烁。
            if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; }
            base.WndProc(ref m);
        }

        static readonly uint Pid = (uint)Process.GetCurrentProcess().Id;

        static bool IsOverView(Point p)
        {
            var h = WindowFromPoint(p);
            if (h == IntPtr.Zero) return false;
            if (_instance != null && _instance.IsHandleCreated && h == _instance.Handle) return true;
            GetWindowThreadProcessId(h, out uint pid);
            return pid == Pid && IsViewportWindow(h);
        }

        /// <summary>
        /// ORD 的视图窗口嵌在宿主的托管容器内，不能用“是否托管控件”区分；按 MicroStation 视口窗口类识别。
        /// </summary>
        public static bool IsViewportWindow(IntPtr h)
        {
            var sb = new StringBuilder(64);
            for (int i = 0; i < 3 && h != IntPtr.Zero; i++, h = GetParent(h))
            {
                sb.Clear();
                GetClassName(h, sb, sb.Capacity);
                if (sb.ToString().StartsWith("MStnViewport", StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _timer.Dispose();
                Region?.Dispose();
            }
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    }
}