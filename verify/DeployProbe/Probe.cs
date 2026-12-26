using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;
using Bentley.DgnPlatformNET;
using Bentley.MstnPlatformNET;
using Mstn = Bentley.Interop.MicroStationDGN;

namespace ERProbe
{
    /// <summary>
    /// 部署方式探针：在隔离的宿主进程里按给定的键入命令加载插件，报告是否加载、三个程序集来自哪个文件夹、
    /// 未配置定义库变量时用的是哪个库，以及管理器和各工具能否启动。
    /// 本程序集不引用任何插件类型，插件的程序集从哪里加载完全由宿主和插件自身决定；探针只通过键入命令和反射观察。
    /// 仅在带 ER_PROBE_LOG 的进程、文件名以 ERTest 开头的图纸副本上运行。
    /// 环境变量：ER_PROBE_PLUGIN 插件文件夹；ER_PROBE_KEYINS 依次尝试的加载键入命令（以 | 分隔）；
    /// ER_PROBE_ON_PATH 该文件夹是否应在 MS_ADDINPATH 上（1/0）；ER_PROBE_EXPECT_LOAD=1 表示预期能加载，未设置时只记录观察结果。
    /// </summary>
    [AddIn(MdlTaskID = "ERProbe")]
    public sealed class ProbeAddin : AddIn
    {
        static readonly string[] Names = { "ElevationScale.Ord", "ElevationScale.Core", "ElevationScale.UI" };
        const string LibraryVariable = "CIMROADS_ELEVATION_SCALEBAR_DEFFILE";

        readonly Timer _timer = new Timer { Interval = 100 };
        readonly Stopwatch _clock = Stopwatch.StartNew();
        readonly Queue<Action> _steps = new Queue<Action>();
        string _log, _dir;
        string[] _keyins;
        bool _onPath, _expectLoad, _libraryDefined;
        long _resumeAt, _untilDeadline;
        Func<bool> _until;
        Action<bool> _untilDone;
        Mstn.Application _com;

        public ProbeAddin(IntPtr p) : base(p) { }

        public static void Start(string args) { }

        protected override int Run(string[] args)
        {
            _log = Environment.GetEnvironmentVariable("ER_PROBE_LOG");
            _dir = Environment.GetEnvironmentVariable("ER_PROBE_PLUGIN");
            if (string.IsNullOrEmpty(_log) || string.IsNullOrEmpty(_dir)) return 0;
            _keyins = (Environment.GetEnvironmentVariable("ER_PROBE_KEYINS") ?? "").Split(new[] { '|' }, StringSplitOptions.RemoveEmptyEntries);
            _onPath = Environment.GetEnvironmentVariable("ER_PROBE_ON_PATH") == "1";
            _expectLoad = Environment.GetEnvironmentVariable("ER_PROBE_EXPECT_LOAD") == "1";
            _timer.Tick += WaitForDrawing;
            _timer.Start();
            return 0;
        }

        void Log(string s) => File.AppendAllText(_log, $"{_clock.ElapsedMilliseconds,7} {s}{Environment.NewLine}");
        void Check(bool ok, string what) => Log($"  {(ok ? "PASS" : "FAIL")} {what}");
        void Wait(int ms) => _resumeAt = _clock.ElapsedMilliseconds + ms;

        static Assembly Loaded(string name) => AppDomain.CurrentDomain.GetAssemblies().LastOrDefault(a => a.GetName().Name == name);
        static bool SameDir(string a, string b) =>
            string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

        void WaitForDrawing(object sender, EventArgs e)
        {
            bool ready;
            try
            {
                ready = Session.Instance.GetActiveDgnFile() != null && Session.Instance.GetActiveDgnModel() != null &&
                        Session.GetActiveViewport() != null;
            }
            catch (Exception) { ready = false; }
            if (!ready) return;
            _timer.Tick -= WaitForDrawing;
            try
            {
                string file = Session.Instance.GetActiveDgnFile().GetFileName();
                if (!Path.GetFileName(file).StartsWith("ERTest", StringComparison.OrdinalIgnoreCase))
                {
                    _timer.Stop();
                    Log("REFUSED " + file);
                    return;
                }
                var util = AppDomain.CurrentDomain.GetAssemblies()
                    .Select(a => a.GetType("Bentley.MstnPlatformNET.InteropServices.Utilities", false)).First(t => t != null);
                _com = (Mstn.Application)util.GetProperty("ComApp").GetValue(null, null);
                Log($"START pid={Process.GetCurrentProcess().Id} file={file}");
                PlanLoad();
                Wait(2000);
                _timer.Tick += Step;
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log("FATAL " + ex);
            }
        }

        void Step(object sender, EventArgs e)
        {
            try
            {
                if (_until != null)
                {
                    bool met = _until();
                    if (!met && _clock.ElapsedMilliseconds <= _untilDeadline) return;
                    _until = null;
                    _untilDone(met);
                    return;
                }
                if (_clock.ElapsedMilliseconds < _resumeAt) return;
                if (_steps.Count == 0) { _timer.Stop(); Log("DONE"); return; }
                _steps.Dequeue()();
            }
            catch (Exception ex)
            {
                _timer.Stop();
                Log("FATAL " + ex.GetBaseException().Message);
            }
        }

        void Keyin(string text, int waitMs) =>
            _steps.Enqueue(() => { Log("> " + text); _com.CadInputQueue.SendKeyin(text); Wait(waitMs); });

        /// <summary>等待条件成立或超时，然后把结果交给 <paramref name="done"/>。</summary>
        void Until(Func<bool> condition, int timeoutMs, Action<bool> done)
        {
            _until = condition;
            _untilDeadline = _clock.ElapsedMilliseconds + timeoutMs;
            _untilDone = done;
        }

        static object ActiveTool()
        {
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
                foreach (var n in new[] { "Bentley.DgnPlatformNET.DgnPrimitiveTool", "Bentley.DgnPlatformNET.DgnTool" })
                {
                    var m = asm.GetType(n, false)?.GetMethod("GetActivePrimitiveTool", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
                    if (m != null) return m.Invoke(null, null);
                }
            return null;
        }

        static Form ManagerWindow() =>
            Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.GetType().FullName == "ElevationScale.UI.ManagerForm" && f.Visible);

        void PlanLoad()
        {
            // 1. 加载前的配置状态
            _steps.Enqueue(() =>
            {
                var entries = (ConfigurationManager.GetVariable("MS_ADDINPATH") ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(x => x.Trim()).ToList();
                bool onPath = entries.Any(x => { try { return SameDir(x, _dir); } catch (Exception) { return false; } });
                var others = entries.Where(x =>
                {
                    try { return !SameDir(x, _dir) && File.Exists(Path.Combine(x, Names[0] + ".dll")); }
                    catch (Exception) { return false; }
                }).ToList();
                _libraryDefined = ConfigurationManager.IsVariableDefined(LibraryVariable);
                Log("  plugin folder: " + _dir);
                Log("  plugin folder on MS_ADDINPATH: " + (onPath ? "yes" : "no"));
                Log("  other folders on MS_ADDINPATH holding the plugin: " + (others.Count == 0 ? "none" : string.Join(", ", others)));
                Log("  " + LibraryVariable + (_libraryDefined ? " = " + ConfigurationManager.GetVariable(LibraryVariable) : " is not defined"));
                Check(onPath == _onPath, "search path is set up as this check intends");
                Check(Names.All(n => Loaded(n) == null), "no plugin assembly loaded before the load key-in");
            });

            // 2. 依次尝试各个加载键入命令，直到插件被加载
            foreach (var keyin in _keyins)
            {
                string k = keyin;
                _steps.Enqueue(() =>
                {
                    if (Loaded(Names[0]) != null) return;
                    Log("> " + k);
                    _com.CadInputQueue.SendKeyin(k);
                    Until(() => Loaded(Names[0]) != null, 20000,
                        ok => Log(ok ? "  OBSERVED plugin loaded by this key-in" : "  OBSERVED plugin NOT loaded by this key-in (waited 20 s)"));
                });
            }
            _steps.Enqueue(() =>
            {
                bool loaded = Loaded(Names[0]) != null;
                Log("  RESULT plugin " + (loaded ? "loaded" : "not loaded by any of the key-ins"));
                if (_expectLoad) Check(loaded, "plugin loads in this configuration");
                if (loaded) PlanChecks();
            });
        }

        void PlanChecks()
        {
            // 3. 用只读的 ELEVSCALE CHECK 让插件用到 Core 与 UI，再看三个程序集来自哪里
            Keyin("ELEVSCALE CHECK", 500);
            _steps.Enqueue(() => Until(() => Names.All(n => Loaded(n) != null), 20000, ok =>
            {
                if (!ok) throw new TimeoutException("dependencies not loaded: " + string.Join(" | ", Names.Select(n => n + "=" + (Loaded(n)?.Location ?? "(not loaded)"))));
            }));
            _steps.Enqueue(() =>
            {
                foreach (var n in Names)
                {
                    var a = Loaded(n);
                    Check(SameDir(Path.GetDirectoryName(a.Location), _dir), $"{n} loaded from {a.Location} ({a.ManifestModule.ModuleVersionId})");
                }
                int copies = AppDomain.CurrentDomain.GetAssemblies().Count(a => a.GetName().Name.StartsWith("ElevationScale.", StringComparison.Ordinal));
                Check(copies == 3, $"exactly one copy of each plugin assembly is loaded ({copies})");
            });

            // 4. 定义库
            _steps.Enqueue(() =>
            {
                var provider = Loaded(Names[0]).GetType("ElevationScale.Ord.Tools.LibraryProvider", true);
                object lib = provider.GetProperty("Current", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static).GetValue(null);
                Func<string, object> get = p => lib.GetType().GetProperty(p).GetValue(lib);
                string state = get("State").ToString();
                int count = ((System.Collections.ICollection)get("Definitions")).Count;
                string summary = $"{get("Path")} state={state} definitions={count}";
                if (_libraryDefined) { Log("  library in use: " + summary); return; }
                string expected = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ElevationRuler", "ElevationScaleLibrary.xml");
                Check(string.Equals((string)get("Path"), expected, StringComparison.OrdinalIgnoreCase) && (state == "Writable" || state == "ReadOnly"),
                    "library variable undefined, default library in use: " + summary);
            });

            // 5. 管理器与各工具都能启动
            Keyin("ELEVSCALE MANAGER", 1800);
            _steps.Enqueue(() =>
            {
                var form = ManagerWindow();
                Check(form != null, "ELEVSCALE MANAGER opens the manager" + (form != null ? $" ('{form.Text}')" : $" (status='{_com.MessageCenter.StatusMessage}')"));
                form?.Close();
                Wait(800);
            });
            foreach (var pair in new[]
            {
                new[] { "ELEVSCALE LINE", "LineToRulerTool" }, new[] { "ELEVSCALE DRAW", "DrawRulerTool" },
                new[] { "ELEVSCALE EDIT se", "EditRulerTool" }, new[] { "ELEVSCALE SYNC", "ScopeTool" },
                new[] { "ELEVSCALE DELETE", "ScopeTool" }, new[] { "ELEVSCALE ORTHO", "OrthoTool" },
                new[] { "ELEVSCALE EXPLODE", "ScopeTool" },
            })
            {
                string keyin = pair[0], tool = pair[1];
                Keyin(keyin, 1300);
                _steps.Enqueue(() =>
                {
                    string actual = ActiveTool()?.GetType().Name ?? "(none)";
                    Check(actual == tool, $"{keyin} starts {tool}" + (actual == tool ? "" : $" (active tool: {actual}; status='{_com.MessageCenter.StatusMessage}')"));
                });
                Keyin("CHOOSE ELEMENT", 700);
            }
        }
    }
}
