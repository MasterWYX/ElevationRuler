using System;
using System.Windows.Forms;

namespace ElevationScale.UI
{
    /// <summary>
    /// T1-16 / TECH-12：管理器打开期间交互守卫。
    /// - 放行：管理器窗口自身（及其下拉菜单/子对话框）的全部消息；宿主视图窗口的平移（中键拖拽）、缩放（滚轮）、动态旋转；
    /// - 拦截：宿主视图左键点选/框选元素、启动 Tool 2～8、切换 Model、Fit View 及非本模块允许视图操作的其他命令。
    /// </summary>
    public static class ManagerViewGuard
    {
        public static bool IsAllowedHostCommand(string keyinOrCommand)
        {
            if (string.IsNullOrWhiteSpace(keyinOrCommand)) return false;
            string cmd = keyinOrCommand.Trim().ToUpperInvariant();
            // 仅明确放行平移、缩放（Zoom In/Out/Scroll）、旋转视图；Fit View、Model 切换、选择与编辑命令一律拦截（T1-16 / TC-T1-17）
            if (cmd.Contains("FIT")) return false;
            if (cmd.Contains("MODEL")) return false;
            if (cmd.StartsWith("VIEW PAN") || cmd.StartsWith("PAN VIEW")) return true;
            if (cmd.StartsWith("VIEW ZOOM") || cmd.StartsWith("ZOOM IN") || cmd.StartsWith("ZOOM OUT")) return true;
            if (cmd.StartsWith("VIEW ROTATE") || cmd.StartsWith("ROTATE VIEW")) return true;
            return false;
        }
    }

    /// <summary>WinForms 消息过滤器：管理器以非模态顶层窗口挂载在 ORD 主窗口上时，拦截宿主视口左键点选但放行滚轮与中键平移旋转。</summary>
    public sealed class ManagerMessageFilter : IMessageFilter
    {
        const int WM_LBUTTONDOWN = 0x0201;
        const int WM_LBUTTONDBLCLK = 0x0203;
        const int WM_RBUTTONDOWN = 0x0204;
        const int WM_KEYDOWN = 0x0100;

        readonly Form _manager;
        readonly Action<string> _blockedNotice;

        public ManagerMessageFilter(Form manager, Action<string> blockedNotice = null)
        {
            _manager = manager ?? throw new ArgumentNullException(nameof(manager));
            _blockedNotice = blockedNotice;
        }

        public bool PreFilterMessage(ref Message m)
        {
            if (_manager.IsDisposed || !_manager.Visible) return false;
            if (BelongsToManagerOrPopup(m.HWnd)) return false; // 管理器自身及下拉菜单完全放行

            // 宿主窗口：滚轮 WM_MOUSEWHEEL(0x020A) 与中键 WM_MBUTTONDOWN/UP/MOUSEMOVE 不在此列，天然放行用于缩放/平移/旋转
            if (m.Msg == WM_LBUTTONDOWN || m.Msg == WM_LBUTTONDBLCLK || m.Msg == WM_RBUTTONDOWN)
            {
                _blockedNotice?.Invoke("请先关闭高程标尺管理器");
                return true;
            }
            if (m.Msg == WM_KEYDOWN)
            {
                var key = (Keys)(int)m.WParam & Keys.KeyCode;
                if (key != Keys.ShiftKey && key != Keys.ControlKey && key != Keys.Menu)
                {
                    _blockedNotice?.Invoke("请先关闭高程标尺管理器");
                    return true;
                }
            }
            return false;
        }

        bool BelongsToManagerOrPopup(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return false;
            if (hwnd == _manager.Handle) return true;
            var ctrl = Control.FromChildHandle(hwnd);
            for (var c = ctrl; c != null; c = c.Parent)
            {
                if (c == _manager || c is ToolStripDropDown) return true;
                if (c is Form f && f.Owner == _manager) return true;
            }
            return false;
        }
    }
}
