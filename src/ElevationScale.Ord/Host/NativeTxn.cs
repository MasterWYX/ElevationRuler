using System;
using System.Runtime.InteropServices;
using Bentley.MstnPlatformNET;

namespace ElevationScale.Ord.Host
{
    /// <summary>
    /// 经 DgnPlatform5.dll 反汇编核验的原生 ITxnManager 事务组与保存点（TECH-02 / TECH-15）：
    /// - 外层：StartTxnGroup(true) … EndTxnGroup() + CloseCurrentTxn(true) 形成跨 Model 单一撤销单元；
    /// - 内层：GetCurrTxnPos() 获取保存点，单条失败或 Esc 中断时调用 CancelToPos(pos, false) 回滚并清理逆转残余。
    /// </summary>
    internal static class NativeTxn
    {
        [DllImport("DgnPlatform5.dll", EntryPoint = "?GetManager@ITxnManager@DgnPlatform@Bentley@@SAAEAU123@XZ", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr ITxnManager_GetManager();

        [DllImport("DgnPlatform5.dll", EntryPoint = "?GetCurrTxnPos@ITxnManager@DgnPlatform@Bentley@@QEAA?AUTxnPos@23@XZ", CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr ITxnManager_GetCurrTxnPos(IntPtr mgr, out int pos);

        [DllImport("DgnPlatform5.dll", EntryPoint = "?CancelToPos@ITxnManager@DgnPlatform@Bentley@@QEAAHUTxnPos@23@_N@Z", CallingConvention = CallingConvention.Cdecl)]
        static extern int ITxnManager_CancelToPos(IntPtr mgr, int pos, [MarshalAs(UnmanagedType.I1)] bool callRestartFunc);

        [DllImport("DgnPlatform5.dll", EntryPoint = "?StartTxnGroup@ITxnManager@DgnPlatform@Bentley@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        static extern void ITxnManager_StartTxnGroup(IntPtr mgr, [MarshalAs(UnmanagedType.I1)] bool startNewTxn);

        [DllImport("DgnPlatform5.dll", EntryPoint = "?EndTxnGroup@ITxnManager@DgnPlatform@Bentley@@QEAAXXZ", CallingConvention = CallingConvention.Cdecl)]
        static extern void ITxnManager_EndTxnGroup(IntPtr mgr);

        [DllImport("DgnPlatform5.dll", EntryPoint = "?CloseCurrentTxn@ITxnManager@DgnPlatform@Bentley@@QEAAX_N@Z", CallingConvention = CallingConvention.Cdecl)]
        static extern void ITxnManager_CloseCurrentTxn(IntPtr mgr, [MarshalAs(UnmanagedType.I1)] bool doValidate);

        [DllImport("ustation.dll", CallingConvention = CallingConvention.Cdecl)]
        [return: MarshalAs(UnmanagedType.I1)]
        public static extern bool mdlView_isActive(int viewIndex);

        [DllImport("ustation.dll", CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr mdlView_getRootModel(int viewIndex);

        public static int GetCurrentPos()
        {
            IntPtr mgr = ITxnManager_GetManager();
            ITxnManager_GetCurrTxnPos(mgr, out int pos);
            return pos;
        }

        public static void BeginOuterGroup(string commandName, out int startPos)
        {
            if (!string.IsNullOrEmpty(commandName))
                Session.Instance.SetCurrentCommandName(commandName);
            IntPtr mgr = ITxnManager_GetManager();
            ITxnManager_GetCurrTxnPos(mgr, out startPos);
            ITxnManager_StartTxnGroup(mgr, true);
        }

        public static void CommitOuterGroup()
        {
            IntPtr mgr = ITxnManager_GetManager();
            ITxnManager_EndTxnGroup(mgr);
            ITxnManager_CloseCurrentTxn(mgr, true);
        }

        public static void RollbackOuterGroup(int startPos)
        {
            IntPtr mgr = ITxnManager_GetManager();
            try { ITxnManager_EndTxnGroup(mgr); } catch (Exception) { }
            ITxnManager_CancelToPos(mgr, startPos, false);
        }

        public static void CancelToSavepoint(int savepointPos)
        {
            IntPtr mgr = ITxnManager_GetManager();
            ITxnManager_CancelToPos(mgr, savepointPos, false);
        }
    }
}
