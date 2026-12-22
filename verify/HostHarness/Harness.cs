using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.UI;
using Mstn = Bentley.Interop.MicroStationDGN;

namespace ERHarness
{
    /// <summary>
    /// 在隔离 DGN 副本中按脚本驱动真实宿主：键入、画线、点选、拖框、按键、缩放、读取状态与截图。
    /// 只有进程带 ER_HARNESS_SCRIPT 且活动文件名以 ERTest 开头时才运行，避免误操作用户图纸。
    /// </summary>
    [AddIn(MdlTaskID = "ERHarness")]
    public sealed class HarnessAddin : AddIn
    {
        readonly Queue<string> _script = new Queue<string>();
        readonly Timer _timer = new Timer { Interval = 60 };
        readonly Stopwatch _clock = Stopwatch.StartNew();
        // 下拉弹出后 Process.MainWindowHandle 会变成弹出窗口，由 front 命令固定。
        static IntPtr Main = Process.GetCurrentProcess().MainWindowHandle;
        string _log;
        long _resumeAt;
        Mstn.Application _com;

        public HarnessAddin(IntPtr p) : base(p) { }

        public static void Start(string args) { }

        protected override int Run(string[] args)
        {
            // 验收器自身的任何异常只写日志，不向宿主抛出错误窗口。
            try { return Begin(); }
            catch (Exception ex) { if (_log != null) Log("FATAL " + ex); return 0; }
        }

        int Begin()
        {
            string path = Environment.GetEnvironmentVariable("ER_HARNESS_SCRIPT");
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return 0;
            _log = path + ".log";
            string file = Session.Instance.GetActiveDgnFile().GetFileName();
            if (!Path.GetFileName(file).StartsWith("ERTest", StringComparison.OrdinalIgnoreCase))
            {
                Log("REFUSED " + file);
                return 0;
            }
            foreach (var line in File.ReadAllLines(path))
                if (line.Trim().Length > 0 && !line.TrimStart().StartsWith("#")) _script.Enqueue(line.Trim());
            var util = AppDomain.CurrentDomain.GetAssemblies()
                .Select(a => a.GetType("Bentley.MstnPlatformNET.InteropServices.Utilities", false)).First(t => t != null);
            _com = (Mstn.Application)util.GetProperty("ComApp").GetValue(null, null);
            Log($"START pid={Process.GetCurrentProcess().Id} file={file} uor/m={Model.GetModelInfo().UorPerMeter}");
            _timer.Tick += Step;
            _timer.Start();
            return 0;
        }

        void Log(string s) => File.AppendAllText(_log, $"{_clock.ElapsedMilliseconds,7} {s}{Environment.NewLine}");

        void Step(object sender, EventArgs e)
        {
            if (_clock.ElapsedMilliseconds < _resumeAt) return;
            if (_script.Count == 0) { _timer.Stop(); Log("DONE"); return; }
            string line = _script.Dequeue();
            // 模态对话框打开时命令内部会嵌套消息循环，定时器须继续运行才能操作对话框。
            Log("> " + line);
            var sw = Stopwatch.StartNew();
            try { Exec(line); }
            catch (Exception ex) { Log("ERROR " + ex.GetBaseException().GetType().Name + ": " + ex.GetBaseException().Message); }
            if (line.StartsWith("dp") || line.StartsWith("drag") || line.StartsWith("reset")) Log($"  took {sw.Elapsed.TotalMilliseconds:F0} ms");
        }

        static double D(string s) => double.Parse(s, CultureInfo.InvariantCulture);

        Mstn.Point3d Pt(string[] a, int i) => _com.Point3dFromXYZ(D(a[i]), D(a[i + 1]), D(a[i + 2]));

        void Exec(string line)
        {
            var a = line.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            string rest = line.Length > a[0].Length ? line.Substring(a[0].Length + 1) : "";
            switch (a[0])
            {
                case "keyin": _com.CadInputQueue.SendKeyin(rest); break;
                case "wait": _resumeAt = _clock.ElapsedMilliseconds + long.Parse(a[1]); break;
                case "dp": { var p = Pt(a, 1); _com.CadInputQueue.SendDataPoint(ref p, 1); break; }
                case "drag": { var p = Pt(a, 1); var q = Pt(a, 4); _com.CadInputQueue.SendDragPoints(ref p, ref q, 1); break; }
                case "reset": _com.CadInputQueue.SendReset(); break;
                case "line": AddLine(a); break;
                case "grid": AddGrid(int.Parse(a[1])); break;
                case "zoom": Zoom(D(a[1])); break;
                case "window": SetWindow(a); break;
                case "key": SendKey((Keys)Enum.Parse(typeof(Keys), a[1])); break;
                case "move": MoveMouse(a); break;
                case "frames": Frames(int.Parse(a[1])); break;
                case "zooms": Zooms(int.Parse(a[1])); break;
                case "sweep": Sweep(a); break;
                case "stats": Stats(); break;
                case "state": State(); break;
                case "hud": Hud(); break;
                case "front": Main = FindMain(); Front(); break;
                case "sdrag": ShiftDrag(a); break;
                case "forms": Forms(); break;
                case "rulers": Rulers(); break;
                case "click": ClickButton(rest); break;
                case "combo": SetCombo(rest); break;
                case "pick": ClickPicker(rest); break;
                case "type": TypeText(rest); break;
                case "picker": PickerState(); break;
                case "lines": Lines(int.Parse(a[1])); break;
                case "layerbench": LayerBench(); break;
                case "pickbench": PickBench(rest); break;
                case "text": SetText(a[1], a[2]); break;
                case "shot": Shot(a[1], a[2]); break;
                case "screen": ScreenShot(a[1]); break;
                case "select": SelectAll(); break;
                case "count": Log("elements=" + Graphics().Count() + " selected=" + SelectionSetManager.NumSelected()); break;
                default: Log("UNKNOWN"); break;
            }
        }

        static DgnModel Model => Session.Instance.GetActiveDgnModel();
        static IEnumerable<Element> Graphics() => Model.GetGraphicElements().Cast<Element>().Where(x => !x.IsDeleted);

        static DPoint3d Uor(double x, double y, double z)
        {
            var i = Model.GetModelInfo();
            return new DPoint3d(x * i.UorPerMeter + i.GlobalOrigin.X, y * i.UorPerMeter + i.GlobalOrigin.Y, z * i.UorPerMeter + i.GlobalOrigin.Z);
        }

        static void AddLine(string[] a) =>
            new LineElement(Model, null, new DSegment3d(Uor(D(a[1]), D(a[2]), D(a[3])), Uor(D(a[4]), D(a[5]), D(a[6])))).AddToModel();

        void AddGrid(int n)
        {
            for (int i = 0; i < n; i++)
                new LineElement(Model, null, new DSegment3d(Uor(i * 3, 0, 0), Uor(i * 3, 20, 0))).AddToModel();
            Log("lines=" + n);
        }

        static Viewport View => Session.GetActiveViewport();

        IntPtr ViewHandle()
        {
            var found = IntPtr.Zero;
            EnumChildWindows(Main, (h, l) =>
            {
                var sb = new System.Text.StringBuilder(64);
                GetClassName(h, sb, 64);
                if (IsWindowVisible(h) && sb.ToString() == "MStnViewport") { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        static Type Plugin(string assembly, string type) =>
            AppDomain.CurrentDomain.GetAssemblies().Last(x => x.GetName().Name == assembly).GetType(type, true);

        /// <summary>读取光标提示全文，并核对视图窗口能否被识别为可显示提示的区域。</summary>
        void Hud()
        {
            var hud = Plugin("ElevationScale.UI", "ElevationScale.UI.CursorHud");
            var h = ViewHandle();
            Log($"  hud view={hud.GetMethod("IsViewportWindow").Invoke(null, new object[] { h })} {hud.GetMethod("Describe").Invoke(null, null)}");
        }
        void MoveMouse(string[] a)
        {
            var p = View.RootToView(new[] { Uor(D(a[1]), D(a[2]), D(a[3])) })[0];
            var h = ViewHandle();
            var pt = new POINT { X = (int)p.X, Y = (int)p.Y };
            ClientToScreen(h, ref pt);
            SetCursorPos(pt.X, pt.Y);
            PostMessage(h, 0x0200, IntPtr.Zero, (IntPtr)(((int)p.Y << 16) | ((int)p.X & 0xffff)));
            Log($"  view=0x{h.ToInt64():X} px=({p.X:F0},{p.Y:F0}) screen=({pt.X},{pt.Y}) hit={WindowClass(pt)}");
        }

        /// <summary>真实移动鼠标，由宿主产生动态帧；随后用 stats 读取插件记录的每帧耗时。</summary>
        void Sweep(string[] a)
        {
            var tool = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.FlowToolBase");
            tool.GetField("FrameCount").SetValue(null, 0);
            tool.GetField("FrameTotalMs").SetValue(null, 0.0);
            tool.GetField("FrameMaxMs").SetValue(null, 0.0);
            int n = int.Parse(a[7]);
            var steps = new List<string>();
            for (int i = 0; i <= n; i++)
            {
                double k = (double)i / n;
                steps.Add(string.Format(CultureInfo.InvariantCulture, "move {0} {1} 0", D(a[1]) + (D(a[4]) - D(a[1])) * k, D(a[2]) + (D(a[5]) - D(a[2])) * k));
            }
            var rest = _script.ToList();
            _script.Clear();
            foreach (var s in steps.Concat(rest)) _script.Enqueue(s);
        }

        void Stats()
        {
            var tool = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.FlowToolBase");
            int n = (int)tool.GetField("FrameCount").GetValue(null);
            Log($"  frames={n} avg={(double)tool.GetField("FrameTotalMs").GetValue(null) / Math.Max(1, n):F1} max={tool.GetField("FrameMaxMs").GetValue(null):F1} ms");
        }

        static string WindowClass(POINT p)
        {
            var h = WindowFromPoint(p);
            var sb = new System.Text.StringBuilder(128);
            GetClassName(h, sb, 128);
            GetWindowThreadProcessId(h, out uint pid);
            return $"0x{h.ToInt64():X} {sb} own={pid == Process.GetCurrentProcess().Id} managed={Control.FromChildHandle(h)?.GetType().FullName ?? "-"}";
        }

        static void Front()
        {
            var h = Main;
            ShowWindow(h, 6); ShowWindow(h, 3); // 最小化再还原，使后台启动的测试窗口可获得前台
            SetForegroundWindow(h);
        }

        void ShiftDrag(string[] a)
        {
            var p = Pt(a, 1); var q = Pt(a, 4);
            keybd_event(0x10, 0, 0, IntPtr.Zero);
            try { Application.DoEvents(); _com.CadInputQueue.SendDataPoint(ref p, 1); }
            finally { keybd_event(0x10, 0, 2, IntPtr.Zero); }
            if (a.Length > 7) return; // 只落第一角，便于截取框选过程
            _com.CadInputQueue.SendDataPoint(ref q, 1);
        }

        void SendKey(Keys k)
        {
            var h = ViewHandle();
            // 键盘钩子只响应真实输入；仅在本测试窗口处于前台时发送，避免按键落到其他程序。
            var main = Main;
            if (GetForegroundWindow() != main) { Front(); }
            if (GetForegroundWindow() != main) throw new InvalidOperationException("test window is not foreground");
            SetFocus(h);
            uint ext = k == Keys.Enter || k == Keys.Escape ? 0u : 1u;
            keybd_event((byte)k, 0, ext, IntPtr.Zero);
            keybd_event((byte)k, 0, ext | 2, IntPtr.Zero);
        }

        void Zoom(double f)
        {
            _com.ActiveDesignFile.Views[1].Zoom(f);
            _com.ActiveDesignFile.Views[1].Redraw();
        }

        void SetWindow(string[] a)
        {
            var v = _com.ActiveDesignFile.Views[1];
            var rot = _com.Matrix3dIdentity(); v.set_Rotation(ref rot);
            var org = _com.Point3dFromXYZ(D(a[1]), D(a[2]), -500); v.set_Origin(ref org);
            var ext = _com.Point3dFromXYZ(D(a[3]) - D(a[1]), D(a[4]) - D(a[2]), 1000); v.set_Extents(ref ext);
            v.Redraw();
        }

        /// <summary>模拟预览中连续缩放：每次缩放后让工具重绘动态预览，记录每次总耗时。</summary>
        void Zooms(int n)
        {
            var ms = new List<double>();
            for (int i = 0; i < n; i++)
            {
                var sw = Stopwatch.StartNew();
                Zoom(i % 2 == 0 ? 0.8 : 1.25);
                CallDynamics(i);
                ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            Report("zoom", ms);
        }

        void Frames(int n)
        {
            var ms = new List<double>();
            for (int i = 0; i < n; i++)
            {
                var sw = Stopwatch.StartNew();
                CallDynamics(i);
                ms.Add(sw.Elapsed.TotalMilliseconds);
            }
            Report("frame", ms);
        }

        void Report(string what, List<double> ms)
        {
            ms.Sort();
            Log($"  {what} n={ms.Count} median={ms[ms.Count / 2]:F2} p95={ms[(int)(ms.Count * 0.95)]:F2} max={ms.Last():F2} ms");
        }

        static object Tool()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                foreach (var n in new[] { "Bentley.DgnPlatformNET.DgnPrimitiveTool", "Bentley.DgnPlatformNET.DgnTool" })
                {
                    var m = asm.GetType(n, false)?.GetMethod("GetActivePrimitiveTool", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (m != null) return m.Invoke(null, null);
                }
            return null;
        }

        void CallDynamics(int i)
        {
            var t = Tool() ?? throw new InvalidOperationException("no active tool");
            const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly;
            MethodInfo mi = null;
            for (var type = t.GetType(); type != null && mi == null; type = type.BaseType)
                mi = type.GetMethods(F).FirstOrDefault(m => m.Name == "OnDynamicFrame");
            // 宿主事件对象不可构造；线转标尺等不依赖鼠标坐标的预览可直接以空事件计时。
            mi.Invoke(t, new object[] { null });
        }

        static object Member(object x, string n) =>
            x == null ? null : x.GetType().GetProperty(n)?.GetValue(x, null) ?? x.GetType().GetField(n)?.GetValue(x);

        void State()
        {
            var t = Tool();
            Log($"  tool={t?.GetType().Name ?? "null"} status='{_com.MessageCenter.StatusMessage}' prompt='{_com.MessageCenter.StatusPrompt}'");
            if (t == null) return;
            foreach (var f in t.GetType().GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(x => x.FieldType.Name.EndsWith("Controller")))
            {
                object c = f.GetValue(t);
                if (c == null) continue;
                string Get(string p) { var v = Member(c, p); return v is System.Collections.ICollection l ? l.Count.ToString() : v?.ToString(); }
                Log($"  {c.GetType().Name} stage={Get("Stage")} mode={Get("Mode")} axis={Get("LockedAxis") ?? Get("AxisMode")} cand={Get("Candidates")} sel={Get("SelectedRulers") ?? Get("Selected")} scope={Get("Scope")}");
            }
        }

        static IEnumerable<Control> All(Control c) => new[] { c }.Concat(c.Controls.Cast<Control>().SelectMany(All));
        static List<Form> Mine() => Application.OpenForms.Cast<Form>().Where(f => f.GetType().FullName.StartsWith("ElevationScale")).Reverse().ToList();

        void Forms()
        {
            foreach (var f in Mine())
            {
                Log($"  FORM {f.GetType().Name} '{f.Text}' visible={f.Visible} client={f.ClientSize.Width}x{f.ClientSize.Height} parent={f.Parent?.GetType().Name} {f.Parent?.ClientSize}");
                foreach (var c in All(f).Skip(1).Where(x => x.Controls.Count == 0 || x is DataGridView || x is ComboBox))
                    Log($"    {c.GetType().Name}:'{(c is ComboBox ? "[" + c.Text + "]" : c.Text)}' {c.Bounds.X},{c.Bounds.Y} {c.Width}x{c.Height}{(c.Enabled ? "" : " disabled")}{(c.Visible ? "" : " hidden")}");
            }
        }

        static Control Find(Func<Control, bool> match) =>
            Mine().SelectMany(All).FirstOrDefault(match) ?? throw new InvalidOperationException("control not found");

        void ClickButton(string text)
        {
            var c = Find(x => x is ButtonBase && x.Visible && (x.Text.Contains(text) || x.AccessibleName == text));
            if (c is CheckBox ck) ck.Checked = !ck.Checked;
            else c.BeginInvoke((Action)(() => ((Button)c).PerformClick())); // 可能打开模态窗口，延后触发让脚本继续
        }

        void SetCombo(string text)
        {
            var c = (ComboBox)Find(x => x is ComboBox cb && cb.Items.Cast<object>().Any(o => o.ToString() == text));
            c.SelectedItem = c.Items.Cast<object>().First(o => o.ToString() == text);
        }

        // ---- 搜索下拉：真实鼠标单击展开，真实键盘输入，用于验证焦点与按键在宿主消息循环中是否正常 ----
        SearchPicker _picker;

        void ClickPicker(string label)
        {
            _picker = Mine().SelectMany(All).OfType<SearchPicker>().First(x => x.Visible && LabelOf(x) == label);
            if (GetForegroundWindow() != Main && !OwnForeground()) Front();
            var at = _picker.PointToScreen(new Point(_picker.Width / 2, _picker.Height / 2));
            Cursor.Position = at;
            mouse_event(2, 0, 0, 0, IntPtr.Zero);
            mouse_event(4, 0, 0, 0, IntPtr.Zero);
        }

        static string LabelOf(Control c)
        {
            if (!(c.Parent is TableLayoutPanel t)) return null;
            return t.Controls.OfType<Label>().LastOrDefault(l => t.GetRow(l) == t.GetRow(c) && l.Text.Length > 0)?.Text;
        }

        static bool OwnForeground()
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out int pid);
            return pid == Process.GetCurrentProcess().Id;
        }

        /// <summary>{Enter}、{Down} 等为按键，其余按 Unicode 字符发送，不经过输入法。焦点保持在当前控件。</summary>
        static void TypeText(string text)
        {
            if (!OwnForeground()) throw new InvalidOperationException("test process is not foreground");
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{(\w+)\}|."))
            {
                if (m.Groups[1].Success)
                {
                    var k = (Keys)Enum.Parse(typeof(Keys), m.Groups[1].Value);
                    uint ext = k == Keys.Enter || k == Keys.Escape ? 0u : 1u;
                    keybd_event((byte)k, 0, ext, IntPtr.Zero);
                    keybd_event((byte)k, 0, ext | 2, IntPtr.Zero);
                    continue;
                }
                var input = new INPUT[2];
                for (int i = 0; i < 2; i++) input[i] = new INPUT { Type = 1, Scan = m.Value[0], Flags = i == 0 ? 4u : 6u };
                SendInput(2, input, Marshal.SizeOf(typeof(INPUT)));
            }
        }

        void PickerState()
        {
            var list = new List<string>();
            for (var n = _picker.Tree.Nodes.Count > 0 ? _picker.Tree.Nodes[0] : null; n != null && list.Count < 12; n = n.NextVisibleNode)
                list.Add((n == _picker.Tree.SelectedNode ? "*" : "") + n.Text);
            Log($"  picker {LabelOf(_picker)} open={_picker.IsDropDownOpen} value='{_picker.DisplayText}' search='{_picker.SearchBox.Text}' focus={_picker.SearchBox.Focused} total={_picker.Tree.GetNodeCount(true)} [{string.Join(" | ", list)}]");
        }

        /// <summary>最后写入的若干直线的图层、颜色、线宽，用于核对样式来源。</summary>
        void Lines(int count)
        {
            foreach (var el in Graphics().Where(x => x is LineElement).Reverse().Take(count).Reverse())
                using (var g = new ElementPropertiesGetter(el))
                    Log($"  LINE {(long)el.ElementId} level={Session.Instance.GetActiveDgnModel().GetLevelCache().GetLevel(g.Level)?.Name} color={g.Color} weight={g.Weight}");
        }
        void LayerBench()
        {
            var type = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Tools.DgnLineCollector");
            var host = Member(Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null), "ActiveModel");
            var w = Stopwatch.StartNew();
            var layers = ((System.Collections.IEnumerable)type.GetMethod("GetUsedLayersWithRefs").Invoke(null, new[] { host })).Cast<string>().ToList();
            Log($"  used layers {layers.Count}: {w.ElapsedMilliseconds} ms");
            var hostObj = Plugin("ElevationScale.Ord", "ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null);
            w.Restart();
            var models = hostObj.GetType().GetMethod("EnumerateModelDescriptors").Invoke(hostObj, null);
            Log($"  models: {w.ElapsedMilliseconds} ms");
            w.Restart();
            var lines = (System.Collections.ICollection)type.GetMethod("CollectInModels").Invoke(null, new[] { new[] { (string)host }, models, new HashSet<string>(new[] { "Default" }) });
            Log($"  collect {lines.Count}: {w.ElapsedMilliseconds} ms");
        }
        static IntPtr FindMain()
        {
            var found = Main;
            EnumChildWindows(IntPtr.Zero, (h, l) =>
            {
                GetWindowThreadProcessId(h, out int pid);
                var title = new System.Text.StringBuilder(200);
                if (pid != Process.GetCurrentProcess().Id || GetWindowTextW(h, title, 200) == 0 || !title.ToString().StartsWith("ERTest")) return true;
                found = h;
                return false;
            }, IntPtr.Zero);
            return found;
        }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
        void PickBench(string query)
        {
            var w = Stopwatch.StartNew();
            _picker.CancelDropDown();
            _picker.OpenDropDown();
            _picker.Tree.Update();
            long open = w.ElapsedMilliseconds;
            var times = new List<string>();
            for (int i = 1; i <= query.Length; i++)
            {
                w.Restart();
                _picker.SearchBox.Text = query.Substring(0, i);
                _picker.Tree.Update();
                times.Add(w.ElapsedMilliseconds.ToString());
            }
            Log($"  bench {LabelOf(_picker)} open={open} ms, per key [{string.Join(",", times)}] ms");
        }
        void SetText(string label, string value)
        {
            var c = Find(x => x is TextBox && LabelOf(x) == label);
            c.Text = value;
        }

        [StructLayout(LayoutKind.Explicit, Size = 40)]
        struct INPUT
        {
            [FieldOffset(0)] public int Type;
            [FieldOffset(10)] public ushort Scan;
            [FieldOffset(12)] public uint Flags;
        }
        [DllImport("user32.dll")] static extern uint SendInput(uint n, INPUT[] i, int size);
        [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, int d, IntPtr e);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr h, out int pid);
        void Shot(string formType, string file)
        {
            var f = Mine().First(x => x.GetType().Name.Contains(formType));
            using (var b = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size));
                b.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            }
            Log($"  saved {f.Width}x{f.Height}");
        }

        void ScreenShot(string file)
        {
            // 宿主按 DPI 虚拟化运行，须临时切换为物理坐标才能截到完整画面。
            var old = SetThreadDpiAwarenessContext((IntPtr)(-4));
            try
            {
                GetWindowRect(ViewHandle(), out var r);
                int w = r.Right - r.Left, h = r.Bottom - r.Top;
                if (w <= 0 || h <= 0) throw new InvalidOperationException($"view {ViewHandle()} rect {w}x{h} main {Main}");
                using (var b = new Bitmap(w, h))
                using (var g = System.Drawing.Graphics.FromImage(b))
                using (var small = new Bitmap(1400, 1400 * h / w))
                using (var gs = System.Drawing.Graphics.FromImage(small))
                {
                    g.CopyFromScreen(r.Left, r.Top, 0, 0, b.Size);
                    gs.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                    gs.DrawImage(b, 0, 0, small.Width, small.Height);
                    small.Save(file, System.Drawing.Imaging.ImageFormat.Png);
                }
            }
            finally { SetThreadDpiAwarenessContext(old); }
        }

        void SelectAll()
        {
            SelectionSetManager.EmptyAll();
            foreach (var e in Graphics().ToList()) SelectionSetManager.AddElement(e, Model);
            Log("  selected=" + SelectionSetManager.NumSelected());
        }

        void Rulers()
        {
            var asm = AppDomain.CurrentDomain.GetAssemblies().Last(x => x.GetName().Name == "ElevationScale.Ord");
            Log("  ord=" + asm.Location + " " + asm.ManifestModule.ModuleVersionId);
            object host = asm.GetType("ElevationScale.Ord.Host.OrdHost").GetProperty("Instance").GetValue(null, null);
            var list = (System.Collections.IEnumerable)host.GetType().GetMethod("EnumerateRulers").Invoke(host, new object[] { Model.ModelName });
            foreach (object o in list)
            {
                var facts = Member(o, "Facts"); var ass = Member(o, "Assessment");
                Log($"  RULER {Member(o, "GroupName")} status={Member(ass, "Status")} editable={Member(ass, "Editable")} reason={Member(ass, "Reason")} " +
                    $"members={((ICollection<long>)Member(facts, "CurrentGroupMembers")).Count} refs={((ICollection<long>)Member(facts, "ReferenceMembers")).Count} visible={Member(o, "Visible")}");
            }
        }

        struct POINT { public int X, Y; }
        struct RECT { public int Left, Top, Right, Bottom; }
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, EnumProc cb, IntPtr l);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref POINT p);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT p);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int m, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr SetFocus(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern IntPtr GetParent(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int n);
        [DllImport("user32.dll")] static extern IntPtr SetThreadDpiAwarenessContext(IntPtr c);
        [DllImport("user32.dll")] static extern void keybd_event(byte k, byte s, uint f, IntPtr x);
    }
}
