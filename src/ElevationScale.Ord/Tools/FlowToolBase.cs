using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using Bentley.GeometryNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Ord.Host;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// 宿主交互工具基类（基于 DgnElementSetTool）：
    /// - 统一分发左键（OnData）、右键（OnReset）、动态绘制（OnDynamics）、框选（OnBox）与键盘 Esc / End / 方向键 / Enter；
    /// - 方向键切换当前阶段的选项，Enter 或左键采用，右键取消（Civil 操作习惯）；
    /// - 支持参考文件拾取（GetReferenceLocateOptions = Normal | SelfAttachment）；
    /// - 退出、切换工具或关闭文件时在 OnCleanup 中彻底清理临时显示与 Tool Settings 面板（T2-UI-02）。
    /// </summary>
    public abstract class FlowToolBase : DgnElementSetTool
    {
        protected OrdHost Host => OrdHost.Instance;
        protected RulerService Service { get; } = new RulerService(OrdHost.Instance);

        KeyboardHook _keyHook;

        protected FlowToolBase() : base(0, 0) { }

        protected override bool NeedAcceptPoint() => false;
        protected override bool WantDynamics() => true;
        protected override bool IsModifyOriginal() => false;
        public override StatusInt OnElementModify(Element element) => StatusInt.Error;
        protected override RefLocateOption GetReferenceLocateOptions() => RefLocateOption.Normal | RefLocateOption.SelfAttachment;

        protected override void OnPostInstall()
        {
            base.OnPostInstall();
            BeginDynamics();
            _keyHook = new KeyboardHook(OnViewportKeyDown);
            ElevationScaleAddin.ActiveModelSwitched += HandleActiveModelSwitched;
            ElevationScaleAddin.UndoRedoCompleted += HandleUndoRedoCompleted;
            ElevationScaleAddin.DisplayStateChanged += QueueDisplayRefresh;
            _displayTimer.Tick += RunDisplayRefresh;
            HostTextStyleCatalog.ResetPreviewStyles();
            OnToolStart();
            // 预选对象已读入工具并由工具自行标示；保留原生选择集会使逐个加减选无法反映到高亮上。
            if (CanBoxSelect && SelectionSetManager.IsActive()) SelectionSetManager.EmptyAll();
        }

        protected override void OnRestartTool() { } // 工具执行后按 FLOW-ALL-03 保持激活，退出仅由显式 ExitTool 触发

        // 缩放、平移会连续触发视图组事件；合并到停顿后处理一次，避免每一步都重新收集线元。
        readonly Timer _displayTimer = new Timer { Interval = 300 };
        void QueueDisplayRefresh() { _displayTimer.Stop(); _displayTimer.Start(); }
        void RunDisplayRefresh(object sender, EventArgs e)
        {
            _displayTimer.Stop();
            OrdHost.Touch();
            HandleDisplayStateChanged();
        }

        protected virtual void OnToolStart() { }
        protected virtual bool OnData(DgnButtonEvent ev) => true;
        protected virtual bool OnReset(DgnButtonEvent ev) => true;
        protected virtual void OnDynamics(DgnButtonEvent ev) { }

        // ---------------- 方向键选项 ----------------
        readonly OptionCursor _options = new OptionCursor();

        /// <summary>当前阶段可用方向键切换的参数；返回空表示方向键不处理。</summary>
        protected virtual IReadOnlyList<OptionGroup> ArrowOptions() => Array.Empty<OptionGroup>();
        protected virtual void OnEndKey() { }

        void ShowOptions() => CursorHud.SetOptions(_options.Active, _options.Index);

        protected void CancelOptions()
        {
            _options.Cancel();
            CursorHud.SetOptions(null, 0);
        }

        // ---------------- 框选 ----------------
        DPoint3d? _boxStart;

        /// <summary>当前阶段是否接受框选：按住左键拖动，或按住 Shift 依次点两个对角。</summary>
        protected virtual bool CanBoxSelect => false;
        protected virtual void OnBox(BoxSelector box, Viewport vp) { }

        void FinishBox(DgnButtonEvent ev)
        {
            var start = _boxStart.Value;
            _boxStart = null;
            var vp = ev.Viewport ?? Session.GetActiveViewport();
            if (vp == null) return;
            var v = vp.ActiveToView(new[] { start, ev.Point });
            OnBox(new BoxSelector(v[0].X, v[0].Y, v[1].X, v[1].Y), vp);
        }

        protected override bool OnModelStartDrag(DgnButtonEvent ev)
        {
            if (!CanBoxSelect || _options.Pending) return base.OnModelStartDrag(ev);
            _boxStart = ev.Point;
            return true;
        }

        protected override bool OnModelEndDrag(DgnButtonEvent ev)
        {
            if (!_boxStart.HasValue) return base.OnModelEndDrag(ev);
            FinishBox(ev);
            return true;
        }

        protected sealed override bool OnDataButton(DgnButtonEvent ev)
        {
            if (_options.Pending) { AcceptOptions(); return true; }
            if (_boxStart.HasValue) { FinishBox(ev); return true; }
            if (CanBoxSelect && (Control.ModifierKeys & Keys.Shift) != 0)
            {
                _boxStart = ev.Point;
                Host.Status("框选：移动到对角点后单击左键，右键取消");
                return true;
            }
            return OnData(ev);
        }

        protected sealed override bool OnResetButton(DgnButtonEvent ev)
        {
            if (_options.Pending) { CancelOptions(); return true; }
            if (_boxStart.HasValue) { _boxStart = null; Preview.Clear(); return true; }
            return OnReset(ev);
        }

        protected sealed override void OnDynamicFrame(DgnButtonEvent ev)
        {
            long t = System.Diagnostics.Stopwatch.GetTimestamp();
            OnDynamics(ev);
            if (_boxStart.HasValue && ev?.Viewport != null)
                Preview.Redraw(Preview.Box(_boxStart.Value, ev.Point, ev.Viewport).ToList());
            double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            FrameCount++; FrameTotalMs += ms; FrameMaxMs = Math.Max(FrameMaxMs, ms);
        }

        /// <summary>动态帧耗时统计，供验收脚本读取。</summary>
        public static int FrameCount;
        public static double FrameTotalMs, FrameMaxMs;

        void AcceptOptions()
        {
            _options.Accept();
            CursorHud.SetOptions(null, 0);
        }
        protected virtual void HandleActiveModelSwitched() { }
        protected virtual void HandleUndoRedoCompleted() { }
        protected virtual void HandleDisplayStateChanged() { }
        /// <summary>阶段自身占用方向键时返回 true（如线转标尺的轴向确认）。</summary>
        protected virtual bool OnStageKey(Keys key) => false;

        bool OnViewportKeyDown(Keys key)
        {
            if (SearchPicker.Active != null) return SearchPicker.Active.HandleHostKey(key);
            // T2-UI-03：若焦点在输入框或打开的下拉菜单中，交由控件自身处理（如取消未提交数值或关闭下拉）
            if (IsEditing(GetFocus())) return false;

            if (key == Keys.Escape)
            {
                Host.CancelFlag = true;
                BeginInvokeToolExit();
                return true;
            }
            if (key == Keys.End) { OnEndKey(); return false; }
            bool arrow = key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right;
            if (!arrow && key != Keys.Enter) return false;
            if (OnStageKey(key)) return true;
            if (key == Keys.Enter)
            {
                if (!_options.Pending) return false;
                AcceptOptions();
                return true;
            }
            bool horizontal = key == Keys.Left || key == Keys.Right;
            bool moved = _options.Move(ArrowOptions(), horizontal, key == Keys.Up || key == Keys.Left ? -1 : 1);
            ShowOptions();
            return moved;
        }

        /// <summary>
        /// 焦点是否在输入控件上。绘图视图本身嵌在宿主的托管面板里，不能凭“是托管控件”就放行按键。
        /// </summary>
        static bool IsEditing(IntPtr focus)
        {
            if (focus == IntPtr.Zero || CursorHud.IsViewportWindow(focus)) return false;
            for (var c = Control.FromChildHandle(focus); c != null; c = c.Parent)
                if (c is TextBoxBase || c is ComboBox || c is ToolSettingsPanel || c is ToolStripDropDown || c is Form f && f.GetType().Assembly == typeof(CursorHud).Assembly)
                    return true;
            var name = new System.Text.StringBuilder(32);
            GetClassName(focus, name, name.Capacity);
            return name.ToString().IndexOf("edit", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        void BeginInvokeToolExit()
        {
            var t = new Timer { Interval = 15 };
            t.Tick += (s, e) =>
            {
                t.Stop();
                t.Dispose();
                ClearTransients();
                ExitTool();
            };
            t.Start();
        }

        public sealed class HitInfo
        {
            public Element Element;
            public DgnModelRef RootModelRef;
            public RulerRecord Ruler;
            public bool IsTextLike;
            /// <summary>未命中任何图元。点在标尺内部空白处时仍会给出 Ruler。</summary>
            public bool IsBlank => Element == null;
        }

        protected HitInfo Pick(DgnButtonEvent ev, bool resolveRuler = true)
        {
            var path = DoLocate(ev, true, 0);
            var el = path?.GetHeadElement() ?? path?.GetCursorElement();
            // 标尺内部未填充的格子没有图元可命中，按标尺范围识别，避免把正常标尺报成“非本模块创建”。
            if (el == null) return new HitInfo { Ruler = resolveRuler ? RulerIndex.HitTest(Host, ev) : null };
            var ruler = !resolveRuler || path.GetRoot() is DgnAttachment ? null : RulerIndex.Find(Host, el);
            bool textLike = TextQuery.GetAsTextQuery(el) != null || el is CellHeaderElement || el is SharedCellElement;
            return new HitInfo
            {
                Element = el,
                RootModelRef = path.GetRoot(),
                Ruler = ruler,
                IsTextLike = textLike,
            };
        }

        protected void OpenSettingsPanel(string title, ToolSettingsPanel panel)
        {
            panel.StatusSink = Host.Status;
            HostToolSettingsAdapter.Open(title, panel);
        }

        protected override void OnCleanup()
        {
            ElevationScaleAddin.ActiveModelSwitched -= HandleActiveModelSwitched;
            ElevationScaleAddin.UndoRedoCompleted -= HandleUndoRedoCompleted;
            ElevationScaleAddin.DisplayStateChanged -= QueueDisplayRefresh;
            _displayTimer.Dispose();
            _keyHook?.Dispose();
            _keyHook = null;
            ClearTransients();
            CancelOptions();
            _boxStart = null;
            CursorHud.Clear();
            HostToolSettingsAdapter.CloseCurrent();
            base.OnCleanup();
        }

        protected virtual void ClearTransients() => Preview.Clear();

        [DllImport("user32.dll")] static extern IntPtr GetFocus();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);

        sealed class KeyboardHook : IDisposable
        {
            const int WH_KEYBOARD = 2;
            readonly Func<Keys, bool> _onKeyDown;
            readonly HookProc _proc;
            IntPtr _hook;

            public KeyboardHook(Func<Keys, bool> onKeyDown)
            {
                _onKeyDown = onKeyDown;
                _proc = Callback;
                try { _hook = SetWindowsHookEx(WH_KEYBOARD, _proc, IntPtr.Zero, GetCurrentThreadId()); }
                catch (Exception) { }
            }

            IntPtr Callback(int code, IntPtr wParam, IntPtr lParam)
            {
                if (code >= 0)
                {
                    bool isKeyUp = (lParam.ToInt64() & 0x80000000L) != 0;
                    if (!isKeyUp && _onKeyDown((Keys)wParam.ToInt32()))
                        return new IntPtr(1);
                }
                return CallNextHookEx(_hook, code, wParam, lParam);
            }

            public void Dispose()
            {
                if (_hook == IntPtr.Zero) return;
                try { UnhookWindowsHookEx(_hook); } catch (Exception) { }
                _hook = IntPtr.Zero;
            }

            delegate IntPtr HookProc(int nCode, IntPtr wParam, IntPtr lParam);
            [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int idHook, HookProc lpfn, IntPtr hMod, uint dwThreadId);
            [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hhk);
            [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
            [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        }
    }

    internal static class RulerIndex
    {
        static List<RulerRecord> _rulers;
        static Dictionary<long, RulerRecord> _members;
        static IntPtr _model;
        static int _version = -1;

        /// <summary>活动 Model 的标尺；图形内容未变化时复用，避免每次点击都遍历全部 Named Group。</summary>
        public static List<RulerRecord> Current(OrdHost host)
        {
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            if (dm == null) return new List<RulerRecord>();
            if (_rulers != null && _model == dm.GetNative() && _version == OrdHost.ContentVersion) return _rulers;
            var list = new List<RulerRecord>();
            var members = new Dictionary<long, RulerRecord>();
            foreach (var r in host.EnumerateRulers(dm.ModelName))
            {
                if (r.Facts.InReferenceFile) continue;
                list.Add(r);
                foreach (var id in r.Facts.CurrentGroupMembers)
                    if (!r.Facts.ReferenceMembers.Contains(id) && !members.ContainsKey(id)) members.Add(id, r);
            }
            _members = members;
            _model = dm.GetNative();
            _version = OrdHost.ContentVersion;
            return _rulers = list;
        }

        public static RulerRecord Find(OrdHost host, Element el)
        {
            var dm = el?.DgnModel;
            if (dm == null || el.DgnModelRef?.IsDgnAttachment == true ||
                dm.GetNative() != OrdHost.ResolveModel(host.ActiveModel)?.GetNative()) return null;
            Current(host);
            for (var cur = el; cur != null; cur = cur.ParentElement)
                if (_members.TryGetValue(ElementIdUtil.ToLong(cur.ElementId), out var hit)) return hit;
            return null;
        }

        /// <summary>光标位于标尺主体范围内时返回该标尺；重叠时取离中心线最近的一条。</summary>
        public static RulerRecord HitTest(OrdHost host, DgnButtonEvent ev)
        {
            var vp = ev.Viewport;
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            if (vp == null || dm == null) return null;
            var p = vp.ActiveToView(new[] { ev.Point })[0];
            RulerRecord best = null;
            double bestDist = double.MaxValue;
            foreach (var r in Current(host))
            {
                if (r.Instance == null) continue;
                var c = RulerFrame.ToView(RulerFrame.Corners(r.Instance, 4 * Preview.MetersPerPixel(r.Instance.Start)), vp, dm);
                if (!Contains(c, p.X, p.Y)) continue;
                double mx = c.Average(q => q.X), my = c.Average(q => q.Y);
                double ux = c[1].X - c[0].X, uy = c[1].Y - c[0].Y, len = Math.Sqrt(ux * ux + uy * uy);
                double dist = len < 1e-9 ? 0 : Math.Abs((p.X - mx) * uy - (p.Y - my) * ux) / len;
                if (dist < bestDist) { bestDist = dist; best = r; }
            }
            return best;
        }

        static bool Contains(List<(double X, double Y)> c, double x, double y)
        {
            bool inside = false;
            for (int i = 0, j = c.Count - 1; i < c.Count; j = i++)
                if (c[i].Y > y != c[j].Y > y && x < (c[j].X - c[i].X) * (y - c[i].Y) / (c[j].Y - c[i].Y) + c[i].X) inside = !inside;
            return inside;
        }

        public static List<RulerRecord> InBox(OrdHost host, BoxSelector box, Viewport vp)
        {
            var dm = OrdHost.ResolveModel(host.ActiveModel);
            return Current(host).Where(r => r.Instance != null &&
                box.AcceptsPolyline(RulerFrame.ToView(RulerFrame.Corners(r.Instance, 0, close: true), vp, dm))).ToList();
        }

        /// <summary>把框内标尺并入选择，返回状态栏文案；只加入，不移出。</summary>
        public static string AddFromBox(OrdHost host, BoxSelector box, Viewport vp, List<RulerRecord> selected, Func<RulerRecord, bool> eligible)
        {
            int added = 0, rejected = 0;
            foreach (var r in InBox(host, box, vp))
            {
                if (!eligible(r)) { rejected++; continue; }
                if (selected.Any(r.SameLocalInstance)) continue;
                selected.Add(r);
                added++;
            }
            return $"框选加入 {added} 条标尺" + (rejected > 0 ? $"，{rejected} 条不符合资格未加入" : "") + $"（共 {selected.Count} 条）";
        }
        public static HashSet<long> LocalMembers(DgnModel dm) =>
            new HashSet<long>(NamedGroupStore.ModuleGroups(dm)
                .SelectMany(g => NamedGroupStore.GetMemberDetails(g, dm))
                .Where(m => !m.IsReference).Select(m => m.ElementId));

        public static bool IsMember(Element el, HashSet<long> members)
        {
            for (var cur = el; cur != null; cur = cur.ParentElement)
                if (members.Contains(ElementIdUtil.ToLong(cur.ElementId))) return true;
            return false;
        }
    }
}
