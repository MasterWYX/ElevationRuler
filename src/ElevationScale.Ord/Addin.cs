using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.MstnPlatformNET;
using ElevationScale.Core;
using ElevationScale.Core.Library;
using ElevationScale.Core.Tools;
using ElevationScale.Ord.Host;
using ElevationScale.Ord.Templates;
using ElevationScale.Ord.Tools;
using ElevationScale.UI;

namespace ElevationScale.Ord
{
    /// <summary>
    /// 高程标尺模块插件主入口（兼容 ORD 2026、ORD 中国版 2025、MicroStation 2026）。
    /// 加载命令：MDL LOAD ElevationScale.Ord.dll
    /// 键入命令：ELEVSCALE MANAGER | LINE | DRAW | EDIT [se|br|in|cp|np|od] | SYNC | REPLACE | DELETE | EXPLODE | ORTHO
    /// </summary>
    [AddIn(MdlTaskID = "ElevationScale")]
    public sealed class ElevationScaleAddin : AddIn
    {
        public static ElevationScaleAddin Instance { get; private set; }

        public static event Action ActiveModelSwitched;
        public static event Action UndoRedoCompleted;
        public static event Action DisplayStateChanged;

        static ElevationScaleAddin()
        {
            AppDomain.CurrentDomain.AssemblyResolve += ResolveSiblingAssembly;
        }

        public ElevationScaleAddin(IntPtr mdlDesc) : base(mdlDesc)
        {
            Instance = this;
        }

        protected override int Run(string[] commandLine)
        {
            // MS-04-B：关闭或切换 DGN 文件时清空该文件会话记忆
            BeforeNewDesignFileEvent += (sender, args) =>
            {
                string cur = OrdHost.Instance.DgnKey;
                if (!string.IsNullOrEmpty(cur))
                {
                    SessionMemory.Instance.Clear(cur);
                    SequenceStore.ClearSessionFile(cur);
                }
            };
            ExitDesignFileStateEvent += (sender, args) =>
            {
                string cur = OrdHost.Instance.DgnKey;
                if (!string.IsNullOrEmpty(cur))
                {
                    SessionMemory.Instance.Clear(cur);
                    SequenceStore.ClearSessionFile(cur);
                }
            };
            // TECH-14：保存 DGN 时将当前会话单调最大序号落盘
            FileSaveEvent += (sender, args) => SequenceStore.FlushOnFileSave(Session.Instance.GetActiveDgnFile());
            // TECH-01 / Tool 3 / Tool 2：切换活动 Model 通知
            ModelChangedEvent += (sender, args) => { OrdHost.Touch(); ActiveModelSwitched?.Invoke(); };
            ElementChangedEvent += (sender, args) => OrdHost.Touch();
            // Tool 7 Preview Undo/Redo 侦测
            UndoRedoFinishedEvent += (sender, args) => { OrdHost.Touch(); UndoRedoCompleted?.Invoke(); };
            // VIS-07～10 / Tool 2 & Tool 6/8 显示状态变化通知
            LevelChangeEvent += (sender, args) => DisplayStateChanged?.Invoke();
            LevelMaskPostChangeEvent += (sender, args) => DisplayStateChanged?.Invoke();
            ViewGroupChangeEvent += (sender, args) => DisplayStateChanged?.Invoke();
            ReferenceModifiedEvent += (sender, args) => DisplayStateChanged?.Invoke();
            ReferenceDetachedEvent += (sender, args) => DisplayStateChanged?.Invoke();
            ReferenceAttachedEvent += (sender, args) => DisplayStateChanged?.Invoke();
            return 0;
        }

        static Assembly ResolveSiblingAssembly(object sender, ResolveEventArgs args)
        {
            var shortName = new AssemblyName(args.Name).Name;
            if (shortName.StartsWith("ElevationScale.", StringComparison.Ordinal))
            {
                string dir = Path.GetDirectoryName(typeof(ElevationScaleAddin).Assembly.Location) ?? "";
                string candidate = Path.Combine(dir, shortName + ".dll");
                if (File.Exists(candidate)) return Assembly.LoadFrom(candidate);
            }
            if (shortName.StartsWith("Bentley.", StringComparison.Ordinal))
            {
                string hostRoot = AppDomain.CurrentDomain.BaseDirectory ?? "";
                foreach (var sub in new[] { "", "Cif", "Assemblies", @"Assemblies\ECFramework", @"MdlSys\Asneeded" })
                {
                    string p = Path.Combine(hostRoot, sub, shortName + ".dll");
                    if (File.Exists(p)) return Assembly.LoadFrom(p);
                }
            }
            return null;
        }
    }

    public static class Keyins
    {
        static ManagerForm _openManager;
        static ManagerMessageFilter _managerFilter;

        public static bool IsManagerOpen => _openManager != null && !_openManager.IsDisposed && _openManager.Visible;

        public static void Check(string unparsed)
        {
            var host = OrdHost.Instance;
            var lines = new List<string>();
            try
            {
                foreach (var assembly in new[] { typeof(Keyins).Assembly, typeof(DefinitionLibrary).Assembly, typeof(ManagerForm).Assembly })
                    lines.Add($"{assembly.Location}（{assembly.ManifestModule.ModuleVersionId}）");
                var model = Session.Instance.GetActiveDgnModel();
                if (model == null) throw new InvalidOperationException("没有活动模型");
                lines.Add($"{host.DgnKey} | {model.ModelName} | UOR/m = {model.GetModelInfo().UorPerMeter:R}");
                var library = LibraryProvider.ReadConfigured();
                lines.Add($"{DefinitionLibrary.ConfigVariable} = {library.Path ?? "(未定义)"}");
                lines.Add($"定义库：{library.State}，定义数：{library.Definitions.Count}，{library.StateMessageId}");
                if (library.State == LibraryState.Missing)
                    lines.Add("请指定现有 XML 定义库的完整文件路径，不能填 1 或目录。");
            }
            catch (Exception ex) { lines.Add("宿主或定义库检查失败：" + ex.Message); }
            try
            {
                var timer = System.Diagnostics.Stopwatch.StartNew();
                var paths = ElementTemplateService.ReadCatalog();
                timer.Stop();
                lines.Add($"元素模板：{paths.Count} 条，读取耗时 {timer.Elapsed.TotalMilliseconds:F2} ms");
            }
            catch (TemplateCatalogException ex) { lines.Add(ex.Message); }
            host.Message(string.Join(Environment.NewLine, lines));
        }

        static bool GuardToolStart(int tool, string mode = null)
        {
            if (IsManagerOpen)
            {
                OrdHost.Instance.Status("请先关闭高程标尺管理器"); // T1-15 / T1-16
                _openManager.Activate();
                return false;
            }
            if (!LibraryGate.RequiresLibrary(tool, mode)) return true;
            var (avail, msg) = LibraryGate.Check(LibraryProvider.Current, tool, mode);
            if (avail == Availability.Disabled)
            {
                if (msg != null) OrdHost.Instance.Status(Messages.Format(msg));
                return false;
            }
            if (msg != null) OrdHost.Instance.Status(Messages.Format(msg));
            return true;
        }

        /// <summary>T1-15 / T1-16 / TECH-12：打开高程标尺管理器（放行视口平移/缩放/旋转，拦截元素选择与其他工具启动）。</summary>
        public static void Manager(string unparsed)
        {
            if (IsManagerOpen) { _openManager.Activate(); return; }
            var lib = LibraryProvider.Current;
            var (avail, msg) = LibraryGate.Check(lib, 1);
            if (avail == Availability.Disabled)
            {
                if (msg != null) OrdHost.Instance.Status(Messages.Format(msg));
                return;
            }
            HostToolSettingsAdapter.CloseCurrent();
            CursorHud.Clear();
            try { Session.Instance.Keyin("choose element"); } catch (Exception) { } // 退出当前其他交互工具（T1-15）

            var form = new ManagerForm(
                lib,
                ManagerForm.Mode.Normal,
                dgnKey: OrdHost.Instance.DgnKey,
                templateCatalogLoader: ElementTemplateService.ReadCatalog,
                textStyles: HostTextStyleCatalog.ReadAll(),
                resolveTypeface: HostTextStyleCatalog.PreviewFont,
                dgnSnapshotProvider: CollectExtractableSnapshotsFromDgn,
                templateExists: ElementTemplateService.Exists,
                textStyleExists: HostTextStyleCatalog.Exists,
                statusSink: OrdHost.Instance.Status,
                messageSink: OrdHost.Instance.Message,
                applyLibraryPath: path =>
                {
                    var (error, warning) = LibraryProvider.ApplyUserPath(path);
                    if (warning != null) OrdHost.Instance.Message(warning);
                    return error;
                });

            var filter = new ManagerMessageFilter(form, OrdHost.Instance.Status);
            _openManager = form;
            _managerFilter = filter;
            Application.AddMessageFilter(filter);
            form.FormClosed += (s, e) =>
            {
                if (_managerFilter != null)
                {
                    Application.RemoveMessageFilter(_managerFilter);
                    _managerFilter = null;
                }
                string applied = form.AppliedLibraryPath;
                form.Dispose();
                _openManager = null;
                if (applied == null) return;
                // TECH-23：所选定义库已生效，按新库重新打开管理器。
                Manager(null);
                OrdHost.Instance.Status("已切换高程标尺定义库：" + applied);
                OrdHost.Instance.Message($"{DefinitionLibrary.ConfigVariable} = {applied}（已写入用户级配置变量）");
            };
            form.TopMost = true;
            form.Show();
        }

        static List<RulerDefinition> CollectExtractableSnapshotsFromDgn()
        {
            var snaps = new List<RulerDefinition>();
            foreach (var m in OrdHost.Instance.EnumerateModelDescriptors())
            {
                foreach (var r in OrdHost.Instance.EnumerateRulers(m.Name))
                {
                    if (Tool4Controller.CanExtractSnapshotForInbound(r))
                    {
                        var s = r.Facts.Data.Snapshot ?? r.Instance?.Snapshot;
                        if (s != null) snaps.Add(s.Clone());
                    }
                }
            }
            return snaps;
        }

        public static void Line(string unparsed) { if (GuardToolStart(2)) new LineToRulerTool().InstallTool(); }
        public static void Draw(string unparsed) { if (GuardToolStart(3)) new DrawRulerTool().InstallTool(); }
        public static void Edit(string mode)
        {
            string m = string.IsNullOrWhiteSpace(mode)
                ? SessionMemory.Instance.Get(OrdHost.Instance.DgnKey, "t4", "modeCode", "se")
                : mode.Trim().ToLowerInvariant();
            if (!GuardToolStart(4, m == "in" || m == "cp" ? m : null)) return;
            new EditRulerTool(m).InstallTool();
        }
        public static void Sync(string unparsed) { if (GuardToolStart(5)) new ScopeTool("tool5_sync").InstallTool(); }
        public static void Replace(string unparsed) { if (GuardToolStart(5)) new ScopeTool("tool5_replace").InstallTool(); }
        public static void Delete(string unparsed) { if (GuardToolStart(6)) new ScopeTool("tool6").InstallTool(); }
        public static void Explode(string unparsed) { if (GuardToolStart(8)) new ScopeTool("tool8").InstallTool(); }
        public static void Ortho(string unparsed) { if (GuardToolStart(7)) new OrthoTool().InstallTool(); }
    }
}
