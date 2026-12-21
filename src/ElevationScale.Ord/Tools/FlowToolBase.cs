using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.DgnPlatformNET.Elements;
using ElevationScale.Core;
using ElevationScale.Core.Host;
using ElevationScale.Ord.Host;
using ElevationScale.UI;

namespace ElevationScale.Ord.Tools
{
    /// <summary>
    /// 宿主交互工具基类（基于 DgnElementSetTool）：
    /// - 接管左键（OnDataButton）、右键（OnResetButton）、鼠标移动（OnModelMotion / OnDynamicFrame）与键盘 Esc / 方向键；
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
            ElevationScaleAddin.DisplayStateChanged += HandleDisplayStateChanged;
            OnToolStart();
        }

        protected override void OnRestartTool() { } // 工具执行后按 FLOW-ALL-03 保持激活，退出仅由显式 ExitTool 触发

        protected override bool OnModelMotion(DgnButtonEvent ev)
        {
            CursorTipOverlay.MarkViewportMotion();
            OnViewportMotion(ev);
            return base.OnModelMotion(ev);
        }

        protected virtual void OnToolStart() { }
        protected virtual void OnViewportMotion(DgnButtonEvent ev) { }
        protected virtual void HandleActiveModelSwitched() { }
        protected virtual void HandleUndoRedoCompleted() { }
        protected virtual void HandleDisplayStateChanged() { }
        protected virtual bool OnArrowKey(Keys key) => false;

        bool OnViewportKeyDown(Keys key)
        {
            // T2-UI-03：若焦点在输入框或打开的下拉菜单中，交由控件自身处理（如取消未提交数值或关闭下拉）
            IntPtr focus = GetFocus();
            if (focus != IntPtr.Zero && Control.FromChildHandle(focus) != null)
                return false;

            if (key == Keys.Escape)
            {
                Host.CancelFlag = true;
                BeginInvokeToolExit();
                return true;
            }
            if (key == Keys.Up || key == Keys.Down || key == Keys.Left || key == Keys.Right)
            {
                return OnArrowKey(key);
            }
            return false;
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
            public bool IsBlank => Element == null;
        }

        protected HitInfo Pick(DgnButtonEvent ev, bool resolveRuler = true)
        {
            var path = DoLocate(ev, true, 0);
            var el = path?.GetHeadElement() ?? path?.GetCursorElement();
            if (el == null) return new HitInfo();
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
            ElevationScaleAddin.DisplayStateChanged -= HandleDisplayStateChanged;
            _keyHook?.Dispose();
            _keyHook = null;
            ClearTransients();
            CursorTipOverlay.ShowText(null);
            HostToolSettingsAdapter.CloseCurrent();
            base.OnCleanup();
        }

        protected virtual void ClearTransients() => Preview.Clear();

        [DllImport("user32.dll")] static extern IntPtr GetFocus();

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
        public static RulerRecord Find(OrdHost host, Element el,
            Dictionary<IntPtr, Dictionary<long, RulerRecord>> batch = null)
        {
            var dm = el?.DgnModel;
            if (dm == null || el.DgnModelRef?.IsDgnAttachment == true ||
                dm.GetNative() != OrdHost.ResolveModel(host.ActiveModel)?.GetNative()) return null;
            var key = dm.GetNative();
            if (batch == null) batch = new Dictionary<IntPtr, Dictionary<long, RulerRecord>>();
            if (!batch.TryGetValue(key, out var members))
            {
                members = new Dictionary<long, RulerRecord>();
                foreach (var r in host.EnumerateRulers(dm.ModelName))
                {
                    if (r.Facts.InReferenceFile) continue;
                    foreach (var id in r.Facts.CurrentGroupMembers)
                        if (!r.Facts.ReferenceMembers.Contains(id) && !members.ContainsKey(id)) members.Add(id, r);
                }
                batch.Add(key, members);
            }
            for (var cur = el; cur != null; cur = cur.ParentElement)
            {
                long id = ElementIdUtil.ToLong(cur.ElementId);
                if (members.TryGetValue(id, out var hit)) return hit;
            }
            return null;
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
