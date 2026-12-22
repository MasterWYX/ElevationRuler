using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using ElevationScale.Core;

namespace ElevationScale.UI
{
    /// <summary>
    /// 跟随鼠标的操作提示：第一行为当前阶段提示，第二行为最近一次结果或错误（数秒后消失），
    /// 其下为方向键选项列表。窗口不抢焦点、点击穿透，只在光标位于本进程绘图视图上时显示。
    /// </summary>
    public sealed class CursorHud : Form
    {
        const int NoticeMs = 4500;
        static readonly Color Back = Color.FromArgb(255, 255, 225);
        static readonly Color NoticeColor = Color.FromArgb(0, 73, 135);
        static readonly Color Hot = Color.FromArgb(0, 120, 215);
        static CursorHud _instance;

        readonly Timer _timer = new Timer { Interval = 30 };
        readonly List<Line> _lines = new List<Line>();
        string _prompt = "", _notice = "";
        long _noticeUntil;
        OptionGroup _options;
        int _selected;
        Point _last = new Point(int.MinValue, 0);

        struct Line { public string Text; public Color Fore, Back; public int Indent; }

        CursorHud()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Back;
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
            if (string.IsNullOrEmpty(text)) { Clear(); return; }
            Active = true;
            var h = Instance;
            if (h._prompt == text) return;
            h._prompt = text;
            h.Rebuild();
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
            _instance.Hide();
        }

        /// <summary>供验收读取：当前提示全文与是否可见。</summary>
        public static string Describe()
        {
            if (_instance == null) return "(无)";
            var sb = new StringBuilder(_instance.Visible ? "可见" : "隐藏");
            foreach (var l in _instance._lines) sb.Append(" | ").Append(l.Back == Hot ? "▶" : "").Append(l.Text);
            return sb.ToString();
        }

        readonly Stopwatch _clock = Stopwatch.StartNew();
        long Now => _clock.ElapsedMilliseconds;

        void Rebuild()
        {
            _lines.Clear();
            void Add(string t, Color fore, Color back, int indent = 0) => _lines.Add(new Line { Text = t, Fore = fore, Back = back, Indent = indent });
            if (_prompt.Length > 0) Add(_prompt, Color.Black, Back);
            if (_notice.Length > 0 && _notice != _prompt) Add(_notice, NoticeColor, Back);
            if (_options != null)
            {
                Add(_options.Title + "（方向键切换，Enter 采用）", Color.DimGray, Back);
                for (int i = 0; i < _options.Labels.Count; i++)
                    Add(_options.Labels[i], i == _selected ? Color.White : Color.Black, i == _selected ? Hot : Color.White, 8);
            }
            int width = 0;
            foreach (var l in _lines)
                width = Math.Max(width, TextRenderer.MeasureText(l.Text, Font, Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width + l.Indent);
            var size = new Size(width + 10, _lines.Count * RowHeight + 6);
            if (Size != size) Size = size;
            _last = new Point(int.MinValue, 0);
            Invalidate();
            _timer.Start();
            Follow();
        }

        int RowHeight => Font.Height + 3;

        void Follow()
        {
            if (_notice.Length > 0 && Now > _noticeUntil) { _notice = ""; Rebuild(); return; }
            var p = Cursor.Position;
            if (_lines.Count == 0 || !IsOverView(p))
            {
                if (Visible) Hide();
                return;
            }
            if (p != _last)
            {
                _last = p;
                var b = Screen.FromPoint(p).WorkingArea;
                int x = p.X + 18, y = p.Y + 20;
                if (x + Width > b.Right) x = p.X - Width - 12;
                if (y + Height > b.Bottom) y = p.Y - Height - 12;
                Location = new Point(Math.Max(b.Left, x), Math.Max(b.Top, y));
            }
            if (!Visible) Show();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int y = 3;
            foreach (var l in _lines)
            {
                var row = new Rectangle(3 + l.Indent, y, Width - 6 - l.Indent, RowHeight);
                if (l.Back != Back) using (var br = new SolidBrush(l.Back)) g.FillRectangle(br, row);
                TextRenderer.DrawText(g, l.Text, Font, row, l.Fore, TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                y += RowHeight;
            }
            g.DrawRectangle(Pens.DimGray, 0, 0, Width - 1, Height - 1);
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
        /// ORD 的视图窗口嵌在托管容器内，不能用“是否托管控件”区分；按 MicroStation 视口窗口类识别。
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
            if (disposing) _timer.Dispose();
            base.Dispose(disposing);
        }

        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int n);
    }
}